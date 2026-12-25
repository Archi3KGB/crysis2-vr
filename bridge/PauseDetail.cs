using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Numerics;

internal static unsafe partial class Program
{
    private static int CheckPauseDetails(string[] args)
    {
        if (args.Length < 3) throw new ArgumentException("Pass the pause feed and a preview path.");
        using var feed = new PauseDetailFeed(args[1]);
        var panels = new Dictionary<string, PauseDetailPage>();
        int revision = 0;
        foreach (string line in File.ReadLines(args[1]))
        {
            feed.Read(line);
            if (feed.Latest is PauseDetailPage state && state.Revision != revision)
            {
                revision = state.Revision;
                if (state.Title.Length > 0 && state.Rows.Length > 0 && !state.Capturing)
                    panels[state.Title] = state;
            }
        }
        if (panels.Count == 0) throw new InvalidOperationException("No complete pause details were captured.");
        foreach (var (name, state) in panels)
        {
            var panel = new PauseDetailPanel();
            panel.Update(state);
            if (panel.Hit(state, new Vector2(0.16f, 0.86f)) != 10)
                throw new InvalidOperationException("Pause details do not route Back.");
            if (state.Apply && panel.Hit(state, new Vector2(0.85f, 0.86f)) != 12)
                throw new InvalidOperationException("Pause details do not route Apply.");
            if (!state.Rows.Any(row => row.Type != PauseRowType.Button) &&
                panel.Hit(state, new Vector2(0.4f, 0.24f)) != 32)
                throw new InvalidOperationException("Could not select the first pause action.");
            using var bitmap = panel.Draw(state, 0, VrLanguage.Russian, "");
            bitmap.Save($"{args[2]}-{name.TrimStart('@')}.png", ImageFormat.Png);
            Console.WriteLine($"{state.Screen} {name} rows={state.Rows.Length} apply={state.Apply}");
        }
        return 0;
    }
    private enum PauseRowType { Button, Slider, Switch, Dropdown, Binding, Display }
    private sealed record PauseOption(string Label, string Value);
    private sealed record PauseDetailRow(PauseRowType Type, string Label, string Id, string Value,
        float Minimum, float Maximum, PauseOption[] Options, int NativeIndex = -1, string Parameter = "")
    {
        public bool Editable => Type == PauseRowType.Slider ? Maximum > Minimum : Options.Length > 0;
    }
    private sealed record PauseDetailPage(int Screen, int Revision, string Title, PauseDetailRow[] Rows, bool Apply,
        bool Capturing, bool Splash = false, string Subscreen = "", bool NativeDialog = false, bool ApplyBrightness = false)
    {
        public NativePauseCommand TitleApply => ApplyBrightness ? NativePauseCommand.ApplyBrightness :
            Apply ? NativePauseCommand.Apply : 0;

        // The frontend can publish the login screen before Flash announces its movie.
        public bool StartupLogin => Subscreen.EndsWith("cw2_MPLoading.gfx", StringComparison.OrdinalIgnoreCase) ||
            Screen == 4 && !Splash && Title.Length == 0 && Rows.Length == 0 && Subscreen.Length == 0;

        public bool UsesNativeTitleSurface => !Capturing &&
            (NativeDialog || !Splash && Rows.Length == 0 && Subscreen.Length > 0 && !StartupLogin);
    }
    private sealed record MenuConfirmation(int Screen, int Revision, NativePauseCommand Action,
        string Title, string Body, string Accept, NativePauseCommand Cancel = 0);

