using System.Numerics;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Application
    {
        public fixed byte Name[128];
        public uint Version;
        public fixed byte Engine[128];
        public uint EngineVersion;
        public ulong ApiVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceInfo
    {
        public int Type;
        public nint Next;
        public ulong Flags;
        public Application App;
        public uint LayerCount;
        public nint Layers;
        public uint ExtensionCount;
        public nint Extensions;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemInfo
    {
        public int Type;
        public nint Next;
        public int FormFactor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct View
    {
        public int Type;
        public nint Next;
        public uint Width, MaxWidth, Height, MaxHeight, Samples, MaxSamples;
    }

    [DllImport("openxr_loader.dll")] private static extern int xrCreateInstance(InstanceInfo* info, out nint instance);
    [DllImport("openxr_loader.dll")] private static extern int xrEnumerateInstanceExtensionProperties(nint layer,
        uint capacity, out uint count, ExtensionProperty* properties);
    [DllImport("openxr_loader.dll")] private static extern int xrDestroyInstance(nint instance);
    [DllImport("openxr_loader.dll")] private static extern int xrGetSystem(nint instance, SystemInfo* info, out ulong system);
    [DllImport("openxr_loader.dll")] private static extern int xrEnumerateViewConfigurationViews(nint instance, ulong system, int configuration, uint capacity, out uint count, View* views);
    [DllImport("openxr_loader.dll")] private static extern int xrResultToString(nint instance, int result, byte* buffer);

    private const string TouchPlusExtension = "XR_META_touch_controller_plus";

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtensionProperty
    {
        public int Type;
        public nint Next;
        public fixed byte Name[128];
        public uint Version;
    }

    private static bool SupportsExtension(string name)
    {
        if (xrEnumerateInstanceExtensionProperties(0, 0, out uint count, null) != 0 || count == 0)
            return false;
        var extensions = new ExtensionProperty[count];
        for (int i = 0; i < extensions.Length; i++) extensions[i].Type = 2;
        fixed (ExtensionProperty* properties = extensions)
        {
            if (xrEnumerateInstanceExtensionProperties(0, count, out uint written, properties) != 0)
                return false;
            for (int i = 0; i < written; i++)
                if (Marshal.PtrToStringAnsi((nint)properties[i].Name) == name) return true;
        }
        return false;
    }

    private static void Check(int result, string operation, nint instance = 0)
    {
        if (result == 0) return;
        var details = result.ToString();
        if (instance != 0)
        {
            byte* buffer = stackalloc byte[64];
            if (xrResultToString(instance, result, buffer) == 0)
                details = Marshal.PtrToStringAnsi((nint)buffer) ?? details;
        }
        throw new InvalidOperationException($"{operation} returned {details} ({result}).");
    }

    private static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--review-smaa")
            return ReviewSmaa(args[1],args[2]);
        if (args.Length == 2 && args[0] == "--check-private-graphics")
        {
            VrSettingsMenu.CheckGraphics(args[1]);
            return 0;
        }
        if (args.Contains("--check-pimax")) return CheckPimax();
        if (args.Contains("--check-render-optics"))
            return CheckRendererOptics();
        if (args.Length == 2 && args[0] == "--check-campaign-movie-in-game")
            return CheckCampaignMovieInGame(args[1]);
        if (args.Length == 2 && args[0] == "--check-opening-look-in-game" && uint.TryParse(args[1], out uint openingGame))
            return CheckOpeningLookInGame(openingGame);
        if (args.Contains("--check-opening-look"))
            return CheckOpeningLook();
        if (args.Length > 0 && args[0] == "--launch-campaign")
            return LaunchCampaign(args);
        if (args.Length > 0 && args[0] == "--pause-detail-check")
            return CheckPauseDetails(args);
        if (args.Length > 0 && args[0] == "--vr-settings-check")
            return PauseOverlay.Check(args);
        if (args.Length == 2 && args[0] == "--check-menu-candidate")
            return PauseOverlay.CheckCandidate(args[1]);
        if (args.Contains("--check-weapon-lens"))
            return CheckWeaponLens();
        if (args.Length > 0 && args[0] == "--upgrades-panel-check")
            return CheckUpgradesPanel(args);
        if (args.Length > 0 && args[0] == "--rifle-support-test")
        {
            RifleSupportGrip.Check();
            CheckHandCarry();
            RoomScaleMovement.CheckWallContact();
            return 0;
        }
        if (args.Length > 0 && args[0] == "--hand-gesture-test")
        {
            VerifyCampaignHandGestures();
            VerifyScarabManualReload();
            return 0;
        }
        if (args.Length > 0 && args[0] == "--suit-selector-test")
            return CheckSuitSelector(args);
        if (args.Length > 0 && args[0] == "--synthetic-suit-action")
            return PublishSyntheticSuit(args);
        if (args.Contains("--exercise-sprint-in-game"))
            return QuestMovement.ExerciseSprintInGame();
        if (args.Contains("--check-sprint-and-suit-controls") || args.Contains("--check-sprint-and-kick"))
        {
            ModuleClicks.Check();
            QuestMovement.VerifySprintAndSuitControls();
            QuestMovement.VerifyButtonRoutes();
            return 0;
        }
        if (args.Contains("--check-vehicle-seats-in-game"))
            return VerifyVehicleSeatsInGame(VehicleSeat.ArmedDriver, VehicleSeat.Gunner, VehicleSeat.OnFoot);
        if (args.Contains("--check-stationary-gun-in-game"))
            return VerifyVehicleSeatsInGame(VehicleSeat.StationaryGun, VehicleSeat.OnFoot);
        if (args.Length > 0 && args[0] == "--check-tactical-visor")
            return CheckTacticalVisor(args);
        if (args.Length > 0 && args[0] == "--preview-live-visor-range")
            return PreviewLiveVisorRange(args);
        if (args.Length > 0 && args[0] == "--check-campaign-interface")
            return CheckCampaignInterface(args);
        if (args.Length > 0 && args[0] == "--inspect-campaign-notice")
            return InspectCampaignNotice();
        if (args.Length > 0 && args[0] == "--inspect-campaign-equipment")
            return InspectCampaignEquipment();
        if (args.Length > 0 && args[0] == "--inspect-campaign-prompt")
            return InspectCampaignPrompt(args);
        if (args.Contains("--check-turret-grip"))
            return VerifyTurretGrip();
        if (args.Contains("--check-vehicle-sticks"))
            return VerifyVehicleSticks();
        if (args.Contains("--synthetic-movement"))
            return TestSyntheticMovement();
        if (args.Length == 2 && args[0] == "--check-scene-sharpening")
            return CheckSceneSharpening(args[1]);
        if (args.Contains("--check-room-turn"))
            return CheckRoomTurn();
        if (args.Length == 4 && (args[0] is "--campaign-drive" or "--campaign-drive-compact" or "--campaign-drive-compact-paced") &&
            int.TryParse(args[2], out int drivePid))
            return RunCampaignDrive(args[1], drivePid, args[3], args[0] != "--campaign-drive",
                args[0] == "--campaign-drive-compact-paced");
        if (args.Contains("--shared-frame-test"))
            return RunSharedFrameTest();
        if (args.Contains("--synthetic-eyes"))
        {
            using var participant = new TestPadEyeBridge();
            EyeView* eyes = stackalloc EyeView[2];
            eyes[0] = new EyeView { Pose = new Pose { Qw = 1, X = -0.031f }, Left = -0.942f, Right = 0.698f, Up = 0.768f, Down = -0.960f };
            eyes[1] = new EyeView { Pose = new Pose { Qw = 1, X = 0.031f }, Left = -0.698f, Right = 0.942f, Up = 0.768f, Down = -0.960f };
            bool stationary = args.Contains("--stationary-eyes");
            int shiftedEye = args.Contains("--shift-left-eye") ? 0 : args.Contains("--shift-right-eye") ? 1 : -1;
            if (shiftedEye >= 0)
            {
                eyes[shiftedEye].Left += 0.24f;
                eyes[shiftedEye].Right += 0.24f;
            }
            int yawOption = Array.IndexOf(args, "--synthetic-yaw");
            float yawDegrees = 0;
            if (yawOption >= 0 && (yawOption + 1 >= args.Length ||
                !float.TryParse(args[yawOption + 1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out yawDegrees) || !(MathF.Abs(yawDegrees) <= 180)))
            {
                Console.Error.WriteLine("Synthetic yaw requires an angle between -180 and 180 degrees.");
                return 1;
            }
            int pitchOption = Array.IndexOf(args, "--synthetic-pitch");
            float pitchDegrees = 0;
            if (pitchOption >= 0 && (pitchOption + 1 >= args.Length ||
                !float.TryParse(args[pitchOption + 1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out pitchDegrees) || !(MathF.Abs(pitchDegrees) <= 75)))
            {
                Console.Error.WriteLine("Synthetic pitch requires an angle between -75 and 75 degrees.");
                return 1;
            }
            bool sweep = args.Contains("--synthetic-sweep");
            bool comparisonSweep = args.Contains("--comparison-sweep");
            bool campaignSoak = args.Contains("--campaign-soak");
            var soakClock = System.Diagnostics.Stopwatch.StartNew();
            int previousAction = -1;
            bool farHead = args.Contains("--synthetic-far-head");
            bool tiltedStart = args.Contains("--synthetic-tilted-start");
            bool headedWalk = args.Contains("--synthetic-headed-walk");
            bool roomBasisTest = args.Contains("--synthetic-room-basis");
            bool roomBasisControl = args.Contains("--room-basis-control");
            NativeBodyPose? previousBody = null;
            bool rifleFire = args.Contains("--rifle-fire");
            bool beltThrow = args.Contains("--synthetic-belt-throw");
            bool beltEdge = beltThrow && args.Contains("--synthetic-belt-edge");
            bool beltStill = beltThrow && args.Contains("--synthetic-belt-still");
            bool detachHmg = args.Contains("--synthetic-hmg-detach");
            bool visorCheck = args.Contains("--synthetic-visor-hud");
            using var walk = campaignSoak || headedWalk || rifleFire || beltThrow || roomBasisTest || detachHmg || visorCheck ? new QuestStickPublisher() : null;
            using var rifle = args.Contains("--synthetic-rifle") ? new RiflePosePublisher() : null;
            float[] riflePose = rifle == null ? null : new float[12];
            float[] handPoses = rifle == null ? null : new float[14];
            bool grabForegrip = rifle != null && args.Contains("--synthetic-foregrip");
            bool releaseForegrip = args.Contains("--synthetic-release-foregrip");
            bool closeRifle = args.Contains("--synthetic-close-rifle");
            bool openHand = args.Contains("--synthetic-open-hand");
            bool hideHands = args.Contains("--synthetic-hide-hands");
            bool fitShoulders = args.Contains("--synthetic-fit-shoulders");
            bool fitCharacter = args.Contains("--synthetic-fit-character");
            bool toggleBody = args.Contains("--synthetic-toggle-body");
            bool inspectWeapon = args.Contains("--synthetic-weapon-inspection");
            bool palmDown = args.Contains("--synthetic-palm-down");
            bool wristRoll = args.Contains("--synthetic-wrist-roll");
            bool handsOnly = args.Contains("--synthetic-hands-only");
            bool marineArms = args.Contains("--synthetic-marine-arms");
            int hudPath = Array.IndexOf(args, "--campaign-hud-log");
            using var campaignHud = hudPath >= 0 && hudPath + 1 < args.Length
                ? new CampaignHudState(args[hudPath + 1], reportVideo: true) : null;
            bool measuredReach = args.Contains("--synthetic-measured-reach");
            RifleSupportGrip support = default;
            CampaignLeftGrip testLeftGrip = default;
            Quaternion hand = args.Contains("--rifle-aim-right")
                ? Quaternion.CreateFromYawPitchRoll(-0.35f, 0.07f, 0) : Quaternion.Identity;
            float handX = args.Contains("--rifle-hand-shift") ? 0.32f : 0.19f;
            Pose aim = new() { X = closeRifle ? 0.12f : handX, Y = closeRifle ? -0.16f : -0.25f, Z = closeRifle ? -0.26f : -0.40f, Qx = hand.X, Qy = hand.Y, Qz = hand.Z, Qw = hand.W };
            bool calibrated = false;
            for (int i = 0; i < (campaignHud == null ? 240 : 45000); i++)
            {
                campaignHud?.Poll();
                uint gestureButtons = 0;
                if (fitShoulders) participant.EyeHeightOffset = i >= 120 ? 0.26f : 0;
                float yaw = yawDegrees + (sweep ? 17 * MathF.Sin(i * 0.065f) : 0);
                double elapsed = soakClock.Elapsed.TotalSeconds;
                double segment = elapsed % 28;
                if (campaignSoak)
                {
                    yaw = segment is >= 4 and < 13
                        ? 50 * MathF.Sin((float)((segment - 4) * (2 * Math.PI / 9)))
                        : 0;
                    pitchDegrees = segment is >= 18 and < 24 ? -12 : 0;
                }
                else if (comparisonSweep)
                {
                    int phase = i % 170;
                    yaw = phase < 16 ? 0 : phase < 38 ? -50 * (phase - 16) / 22f :
                        phase < 67 ? -50 : phase < 109 ? -50 + 100 * (phase - 67) / 42f :
                        phase < 135 ? 50 : phase < 157 ? 50 - 50 * (phase - 135) / 22f : 0;
                }
                Quaternion rotation = calibrated
                    ? Quaternion.CreateFromYawPitchRoll(yaw * MathF.PI / 180, pitchDegrees * MathF.PI / 180, 0)
                    : tiltedStart ? Quaternion.CreateFromYawPitchRoll(0, 0.15f, 0.3f) : Quaternion.Identity;
                Pose head = new() { Qw = rotation.W, Qx = rotation.X, Qy = rotation.Y, Qz = rotation.Z, X = calibrated && farHead ? 1.5f : stationary ? 0 : MathF.Sin(i * 0.05f) * 0.15f };
                Vector3 halfSeparation = Vector3.Transform(new Vector3(0.031f, 0, 0), rotation);
                eyes[0].Pose = head;
                eyes[1].Pose = head;
                eyes[0].Pose.X -= halfSeparation.X;
                eyes[0].Pose.Y -= halfSeparation.Y;
                eyes[0].Pose.Z -= halfSeparation.Z;
                eyes[1].Pose.X += halfSeparation.X;
                eyes[1].Pose.Y += halfSeparation.Y;
                eyes[1].Pose.Z += halfSeparation.Z;
                if (roomBasisTest && i % 6 == 0 && rifle?.ReadBody(Environment.TickCount64) is NativeBodyPose body)
                {
                    if (previousBody is NativeBodyPose prior && body.Tick > prior.Tick)
                    {
                        float delta = body.Yaw - prior.Yaw;
                        participant.ConsumeBodyMotion(Vector2.Zero, MathF.Atan2(MathF.Sin(delta), MathF.Cos(delta)));
                    }
                    previousBody = body;
                    Console.WriteLine(FormattableString.Invariant($"Native yaw sample tick={body.Tick} yaw={body.Yaw:F5}"));
                    participant.RoomTurnCameraYaw = roomBasisControl ? null : body.Yaw;
                }
                if (participant.Publish(head, eyes))
                {
                    calibrated = true;
                    if (comparisonSweep || campaignSoak)
                        Console.WriteLine(FormattableString.Invariant($"{participant.Key},{yaw:F3}"));
                    else if (campaignHud == null) Console.WriteLine(participant.Key);
                    if (rifle != null)
                    {
                        if (fitShoulders && i >= 164)
                        {
                            aim.X = 0.48f;
                            aim.Y = 0.19f;
                            aim.Z = -0.50f;
                        }
                        WeaponSupport? foregrip = rifle.ReadSupport(Environment.TickCount64);
                        bool reachForGrip = grabForegrip && foregrip.HasValue && (!releaseForegrip || i < 160);
                        Vector3 gripOffset = foregrip?.Offset ?? Vector3.Zero;
                        Pose left = aim;
                        left.X = reachForGrip ? aim.X + gripOffset.X + (i >= 35 ? 0.11f : 0.02f) : -0.22f;
                        left.Y += reachForGrip ? gripOffset.Y : -0.14f;
                        left.Z += reachForGrip ? gripOffset.Z : -0.04f;
                        if (palmDown)
                        {
                            left.X = -0.38f;
                            left.Y = 0.02f;
                            Quaternion raised = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -1.1f) *
                                Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.25f);
                            left.Qx = raised.X; left.Qy = raised.Y; left.Qz = raised.Z; left.Qw = raised.W;
                        }
                        if (beltThrow)
                        {
                            float forward = beltStill ? 0 : Math.Clamp((i - 64) * 0.025f, 0, 0.50f);
                            left.X = beltEdge ? -0.42f : -0.24f;
                            left.Y = (beltEdge ? -0.75f : -0.66f) + 0.75f * forward;
                            left.Z = (beltEdge ? -0.12f : -0.03f) - forward;
                            long time = Environment.TickCount64;
                            testLeftGrip.Update(new ButtonState { Active = 1, Pressed = i is >= 35 and < 82 ? 1u : 0u },
                                head, left, true, false, time, rifle.ReadGrenadesAvailable(time),
                                beltEdge ? Quaternion.Identity : null);
                            gestureButtons = testLeftGrip.Buttons(time);
                        }
                        var squeeze = new ButtonState { Active = 1, Pressed = reachForGrip && i >= 24 ? 1u : 0u };
                        Pose adjusted = support.Update(squeeze, aim, left, foregrip).Value;
                        if (inspectWeapon && PlaceLevelPanel(head, 1.45f, -0.03f, out Pose panel, out _))
                        {
                            adjusted = WeaponInspectionPose(panel, aim, Math.Clamp(i / 18f, 0, 1));
                        }
                        Pose rightHand = aim;
                        if (wristRoll)
                        {
                            // Hold each palm center still while the wrist turns in both directions.
                            float roll = 1.31f * MathF.Sin(i * (2 * MathF.PI / 120));
                            left.Qz = MathF.Sin(roll * 0.5f);
                            left.Qx = left.Qy = 0;
                            left.Qw = MathF.Cos(roll * 0.5f);
                            rightHand.Qz = -left.Qz;
                            rightHand.Qx = rightHand.Qy = 0;
                            rightHand.Qw = left.Qw;
                        }
                        bool handsTracked = !hideHands && participant.TryHandPose(head, rightHand, handPoses.AsSpan(0, 7)) &&
                            participant.TryHandPose(head, left, handPoses.AsSpan(7, 7));
                        rifle.Write(!handsOnly && participant.TryRifleTransform(head, adjusted, riflePose) ? riflePose : null,
                            handsTracked ? handPoses : null, support.Item, rightSqueeze: openHand ? 0 : 0.9f,
                            leftSqueeze: args.Contains("--synthetic-left-fist") ? 0.9f : squeeze.Pressed == 0 && !testLeftGrip.HoldingGrenade ? 0 : 0.9f,
                            armReachCm: measuredReach ? 55 : 0,
                            headOffset: handsTracked ? participant.ArmHeadOffset(head) : null,
                            characterSize: fitCharacter ? i < 100 ? 84 : 100 : 0, inspection: inspectWeapon,
                            holdingGrenade: testLeftGrip.HoldingGrenade,
                            roomTurnCameraYaw: participant.RoomTurnCameraYaw,
                            showFullBody: toggleBody && i is >= 75 and < 155, marineArms: campaignHud?.Intro ?? marineArms);
                    }
                }
                if (walk != null)
                {
                    Vector2 request = !headedWalk ? Vector2.Zero : i switch
                    {
                        >= 40 and < 68 => new(0, 0.6f),
                        >= 90 and < 118 => new(0, -0.6f),
                        >= 140 and < 168 => new(-0.6f, 0),
                        >= 190 and < 218 => new(0.6f, 0),
                        _ => Vector2.Zero
                    };
                    uint buttons = rifleFire && i is >= 56 and < 63 or >= 124 and < 131 ? 0x10000u : 0;
                    if (campaignSoak)
                    {
                        int action = segment switch
                        {
                            >= 14 and < 14.55 => 1,
                            >= 15.5 and < 16.05 => 2,
                            >= 20 and < 20.30 or >= 22.6 and < 22.90 => 3,
                            _ => 0
                        };
                        request = action == 1 ? new Vector2(0.48f, 0) : action == 2 ? new Vector2(-0.48f, 0) : Vector2.Zero;
                        buttons = action == 3 ? 0x10000u : 0;
                        if (action != previousAction)
                        {
                            Console.WriteLine(FormattableString.Invariant($"Soak,{elapsed:F3},{participant.Key},{action}"));
                            previousAction = action;
                        }
                    }
                    var relative = QuestMovement.OrientMovement(request, participant.MovementHeading);
                    if (visorCheck)
                    {
                        if (i is >= 35 and < 41 or >= 204 and < 210) buttons |= 0x0001;
                        if (i is >= 100 and < 128) buttons |= 0x20000;
                    }
                    float turn = roomBasisTest && i is >= 45 and < 165 ? 0.83f : 0;
                    VehicleSeat seat = detachHmg ? rifle?.ReadVehicleSeat(Environment.TickCount64) ?? VehicleSeat.OnFoot : VehicleSeat.OnFoot;
                    if (detachHmg && seat == VehicleSeat.StationaryGun && i is >= 45 and < 135)
                        buttons |= 0x0080;
                    walk.Write(relative.X, relative.Y, turn, buttons | gestureButtons, calibrated, seat: seat);
                }
                Thread.Sleep(16);
            }
            return 0;
        }
        if (args.Contains("--projection-test"))
        {
            EyeProjection.Verify(-0.942f, 0.698f, 0.768f, -0.960f);
            EyeProjection.Verify(-0.698f, 0.942f, 0.768f, -0.960f);
            Console.WriteLine("Both Quest eye projections passed near/far corner checks.");
            return 0;
        }
        if (args.Contains("--gpu-capture-test"))
        {
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out nint device, out _, out nint context));
            try
            {
                using var capture = new GpuTestPadCapture(device);
                using var client = new TestPadCapture();
                var timer = System.Diagnostics.Stopwatch.StartNew();
                int count = 0, transferable = 0;
                bool verifiedPixels = false;
                TimeSpan first = default, last = default;
                while (timer.Elapsed < TimeSpan.FromSeconds(4))
                {
                    using var frame = capture.NextFrame();
                    if (frame == null) { Thread.Sleep(2); continue; }
                    if (capture.CanCopy(frame)) transferable++;
                    if (count == 10) verifiedPixels = capture.VerifyClientPixels(frame, device, context);
                    var texture = GpuTestPadCapture.GetTexture(frame);
                    Marshal.Release(texture);
                    if (count++ == 0) first = frame.SystemRelativeTime;
                    last = frame.SystemRelativeTime;
                }
                Console.WriteLine($"GPU capture {capture.Width} x {capture.Height}; game client {client.Width} x {client.Height}.");
                Console.WriteLine($"Received {count} GPU frames spanning {(last - first).TotalSeconds:F2} seconds.");
                Console.WriteLine($"Frames containing the complete game client: {transferable}.");
                return transferable > 30 && verifiedPixels ? 0 : 1;
            }
            finally { Marshal.Release(context); Marshal.Release(device); }
        }
        if (args.Contains("--capture-test"))
        {
            using var capture = new TestPadCapture();
            if (!capture.Capture(false)) { Console.Error.WriteLine("No usable game frame."); return 1; }
            var pixels = new ReadOnlySpan<uint>((void*)capture.Pixels, capture.Width * capture.Height);
            int eyeWidth = capture.Width / 2;
            int differing = 0;
            for (int y = 0; y < capture.Height; y++)
                for (int x = 0; x < eyeWidth; x++)
                    if (pixels[y * capture.Width + x] != pixels[y * capture.Width + x + eyeWidth]) differing++;
            Console.WriteLine($"Captured {capture.Width} x {capture.Height}; eye halves differ at {differing} pixel positions.");
            return differing > 0 ? 0 : 1;
        }
        if (args.Contains("--synthetic"))
        {
            using var bridge = new TestPadPoseBridge();
            bridge.Publish(default, System.Numerics.Quaternion.Identity);
            for (int i = 0; i < 240; i++)
            {
                float phase = i * 0.08f;
                bridge.Publish(new(0.25f * MathF.Sin(phase), 0, 0),
                    System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, 0.18f * MathF.Sin(phase)));
                Thread.Sleep(16);
            }
            return 0;
        }
        nint instance = 0;
        try
        {
            InstanceInfo info = new() { Type = 3 };
            info.App.ApiVersion = 1UL << 48;
            var name = System.Text.Encoding.ASCII.GetBytes("Crysis 2 VR preflight");
            name.CopyTo(new Span<byte>(info.App.Name, 128));
            bool optics = args.Contains("--query-render-optics") || args.Contains("--pimax-probe");
            bool track = (optics || args.Contains("--track") || args.Contains("--bridge") || args.Contains("--preview") || args.Contains("--gpu-preview") || args.Contains("--eye-bridge") || args.Contains("--projection-preview") || args.Contains("--live-projection"));
            bool touchPlus = track && args.Contains("--quest-movement") && SupportsExtension(TouchPlusExtension);
            nint* extensions = stackalloc nint[2];
            extensions[0] = extensions[1] = 0;
            try
            {
                if (track)
                {
                    extensions[0] = Marshal.StringToHGlobalAnsi("XR_KHR_D3D11_enable");
                    if (touchPlus) extensions[1] = Marshal.StringToHGlobalAnsi(TouchPlusExtension);
                    info.ExtensionCount = touchPlus ? 2u : 1u;
                    info.Extensions = (nint)extensions;
                }
                Check(xrCreateInstance(&info, out instance), "xrCreateInstance");
            }
            finally
            {
                if (extensions[0] != 0) Marshal.FreeHGlobal(extensions[0]);
                if (extensions[1] != 0) Marshal.FreeHGlobal(extensions[1]);
            }
            Console.WriteLine("OpenXR runtime initialized.");
            SystemInfo systemInfo = new() { Type = 4, FormFactor = 1 };
            Check(xrGetSystem(instance, &systemInfo, out ulong system), "xrGetSystem", instance);
            ReadRuntime(instance,system);
            Check(xrEnumerateViewConfigurationViews(instance, system, 2, 0, out uint count, null), "Stereo view count", instance);
            if (count != 2) throw new InvalidOperationException($"Expected two stereo views, got {count}.");
            View* views = stackalloc View[2];
            views[0] = new View { Type = 41 };
            views[1] = new View { Type = 41 };
            Check(xrEnumerateViewConfigurationViews(instance, system, 2, 2, out count, views), "Stereo view sizes", instance);
            if (count != 2) throw new InvalidOperationException($"Stereo view count changed to {count}.");
            for (int i = 0; i < 2; i++)
                Console.WriteLine($"Eye {i + 1}: {views[i].Width} x {views[i].Height} recommended.");
            return track ? Track(instance, system, views, touchPlus) : 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return endFailureCode == 0 ? 1 : endFailureCode;
        }
        finally
        {
            if (instance != 0) xrDestroyInstance(instance);
        }
    }
}










