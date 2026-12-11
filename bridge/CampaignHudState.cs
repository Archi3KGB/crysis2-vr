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
            log = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            if (reportVideo)
            {
                video = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateOrOpen(@"Local\Crysis2-XR-CampaignState-v3", 8);
                videoState = video.CreateViewAccessor();
            }
        }

        public void Poll()
        {
            long now = Environment.TickCount64;
            if (now < nextPoll) return;
            nextPoll = now + 80;
            const string marker = "CHUD::ActivateState(\"";
            while (log.ReadLine() is { } line)
            {
                const string level = "============================ Loading level ";
                int levelStart = line.IndexOf(level, StringComparison.Ordinal);
                if (levelStart >= 0)
                {
                    Intro = line.AsSpan(levelStart + level.Length).StartsWith("Intro ", StringComparison.OrdinalIgnoreCase);
                    transitionFilm = fullscreenFilm = false;
                    ScriptedCamera = suitCommunication = false;
                    suitCommunicationUntil = 0;
                }
                const string loadedLevel = "*LOADING: Level ";
                int loadedStart = line.IndexOf(loadedLevel, StringComparison.Ordinal);
                if (loadedStart >= 0)
                    Intro = line.AsSpan(loadedStart + loadedLevel.Length).StartsWith("Intro ", StringComparison.OrdinalIgnoreCase);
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
            videoState?.Write(0, (now << 4) | (VideoPlaying ? 1L : 0L) |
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