    // Per-campaign cache. Never write to a CSF, metadata file or profile.
    private static class SavePreview
    {
        private static string root;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> places=new(StringComparer.OrdinalIgnoreCase);
        private static string pending, loading, location;
        private static long due, until;
        private static bool saving;
        private static readonly System.Text.RegularExpressions.Regex Saved=new(
            @"saving to '([^']+\.CSF)'.*checkpoint=""([^""]+)""",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static string Short(string file)=>System.Text.RegularExpressions.Regex.Replace(file,@"^.*?(?=\d+_[A-Za-z0-9]+_\d+\.CSF$)","");
        private static string Clean(string cp){
            var r=System.Text.RegularExpressions.Regex.Replace(cp,@"^CP\d+[A-Za-z]?_","").Replace('_',' ');
            r=System.Text.RegularExpressions.Regex.Replace(r,@"(?<=[a-z])(?=[A-Z0-9])"," ");
            return r.Replace("Gould Apartment Cine","Gould’s Apartment").Replace("Maint Room","Maintenance Room")
                .Replace("Hoteltop","Hotel Roof").Replace("Hvy Approach","Heavy Approach");
        }
        private static void Record(string file,string cp){
            if(cp.Length>0 && cp!="(null)")places[Short(file)]=Clean(cp);
        }
        internal static void Start(string game){
            root=game;
            Task.Run(()=>{
                try{
                    string logs=Path.Combine(game,"launcher_logs");
                    if(!Directory.Exists(logs))return;
                    // Read archived save events once off the render thread, newest first.
                    var wanted=Directory.EnumerateFiles(Path.Combine(game,"USER","SaveGames"),"*.CSF")
                        .Select(f=>Short(Path.GetFileName(f))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach(var log in Directory.EnumerateFiles(logs,"Game_*.log").OrderByDescending(f=>f).Take(400)){
                        if(wanted.Count==0)break;
                        try{
                            foreach(var line in File.ReadLines(log)){
                                if(!line.Contains("[SAVE GAME]"))continue;
                                var m=Saved.Match(line);
                                if(m.Success && wanted.Remove(Short(m.Groups[1].Value)) && m.Groups[2].Value!="(null)")
                                    places.TryAdd(Short(m.Groups[1].Value),Clean(m.Groups[2].Value));
                            }
                        }catch(IOException){}
                    }
                }catch(Exception ex){Console.WriteLine("Checkpoint history unavailable: "+ex.Message);}
            });
        }
        internal static void Observe(string line,long now){
            if(root==null)return;
            if(line.Contains("[SAVE GAME]")){
                var m=Saved.Match(line);
                if(!m.Success)return;
                Record(m.Groups[1].Value,m.Groups[2].Value);
                pending=m.Groups[1].Value;saving=true;due=now+300;until=now+5000;
            }else if(line.Contains("[CryAction] LoadGame: '")){
                var parts=line.Split('\'');
                if(parts.Length<3)return;
                if(parts[2].Contains("done.")){
                    if(loading==parts[1] && location!=null)Record(loading,location);
                    pending=parts[1];saving=false;due=now+1100;until=now+6500;
                }else{pending=null;loading=parts[1];location=null;}
            }else if(line.Contains("Loading checkpoint ")){
                location=line.Split("Loading checkpoint ").Last().Trim();
            }else if(line.Contains("HUD: Unloading HUD."))pending=null;
        }
        private static string Key(string file){
            if(root==null || Path.GetFileName(file)!=file || !file.EndsWith(".CSF",StringComparison.OrdinalIgnoreCase))return null;
            var f=new FileInfo(Path.Combine(root,"USER","SaveGames",file));
            if(!f.Exists)return null;
            var meta=new FileInfo(Path.ChangeExtension(f.FullName,".meta"));
            long version=meta.Exists ? meta.LastWriteTimeUtc.Ticks : f.LastWriteTimeUtc.Ticks;
            return Path.Combine(root,"USER","VRPreviews",file+"."+version+"."+f.Length+".jpg");
        }
        internal static string Request(){
            long now=Environment.TickCount64;
            if(pending==null || now<due || now>until)return null;
            due=now+400;
            try{
                string name=pending;
                if(saving){
                    string dir=Path.Combine(root,"USER","SaveGames");
                    var match=Directory.EnumerateFiles(dir,"*.CSF").Where(f=>Path.GetFileName(f).Equals(name,StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith("_"+name,StringComparison.OrdinalIgnoreCase)).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                    if(match==null || (DateTime.UtcNow-File.GetLastWriteTimeUtc(match)).TotalSeconds>8)return null;
                    name=Path.GetFileName(match);
                }
                string path=Key(name);
                if(path==null)return null;
                pending=null;
                return File.Exists(path)?null:path;
            }catch(Exception){pending=null;return null;}
        }
        internal static string Describe(string file,out string elapsed,out string number){
            string[] parts=Path.GetFileNameWithoutExtension(file).Split('_');
            elapsed="";number="";
            if(parts.Length>2 && int.TryParse(parts[^1],out int seconds) && seconds>=0){
                elapsed=$"{seconds/60:00}:{seconds%60:00}";
                if(int.TryParse(parts[^3],out int id))number=$"#{id:00}";
            }
            if(places.TryGetValue(Short(file),out string name))return name;
            return parts[^1].Equals("crysis",StringComparison.OrdinalIgnoreCase)?"Mission start":"Checkpoint";
        }
        internal static Bitmap Picture(string file){
            try{
                string path=Key(file);
                if(path==null || !File.Exists(path) || new FileInfo(path).Length>128000)return null;
                return new Bitmap(path);
            }catch(Exception){return null;}
        }
    }

    private sealed class SaveFrame : IDisposable
    {
        private nint texture;
        private string dest;
        private int width,height;
        private bool rgba;
        internal void Capture(nint device,nint context,nint image,int wide,int high,int format){
            if(texture!=0 || (dest=SavePreview.Request())==null)return;
            int eye=wide/2;
            width=Math.Min(eye,high*16/9);height=width*9/16;
            if(width<192 || height<108)return;
            rgba=format==28 || format==29;
            var desc=new SharedTextureDesc{Width=(uint)width,Height=(uint)height,Mips=1,ArraySize=1,Format=(uint)format,Samples=1,Usage=3,CpuAccess=0x20000};
            var create=(delegate* unmanaged<nint,SharedTextureDesc*,nint,out nint,int>)(*(nint**)device)[5];
            if(create(device,&desc,0,out texture)<0){texture=0;return;}
            int x=(eye-width)/2,y=(high-height)/2;
            int* box=stackalloc int[]{x,y,0,x+width,y+height,1};
            var copy=(delegate* unmanaged<nint,nint,uint,uint,uint,uint,nint,uint,int*,void>)(*(nint**)context)[46];
            copy(context,texture,0,0,0,0,image,0,box);
        }
        internal void Poll(nint context){
            if(texture==0)return;
            var map=(delegate* unmanaged<nint,nint,uint,uint,uint,SharedMappedTexture*,int>)(*(nint**)context)[14];
            SharedMappedTexture data;
            int hr=map(context,texture,0,1,0x100000,&data);
            if(hr==unchecked((int)0x887A000A))return;
            if(hr!=0){Dispose();return;}
            const int w=256,h=144;
            var bytes=new byte[w*h*4];
            int bright=0;
            try{
                for(int y=0;y<h;y++){
                    byte* row=(byte*)data.Data+((4*y+1)*height/(4*h))*data.RowPitch;
                    byte* lower=(byte*)data.Data+((4*y+3)*height/(4*h))*data.RowPitch;
                    for(int x=0;x<w;x++){
                        int l=4*((4*x+1)*width/(4*w)),r=4*((4*x+3)*width/(4*w));
                        int i=(y*w+x)*4;
                        for(int c=0;c<3;c++)bytes[i+(rgba?2-c:c)]=(byte)((row[l+c]+row[r+c]+lower[l+c]+lower[r+c]+2)/4);
                        if(bytes[i+1]>24)bright++;
                    }
                }
            }finally{
                ((delegate* unmanaged<nint,nint,uint,void>)(*(nint**)context)[15])(context,texture,0);
                Dispose();
            }
            if(bright<w*h/100)return;
            string file=dest;
            Task.Run(()=>{
                try{
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using var stream=new MemoryStream();
                    var gamma=new byte[256];
                    for(int j=0;j<256;j++)gamma[j]=(byte)Math.Round(255*Math.Pow(j/255.0,0.8));
                    for(int j=0;j<bytes.Length;j++)bytes[j]=gamma[bytes[j]];
                    fixed(byte* pixels=bytes){
                        using var image=new Bitmap(w,h,w*4,PixelFormat.Format32bppRgb,(nint)pixels);
                        image.Save(stream,ImageFormat.Jpeg);
                    }
                    using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    stream.WriteTo(output);
                }catch(Exception ex){Console.WriteLine("Checkpoint preview skipped: "+ex.Message);}
            });
        }
        public void Dispose(){if(texture!=0)System.Runtime.InteropServices.Marshal.Release(texture);texture=0;}
    }

    private sealed class PauseDetailFeed : IDisposable
    {
        private readonly string path;
        private StreamReader log;
        private long next;
        private int revision, difficultyLevel;
        private string title = "";
        private bool apply, applyNoCommand, capturing, splash, nativeDialog;
        private string subscreen = "";
        private readonly List<PauseDetailRow> rows = new();
        private readonly SortedDictionary<int, PauseDetailRow> bindings = new();
        private readonly Dictionary<int, string> keyValues = new();
        // Vehicle controls shown in the pause menu.
        private static readonly (string Action, string Control)[] VehicleControls =
        {
            ("steer", "LS"), ("look", "RS"), ("throttle", "RT"), ("reverse", "LT"), ("handbrake", "A"),
            ("primary", "RT"), ("secondary", "LT"), ("seat", "X"), ("exit", "B"),
            ("lights", "D-pad ↑"), ("horn", "D-pad ↓")
        };
        public PauseDetailPage Latest { get; private set; }
        public long DisplayDeadline { get; private set; }

        public PauseDetailFeed(string path) => this.path = path;

        public void Poll(long now)
        {
            if (now < next) return;
            next = now + 55;
            if (log == null)
            {
                try
                {
                    log = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete));
                }
                catch (IOException) { return; }
            }
            for (int i = 0; i < 1600 && log.ReadLine() is { } line; ++i)
                Read(line);
        }

        public void Read(string line)
        {
            var columns = line.Split('\t');
            switch (columns[0])
            {
                case "reset":
                    title = "";
                    rows.Clear();
                    bindings.Clear();
                    keyValues.Clear();
                    apply = false;
                    applyNoCommand = false;
                    difficultyLevel = 0;
                    capturing = false;
                    splash = false;
                    nativeDialog = false;
                    subscreen = "";
                    break;
                case "addScreen" when columns.Length > 5: title = columns[5]; break;
                case "addSubScreen" when columns.Length > 1:
                    subscreen = columns[1];
                    splash = columns[1].EndsWith("SplashScreen.gfx", StringComparison.OrdinalIgnoreCase);
                    break;
                case "addButton" when columns.Length > 3:
                case "addQuitButton" when columns.Length > 3:
                case "addKeyBinding" when columns.Length > 3:
                    rows.Add(new(PauseRowType.Button, columns[1], columns[3], "", 0, 0, Array.Empty<PauseOption>(),
                        Parameter:columns.Length>4?columns[4]:""));
                    break;
                case "addAssetButton" when columns.Length > 4:
                    rows.Add(new(PauseRowType.Button, columns[1], columns[4], "", 0, 0, Array.Empty<PauseOption>(),
                        Parameter:columns.Length>5?columns[5]:""));
                    break;
                case "saveRow" when columns.Length > 2:
                    rows.Add(new(PauseRowType.Button,CheckpointLabel(columns[1]),"vr_load_checkpoint",columns[2],
                        0,0,Array.Empty<PauseOption>(),Parameter:columns[1]));
                    break;
                case "stat" when columns.Length > 2:
                    if (columns[1].StartsWith("@ui_menu_stats_",StringComparison.OrdinalIgnoreCase))
                        rows.Add(new(PauseRowType.Display,columns[1],"",columns[2],0,0,Array.Empty<PauseOption>()));
                    break;
                case "addSlider" when columns.Length > 8:
                    float.TryParse(columns[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float low);
                    float.TryParse(columns[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float high);
                    rows.Add(new(PauseRowType.Slider, columns[1], columns[3], columns[8], low, high, Array.Empty<PauseOption>()));
                    break;
                case "addSwitch" when columns.Length > 5:
                case "addDropdownBox" when columns.Length > 5:
                    rows.Add(new(columns[0] == "addSwitch" ? PauseRowType.Switch : PauseRowType.Dropdown,
                        columns[1], columns[3], columns[5], 0, 0, Array.Empty<PauseOption>()));
                    break;
                case "addSwitchOption" when columns.Length > 3:
                case "addDropdownOption" when columns.Length > 3:
                    int index = rows.FindLastIndex(row => row.Id.Equals(columns[1], StringComparison.OrdinalIgnoreCase));
                    if (index >= 0)
                    {
                        var row = rows[index];
                        var option = new PauseOption(columns[2], columns[3]);
                        rows[index] = row with { Options = row.Options.Append(option).ToArray() };
                    }
                    break;
                case "setButtonValue" when columns.Length > 2:
                case "setSliderValue" when columns.Length > 2:
                case "setSwitchValue" when columns.Length > 2:
                case "setDropdownValue" when columns.Length > 2:
                    int found = rows.FindLastIndex(row => row.Id.Equals(columns[1], StringComparison.OrdinalIgnoreCase));
                    if (found >= 0) rows[found] = rows[found] with { Value = columns[2] };
                    break;
                case "addApplyButton": apply = true; break;
                case "addApplyNoCmdButton": applyNoCommand = true; break;
                case "fadeMenuOut": nativeDialog=true; break;
                case "fadeMenuIn": nativeDialog=false; break;
                case "displayConfirm" when columns.Length > 1 && long.TryParse(columns[1],out long deadline):
                    DisplayDeadline=deadline;
                    break;
                case "keyCapture" when columns.Length > 1: capturing = columns[1] == "1"; break;
                case "_root.Root.SubScreenCurrent.setLayout" when title == "@menu_vehicle_controls" &&
                    columns.Length > 1 && columns[1] == "default" && rows.Count == 0:
                    foreach (var (action, control) in VehicleControls)
                        rows.Add(new(PauseRowType.Display, $"@menu_vr_vehicle_{action}", "", control, 0, 0,
                            Array.Empty<PauseOption>()));
                    break;
                case "_root.Root.SubScreenCurrent.UpdateStatsGroup": keyValues.Clear(); break;
                case "keyValue" when columns.Length > 3 && int.TryParse(columns[1], out int slot):
                    keyValues[slot] = columns[2];
                    if (slot % 3 == 2 && int.TryParse(columns[3], out int binding) && binding is >= 0 and < 74 &&
                        keyValues.TryGetValue(slot - 2, out string name) && keyValues.TryGetValue(slot - 1, out string key))
                        bindings[binding] = new(PauseRowType.Binding, name, columns[2], key, 0, 0,
                            Array.Empty<PauseOption>(), binding);
                    break;
                case "difficultyLevel" when columns.Length > 1 && int.TryParse(columns[1], out int level):
                    difficultyLevel = level;
                    break;
                case "commit" when columns.Length > 1 && int.TryParse(columns[1], out int screen):
                    var visibleRows = bindings.Count > 0 ? bindings.Values.ToArray() : rows.ToArray();
                    if (rows.Any(row => row.Id == "change_difficulty"))
                    {
                        string[] labels = { "@menu_difficulty_recruit", "@menu_difficulty_soldier",
                            "@menu_difficulty_veteran", "@menu_difficulty_supersoldier" };
                        visibleRows = labels.Select((label, i) => new PauseDetailRow(PauseRowType.Button, label,
                            "change_difficulty", difficultyLevel == i + 1 ? "@menu_vr_current_difficulty" : "",
                            0, 0, Array.Empty<PauseOption>())).ToArray();
                    }
                    Latest = new PauseDetailPage(screen, ++revision, title,
                        visibleRows, apply, capturing, splash, subscreen,
                        nativeDialog, applyNoCommand && screen == 2 && subscreen.EndsWith("GammaSetup.gfx", StringComparison.OrdinalIgnoreCase));
                    break;
            }
        }

        public void Dispose() => log?.Dispose();

        private static string CheckpointLabel(string filename)
        {
            string name=Path.GetFileNameWithoutExtension(filename);
            string[] parts=name.Split('_');
            if (parts.Length>2 && (int.TryParse(parts[^1],out _) || parts[^1]=="crysis"))
                return "@vr_checkpoint_"+parts[^2];
            return name;
        }
    }

    private sealed class PauseDetailPanel
    {
        public const int RowsPerPage = 5, Width = 1140, Height = 720;
        private const int Back = 10, Apply = 12, PreviousPage = -2, NextPage = -3;
        public const int VrSettings = -4;
        public const int CancelConfirmation = -5, AcceptConfirmation = -6;
        public const int VirtualKeyOffset=256;
        private static readonly (string Label,ushort Key)[][] KeyRows=
        {
            "1234567890".Select(c=>(c.ToString(),(ushort)c)).ToArray(),
            "QWERTYUIOP".Select(c=>(c.ToString(),(ushort)c)).ToArray(),
            "ASDFGHJKL".Select(c=>(c.ToString(),(ushort)c)).ToArray(),
            "ZXCVBNM".Select(c=>(c.ToString(),(ushort)c)).ToArray(),
            new (string,ushort)[] {("Space",32),("Ctrl",17),("Shift",16),("Alt",18),("↑",38),("←",37),("↓",40),("→",39),("Tab",9),("Enter",13)}
        };
        private static Rectangle KeyBounds(int row,int index)=>
            new(282+index*80,155+row*83,76,67);
        private static readonly Rectangle CancelBox = new(464,420,190,51);
        private static readonly Rectangle ConfirmBox = new(669,420,201,51);
        private static readonly Rectangle TitleSettingsBox = new(24, 243, 226, 65);
        private static readonly Rectangle TitleStartBox = new(282, 169, 795, 66);
        private static readonly Rectangle TitleHomeBox = new(24,120,226,65);
        private static readonly Rectangle GameSettingsBox = new(24,194,226,49);
        private static readonly Rectangle BackBounds = new(70, 585, 244, 78);
        private static readonly Rectangle ApplyBounds = new(826, 585, 244, 78);
        private static readonly Rectangle PreviousBounds = new(420, 585, 105, 78);
        private static readonly Rectangle NextBounds = new(615, 585, 105, 78);
        private static readonly Rectangle FrontBack = new(282,648,130,47);
        private static readonly Rectangle FrontApply = new(826,648,251,47);
        private static readonly Rectangle FrontPrevious = new(444,648,101,47);
        private static readonly Rectangle FrontNext = new(637,648,103,47);
        private int page, screen;
        public int PageNumber => page;

        public void Update(PauseDetailPage detail)
        {
            if (detail == null || screen == detail.Screen) return;
            page = 0;
            screen = detail.Screen;
        }

        public int Hit(PauseDetailPage detail, Vector2? cursor, bool frontend = false, MenuConfirmation confirm = null)
        {
            if (cursor is not Vector2 point) return 0;
            int x = (int)(Width * point.X), y = (int)(Height * point.Y);
            if (confirm != null) return CancelBox.Contains(x,y) ? CancelConfirmation :
                ConfirmBox.Contains(x,y) ? AcceptConfirmation : 0;
            if (detail?.Capturing==true)
            {
                if (FrontBack.Contains(x,y)) return (int)NativePauseCommand.CancelBinding;
                for (int row=0; row<KeyRows.Length; ++row)
                    for (int key=0;key<KeyRows[row].Length;++key)
                        if (KeyBounds(row,key).Contains(x,y))
                            return VirtualKeyOffset+KeyRows[row][key].Key;
                return 0;
            }
            if (frontend && TitleSettingsBox.Contains(x,y)) return VrSettings;
            if (frontend && detail?.Splash == true)
                return TitleStartBox.Contains(x,y) ? (int)NativePauseCommand.EnterTitle : 0;
            if (frontend && detail?.StartupLogin == true)
                return TitleStartBox.Contains(x,y) ? (int)NativePauseCommand.ContinueOffline : 0;
            if (frontend && detail?.Rows.Length>0 && TitleHomeBox.Contains(x,y)) return (int)NativePauseCommand.TitleHome;
            if (frontend && detail?.Rows.Length>0 && GameSettingsBox.Contains(x,y)) return (int)NativePauseCommand.Settings;
            var back=frontend?FrontBack:BackBounds;
            if (detail == null) return back.Contains(x,y) ? Back : 0;
            if (detail.Capturing) return back.Contains(x, y) ? (int)NativePauseCommand.CancelBinding : 0;
            if (back.Contains(x, y)) return Back;
            int applyAction = frontend ? (int)detail.TitleApply : detail.Apply ? Apply : 0;
            if (applyAction != 0 && (frontend ? FrontApply : ApplyBounds).Contains(x, y)) return applyAction;
            if (page > 0 && (frontend?FrontPrevious:PreviousBounds).Contains(x, y)) return PreviousPage;
            if ((page + 1) * RowsPerPage < detail.Rows.Length && (frontend?FrontNext:NextBounds).Contains(x, y)) return NextPage;

            for (int i = 0; i < RowsPerPage; ++i)
            {
                int row = page * RowsPerPage + i;
                if (row >= detail.Rows.Length || row >= 74) break;
                var bounds = GetRow(i, frontend);
                if (!bounds.Contains(x, y)) continue;
                if (detail.Rows[row].Type is PauseRowType.Button or PauseRowType.Binding)
                    return 32 + (detail.Rows[row].NativeIndex >= 0 ? detail.Rows[row].NativeIndex : row) * 3;
                if (!detail.Rows[row].Editable) return 0;
                if (Left(bounds).Contains(x, y)) return 33 + row * 3;
                if (Right(bounds).Contains(x, y)) return 34 + row * 3;
            }
            return 0;
        }

        public int Select(int hit)
        {
            if (hit == PreviousPage || hit == NextPage)
            {
                page += hit == NextPage ? 1 : -1;
                return 0;
            }
            return hit;
        }

        private static Rectangle GetRow(int index, bool frontend = false) =>
            new(frontend ? 282 : 70, 147 + index * 83, frontend ? 795 : 1000, 67);
        private static Rectangle Left(Rectangle row) => new(row.Right - 352, row.Y, 65, row.Height);
        private static Rectangle Right(Rectangle row) => new(row.Right - 65, row.Y, 65, row.Height);

        public MenuArtwork Draw(PauseDetailPage detail, int hover, VrLanguage language, string status,
            bool frontend = false, MenuConfirmation confirm = null)
        {
            if (detail?.Capturing == true) return DrawKeyboard(hover, language);
            using var surface = new VrMenuSurface();
            surface.Header("");

            if (frontend || confirm != null)
            {
                DrawTitle(surface, detail, hover, language, status, confirm);
                return surface.Take();
            }

            string title = detail?.Title ?? "";
            surface.Text(title.Length == 0 ? VrText(language, "Game Settings", "Настройки игры") :
                PauseMenuText(title, language), new(70, 76, 1000, 58), title: true);
            surface.Rail(new(70, 147, 1000, 399));
            DrawRows(surface, detail, hover, language, frontend: false);
            if (detail?.Rows.Length is null or 0)
                surface.Text(VrText(language, "Waiting for game settings…", "Загрузка настроек игры…"),
                    new(70, 170, 1000, 70), muted: true);
            if (status.Length != 0)
                surface.Text(status, new(70, 545, 1000, 32), muted: true);

            surface.Button(BackBounds, VrText(language, "Back", "Назад"), hover == Back, center: true);
            if (detail?.Apply == true)
                surface.Button(ApplyBounds, VrText(language, "Apply", "Применить"), hover == Apply, center: true);
            DrawPaging(surface, detail, hover, frontend: false);
            return surface.Take();
        }

        private void DrawRows(VrMenuSurface surface, PauseDetailPage detail, int hover, VrLanguage language, bool frontend)
        {
            if (detail == null) return;
            for (int i = 0; i < RowsPerPage; ++i)
            {
                int index = page * RowsPerPage + i;
                if (index >= detail.Rows.Length) break;
                var row = detail.Rows[index];
                var bounds = GetRow(i, frontend);
                int choice = 32 + 3 * (row.NativeIndex >= 0 ? row.NativeIndex : index);
                bool pointed = hover == choice;
                string label = PauseMenuText(row.Label, language);
                if(frontend && row.Id=="vr_load_checkpoint"){
                    surface.SaveRow(bounds,label,row.Parameter,row.Value,pointed);
                    continue;
                }
                if (row.Type is PauseRowType.Button or PauseRowType.Binding)
                {
                    surface.Navigation(bounds, label, pointed);
                    if (row.Value.Length > 0)
                        surface.Text(PauseMenuText(row.Value, language),
                            new(bounds.Right - 275, bounds.Y, 255, bounds.Height), muted: true, end: true);
                    continue;
                }

                surface.Setting(bounds);
                surface.Text(label, new(bounds.X + 15, bounds.Y, bounds.Width - 378, bounds.Height));
                string value = row.Options.FirstOrDefault(option => option.Value == row.Value)?.Label ?? row.Value;
                if (row.Type == PauseRowType.Slider &&
                    double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double scalar))
                    value = scalar.ToString("0.###", CultureInfo.InvariantCulture);
                if (!row.Editable && (value.Length == 0 || value == "-1")) value = "—";
                surface.Text(PauseMenuText(value, language), new(bounds.Right - 283, bounds.Y, 213, bounds.Height),
                    muted: true, center: true);
                if (row.Editable)
                {
                    surface.Button(Left(bounds), "−", hover == choice + 1, center: true);
                    surface.Button(Right(bounds), "+", hover == choice + 2, center: true);
                }
            }
        }

        private void DrawPaging(VrMenuSurface surface, PauseDetailPage detail, int hover, bool frontend)
        {
            if (!(detail?.Rows.Length > RowsPerPage)) return;
            int pages = (detail.Rows.Length + RowsPerPage - 1) / RowsPerPage;
            var previous = frontend ? FrontPrevious : PreviousBounds;
            var next = frontend ? FrontNext : NextBounds;
            if (page > 0) surface.Button(previous, "‹", hover == PreviousPage, center: true);
            if (page + 1 < pages) surface.Button(next, "›", hover == NextPage, center: true);
            surface.Text($"{page + 1}/{pages}", new(previous.Right, previous.Y,
                next.Left - previous.Right, previous.Height), muted: true, center: true);
        }

        private static MenuArtwork DrawKeyboard(int hover, VrLanguage language)
        {
            using var surface = new VrMenuSurface();
            surface.Header(VrText(language, "Keyboard Bindings", "Назначение клавиш"));
            surface.Section(new(270, 75, 825, 515));
            surface.Text(VrText(language, "Choose a key", "Выберите клавишу"), new(282, 86, 794, 55), title: true);
            for (int row = 0; row < KeyRows.Length; ++row)
                for (int i = 0; i < KeyRows[row].Length; ++i)
                {
                    var key = KeyRows[row][i];
                    surface.Button(KeyBounds(row, i), key.Label, hover == VirtualKeyOffset + key.Key, center: true);
                }
            surface.Button(FrontBack, VrText(language, "Cancel", "Отмена"),
                hover == (int)NativePauseCommand.CancelBinding, center: true);
            return surface.Take();
        }

        private void DrawTitle(VrMenuSurface surface, PauseDetailPage detail, int hover, VrLanguage language,
            string status, MenuConfirmation confirm)
        {
            if (detail?.Rows.Length > 0)
            {
                surface.Rail(new(24, 120, 226, 189));
                surface.Navigation(TitleHomeBox, VrText(language, "Main Menu", "Главное меню"),
                    hover == (int)NativePauseCommand.TitleHome);
                surface.Navigation(GameSettingsBox, VrText(language, "Game Settings", "Настройки игры"),
                    hover == (int)NativePauseCommand.Settings);
            }
            surface.Navigation(TitleSettingsBox, VrText(language, "VR Settings", "Настройки VR"), hover == VrSettings);
            string title = detail?.Title ?? "";
            surface.Section(new(282, 76, 795, 516));
            surface.Text(title.Length == 0 ? VrText(language, "Main Menu", "Главное меню") :
                PauseMenuText(title, language), new(297, 86, 763, 55), title: true);
            if (detail?.Splash == true)
                surface.Button(TitleStartBox, VrText(language, "Enter Main Menu", "Открыть главное меню"),
                    hover == (int)NativePauseCommand.EnterTitle);
            else if (detail?.StartupLogin == true)
                surface.Button(TitleStartBox, VrText(language, "Continue Offline", "Продолжить без сети"),
                    hover == (int)NativePauseCommand.ContinueOffline);
            else
            {
                DrawRows(surface, detail, hover == 0 && detail?.Screen == 7 && page == 0 ? 32 : hover,
                    language, frontend: true);
                if (detail?.Rows.Length is null or 0)
                    surface.Text(VrText(language, "Waiting for game menu…", "Загрузка меню игры…"),
                        new(297, 164, 763, 65), muted: true);
                surface.Button(FrontBack, VrText(language, "Back", "Назад"), hover == Back, center: true);
                if (detail is { TitleApply: not 0 })
                    surface.Button(FrontApply, VrText(language, "Apply", "Применить"), hover == (int)detail.TitleApply, center: true);
                DrawPaging(surface, detail, hover, frontend: true);
            }
            surface.Footer(status);
            if (confirm != null)
                surface.Dialog(confirm.Title, confirm.Body, CancelBox, ConfirmBox,
                    confirm.Cancel == NativePauseCommand.RevertDisplay ? VrText(language, "Revert", "Вернуть") :
                        VrText(language, "Cancel", "Отмена"),
                    confirm.Accept, hover == CancelConfirmation, hover == AcceptConfirmation);
        }
    }
}

