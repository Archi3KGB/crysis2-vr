using System.ComponentModel;
using System.Diagnostics;

internal static unsafe partial class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetSystemMetrics")]
    private static extern int SceneSystemMetric(int index);
    private const int SceneMousePresent = 19;

    private static int LaunchCampaign(string[] options)
    {
        int stageIndex = Array.IndexOf(options, "--campaign-directory");
        if (stageIndex >= 0 && stageIndex + 1 == options.Length)
        {
            Console.Error.WriteLine("Supply the isolated campaign directory.");
            return 1;
        }
        string stage = Path.GetFullPath(stageIndex < 0
            ? Path.Combine(AppContext.BaseDirectory, "..") : options[stageIndex + 1]);
        string gameDirectory = Path.Combine(stage, "game");
        string gameExe = Path.Combine(gameDirectory, "Bin64", "Crysis2VR-Campaign.exe");
        string bridgeExe = Path.Combine(AppContext.BaseDirectory, "OpenXRPreflight.exe");
        string gameLog = Path.Combine(gameDirectory, "Game.log");
        string saves = Path.Combine(gameDirectory, "USER", "SaveGames");
        int checkpointIndex = Array.IndexOf(options, "--campaign-checkpoint");
        bool pcOnly = options.Contains("--campaign-pc-only");
        bool transportFixture = options.Contains("--campaign-transport-fixture");
        bool dualCamera = options.Contains("--campaign-dual-camera");
        bool preparedScene = options.Contains("--campaign-prepared-scene");
        bool renderCheck = options.Contains("--campaign-render-check");
        bool renderCheckTimesSquare = options.Contains("--campaign-render-check-times-square");
        bool noDamageOverlay = options.Contains("--campaign-no-damage-overlay");
        bool runtimeSized = options.Contains("--campaign-runtime-sized");
        bool paced = options.Contains("--campaign-paced-render");
        bool bodyLab = options.Contains("--campaign-body-lab");
        bool independentLab = bodyLab && dualCamera && options.Contains("--campaign-body-lab-independent-eyes");
        var profile = VrFitProfile.Load(Path.Combine(gameDirectory, "vr-settings.json"));
        var renderSize = profile.RenderSize(packedStereo: !dualCamera && !preparedScene);
        int lightIndex = Array.IndexOf(options, "--campaign-test-lighting");
        string lighting = lightIndex >= 0 && lightIndex + 1 < options.Length ? options[lightIndex + 1] : "";
        string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"Oculus\Support\oculus-runtime\oculus_openxr_64.json");

        using var gate = new Mutex(false, @"Local\Crysis2-VR-Campaign-Launcher");
        bool ownsGate = false;
        try
        {
            try { ownsGate = gate.WaitOne(0); }
            catch (AbandonedMutexException) { ownsGate = true; }
            if (!ownsGate)
                throw new InvalidOperationException("The campaign launcher is already running.");
            if (CampaignProcessRunning())
                throw new InvalidOperationException("Close the other Crysis 2 or VR test window before starting the campaign.");
            if ((preparedScene && dualCamera) || (renderCheck && !preparedScene))
                throw new InvalidOperationException("The lighting check requires the prepared scene renderer.");
            if ((lightIndex >= 0 || renderCheck || noDamageOverlay || renderCheckTimesSquare) &&
                (!renderCheck || lighting is not ("ForwardLights" or "DynamicLightsOff" or "LocalShadowsOff")))
                throw new InvalidOperationException("Select a lighting setup for the isolated crash-site test.");

            if (!File.Exists(gameExe) || !File.Exists(Path.Combine(gameDirectory, "system.cfg")))
                throw new FileNotFoundException($"Campaign files are missing from {gameDirectory}.");
            if (!pcOnly && !options.Contains("--campaign-system-runtime") && !File.Exists(runtime))
                throw new FileNotFoundException("The Meta Quest Link OpenXR runtime is missing.", runtime);

            if ((runtimeSized || paced) && (pcOnly || (!preparedScene && !independentLab)))
                throw new InvalidOperationException("Headset-driven rendering requires an OpenXR session and a supported stereo renderer.");
            if (runtimeSized)
            {
                RendererTarget target = ProbeRendererTarget(bridgeExe,
                    options.Contains("--campaign-system-runtime") ? null : runtime, profile.RenderScalePercent);
                renderSize = (target.Width, target.Height);
            }

            string logs = Directory.CreateDirectory(Path.Combine(stage, "sessions",
                DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"))).FullName;
            var targetSize = renderSize;
            bool ngx = preparedScene && runtimeSized && !pcOnly && !renderCheck;
            if (ngx)
            {
                // Always start the installed renderer. NGX is optional.
                bool localDlss = File.Exists(Path.Combine(Path.GetDirectoryName(gameExe)!, "nvngx_dlss.dll"));
                renderSize = NgxInputSize(targetSize, localDlss ? profile.AntiAliasing : 1);
            }
            var gameStart = new ProcessStartInfo(gameExe) { WorkingDirectory = gameDirectory };
            if (ngx)
            {
                // Set once, before map load. Live POM changes rebuild material permutations.
                Configure129(gameStart, gameDirectory, profile);
                gameStart.Environment["C2AA_ROOT"]=gameDirectory;
                gameStart.Environment["C2AA_SCALE"]=profile.RenderScalePercent.ToString();
                gameStart.Environment["C2AA_MODE"]=profile.AntiAliasing.ToString();
                gameStart.Environment["C2AA_PRESET"]=profile.NgxPreset.ToString();
                gameStart.Environment["C2AA_WIDTH"]=renderSize.Width.ToString();
                gameStart.Environment["C2AA_HEIGHT"]=renderSize.Height.ToString();
                gameStart.Environment["C2AA_OUT_WIDTH"]=targetSize.Width.ToString();
                gameStart.Environment["C2AA_OUT_HEIGHT"]=targetSize.Height.ToString();
                gameStart.Environment["C2AA_LOG"]=Path.Combine(logs,"engine-aa.log");
                gameStart.ArgumentList.Add("-vr-prepared-trace-hdr");
                if(options.Contains("--legacy-decals")) gameStart.ArgumentList.Add("-vr-legacy-decals");
                // Native resolution DLAA exhausted the dynamic texture pool in BatteryPark.
                if ((long)targetSize.Width * targetSize.Height * 130 * 130 >= 25_000_000L * profile.RenderScalePercent * profile.RenderScalePercent)
                {
                    gameStart.ArgumentList.Add("+r_DynTexMaxSize");
                    gameStart.ArgumentList.Add("1024");
                }
            }
            string[] flags =
            {
                "-vr-campaign-launch", "-vr-interface", "-vr-sharp-visor", "-vr-stereo-decals", "-vr-first-person-arms",
                "-vr-rifle-test", "-vr-compact-menu", "-vr-quest-movement", "-vr-camera-probe",
                "-vr-campaign-cull-probe", "-vr-symmetric-eyes", "-noborderless",
                "-vr-renderer-eye-probe", "-vr-eye-bridge", "-vr-campaign-test", "-vr-present-probe", "-vr-present-copy",
                "+r_Fullscreen", "0", "+r_Width", renderSize.Width.ToString(), "+r_Height", renderSize.Height.ToString(),
                "+r_StereoMode", "0", "+r_StereoOutput", "4",
                "+r_StereoEyeDist", "0", "+r_PostMSAA", "0", "+r_DepthOfField", profile.DepthOfField ? "2" : "0",
                // The native renderer arms the velocity pass only while actually rendering temporal AA.
                "+r_MotionBlur", "0", "+r_MotionBlurShutterSpeed", "0",
                "+hud_hide", "0", "+hud_Crosshair", "0", "+r_PostProcessHUD3D", "0", "+HUD_setCustomSafeArea", "0.42", "0.46",
                "+i_useCharacterAttachments", "0", "+r_NoDrawNear", "1", "+r_Beams", "0", "+r_SSReflections", "0",
                "+r_DeferredShadingScissor", "0", "+r_DeferredDecals", "3",
                // DX11 water reflections revisit the stereo camera with a mirrored view.
                "+r_WaterReflections", pcOnly && options.Contains("--campaign-check-stock-reflections") ? "1" : "0"
            };
            foreach (string flag in flags) gameStart.ArgumentList.Add(flag);
            if (options.Contains("--campaign-longer-cover-test"))
            {
                gameStart.ArgumentList.Add("+e_ViewDistRatio");
                gameStart.ArgumentList.Add("60");
            }
            bool trackedSequences = options.Contains("--campaign-tracked-sequences");
            if (trackedSequences) gameStart.ArgumentList.Add("-vr-tracked-sequences");
            bool scopeLens = options.Contains("--campaign-scope-lens");
            bool scopeFade = scopeLens && options.Contains("--campaign-scope-fade");
            bool scopeCrop = scopeLens && !scopeFade && options.Contains("--campaign-scope-crop");
            if (scopeLens) gameStart.ArgumentList.Add("-vr-scope-lens");
            if (scopeCrop) gameStart.ArgumentList.Add("-vr-scope-crop");
            if (scopeFade) gameStart.ArgumentList.Add("-vr-scope-fade");
            if (transportFixture)
                foreach (string flag in new[] { "-devmode", "-vr-fdr-transport-fixture", "-vr-sight-audit" })
                    gameStart.ArgumentList.Add(flag);
            if (options.Contains("--campaign-local-optic-materials"))
                gameStart.ArgumentList.Add("-vr-local-optic-materials");
            if (options.Contains("--campaign-optic-materials") || options.Contains("--campaign-local-optic-materials"))
            {
                gameStart.ArgumentList.Add("+sys_PakPriority");
                gameStart.ArgumentList.Add("0");
            }
            if (paced) gameStart.ArgumentList.Add("-vr-paced-render");
            if (runtimeSized || paced)
            {
                gameStart.ArgumentList.Add("+r_VSync");
                gameStart.ArgumentList.Add("0");
            }
            if (renderCheckTimesSquare && options.Contains("--campaign-test-loadout"))
                gameStart.ArgumentList.Add("-vr-weapon-audit");
            if (dualCamera || preparedScene)
            {
                gameStart.ArgumentList.Add(preparedScene ? "-vr-prepared-scene" : "-vr-dual-camera");
                gameStart.ArgumentList.Add("-vr-benchmark-sync-renderer");
                gameStart.ArgumentList.Add("+r_MultiThreaded");
                gameStart.ArgumentList.Add("0");
                gameStart.ArgumentList.Add("+r_HDRRendering");
                gameStart.ArgumentList.Add(preparedScene || independentLab || options.Contains("--campaign-hdr") ? "1" : "0");
            }
            if (preparedScene || independentLab)
            {
                string[] settings = { "+r_StereoDevice", "1", "+r_StereoGammaAdjustment", "0",
                    "+r_StereoNearGeoScale", "1", "+r_HDRGrainAmount", "0",
                    // Mode 2 draws different ocean caustics in the two prepared eye passes.
                    "+r_WaterCausticsDeferred", "1" };
                foreach (string setting in settings) gameStart.ArgumentList.Add(setting);
                if (preparedScene)
                {
                    // The prepared scene can alternate distant terrain when the coverage buffer reprojects its history.
                    gameStart.ArgumentList.Add("+e_CoverageBufferReproj");
                    gameStart.ArgumentList.Add("0");
                }
                if (renderCheck)
                {
                    gameStart.ArgumentList.Add(lighting switch
                    {
                        "ForwardLights" => "+e_DynamicLightsForceDeferred",
                        "DynamicLightsOff" => "+e_DynamicLights",
                        _ => "+e_ShadowsCastViewDistRatioLights"
                    });
                    gameStart.ArgumentList.Add("0");
                }
                if (noDamageOverlay)
                {
                    gameStart.ArgumentList.Add("+r_HUDHitEffect");
                    gameStart.ArgumentList.Add("0");
                }
            }
            if (options.Contains("--campaign-diagnostics"))
            {
                gameStart.ArgumentList.Add("-vr-interface-trace");
                gameStart.ArgumentList.Add("-vr-arm-draw-trace");
                gameStart.ArgumentList.Add("-vr-rig-visibility-trace");
            }
            if (options.Contains("--campaign-grenade-check"))
            {
                gameStart.ArgumentList.Add("-devmode");
                gameStart.ArgumentList.Add("-vr-weapon-audit");
            }
            if (options.Contains("--campaign-menu-proof")) gameStart.ArgumentList.Add("-vr-menu-audit");
            bool captureGrabs = options.Contains("--campaign-grab-audit");
            if (captureGrabs) gameStart.ArgumentList.Add("-vr-grab-hand-audit");
            if (pcOnly && options.Contains("--campaign-menu-hand-audit"))
                gameStart.ArgumentList.Add("-vr-menu-hand-audit");
            if (bodyLab)
            {
                string[] lab = { "-devmode", "-vr-arm-draw-trace", "-vr-contact-audit", "+map", "SDK_TestPad",
                    "+wait_seconds", "4", "+exec", "vr_body_lab" };
                foreach (string argument in lab) gameStart.ArgumentList.Add(argument);
                if (independentLab)
                {
                    gameStart.ArgumentList.Add("-vr-dual-eye-visibility");
                    gameStart.ArgumentList.Add("-vr-dual-symmetric-end");
                }
                if (options.Contains("--campaign-body-lab-terrain-audit"))
                {
                    gameStart.ArgumentList.Add("-vr-probe-eye-depth");
                    gameStart.ArgumentList.Add("-vr-terrain-depth-audit");
                    gameStart.ArgumentList.Add("-vr-pose-transition-trace");
                    gameStart.ArgumentList.Add("-vr-render-lab");
                }
            }
            else if (checkpointIndex >= 0)
            {
                string checkpoint = options.ElementAtOrDefault(checkpointIndex + 1);
                if (string.IsNullOrEmpty(checkpoint) || Path.GetFileName(checkpoint) != checkpoint ||
                    !checkpoint.EndsWith(".CSF", StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(Path.Combine(saves, checkpoint)))
                    throw new InvalidOperationException("Choose an existing campaign checkpoint from this test copy.");
                gameStart.ArgumentList.Add("+load");
                gameStart.ArgumentList.Add(checkpoint);
            }
            else if (options.Contains("--campaign-resume") && Directory.Exists(saves) && Directory.EnumerateFiles(saves, "*.CSF").Any())
                gameStart.ArgumentList.Add("+loadLastSave");
            if (options.Contains("--campaign-keypad-check"))
            {
                foreach (string flag in new[] { "-devmode", "+wait_seconds", "10", "+playerGoto",
                    "523.30", "353.02", "45.04", "0", "0", "135" })
                    gameStart.ArgumentList.Add(flag);
            }
            if (renderCheck)
            {
                string[] route = renderCheckTimesSquare
                    ? new[] { "-devmode", "+g_godMode", "1", "+wait_seconds", "6",
                        "+playerGoto", "160.73", "144.38", "30.25", "0", "0", "90" }
                    : new[] { "-devmode", "+g_godMode", "1", "+wait_seconds", "6",
                        "+playerGoto", "108.24", "259.42", "30.85", "0", "0", "135" };
                foreach (string argument in route) gameStart.ArgumentList.Add(argument);
            }

            if (preparedScene)
            {
                if (SceneSystemMetric(SceneMousePresent) == 0)
                    gameStart.ArgumentList.Add("-nomouse");
                // Listen for prop ownership requests, including after a live toggle.
                if (File.Exists(Path.Combine(gameDirectory,"GameCrysis2","Scripts","Crysis2VR","SceneHands.lua")))
                    gameStart.ArgumentList.Add("-vr-scene-props");
            }
            using var game = Process.Start(gameStart) ?? throw new InvalidOperationException("Crysis 2 could not start.");
            File.WriteAllText(Path.Combine(logs, "game-pid.txt"), game.Id.ToString());
            Console.WriteLine($"Crysis 2 started. Logs are in {logs}.");
            if (transportFixture)
            {
                bool prepared = false;
                try
                {
                    PrepareTransportFixture(game, gameDirectory);
                    prepared = true;
                }
                finally
                {
                    if ((pcOnly || !prepared) && !game.HasExited)
                    {
                        game.CloseMainWindow();
                        if (!game.WaitForExit(8000))
                        {
                            game.Kill();
                            game.WaitForExit();
                        }
                    }
                }
            }
            if (pcOnly) return 0;

            Console.WriteLine("Waiting for the first game frame to open the headset screen.");
            while (!game.HasExited && !SharedStereoFrame.HasPublishedFrame(game.Id))
                game.WaitForExit(100);

            bool fallback = false;
            int consecutiveFailures = 0;
            for (int attempt = 1; !game.HasExited; ++attempt)
            {
                var xrStart = new ProcessStartInfo(bridgeExe)
                {
                    WorkingDirectory = AppContext.BaseDirectory,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                xrStart.Environment["C2VR_LAUNCH_AA"] = profile.AntiAliasing.ToString();
                if (ngx) xrStart.Environment["C2VR_OUTPUT_SIZE"] = $"{targetSize.Width} × {targetSize.Height}";
                if (!options.Contains("--campaign-system-runtime"))
                    xrStart.Environment["XR_RUNTIME_JSON"] = runtime;
                string[] arguments =
                {
                    "--live-projection", "--symmetric-eyes", "--quest-movement",
                    "--rifle-prototype", "--campaign-interface", "--sharp-visor", "--campaign-session",
                    "--game-pid", game.Id.ToString(), "--campaign-hud-log", gameLog
                };
                foreach (string argument in arguments) xrStart.ArgumentList.Add(argument);
                if (trackedSequences) xrStart.ArgumentList.Add("--tracked-sequences");
                if (scopeLens) xrStart.ArgumentList.Add("--scope-lens");
                if (scopeCrop) xrStart.ArgumentList.Add("--scope-crop");
                if (scopeFade) xrStart.ArgumentList.Add("--scope-fade");
                xrStart.ArgumentList.Add("--sharpen-scene");
                if (paced) xrStart.ArgumentList.Add("--paced-render");
                if (runtimeSized || paced)
                {
                    xrStart.ArgumentList.Add("--render-lab-dir");
                    string rendererLog = Directory.CreateDirectory(Path.Combine(logs, $"renderer-{attempt}")).FullName;
                    File.WriteAllText(Path.Combine(rendererLog, "render-lab.json"), "{\"CaptureMirrors\":false}");
                    xrStart.ArgumentList.Add(rendererLog);
                }
                if (dualCamera && !options.Contains("--campaign-desktop-color")) xrStart.ArgumentList.Add("--linear-capture");
                bool captureBursts = options.Contains("--campaign-capture-stereo-bursts");
                bool compactCapture = options.Contains("--campaign-capture-stereo-compact");
                if (options.Contains("--campaign-menu-proof"))
                {
                    xrStart.ArgumentList.Add("--menu-proof");
                    xrStart.ArgumentList.Add(Path.Combine(logs,"menu-proof"));
                }
                if (captureGrabs || captureBursts || compactCapture || options.Contains("--campaign-capture-stereo"))
                {
                    xrStart.ArgumentList.Add("--stereo-capture-dir");
                    xrStart.ArgumentList.Add(Path.Combine(logs, $"stereo-{attempt}"));
                    if (captureBursts) xrStart.ArgumentList.Add(StereoPairCapture.BurstOption);
                    if (compactCapture || captureGrabs) xrStart.ArgumentList.Add(StereoPairCapture.CompactOption);
                    if (captureGrabs) xrStart.ArgumentList.Add(StereoPairCapture.GrabOption);
                }
                if (fallback) xrStart.Environment["CRYSIS2VR_PIMAX_SINGLE_QUAD"]="1";
                using var session = Process.Start(xrStart) ?? throw new InvalidOperationException("The VR session could not start.");
                using var output = File.Open(Path.Combine(logs, $"quest-{attempt}.log"), FileMode.Create, FileAccess.Write, FileShare.Read);
                using var errors = File.Open(Path.Combine(logs, $"quest-{attempt}.err"), FileMode.Create, FileAccess.Write, FileShare.Read);
                Task stdout = session.StandardOutput.BaseStream.CopyToAsync(output);
                Task stderr = session.StandardError.BaseStream.CopyToAsync(errors);
                File.WriteAllText(Path.Combine(logs, "bridge-pid.txt"), session.Id.ToString());
                while (!game.HasExited && !session.WaitForExit(500)) { }
                if (game.HasExited && !session.WaitForExit(6000))
                    session.Kill();
                session.WaitForExit();
                Task.WaitAll(stdout, stderr);
                // Only a renderer that detected PiOpenXR returns these recovery codes.
                if (!game.HasExited && (fallback || session.ExitCode is RetrySingleMenu or StopRenderer))
                {
                    consecutiveFailures = session.ExitCode == 0 ? 0 : consecutiveFailures + 1;
                    var decision = NextSession(session.ExitCode, fallback, consecutiveFailures);
                    File.AppendAllText(Path.Combine(logs,"xr-recovery.log"), $"Renderer {attempt} exit={session.ExitCode} decision={decision}"+Environment.NewLine);
                    if (decision==SessionDecision.Stop) return StopRenderer;
                    if (decision==SessionDecision.SingleMenu) { fallback=true; continue; }
                }
                if (!game.HasExited)
                {
                    Console.WriteLine("VR session ended. Reconnect the headset to resume.");
                    game.WaitForExit(8000);
                }
            }
            if (game.ExitCode != 0)
                Console.Error.WriteLine($"Crysis 2 exited with code {game.ExitCode}. See {gameLog}.");
            return game.ExitCode;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or Win32Exception or AggregateException)
        {
            Console.Error.WriteLine(error.Message);
            if (!pcOnly && !Console.IsInputRedirected)
            {
                Console.Error.WriteLine("Press Enter to close the campaign launcher.");
                Console.ReadLine();
            }
            return 1;
        }
        finally
        {
            if (ownsGate) gate.ReleaseMutex();
        }
    }

    private static void PrepareTransportFixture(Process game, string gameDirectory)
    {
        using var rifle = new RiflePosePublisher();
        using var controls = new QuestStickPublisher();
        long deadline = Environment.TickCount64 + 45000;
        bool sawDriver = false;
        bool exited = false;
        while (!game.HasExited && Environment.TickCount64 < deadline)
        {
            var seat = rifle.ReadVehicleSeatSample(Environment.TickCount64);
            if (seat == VehicleSeat.ArmedDriver)
            {
                sawDriver = true;
                controls.Write(0, 0, 0, 0x4000, true, seat: seat.Value);
            }
            else if (sawDriver && seat == VehicleSeat.OnFoot)
            {
                exited = true;
                break;
            }
            Thread.Sleep(25);
        }
        controls.Write(0, 0, 0, 0, false);
        if (!exited) throw new InvalidOperationException("The Roadblock save did not exit the transport.");
        Console.WriteLine("Roadblock fixture exited the transport and is on foot.");

        string opticsLog = Path.Combine(gameDirectory, "optics-audit.log");
        long start = File.Exists(opticsLog) ? new FileInfo(opticsLog).Length : 0;
        SendTransportFixtureCommand(game, gameDirectory, "i_giveitem DSG1");
        SendTransportFixtureCommand(game, gameDirectory, "select DSG1");

        deadline = Environment.TickCount64 + 6000;
        while (!game.HasExited && Environment.TickCount64 < deadline)
        {
            if (File.Exists(opticsLog))
            {
                using var stream = new FileStream(opticsLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                stream.Position = start;
                using var reader = new StreamReader(stream);
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith("Optics DSG1:", StringComparison.Ordinal) ||
                        !line.Contains("SniperScope=", StringComparison.Ordinal)) continue;
                    Console.WriteLine("Roadblock fixture equipped the DSG-1 with its sniper scope.");
                    return;
                }
            }
            Thread.Sleep(100);
        }
        throw new InvalidOperationException("The Roadblock fixture did not confirm a scoped DSG-1.");
    }

    private static void SendTransportFixtureCommand(Process game, string gameDirectory, string command)
    {
        string request = Path.Combine(gameDirectory, "weapon-audit-next.txt");
        if (File.Exists(request)) throw new InvalidOperationException("A weapon fixture request is already queued.");
        string pending = request + ".transport";
        File.WriteAllText(pending, command);
        File.Move(pending, request);
        long deadline = Environment.TickCount64 + 5000;
        while (!game.HasExited && File.Exists(request) && Environment.TickCount64 < deadline)
            Thread.Sleep(100);
        if (File.Exists(request))
        {
            File.Delete(request);
            throw new InvalidOperationException("The game did not consume the transport weapon request.");
        }
    }

    private static (int Width, int Height) NgxInputSize((int Width,int Height) target,int mode)
    {
        if(target.Width>8192 || target.Height>16384) throw new InvalidOperationException("Stereo target exceeds DX11 limits.");
        if(mode<=2 || mode==7) return target;
        double fraction = mode switch { 3=>2.0/3, 4=>0.58, 5=>0.5, 6=>1.0/3, _=>throw new ArgumentOutOfRangeException(nameof(mode)) };
        // Even dimensions are required for the engine's half-resolution velocity pass.
        int Scale(int n) => ((int)Math.Round(fraction*n,MidpointRounding.AwayFromZero)+1)&~1;
        return (Math.Max(512,Scale(target.Width)),Math.Max(384,Scale(target.Height)));
    }

    private static bool CampaignProcessRunning()
    {
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId) continue;
                string name = process.ProcessName;
                if (name.Equals("Crysis2", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Crysis2VR-Campaign", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA132", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA133", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA137", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA136", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA135", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA134", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA130", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA129", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA124", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA122", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA121", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA12", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-AA11", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("C2VR-NGX", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("OpenXRPreflight", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("launcher64", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }
}
