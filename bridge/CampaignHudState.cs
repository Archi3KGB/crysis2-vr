internal static unsafe partial class Program
{
    private enum VrLanguage { English, Russian }

    private static string VrText(VrLanguage language, string english, string russian) =>
        language == VrLanguage.Russian ? russian : english;

    private sealed class CampaignHudState : IDisposable
    {
        private readonly StreamReader log;
        private readonly System.IO.MemoryMappedFiles.MemoryMappedFile video;
        private readonly System.IO.MemoryMappedFiles.MemoryMappedViewAccessor videoState;
        public bool VideoPlaying { get; private set; }
        public bool Intro { get; private set; }
        public bool MinimalHud { get; private set; }
        private long nextPoll;
        private bool transitionFilm;
        private bool fullscreenFilm;
        private bool suitCommunication;
        private long suitCommunicationUntil;

        public bool ScriptedCamera { get; private set; }
        public bool SuitCommunication => suitCommunication || Environment.TickCount64 < suitCommunicationUntil;
        public bool MenuOpen { get; private set; }
        public bool UpgradesOpen { get; private set; }
        public bool PauseOpen => MenuOpen && !UpgradesOpen;
        public bool CampaignOpen { get; private set; }
        public string Level { get; private set; }
        public string GameDirectory { get; }
        public int SceneRevision { get; private set; }
        public VrLanguage Language { get; private set; }

        public static bool TryReadGameLanguage(string line, out VrLanguage language)
        {
            language = VrLanguage.English;
            const string marker = "LoadLocalizationData() is loading localization file=localization_";
            int start = line.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start < 0) return false;
            start += marker.Length;
            int end = line.IndexOf(".xml", start, StringComparison.OrdinalIgnoreCase);
            if (end <= start) return false;
            if (line.AsSpan(start, end - start).Equals("Russian", StringComparison.OrdinalIgnoreCase))
                language = VrLanguage.Russian;
            return true;
        }

        public CampaignHudState(string path, bool reportVideo = false)
        {
            GameDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
            log = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            if(reportVideo)SavePreview.Start(GameDirectory); if (reportVideo)
            {
                video = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateOrOpen(@"Local\Crysis2-XR-CampaignState-v3", 8);
                videoState = video.CreateViewAccessor();
            }
        }

                // Native cinematic movies are keyed by the script, not the catalyst balance.
        private long visorStart, visorEnd, prophetArmed, prophetScene;
        private long distortionStart, distortionEnd;
        // Arm before the movie. The engine can block frame updates during level load.
        private long downtownUntil;
        private bool firstSpore, wideVisor, bootVisor;
        private bool VisorActive(long now) => visorStart>0 && now>=visorStart && now<visorEnd && !MenuOpen && !VideoPlaying;
        public float VisorTime {
            get {
                var now=Environment.TickCount64;
                if(MenuOpen || VideoPlaying || now<distortionStart || now>=distortionEnd)return -1f;
                return 11.9f*(now-distortionStart)/(distortionEnd-distortionStart);
            }
        }
        private void BeginVisor(long now,int ms,bool blue,string source) {
            visorStart=now;visorEnd=now+ms;
            // The two placement bits together select the chair movie in both levels.
            bool cradle=source.Equals("cradleboot",StringComparison.OrdinalIgnoreCase);
            wideVisor=blue || cradle;
            bootVisor=source=="Prophet" || cradle;
            firstSpore=blue && source.StartsWith("Spore1_",StringComparison.OrdinalIgnoreCase);
            // On checkpoint resumes the objective event may have already passed.
            if(firstSpore) {
                if(now<distortionStart || now>=distortionEnd || now-distortionStart>5000)
                    distortionStart=now-2900;
                distortionEnd=distortionStart+11900;
            } else {
                distortionStart=blue?now:0;
                distortionEnd=blue?now+6050:0;
            }
            Console.WriteLine($"Visor begin {source} tick={now} interference={blue}");
        }
        private void EndVisor(long now,bool returning=false) {
            if(visorStart!=0) Console.WriteLine($"Visor end tick={now} elapsed={now-visorStart}");
            visorStart=visorEnd=prophetArmed=prophetScene=0;
            if(!returning || !firstSpore || now-distortionStart<7900)
                distortionStart=distortionEnd=0;
            firstSpore=bootVisor=false;
        }
        private void VisorEvent(string line,long now) {
            if(line.Contains("Precaching render data for cutscene: cine_blackoppushed2",StringComparison.OrdinalIgnoreCase) ||
               line.Contains("/Videos/Levels/downtown.usm",StringComparison.OrdinalIgnoreCase))
                downtownUntil=now+120000;
            else if(line.Contains(" is loaded in ",StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("[LOAD GAME] Loading saved game",StringComparison.OrdinalIgnoreCase) ||
                    (line.Contains("==== Loading level ",StringComparison.OrdinalIgnoreCase) &&
                     !line.Contains("Loading level downtown ",StringComparison.OrdinalIgnoreCase)))
                downtownUntil=0;
            const string movie="setMoviePath(/Videos/CinematicHud/";
            if(line.Contains("Loading level ",StringComparison.OrdinalIgnoreCase) ||
               line.Contains("[CryAction] LoadGame:",StringComparison.Ordinal) ||
               line.Contains("CHUD::ActivateState(\"no_hud\")",StringComparison.Ordinal))
                EndVisor(now);
            if(line.EndsWith("MissionObjective Alienvessel.Alien_Vessel_Objective_06 Completed",StringComparison.OrdinalIgnoreCase)){
                distortionStart=now+2100;
                distortionEnd=distortionStart+11900;
                Console.WriteLine($"Visor catalyst interference tick={distortionStart}");
            }
            if(line.Contains("Precaching render data for cutscene: cine_intro_prophet",StringComparison.OrdinalIgnoreCase))
                {prophetArmed=now;prophetScene=0;}
            if(prophetArmed!=0 && now-prophetArmed<30000 && line.Contains("CHUD::ActivateState(\"sp_cutscene\")",StringComparison.Ordinal)) {
                if(prophetScene==0)prophetScene=now;
                else if(now-prophetScene>=4000 && now-prophetScene<14500){
                    BeginVisor(now,13500,false,"Prophet");
                    prophetArmed=0;
                }
            }
            int at=line.IndexOf(movie,StringComparison.OrdinalIgnoreCase);
            if(at>=0) {
                int end=line.IndexOf(".usm)",at,StringComparison.OrdinalIgnoreCase);
                if(end>at+movie.Length){
                    string key=line.Substring(at+movie.Length,end-at-movie.Length);
                    bool spore=key.StartsWith("Spore",StringComparison.OrdinalIgnoreCase);
                    BeginVisor(now,spore?7000:14000,spore,key);
                }
            }
            if((prophetArmed==0 || prophetScene!=0) && line.Contains("CHUD::ActivateState(\"sp_core_hud\")",StringComparison.Ordinal))
                EndVisor(now,true);
            if(line.Contains("CHUD::ActivateState(\"infiction_menu\")",StringComparison.Ordinal))
                EndVisor(now);
        }

        private long lastWater;
        private long cellUntil;
        public long PanelAck {get;private set;}
        public int PanelSide {get;private set;}
        public bool CellReady(long now,CampaignPrompt p)=>now<cellUntil && (p is CampaignPrompt.None or CampaignPrompt.Use or CampaignPrompt.Grab);
        private long bellUntil;
        public bool Doorbell(long now)=>now<bellUntil;
        public int WaterDepth {get;private set;}
        public bool IsSwimming(long now)=>lastWater>0 && now-lastWater<480;
        private void ReadWater(string line,long now){
            if(line.Contains("[VRCell] pressed TurnedOn") || line.Contains("[VRCell] pressed TurnedOff")){
                PanelAck=now;PanelSide=line.Contains(" 1 ")?1:2;
            }
            if(line.Contains("[VRCell] ready"))cellUntil=now+350;
            if(line.Contains("[VRCell] pressed") || line.Contains("Loading level ") || line.Contains("LoadGame:"))cellUntil=0;
            if(line.Contains("[VRBell] ready"))bellUntil=now+470;
            if(line.Contains("[VRBell] pressed") || line.Contains("Loading level "))bellUntil=0;
            int i=line.IndexOf("[VRWater] ",StringComparison.Ordinal);
            if(i<0)return;
            var fields=line.AsSpan(i+10).Trim();
            int k=fields.IndexOf(' ');
            if(k<0 || !int.TryParse(fields[..k],out int depth)){
                lastWater=0;WaterDepth=0;return;
            }
            WaterDepth=depth;lastWater=now;
        }
        public void Poll()
        {
            long now = Environment.TickCount64;
            if (now < nextPoll) return;
            nextPoll = now + 80;
            const string marker = "CHUD::ActivateState(\"";
            while (log.ReadLine() is { } line)
            {
                SavePreview.Observe(line,now); ReadWater(line,now);VisorEvent(line,now);
                const string level = "============================ Loading level ";
                int levelStart = line.IndexOf(level, StringComparison.Ordinal);
                // Even the same checkpoint can reuse all of its object IDs.
                if (levelStart >= 0 || line.Contains("[CryAction] LoadGame:", StringComparison.Ordinal) ||
                    line.Contains("CHUD::ActivateState(\"no_hud\")", StringComparison.Ordinal))
                    {SceneRevision++;lastWater=0;}
                if (levelStart >= 0)
                {
                    {
                    Level = line[(levelStart + level.Length)..].Trim().Split(' ')[0];
                    Intro = string.Equals(Level,"Intro",StringComparison.OrdinalIgnoreCase);
                    }
                    transitionFilm = fullscreenFilm = false;
                    ScriptedCamera = suitCommunication = false;
                    suitCommunicationUntil = 0;
                }
                const string loadedLevel = "*LOADING: Level ";
                int loadedStart = line.IndexOf(loadedLevel, StringComparison.Ordinal);
                if (loadedStart >= 0)
                    {
                    Level = line[(loadedStart + loadedLevel.Length)..].Trim().Split(' ')[0];
                    Intro = string.Equals(Level,"Intro",StringComparison.OrdinalIgnoreCase);
                    }
                // These transition videos play through the menu without suspending the scene renderer.
                if (line.Contains("CFlashMenuObject::PlayVideo", StringComparison.Ordinal) &&
                    (line.Contains("'/Videos/Levels/Intro.usm'", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("'/Videos/Levels/BatteryPark_st.usm'", StringComparison.OrdinalIgnoreCase)))
                    transitionFilm = true;
                if (line.Contains("Disable scene rendering for playback of FMV sequence", StringComparison.Ordinal))
                    fullscreenFilm = true;
                else if (line.Contains("re-enable scene rendering after playback of FMV sequence", StringComparison.Ordinal))
                    transitionFilm = fullscreenFilm = false;
                VideoPlaying = transitionFilm || fullscreenFilm;
                if (line.Contains("setMoviePath(/Videos/CinematicHud/gouldhackingsuit.usm)", StringComparison.OrdinalIgnoreCase))
                    suitCommunication = true;
                if (TryReadGameLanguage(line, out VrLanguage language))
                    Language = language;
                int at = line.IndexOf(marker, StringComparison.Ordinal);
                if (at < 0 || at + marker.Length > line.Length - 2 ||
                    !line.EndsWith("\")", StringComparison.Ordinal)) continue;
                var state = line.AsSpan(at + marker.Length, line.Length - at - marker.Length - 2);
                CampaignOpen = state.SequenceEqual("sp_core_hud");
                ScriptedCamera = state.SequenceEqual("sp_cutscene");
                if (CampaignOpen && suitCommunication)
                {
                    suitCommunication = false;
                    // The native sequence flag can outlive the HUD transition by a frame.
                    suitCommunicationUntil = now + 200;
                }
                MinimalHud = state.SequenceEqual("minimal_hud");
                UpgradesOpen = state.SequenceEqual("infiction_menu");
                MenuOpen = UpgradesOpen || state.SequenceEqual("menu");
            }
            videoState?.Write(0, (now<downtownUntil?1L<<59:0L) | (VisorActive(now)?(1L<<62) | (wideVisor?1L<<61:0L) | (bootVisor?1L<<60:0L) | (firstSpore?1L<<58:0L):0L) | (now << 4) | (VideoPlaying ? 1L : 0L) |
                (ScriptedCamera ? 2L : 0L) | (Intro ? 4L : 0L) | (SuitCommunication ? 8L : 0L));
        }

        public void Dispose()
        {
            videoState?.Dispose();
            video?.Dispose();
            log.Dispose();
        }
    }
}





