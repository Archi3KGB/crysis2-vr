using System.Numerics;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)] private struct GraphicsRequirements { public int Type; public nint Next; public long AdapterLuid; public uint MinimumFeatureLevel; }
    [StructLayout(LayoutKind.Sequential)] private struct Binding { public int Type; public nint Next; public nint Device; }
    [StructLayout(LayoutKind.Sequential)] private struct SessionInfo { public int Type; public nint Next; public ulong Flags, System; }
    [StructLayout(LayoutKind.Sequential)] private struct Pose { public float Qx, Qy, Qz, Qw, X, Y, Z; }
    [StructLayout(LayoutKind.Sequential)] private struct SpaceInfo { public int Type; public nint Next; public int SpaceType; public Pose Pose; }
    [StructLayout(LayoutKind.Sequential)] private struct Location { public int Type; public nint Next; public ulong Flags; public Pose Pose; }
    [StructLayout(LayoutKind.Sequential)] private struct FrameInfo { public int Type; public nint Next; }
    [StructLayout(LayoutKind.Sequential)] private struct BeginInfo { public int Type; public nint Next; public int Configuration; }
    [StructLayout(LayoutKind.Sequential)] private struct FrameState { public int Type; public nint Next; public long DisplayTime, Period; public uint ShouldRender; }
    [StructLayout(LayoutKind.Sequential)] private struct EndInfo { public int Type; public nint Next; public long DisplayTime; public int BlendMode; public uint LayerCount; public nint Layers; }
    [StructLayout(LayoutKind.Sequential)] private struct SessionEvent { public int Type; public nint Next, Session; public int State; public long Time; }

    [DllImport("openxr_loader.dll")] private static extern int xrGetInstanceProcAddr(nint instance, [MarshalAs(UnmanagedType.LPStr)] string name, out nint address);
    [DllImport("openxr_loader.dll")] private static extern int xrCreateSession(nint instance, SessionInfo* info, out nint session);
    [DllImport("openxr_loader.dll")] private static extern int xrDestroySession(nint session);
    [DllImport("openxr_loader.dll")] private static extern int xrBeginSession(nint session, BeginInfo* info);
    [DllImport("openxr_loader.dll")] private static extern int xrEndSession(nint session);
    [DllImport("openxr_loader.dll")] private static extern int xrRequestExitSession(nint session);
    [DllImport("openxr_loader.dll")] private static extern int xrPollEvent(nint instance, void* data);
    [DllImport("openxr_loader.dll")] private static extern int xrCreateReferenceSpace(nint session, SpaceInfo* info, out nint space);
    [DllImport("openxr_loader.dll")] private static extern int xrDestroySpace(nint space);
    [DllImport("openxr_loader.dll")] private static extern int xrLocateSpace(nint space, nint basis, long time, Location* location);
    [DllImport("openxr_loader.dll")] private static extern int xrWaitFrame(nint session, nint info, FrameState* frame);
    [DllImport("openxr_loader.dll")] private static extern int xrBeginFrame(nint session, nint info);
    [DllImport("openxr_loader.dll")] private static extern int xrEndFrame(nint session, EndInfo* info);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(nint adapter, uint driverType, nint software, uint flags, nint levels, uint levelCount, uint sdkVersion, out nint device, out uint featureLevel, out nint context);

    [StructLayout(LayoutKind.Sequential)]
    private struct SwapchainInfo
    {
        public int Type;
        public nint Next;
        public ulong Flags, Usage;
        public long Format;
        public uint Samples, Width, Height, Faces, ArraySize, Mips;
    }

    [DllImport("openxr_loader.dll")] private static extern int xrEnumerateSwapchainFormats(nint session, uint capacity, out uint count, long* formats);
    [DllImport("openxr_loader.dll")] private static extern int xrCreateSwapchain(nint session, SwapchainInfo* info, out nint swapchain);
    [DllImport("openxr_loader.dll")] private static extern int xrDestroySwapchain(nint swapchain);

    private static nint CreateTestSwapchain(nint instance, nint session, uint width, uint height, bool gpuCapture, out long format)
    {
        Check(xrEnumerateSwapchainFormats(session, 0, out uint count, null), "Swapchain format count", instance);
        if (count == 0 || count > 256) throw new InvalidOperationException($"Unexpected swapchain format count {count}.");
        long* formats = stackalloc long[(int)count];
        Check(xrEnumerateSwapchainFormats(session, count, out count, formats), "Swapchain formats", instance);
        format = 0;
        foreach (long candidate in new ReadOnlySpan<long>(formats, (int)count))
        {
            if (gpuCapture ? candidate is 91 or 87 : candidate is 29 or 91 or 28 or 87) { format = candidate; break; }
        }
        if (format == 0) throw new InvalidOperationException("No supported 8-bit color swapchain format.");
        SwapchainInfo info = new() { Type = 9, Usage = ImageUsage, Format = format, Samples = 1, Width = width, Height = height, Faces = 1, ArraySize = 1, Mips = 1 };
        Console.WriteLine($"Trying DXGI format {format}, {width} x {height}.");
        Check(xrCreateSwapchain(session, &info, out nint swapchain), "xrCreateSwapchain", instance);
        Console.WriteLine($"Test swapchain created at {width} x {height}, DXGI format {format}.");
        return swapchain;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ViewLocateInfo
    {
        public int Type;
        public nint Next;
        public int Configuration;
        public long DisplayTime;
        public nint Space;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ViewState { public int Type; public nint Next; public ulong Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct EyeView
    {
        public int Type;
        public nint Next;
        public Pose Pose;
        public float Left, Right, Up, Down;
    }

    [DllImport("openxr_loader.dll")] private static extern int xrLocateViews(nint session, ViewLocateInfo* info, ViewState* state, uint capacity, out uint count, EyeView* views);

    private static bool ReadEyeGeometry(nint instance, nint session, nint local, long time)
    {
        ViewLocateInfo info = new() { Type = 6, Configuration = 2, DisplayTime = time, Space = local };
        ViewState state = new() { Type = 11 };
        EyeView* eyes = stackalloc EyeView[2];
        eyes[0] = new EyeView { Type = 7 };
        eyes[1] = new EyeView { Type = 7 };
        Check(xrLocateViews(session, &info, &state, 2, out uint count, eyes), "xrLocateViews", instance);
        if (count != 2 || (state.Flags & 15) != 15) return false;
        var left = eyes[0].Pose;
        var right = eyes[1].Pose;
        var difference = new System.Numerics.Vector3(right.X - left.X, right.Y - left.Y, right.Z - left.Z);
        Console.WriteLine($"Eye separation: {difference.Length() * 1000:F1} mm.");
        for (int i = 0; i < 2; i++)
        {
            EyeProjection.Verify(eyes[i].Left, eyes[i].Right, eyes[i].Up, eyes[i].Down);
            Console.WriteLine($"Eye {i + 1} FOV (L/R/U/D radians): {eyes[i].Left:F3} {eyes[i].Right:F3} {eyes[i].Up:F3} {eyes[i].Down:F3}");
        }
        return true;
    }

    private static nint CreateSpace(nint instance, nint session, int type)
    {
        SpaceInfo info = new() { Type = 37, SpaceType = type, Pose = new Pose { Qw = 1 } };
        Check(xrCreateReferenceSpace(session, &info, out nint space), "xrCreateReferenceSpace", instance);
        return space;
    }

    private static int Track(nint instance, ulong system, View* views, bool touchPlus)
    {
        Check(xrGetInstanceProcAddr(instance, "xrGetD3D11GraphicsRequirementsKHR", out nint address), "D3D11 extension lookup", instance);
        var requirementsFn = (delegate* unmanaged<nint, ulong, GraphicsRequirements*, int>)address;
        GraphicsRequirements requirements = new() { Type = 1000027002 };
        Check(requirementsFn(instance, system, &requirements), "OpenXR D3D11 requirements", instance);
        Console.WriteLine($"Runtime adapter LUID: {requirements.AdapterLuid:X16}. Minimum D3D feature level: {requirements.MinimumFeatureLevel:X}.");

        nint device = 0, context = 0, session = 0, local = 0, head = 0, stage = 0, swapchain = 0;
        try
        {
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, out uint featureLevel, out context));
            if (featureLevel < requirements.MinimumFeatureLevel)
                throw new InvalidOperationException("Default adapter does not meet the OpenXR minimum feature level.");
            Binding binding = new() { Type = 1000027000, Device = device };
            SessionInfo info = new() { Type = 8, Next = (nint)(&binding), System = system };
            Check(xrCreateSession(instance, &info, out session), "xrCreateSession using default D3D11 adapter", instance);
            string[] options = Environment.GetCommandLineArgs();
            using var limit = nativePimax && maxLayers < 13 ? new LayerMixer(instance,device,context) : null;
            if (options.Contains("--pimax-probe"))
            {
                if (!nativePimax) throw new InvalidOperationException("Probe requires native Pimax OpenXR.");
                local = CreateSpace(instance, session, 2);
                head = CreateSpace(instance, session, 1);
                return ProbePimax(instance, session, context, local, head, options);
            }
            if (options.Contains("--query-render-optics"))
                return QueryRendererTarget(instance, system, session, views, options);
            if (Array.IndexOf(options,"--review-smaa-xr") is int replay && replay>=0 && replay+1<options.Length)
            {
                local = CreateSpace(instance,session,2);
                return ReviewSmaaXr(instance,session,device,context,local,options[replay+1]);
            }
            using var gpuCapture = options.Contains("--gpu-preview") ? new GpuTestPadCapture(device) : null;
            using var capture = gpuCapture == null && options.Contains("--preview") ? new TestPadCapture() : null;
            swapchain = CreateTestSwapchain(instance, session,
                (uint?)gpuCapture?.ClientWidth ?? (uint?)capture?.Width ?? views[0].Width,
                (uint?)gpuCapture?.ClientHeight ?? (uint?)capture?.Height ?? views[0].Height,
                gpuCapture != null, out long format);
            var preview = capture == null && gpuCapture == null ? null :
                new StereoPreview(capture, gpuCapture, instance, swapchain, context, format);
            head = CreateSpace(instance, session, 1);
            local = CreateSpace(instance, session, 2);
            Console.WriteLine("OpenXR session created. Looking for tracked position and orientation.");
            using var lab = RenderLab.Create(options);
            using var projection = options.Contains("--projection-preview") || options.Contains("--live-projection") ?
                new GameProjection(instance, session, device, context, options.Contains("--live-projection"),
                    options.Contains("--symmetric-eyes"), lab) : null;
            bool questMovement = options.Contains("--quest-movement");
            bool suitSelector = questMovement && projection != null && options.Contains("--live-projection");
            int hudLog = Array.IndexOf(options, "--campaign-hud-log");
            bool upgradePointer = suitSelector && hudLog >= 0 && hudLog + 1 < options.Length;
            using var rifle = suitSelector && options.Contains("--rifle-prototype") ? new RiflePosePublisher() : null;
            using var movement = questMovement ? new QuestMovement(instance, session, suitSelector,
                upgradePointer || rifle != null, rifle != null, touchPlus) : null;
            SuitSelectorOverlay suitOverlay = null;
            XrSystemProperties properties = new() { Type = 5 };
            bool splitWeaponMenu = upgradePointer &&
                xrGetSystemProperties(instance, system, &properties) == 0 &&
                properties.MaxLayers >= UpgradesOverlay.MaxOverlayLayers + 1;
            using var upgrades = upgradePointer ? new UpgradesOverlay(instance, session, device, context, splitWeaponMenu) : null;
            using var hud = hudLog >= 0 && hudLog + 1 < options.Length ? new CampaignHudState(options[hudLog + 1], options.Contains("--campaign-session")) : null;
            using var pause = upgradePointer ? new PauseOverlay(instance, session, context,
                Path.Combine(hudLog >= 0 && hudLog + 1 < options.Length
                    ? Path.GetDirectoryName(Path.GetFullPath(options[hudLog + 1]))!
                    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "game")), "vr-settings.json")) : null;
            using var campaignInterface = upgradePointer && options.Contains("--campaign-interface")
                ? new CampaignInterfaceOverlay(instance, session, context, options.Contains("--sharp-visor")) : null;
            if (pause != null)
            {
                SpaceInfo stageInfo = new() { Type = 37, SpaceType = 3, Pose = new Pose { Qw = 1 } };
                int stageResult = xrCreateReferenceSpace(session, &stageInfo, out stage);
                if (stageResult == -31)
                {
                    stage = 0;
                    Console.WriteLine("Headset floor space unavailable. Manual eye-height adjustment is available.");
                }
                else Check(stageResult, "Create floor reference space", instance);
                projection.SetEyeHeight(pause.EyeHeightCm);
            }
            return SampleFrames(instance, session, context, head, local, stage, preview, projection, movement, hud, suitOverlay, upgrades, pause, rifle, campaignInterface, lab);
        }
        finally
        {
            if (stage != 0) xrDestroySpace(stage);
            if (head != 0) xrDestroySpace(head);
            if (local != 0) xrDestroySpace(local);
            if (swapchain != 0) xrDestroySwapchain(swapchain);
            if (session != 0) xrDestroySession(session);
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
        }
    }

    private static int SampleFrames(nint instance, nint session, nint context, nint head, nint local, nint stage, StereoPreview preview,
        GameProjection projection, QuestMovement movement, CampaignHudState hud, SuitSelectorOverlay suitOverlay, UpgradesOverlay upgrades, PauseOverlay pause, RiflePosePublisher rifle, CampaignInterfaceOverlay campaignInterface, RenderLab lab)
    {
        using var bridge = Environment.GetCommandLineArgs().Contains("--bridge") ? new TestPadPoseBridge() : null;
        if (!int.TryParse(Environment.GetEnvironmentVariable("C2VR_LAUNCH_AA"), out int launchAa))
            launchAa = pause?.Fit.AntiAliasing ?? 0;
        Console.WriteLine($"Active AA mode {launchAa}, sharpening {pause?.Fit.Sharpness}%");
        // Projection owns the eye pose keys used to match the game's rendered frames.
        using var eyeBridge = projection == null && Environment.GetCommandLineArgs().Contains("--eye-bridge")
            ? new TestPadEyeBridge() : null;
        uint reportedOptics = 0;
        EyeView* bridgeEyes = stackalloc EyeView[2];
        ProjectionLayer projectionLayer = default;
        Quad* overlay = stackalloc Quad[UpgradesOverlay.MaxOverlayLayers];
        float[] rifleMatrix = rifle == null ? null : new float[12];
        float[] handPoses = rifle == null ? null : new float[14];
        float[] inventoryTransforms = rifle == null ? null : new float[48];
        ProjectionView* projectionViews = stackalloc ProjectionView[2];
        nint* projectionLayers = stackalloc nint[1 + UpgradesOverlay.MaxOverlayLayers];
        projectionLayers[0] = (nint)(&projectionLayer);
        for (int i = 0; i < UpgradesOverlay.MaxOverlayLayers; i++) projectionLayers[i + 1] = (nint)(overlay + i);
        bool focused = false;
        byte* data = stackalloc byte[4096];
        Quad* quads = stackalloc Quad[2];
        nint* layers = stackalloc nint[2] { (nint)quads, (nint)(quads + 1) };
        nint* cinemaLayers = stackalloc nint[7]
        {
            (nint)quads, (nint)overlay, (nint)(overlay + 1), (nint)(overlay + 2),
            (nint)(overlay + 3), (nint)(overlay + 4), (nint)(overlay + 5)
        };
        bool running = false;
        bool trackedSequences = Environment.GetCommandLineArgs().Contains("--tracked-sequences");
        bool cinemaLogged = false;
        bool menuLogged = false;
        int samples = 0;
        int pacingOption = Array.IndexOf(Environment.GetCommandLineArgs(), "--frame-pacing-log");
        string[] pacingArguments = Environment.GetCommandLineArgs();
        using var pacingLog = pacingOption >= 0 && pacingOption + 1 < pacingArguments.Length
            ? new StreamWriter(new FileStream(pacingArguments[pacingOption + 1], FileMode.Create, FileAccess.Write, FileShare.Read))
            : null;
        pacingLog?.WriteLine("tick,qpc,displayTimeNs,displayPeriodNs,focused,gameForeground,shouldRender,submitted,fresh,unmatched,gameSerial,poseKey,moveX,moveY,turn,headYawRad,nativeYawRad,roomTurn,compensatedYawRad,followHeadYaw");
        bool eyeGeometryRead = false;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var nextSample = TimeSpan.Zero;
        var exitRequested = false;
        var options = Environment.GetCommandLineArgs();
        bool campaignSession = projection != null && options.Contains("--campaign-session");
        bool fullTest = !campaignSession && projection != null && options.Contains("--full-test");
        bool extendedTest = !campaignSession && (fullTest || (projection != null && options.Contains("--extended-test")));
        int testSeconds = fullTest ? 90 : extendedTest ? 30 : options.Contains("--movement-test") ? 25 : 12;
        int durationOption = Array.IndexOf(options, "--test-seconds");
        if (extendedTest && durationOption >= 0 && durationOption + 1 < options.Length &&
            int.TryParse(options[durationOption + 1], out int requestedSeconds) && requestedSeconds > 0)
            testSeconds = requestedSeconds;
        int pidOption = Array.IndexOf(options, "--game-pid");
        uint gamePid = 0;
        if (pidOption >= 0 && pidOption + 1 < options.Length)
            uint.TryParse(options[pidOption + 1], out gamePid);
        if (campaignSession && (gamePid == 0 || gamePid > int.MaxValue))
            throw new ArgumentException("Campaign projection needs the game process ID.");
        using var liveAA = campaignSession && pause!=null ? new LiveAA(gamePid,launchAa) : null;
        using var campaignGame = campaignSession ? System.Diagnostics.Process.GetProcessById((int)gamePid) : null;
        bool? gameForeground = null;
        var lookTutorial = new CampaignLookTutorial();
        var setupAim = new MenuRenderPose();
        var menuRight = new MenuRenderPose();
        var menuLeft = new MenuRenderPose();
        int previousMenuPoseGap = 0;
        using var comfort = pause==null ? null : new VrComfortLayers(instance,session,context);
        using var scopeFade = options.Contains("--scope-fade") ? new ImmersiveScopeFade(instance, session, context) : null;
        var nativeMenuPointer = new NativeMenuPointer();
        var physicalCrouch = rifle != null && pause != null ? new PhysicalCrouch() : null;
        var roomScale = physicalCrouch != null ? new RoomScaleMovement(projection) : null;
        int turnControlOption = Array.IndexOf(options, "--room-turn-control");
        string turnControl = turnControlOption >= 0 && turnControlOption + 1 < options.Length
            ? options[turnControlOption + 1] : null;
        long nextTurnControlCheck = 0;
        var nextFocusSample = TimeSpan.Zero;
        TimeSpan? testStartedAt = extendedTest || campaignSession ? null : TimeSpan.Zero;
        var deadline = campaignSession ? TimeSpan.MaxValue : TimeSpan.FromSeconds(testSeconds + (extendedTest ? 21d : 6d));
        if (campaignSession) Console.WriteLine("Campaign projection ready. The session follows the game process.");
        while (timer.Elapsed < deadline)
        {
            if (campaignGame?.HasExited == true && !exitRequested)
            {
                if (!running) return 0;
                Check(xrRequestExitSession(session), "xrRequestExitSession after game exit", instance);
                exitRequested = true;
                deadline = timer.Elapsed + TimeSpan.FromSeconds(4);
            }
            new Span<byte>(data, 4096).Clear();
            *(int*)data = 16;
            int result = xrPollEvent(instance, data);
            while (result == 0)
            {
                var state = (SessionEvent*)data;
                if (state->Type == 18 && state->Session == session)
                {
                    focused = state->State == 5;
                    if (extendedTest && !focused && !exitRequested) testStartedAt = null;
                    Console.WriteLine($"Session state: {state->State}");
                    if (state->State == 2)
                    {
                        BeginInfo begin = new() { Type = 10, Configuration = 2 };
                        Check(xrBeginSession(session, &begin), "xrBeginSession", instance);
                        running = true;
                    }
                    if (state->State == 6)
                    {
                        Check(xrEndSession(session), "xrEndSession", instance);
                        if (projection != null) Console.WriteLine($"Projection frames accepted: {projection.Submitted}; fresh game frames: {projection.Fresh}; unmatched: {projection.Unmatched}.");
                        if (preview != null) Console.WriteLine($"Stereo frames accepted: {preview.Frames}; held frames: {preview.HeldFrames}; unusable captures: {preview.CaptureMisses}.");
                        return campaignGame?.HasExited == true || ((!extendedTest || exitRequested) && samples >= 2 && eyeGeometryRead && (preview == null || preview.Frames > 0) && (projection == null || projection.Submitted > 0)) ? 0 : 1;
                    }
                    if (state->State is 7 or 8) return campaignGame?.HasExited == true || ((!extendedTest || exitRequested) && samples >= 2 && eyeGeometryRead && (preview == null || preview.Frames > 0) && (projection == null || projection.Submitted > 0)) ? 0 : 1;
                }
                new Span<byte>(data, 4096).Clear();
                *(int*)data = 16;
                result = xrPollEvent(instance, data);
            }
            if (result != 4) Check(result, "xrPollEvent", instance);
            if (!running) { Thread.Sleep(20); continue; }
            if (gamePid != 0 && timer.Elapsed >= nextFocusSample)
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint owner);
                bool inFront = owner == gamePid;
                if (gameForeground != inFront)
                    Console.WriteLine($"PC game focus tick={Environment.TickCount64}: {(inFront ? "active" : "inactive")}.");
                gameForeground = inFront;
                nextFocusSample = timer.Elapsed + TimeSpan.FromMilliseconds(100);
            }
            hud?.Poll();
            VrLanguage language = hud?.Language ?? VrLanguage.English;
            liveAA?.Tick(pause,language);
            bool playingVideo = hud?.VideoPlaying == true;
            bool flatGameImage = campaignSession && projection.FlatImage;
            bool flatMenu = flatGameImage && !playingVideo;
            bool menuOpen = hud?.MenuOpen == true || flatMenu;
            if (!exitRequested && testStartedAt.HasValue && timer.Elapsed - testStartedAt.Value >= TimeSpan.FromSeconds(testSeconds))
            {
                if (extendedTest) Console.WriteLine($"Completed {testSeconds} seconds of focused projection.");
                Check(xrRequestExitSession(session), "xrRequestExitSession", instance);
                exitRequested = true;
            }
            FrameState frame = new() { Type = 44 };
            FrameInfo waitInfo = new() { Type = 33 };
            Check(xrWaitFrame(session, (nint)(&waitInfo), &frame), "xrWaitFrame", instance);
            FrameInfo beginInfo = new() { Type = 46 };
            int begun = xrBeginFrame(session, (nint)(&beginInfo));
            if (begun < 0) Check(begun, "xrBeginFrame", instance);
            bool prepared = false, projectionPrepared = false, scopePrepared = false, cinemaPrepared = false;
            int overlayLayers = 0, immersiveScopeLayers = 0;
            bool immersiveScopePrepared = false, menuPrepared = false;
            uint opticLayer = 0;
            bool campaignUiFrame = false, campaignUiShown = false, wristUiShown = false;
            try
            {
                Pose? trackedHead = null;
                bool stereoEyesLocated = false;
                bool inputFocused = focused && !exitRequested && gameForeground != false;
                long now = Environment.TickCount64;
                VehicleSeat vehicleSeat = rifle?.ReadVehicleSeat(now) ?? VehicleSeat.OnFoot;
                bool inVehicle = vehicleSeat != VehicleSeat.OnFoot;
                if (projection != null) projection.VehicleCamera = inVehicle;
                bool flatScene = projection?.FlatImage == true || playingVideo;
                bool sequencePose = trackedSequences && !flatScene && hud?.Intro != true &&
                    (rifle?.ReadSequencePose(now) == true || hud?.ScriptedCamera == true || hud?.SuitCommunication == true);
                CampaignPrompt activePrompt = campaignInterface?.ActivePrompt(now) ?? CampaignPrompt.None;
                float floorEye = float.NaN;
                if (inputFocused && stage != 0)
                {
                    Location floor = new() { Type = 42 };
                    int located = xrLocateSpace(head, stage, frame.DisplayTime, &floor);
                    if (located == 0 && (floor.Flags & 15) == 15) floorEye = floor.Pose.Y;
                }
                if (physicalCrouch != null)
                {
                    bool crouchPrompt = activePrompt is CampaignPrompt.Crouch or CampaignPrompt.Slide;
                    physicalCrouch.Update(pause.Fit, floorEye, rifle.ReadStance(now),
                        inputFocused && !menuOpen && !inVehicle && (!sequencePose || crouchPrompt), now);
                    projection.SetStanceLift(physicalCrouch.CameraLift);
                    roomScale.Enabled = inputFocused && !flatScene && !sequencePose && hud?.ScriptedCamera != true && !menuOpen && !inVehicle && (!pause.Fit.Seated || rifle.GuidedSwarm(now));
                    roomScale.SuspendRequests = physicalCrouch.IsSquatting;
                    roomScale.FollowWalking = !pause.Fit.Seated && pause.Fit.RoomScaleWalking;
                    if (turnControl != null && now >= nextTurnControlCheck)
                    {
                        nextTurnControlCheck = now + 250;
                        bool enabled = !File.Exists(turnControl);
                        if (roomScale.FollowHeadYaw != enabled)
                        {
                            roomScale.FollowHeadYaw = enabled;
                            Console.WriteLine($"Automatic body turn enabled={enabled} tick={now}.");
                        }
                    }
                    roomScale.InwardContact = rifle.ReadHeadContact(now);
                    roomScale.Reconcile(rifle.ReadBody(now), now);
                    // The neutral pose has absorbed motion up to this exact game heading.
                    projection.RoomTurnCameraYaw = sequencePose ? null : roomScale.CameraYawForPose(now);
                }
                System.Numerics.Vector2? movementHeading = menuOpen || projection == null ? System.Numerics.Vector2.UnitY : null;
                if ((focused || (nativePimax && flatMenu && frame.ShouldRender!=0 && !exitRequested)) && (bridge != null || preview != null || eyeBridge != null || projection != null))
                {
                    Location tracked = new() { Type = 42 };
                    Check(xrLocateSpace(head, local, frame.DisplayTime, &tracked), "Bridge pose", instance);
                    if ((tracked.Flags & 15) == 15)
                    {
                        var p = tracked.Pose;
                        trackedHead = p;
                        if (eyeBridge != null || projection != null)
                        {
                            ViewLocateInfo locate = new() { Type = 6, Configuration = 2, DisplayTime = frame.DisplayTime, Space = local };
                            ViewState state = new() { Type = 11 };
                            bridgeEyes[0] = new EyeView { Type = 7 };
                            bridgeEyes[1] = new EyeView { Type = 7 };
                            Check(xrLocateViews(session, &locate, &state, 2, out uint count, bridgeEyes), "Locate eye pair", instance);
                            if (count == 2 && (state.Flags & 15) == 15)
                            {
                                stereoEyesLocated = true;
                                if(rifle!=null) projection?.PairWithHands();
                                projection?.Update(p, bridgeEyes, frame.ShouldRender != 0 ? frame.DisplayTime : 0);
                                if (!menuOpen) movementHeading = projection?.MovementHeading ?? movementHeading;
                                eyeBridge?.Publish(p, bridgeEyes);
                            }
                        }
                        preview?.PlaceScreen(p);
                        bridge?.Publish(new(p.X, p.Y, p.Z), new(p.Qx, p.Qy, p.Qz, p.Qw));
                    }
                }
                bool lookHint = campaignSession && (hud?.Intro == true || sequencePose) && activePrompt == CampaignPrompt.Look;
                if (lookTutorial.Observe(lookHint, inputFocused ? trackedHead : null, out int mouseX))
                    SubmitLookTutorialMouse(gamePid, mouseX);
                bool upgradePointer = upgrades?.Begin(hud?.UpgradesOpen == true, inputFocused, now) == true;
                bool modulesOpen = hud?.UpgradesOpen == true && upgrades?.IsWeapon != true;
                bool tutorialModules = modulesOpen && sequencePose;
                bool pausePointer = pause?.Begin((hud?.PauseOpen == true && !flatScene) || flatMenu, inputFocused || (nativePimax && flatMenu && frame.ShouldRender!=0 && !exitRequested),
                    frame.ShouldRender != 0 && projection.Submitted > 0, trackedHead, now, language, atTitle:flatMenu) == true;
                bool nativeTitle=pause?.NativeTitleSurface==true;
                if(movement!=null){
                    if(inputFocused && hud!=null)movement.PanelFeedback(hud.PanelAck,hud.PanelSide,now,pause?.Fit?.Haptics??0);
                    movement.CellDesk=!inVehicle && !sequencePose && !flatScene && hud?.CellReady(now,activePrompt)==true;
                    movement.Swimming=hud?.IsSwimming(now)==true;
                    movement.WaterDepth=hud?.WaterDepth??0;
                }
                movement?.Poll(inputFocused && !playingVideo, movementHeading, local, frame.DisplayTime, trackedHead, menuOpen,
                    hud?.UpgradesOpen == true, upgradePointer, pausePointer || nativeTitle, pause?.ResumeRequested(now) == true,
                    rifle, physicalCrouch, roomScale, upgradePointer && upgrades.IsWeapon, pause?.MeasuringReach(now) == true,
                    projection?.BodyHeading, pause?.Fit, vehicleSeat, activePrompt, sequencePose && !menuOpen, tutorialModules,
                    campaignInterface?.VisorActive(now) == true,
                    gameplayPause: hud?.PauseOpen == true && !flatScene && !sequencePose && !inVehicle && !hud.Intro,
                    sceneRevision: hud?.SceneRevision ?? 0,
                    renderable: frame.ShouldRender != 0 && !flatScene && !sequencePose && !inVehicle,
                    // The campaign locks character movement during the Modules lesson.
                    // Preserve click history for that prompt and panel only.
                    tutorialClickFrame: frame.ShouldRender != 0 && !flatScene && !inVehicle && sequencePose &&
                        (tutorialModules || (!menuOpen && (activePrompt == CampaignPrompt.SuitModules || activePrompt is CampaignPrompt.Nanovision or CampaignPrompt.VisionOff))),
                    // The submarine is playable in Intro. Keep the same owner while a held
                    // Use prompt fades. CampaignUse filters eligible prompts and window focus.
                    usePid: campaignSession && !flatScene && frame.ShouldRender != 0 ? gamePid : 0);
                if (movement?.NativeMenuBack == true)
                {
                    if (nativeTitle) nativeMenuPointer.Back(gamePid);
                    else pause?.BackPressed(now, language);
                }
                bool weaponSetup = upgradePointer && upgrades.IsWeapon;
                bool trackWeaponSetup = weaponSetup && inputFocused && !flatScene && !inVehicle;
                bool keepMenuHands = upgradePointer && inputFocused && !flatScene && !inVehicle;
                bool keepGameplayPose = inputFocused && !flatScene && hud?.Intro != true &&
                    (sequencePose || hud?.ScriptedCamera != true || hud.SuitCommunication) && !inVehicle &&
                    (movement?.RetainingSuitGrip == true || !menuOpen);
                bool drawHands = keepMenuHands || keepGameplayPose || modulesOpen && inputFocused && !flatScene && !inVehicle;
                bool drawWeapon = trackWeaponSetup || keepGameplayPose && !modulesOpen;
                int handHold = keepMenuHands ? MenuRenderPose.MenuHoldMs : MenuRenderPose.GameplayHoldMs;
                Pose? heldAim = setupAim.Update(drawWeapon, movement?.RifleAim, now,
                    holdMs: trackWeaponSetup ? MenuRenderPose.MenuHoldMs : MenuRenderPose.GameplayHoldMs);
                Pose? heldRight = menuRight.Update(drawHands, movement?.RightGrip, now,
                    movement?.RightSqueeze ?? 0, movement?.RightFingers ?? 0, holdMs: handHold);
                Pose? leftSample = keepMenuHands || modulesOpen ? movement?.LeftGrip : movement?.VisualLeftGrip;
                Pose? heldLeft = menuLeft.Update(drawHands, leftSample, now,
                    movement?.LeftSqueeze ?? 0, movement?.LeftFingers ?? 0,
                    persist: trackWeaponSetup && heldAim.HasValue && heldRight.HasValue, holdMs: handHold);
                int poseGap = trackWeaponSetup
                    ? (movement.RifleAim.HasValue ? 0 : 1) | (movement.RightGrip.HasValue ? 0 : 2) | (movement.LeftGrip.HasValue ? 0 : 4)
                    : 0;
                if (poseGap != previousMenuPoseGap)
                {
                    Console.WriteLine($"Weapon Setup tracking tick={now} missing: aim={(poseGap & 1) != 0}, right={(poseGap & 2) != 0}, left={(poseGap & 4) != 0}.");
                    previousMenuPoseGap = poseGap;
                }
                MenuHandPose? menuHand = null;
                if (upgradePointer)
                {
                    if (weaponSetup)
                        upgrades.PlaceWeapon(trackedHead, heldAim, rifle?.ReadWeaponMenuMounts(now));
                    else
                        upgrades.PlaceModules(trackedHead, movement.LeftGrip, now);
                    if (movement.LeftGrip is Pose indexHand)
                        menuHand = rifle?.ReadMenuHand(indexHand, Environment.TickCount64);
                    var tip = movement.MenuTrigger.Active != 0 && movement.MenuTrigger.Pressed == 0 &&
                        (movement.LeftFingers & 0xFFu) <= 26 ? menuHand?.IndexTip : null;
                    bool close = upgrades.Point(menuHand?.PointingRay ?? movement.LeftMenuAim, movement.MenuTrigger, now, tip);
                    if (weaponSetup)
                    {
                        if (close || movement.WeaponMenuClose) upgrades.RequestWeaponClose(now);
                    }
                    else if (close) movement.RequestModulesClose(now);
                }
                if (pausePointer)
                {
                    if (pause.ReplayProofInput(now,out Pose? proofAim,out ButtonState proofButton))
                        pause.Point(proofAim,proofButton,trackedHead,floorEye,projection,now,language);
                    else pause.Point(movement.RightAim, movement.MenuTrigger, trackedHead, floorEye, projection, now, language);
                    projection.SetEyeHeight(pause.EyeHeightCm);
                }
                pause?.ObserveReach(inputFocused ? trackedHead : null, movement?.LeftGrip, movement?.RightGrip, now, language);
                if (rifle != null)
                {
                    Pose rifleHead = trackedHead.GetValueOrDefault();
                    bool trackRifle = trackedHead.HasValue && heldAim is Pose aim &&
                        projection.TryRifleTransform(rifleHead, aim, rifleMatrix);
                    bool trackHands = trackedHead.HasValue && heldRight is Pose rightHand && heldLeft is Pose leftHand &&
                        projection.TryHandPose(rifleHead, rightHand, handPoses.AsSpan(0, 7)) &&
                        projection.TryHandPose(rifleHead, leftHand, handPoses.AsSpan(7, 7));
                    InventoryProps props = inputFocused && trackedHead.HasValue && !menuOpen && !flatScene &&
                        !sequencePose && !inVehicle ? movement.WorldInventoryProps(now) : default;
                    uint inventoryMask = WriteInventoryTransforms(projection, rifleHead, props, inventoryTransforms);
                    rifle.Write(trackRifle ? rifleMatrix : null, trackHands ? handPoses : null,
                        trackWeaponSetup || modulesOpen ? 0u : movement.SupportedWeapon,
                        menuRight.Squeeze, menuLeft.Squeeze,
                        pause?.Fit.ScaledArmReachCm ?? 0, trackHands ? projection.ArmHeadOffset(rifleHead) : null,
                        pause?.Fit.CharacterSize ?? 0, holdingGrenade: trackHands && !menuOpen && !modulesOpen && !trackWeaponSetup && movement.HoldingGrenade,
                        roomTurnCameraYaw: projection.RoomTurnCameraYaw, showFullBody: pause?.Fit.ShowFullBody ?? false,
                        rightFingers: menuRight.Fingers, leftFingers: menuLeft.Fingers,
                        standingEyeCm: pause?.Fit.StandingEyeCm ?? 0, menuPointing: upgradePointer && trackHands,
                        leftSalute: trackHands && movement.LeftSalute, scarabManualReload: pause?.Fit.ScarabManualReload == true,
                        reload: movement.ManualReloadCommand, inventoryTransforms: inventoryTransforms, inventoryMask: inventoryMask,
                        droppedItem: props.DroppedItem, heldItem: props.HeldItem, boltProgress: movement.ManualBoltProgress,
                        boltGripItem: movement.ManualBoltGripItem,
                        leftPinch: inputFocused && !menuOpen && !trackWeaponSetup && !modulesOpen &&
                            !sequencePose && !flatScene && !inVehicle && movement.LeftPinchPose,
                        freeRightHand: keepGameplayPose && !menuOpen && movement.RightHandFree,
                        releaseItem: keepGameplayPose && !menuOpen ? movement.ReleaseItem : 0u);
                }
                projection?.FlushEyes();
                ScopeMount? candidateOptic = rifle?.ReadScopeMount(Environment.TickCount64);
                if (scopeFade != null && rifle != null && projection != null)
                {
                    bool scopeInput = frame.ShouldRender != 0 && inputFocused && !menuOpen && !flatScene &&
                        !inVehicle && !sequencePose && movement?.WeaponZoomHeld == true;
                    long scopeNow = Environment.TickCount64;
                    rifle.WriteScopeViewRequest(scopeFade.Update(scopeInput, trackedHead, movement?.RifleAim,
                        candidateOptic, projection.ImmersiveScopeFrame, scopeNow), scopeNow);
                }
                if (frame.ShouldRender != 0 && projection != null)
                {
                    projection.EnableSharpening = pause?.Fit.SceneSharpening != false;
                    projection.VisorTime = hud?.VisorTime ?? -1f;
                    projection.EnableSmaa = (liveAA?.Active ?? launchAa) == 1;
                    projection.Sharpness = pause?.Fit.Sharpness ?? 100;
                    projection.IsTemporalAA = (liveAA?.Active ?? launchAa) >= 2;
                    projection.ScopeZoomHeld = movement?.WeaponZoomHeld == true;
                    projection.ObserveGrabForCapture(rifle?.ReadHeldGrab(now) ?? 0, now);
                    projectionPrepared = projection.Prepare(local, &projectionLayer, projectionViews,
                        movement?.RifleAim, candidateOptic);
                    bool comfortCinema = !pausePointer && !upgradePointer &&
                        (inVehicle && pause?.Fit.VehicleCinema == true || hud?.ScriptedCamera == true && pause?.Fit.ScriptedCinema == true);
                    if (projectionPrepared && scopeFade != null && projection.ImmersiveScopeFrame && !playingVideo)
                    {
                        immersiveScopePrepared = true;
                        if (projection.PrepareImmersiveLens(local, trackedHead, movement?.RifleAim, candidateOptic, now, quads))
                        {
                            immersiveScopeLayers = 1;
                            opticLayer = candidateOptic.Value.Kind;
                        }
                        if (scopeFade.PrepareMask(head, scoped: true, quads + immersiveScopeLayers))
                            immersiveScopeLayers++;
                    }
                    else if (projectionPrepared && (projection.FlatImage || comfortCinema))
                    {
                        projectionPrepared = trackedHead.HasValue;
                        if (projectionPrepared)
                        {
                            projection.PrepareCinema(local, trackedHead.Value, quads, fromStereo:!projection.FlatImage,nativeMenu:nativeTitle);
                            cinemaPrepared = true;
                            if (nativeTitle && movement != null)
                            {
                                Quad panel = quads[0];
                                Vector2? hit = movement.RightAim is Pose ray
                                    ? PointAtPanel(panel.Pose, ray, panel.Width, panel.Height, out _) : null;
                                Vector2? target = hit is Vector2 point ? projection.DesktopMenuPoint(panel, point) : null;
                                if (nativeMenuPointer.Update(gamePid, target, movement.MenuTrigger) && hit is Vector2 cursor)
                                    overlay[overlayLayers++] = pause.PrepareNativePointer(local, panel, cursor);
                            }
                            else if (pausePointer && !playingVideo)
                                { overlayLayers = pause.Prepare(local, overlay, now, language); menuPrepared = overlayLayers > 0; }
                            else if (inputFocused && hud?.Intro == true && hud.MinimalHud && campaignInterface != null)
                            {
                                campaignUiFrame = true;
                                overlayLayers = campaignInterface.Prepare(head, local, default, null, overlay, VehicleSeat.OnFoot,
                                    Environment.TickCount64, language, out campaignUiShown, out wristUiShown,
                                    promptOnly: true, fit: pause?.Fit, suitThumbRest: movement?.TouchSuitAvailable == true);
                            }
                        }
                    }
                    else if (hud?.VideoPlaying == true)
                        projectionPrepared = false;
                    else if (projectionPrepared && pausePointer)
                        { overlayLayers = pause.Prepare(local, overlay, now, language); menuPrepared = overlayLayers > 0; }
                    else if (projectionPrepared && projection.ScopeImage)
                    {
                        projectionPrepared = trackedHead.HasValue && (rifle != null || projection.VirtualHeadsetObserver);
                        if (projectionPrepared)
                        {
                            projection.PrepareScope(local, trackedHead.Value, movement?.RightGrip, quads);
                            scopePrepared = true;
                        }
                    }
                    else if (projectionPrepared && upgradePointer)
                        overlayLayers = upgrades.Prepare(local, overlay, now, language,
                            projection.PresentedMenuHand, projectionViews, projection.PresentedMenuDepth);
                    else if (projectionPrepared && candidateOptic is ScopeMount scopeMount &&
                        projection.PrepareWeaponLens(local, trackedHead, movement?.RifleAim, scopeMount, now, overlay))
                    {
                        overlayLayers = 1;
                        opticLayer = scopeMount.Kind;
                    }
                    else if (projectionPrepared && inputFocused && campaignInterface != null)
                    {
                        campaignUiFrame = true;
                        bool promptOnly = hud?.CampaignOpen != true || hud.Intro;
                        var forearm = promptOnly || movement?.LeftGrip.HasValue != true ? null : projection.PresentedForearm;
                        campaignInterface.AmmoForDisplay=movement?.WristFeed;
                        overlayLayers = campaignInterface.Prepare(head, local, projection.PresentedLeftView, forearm,
                            overlay, vehicleSeat, Environment.TickCount64, language, out campaignUiShown, out wristUiShown,
                            promptOnly, pause?.Fit, suitThumbRest: movement?.TouchSuitAvailable == true,
                            scarabBoltPending: !sequencePose && movement?.ManualBoltPending == true,
                            scarabIndexSlider: movement?.IndexSlider == true,
                            sceneHint: sequencePose || menuOpen || flatScene ? 0 : rifle?.Scenery.Hint ?? 0,
                            otherEye: projection.PresentedRightView.Pose, hudState: hud);
                        if(!promptOnly && comfort!=null && movement!=null)
                            overlayLayers+=comfort.Prepare(head,pause.Fit,movement.LastPublishedStick,movement.SnapTurning,
                                projection.Fresh,frame.Period,now,overlay+overlayLayers);
                    }
                    if (projectionPrepared && inputFocused && !menuOpen && !cinemaPrepared && !scopePrepared && !immersiveScopePrepared &&
                        stereoEyesLocated && overlayLayers <= 4)
                    {
                        int dots = projection.PrepareHoloDots(local, bridgeEyes, movement?.RifleAim,
                            candidateOptic, overlay + overlayLayers);
                        overlayLayers += dots;
                        if (dots > 0) opticLayer = 3;
                    }
                    if (projectionPrepared && !(cinemaPrepared || scopePrepared || immersiveScopePrepared) &&
                        scopeFade != null && overlayLayers < 6 && scopeFade.PrepareMask(head, scoped: false, overlay + overlayLayers))
                        overlayLayers++;
                    if (!cinemaPrepared) projection.ResetCinema();
                    if (!nativeTitle) nativeMenuPointer.Update(0,null,default);
                }
                if (frame.ShouldRender != 0 && preview != null)
                    prepared = preview.Prepare(local, quads);
                if (timer.Elapsed >= nextSample)
                {
                    Location location = new() { Type = 42 };
                    Check(xrLocateSpace(head, local, frame.DisplayTime, &location), "xrLocateSpace", instance);
                    if ((location.Flags & 3) == 3)
                    {
                        var p = location.Pose;
                        Console.WriteLine($"Head pose flags=0x{location.Flags:X} xyz=({p.X:F3}, {p.Y:F3}, {p.Z:F3}) m q=({p.Qx:F3}, {p.Qy:F3}, {p.Qz:F3}, {p.Qw:F3})");
                        if ((location.Flags & 12) == 12)
                        {
                            samples++;
                            if (!eyeGeometryRead)
                                eyeGeometryRead = ReadEyeGeometry(instance, session, local, frame.DisplayTime);
                        }
                    }
                    nextSample = timer.Elapsed + TimeSpan.FromSeconds(1);
                }
            }
            finally
            {
                EndInfo end = new() { Type = 12, DisplayTime = frame.DisplayTime, BlendMode = 1 };
                if (prepared)
                {
                    end.LayerCount = 2;
                    end.Layers = (nint)layers;
                }
                if (projectionPrepared)
                {
                    end.LayerCount = immersiveScopePrepared ? (uint)immersiveScopeLayers :
                        scopePrepared ? 2u : (uint)(1 + overlayLayers);
                    end.Layers = cinemaPrepared ? (nint)cinemaLayers :
                        scopePrepared || immersiveScopePrepared ? (nint)layers : (nint)projectionLayers;
                }
                int ended = SubmitLimited(session,&end,local,head);
                if(nativePimax){
                    if (end.LayerCount <= maxLayers) TraceLayers(end, ended, menuPrepared ? "menu" : cinemaPrepared ? "cinema" : campaignUiFrame ? "HUD" : "frame");
                    if(ended<0) endFailureCode=ClassifyEndFailure(ended,true,menuPrepared,singleMenu);
                }
                if (ended == 0 && opticLayer != 0 && (reportedOptics & (1u << (int)opticLayer)) == 0)
                {
                    reportedOptics |= 1u << (int)opticLayer;
                    Console.WriteLine($"OpenXR accepted the weapon-mounted optic layer. Optic type {opticLayer}.");
                }
                if (lab != null && projection != null)
                {
                    bool world = projectionPrepared && !cinemaPrepared && !scopePrepared && !immersiveScopePrepared;
                    string kind = world ? "world" : cinemaPrepared ? "cinema" : scopePrepared || immersiveScopePrepared ? "scope" : "empty";
                    lab.Record(frame, end, ended, kind, projection.LastFreshSerial, projection.LastFreshPoseKey,
                        projection.LastFreshDisplayTime,
                        world ? projectionViews[0].Image : cinemaPrepared ? quads[0].Image : default,
                        world ? projectionViews[1].Image : default, opticLayer, projection.LensUpdates);
                }
                campaignInterface?.Commit(ended == 0 && campaignUiFrame, campaignUiShown, wristUiShown, Environment.TickCount64);
                if (ended == 0 && projectionPrepared)
                {
                    projection.MarkSubmitted();
                    if (overlayLayers>0 && !menuLogged && menuOpen && pause!=null)
                    {
                        menuLogged=true;
                        Console.WriteLine("OpenXR accepted a rendered menu layer.");
                    }
                    if (projection.VirtualHeadsetObserver)
                        projection.ReportVirtualScope(scopePrepared || immersiveScopePrepared);
                    if (cinemaPrepared && !cinemaLogged)
                    {
                        Console.WriteLine("First flat game frame accepted by OpenXR.");
                        cinemaLogged = true;
                    }
                    if (extendedTest && focused && !testStartedAt.HasValue)
                    {
                        testStartedAt = timer.Elapsed;
                        Console.WriteLine($"Starting {testSeconds}-second projection test.");
                    }
                }
                if (pacingLog != null && projection != null)
                {
                    var stick = movement?.LastPublishedStick ?? default;
                    pacingLog.WriteLine(FormattableString.Invariant(
                        $"{Environment.TickCount64},{System.Diagnostics.Stopwatch.GetTimestamp()},{frame.DisplayTime},{frame.Period},{focused},{gameForeground},{frame.ShouldRender},{projection.Submitted},{projection.Fresh},{projection.Unmatched},{projection.LastFreshSerial},{projection.LastFreshPoseKey},{stick.X:F3},{stick.Y:F3},{stick.Turn:F3},{roomScale?.HeadYaw:F4},{roomScale?.NativeYaw:F4},{roomScale?.RequestedTurn:F4},{roomScale?.CompensatedYaw:F4},{roomScale?.FollowHeadYaw}"));
                }
                if (ended == 0 && prepared) preview.MarkSubmitted();
                if (ended < 0) Check(ended, "xrEndFrame", instance);
            }
        }
        Console.WriteLine($"Fully tracked samples: {samples}.");
        return campaignGame?.HasExited == true || ((!extendedTest || exitRequested) && samples >= 2 && eyeGeometryRead && (preview == null || preview.Frames > 0) && (projection == null || projection.Submitted > 0)) ? 0 : 1;
    }

    private struct MenuRenderPose
    {
        public const int MenuHoldMs = 2500;
        public const int GameplayHoldMs = 120;
        private Pose? last;
        private long tick;
        public float Squeeze { get; private set; }
        public uint Fingers { get; private set; }

        public Pose? Update(bool active, Pose? sample, long now, float squeeze = 0, uint fingers = 0, bool persist = false,
            int holdMs = MenuHoldMs)
        {
            if (!active)
            {
                this = default;
                return null;
            }
            if (sample.HasValue)
            {
                last = sample;
                tick = now;
                Squeeze = squeeze;
                Fingers = fingers;
            }
            // Button and menu input still uses live tracking.
            return last.HasValue && now >= tick && (persist || now - tick <= holdMs) ? last : null;
        }

        public static void Check()
        {
            MenuRenderPose hold = default;
            var pose = new Pose { Qw = 1, X = 0.3f };
            if (!Nullable.Equals(hold.Update(true, pose, 100, 0.4f, 3), pose) ||
                !Nullable.Equals(hold.Update(true, null, 800), pose) || hold.Squeeze != 0.4f || hold.Fingers != 3 ||
                hold.Update(true, null, 2700).HasValue ||
                !Nullable.Equals(hold.Update(true, null, 3800, persist: true), pose) ||
                !Nullable.Equals(hold.Update(true, pose, 3000), pose) ||
                hold.Update(false, null, 3100).HasValue || hold.Update(true, null, 3120).HasValue)
                throw new InvalidOperationException("The menu did not hold and release its drawn pose correctly.");
            hold.Update(true, pose, 4000, 0.4f, 3);
            if (!Nullable.Equals(hold.Update(true, null, 4070, holdMs: GameplayHoldMs), pose) ||
                hold.Update(true, null, 4121, holdMs: GameplayHoldMs).HasValue ||
                hold.Update(false, pose, 4122, holdMs: GameplayHoldMs).HasValue)
                throw new InvalidOperationException("Short gameplay pose gaps did not expire correctly.");
        }
    }
}



















// Forearm03

