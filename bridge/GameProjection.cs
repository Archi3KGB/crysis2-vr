using System.Runtime.InteropServices;
using System.Numerics;

internal static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ProjectionView
    {
        public int Type;
        public nint Next;
        public Pose Pose;
        public float Left, Right, Up, Down;
        public SubImage Image;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProjectionLayer
    {
        public int Type;
        public nint Next;
        public ulong Flags;
        public nint Space;
        public uint Count;
        public ProjectionView* Views;
    }

    private sealed class GameProjection : IDisposable
    {
        private uint xrFormat;
        private readonly nint instance, session, device, context;
        private readonly TestPadEyeBridge bridge;
        private readonly bool paced;
        private readonly EyeView[] saved = new EyeView[2];
        private readonly bool live, symmetricEyes;
        private readonly RenderLab lab;
        private readonly bool sharpenScene = Environment.GetCommandLineArgs().Contains("--sharpen-scene");
        private readonly bool linearCapture = Environment.GetCommandLineArgs().Contains("--linear-capture");
        private SceneSharpening sharpening;
        private StereoSmaa smaa;
        private bool smaaFailed;
        public float VisorTime = -1;
        public bool EnableSmaa { get; set; }
        public bool IsTemporalAA { get; set; }
        public int Sharpness { get; set; } = 100;
        private readonly string stereoCaptureDirectory = StereoPairCapture.ReadOption();
        private StereoPairCapture stereoCapture; private readonly SaveFrame saveFrame=new();
        private readonly bool grabCapture = Environment.GetCommandLineArgs().Contains(StereoPairCapture.GrabOption);
        private long grabCaptureUntil;
        public void ObserveGrabForCapture(uint held, long now)
        {
            if (grabCapture && held != 0) grabCaptureUntil = now + 600;
        }
        private readonly Dictionary<long, (EyeView Left, EyeView Right, long DisplayTime)> recent = new();
        private readonly Queue<long> order = new();
        private (EyeView Left, EyeView Right) presented;
        public int Unmatched { get; private set; }
        private Pose head;
        private SharedStereoFrame source;
        private SwapImage[] images;
        private nint chain;
        private long firstTick;
        private long nextOpenAttempt;
        private bool ready;
        private bool uploaded;
        private bool immersiveLogged;
        private ScopeReticle scopeReticle;
        private WeaponScopeLens scopeLens;
        private VrQuadTexture holoDot;
        private bool holoDotUnavailable;
        private bool scopeLensUnavailable;
        private readonly bool weaponLensEnabled = Environment.GetCommandLineArgs().Contains("--scope-lens");
        private readonly bool scopeCropEnabled = Environment.GetCommandLineArgs().Contains("--scope-crop");
        private readonly bool scopeFadeEnabled = Environment.GetCommandLineArgs().Contains("--scope-fade");
        private long lastCropSerial;
        public bool ImmersiveScopeFrame { get; private set; }
        private float immersiveApertureTangent;
        public bool ScopeZoomHeld { get; set; }
        public bool ScopeImage { get; private set; }
        public long LensUpdates { get; private set; }
        public bool EnableSharpening { get; set; } = true;
        public bool VirtualHeadsetObserver { get; } =
            Environment.GetCommandLineArgs().Contains("--virtual-headset-observer");
        private bool virtualScopeShown;

        public void ReportVirtualScope(bool scoped)
        {
            if (virtualScopeShown == scoped) return;
            virtualScopeShown = scoped;
            Console.WriteLine(scoped ? "Virtual headset accepted the masked scope." :
                "Virtual headset returned to the stereo scene.");
        }
        public bool FlatImage { get; private set; }
        private Pose? cinemaScreen;
        private bool cinemaUsesStereo;
        private int flatImageWidth, flatCanvasWidth;
        public int Submitted { get; private set; }
        public int Fresh { get; private set; }
        public long LastFreshPoseKey { get; private set; }
        public long LastFreshDisplayTime { get; private set; }
        public long LastFreshSerial { get; private set; }
        public StereoForearmPose? PresentedForearm { get; private set; }
        public RenderedMenuHand? PresentedMenuHand { get; private set; }
        private WeaponMenuSceneDepth menuDepth;
        public WeaponMenuSceneDepth PresentedMenuDepth => menuDepth?.Eyes.HasValue == true ? menuDepth : null;
        public EyeView PresentedLeftView => presented.Left;
        public EyeView PresentedRightView => presented.Right;
        public Vector2 MovementHeading => bridge.MovementHeading;
        public Quaternion? BodyHeading => bridge.BodyHeading;
        public float? RoomTurnCameraYaw
        {
            get => bridge.RoomTurnCameraYaw;
            set => bridge.RoomTurnCameraYaw = value;
        }
        public bool Recenter(Pose head) => live && bridge.Recenter(head);
        public void SetEyeHeight(int centimeters) => bridge.EyeHeightOffset = centimeters / 100f;
        public void SetStanceLift(float meters) => bridge.StanceLift = meters;
        public bool VehicleCamera { set => bridge.VehicleCamera = value; }
        public bool TryGetRoomMotion(Pose head, out Vector2 offset, out float yaw) =>
            bridge.TryGetRoomMotion(head, out offset, out yaw);
        public void ConsumeBodyMotion(Vector2 translation, float yaw) => bridge.ConsumeBodyMotion(translation, yaw);
        public Vector3? ArmHeadOffset(Pose head) => live ? bridge.ArmHeadOffset(head) : null;
        public bool TryRifleTransform(Pose head, Pose hand, Span<float> matrix) =>
            live && bridge.TryRifleTransform(head, hand, matrix);
        public bool TryHandPose(Pose head, Pose hand, Span<float> data) =>
            live && bridge.TryHandPose(head, hand, data);

        public GameProjection(nint instance, nint session, nint device, nint context, bool live, bool symmetricEyes, RenderLab lab = null)
        {
            this.instance = instance;
            this.session = session;
            this.device = device;
            this.context = context;
            this.live = live;
            this.symmetricEyes = symmetricEyes;
            this.lab = lab;
            paced = Environment.GetCommandLineArgs().Contains("--paced-render");
            bridge = new TestPadEyeBridge(paced);
        }

        public void Update(Pose currentHead, EyeView* eyes, long displayTime)
        {
            if (lab != null)
            {
                EyeView* opticalViews = stackalloc EyeView[2];
                opticalViews[0] = eyes[0];
                opticalViews[1] = eyes[1];
                lab.ApplyRecordedOptics(opticalViews);
                eyes = opticalViews;
            }
            if (!ready)
            {
                for (int i = 0; i < 2; i++)
                {
                    EyeView eye = eyes[i];
                    EyeProjection.Verify(eye.Left, eye.Right, eye.Up, eye.Down);
                    saved[i] = eye;
                }
                firstTick = Environment.TickCount64;
                head = currentHead;
                ready = true;
                Console.WriteLine(live ? "Live projection calibrated." : "Stationary projection eye pair anchored.");
            }
            if (!live)
            {
                if (!VirtualHeadsetObserver)
                    fixed (EyeView* pair = saved) bridge.Publish(head, pair);
                return;
            }

            EyeView* renderEyes = eyes;
            Pose renderHead = currentHead;
            if (lab != null)
            {
                EyeView* simulated = stackalloc EyeView[2];
                renderHead = lab.SimulateLook(currentHead, eyes, simulated);
                renderEyes = simulated;
            }
            if ((paced && displayTime == 0) || !bridge.Publish(renderHead, renderEyes)) return;
            long key = bridge.Key;
            recent[key] = (eyes[0], eyes[1], displayTime);
            order.Enqueue(key);
            while (order.Count > 128) recent.Remove(order.Dequeue());
        }

        public void PairWithHands() => bridge.DeferForHands=true;
        public void FlushEyes() => bridge.FlushEyes();
        public bool Prepare(nint space, ProjectionLayer* layer, ProjectionView* views,
            Pose? scopeWeapon = null, ScopeMount? scopeOptic = null)
        {
            if (!ready) return false;
            if (source?.Replaced==true)
            {
                ReleaseImages();
                uploaded=false;
                Console.WriteLine("Game renderer resized. Reopening the VR frame source.");
            }
            if (source == null)
            {
                long now = Environment.TickCount64;
                if (now < nextOpenAttempt) return false;
                nextOpenAttempt = now + 100;
                try { source = new SharedStereoFrame(device); }
                catch (FileNotFoundException) { return false; }
                catch (InvalidOperationException) { return false; }
                catch (COMException) { return false; }
                OpenImages();
                if (stereoCaptureDirectory != null)
                {
                    try
                    {
                        bool bursts = Environment.GetCommandLineArgs().Contains(StereoPairCapture.BurstOption);
                        bool compact = Environment.GetCommandLineArgs().Contains(StereoPairCapture.CompactOption);
                        stereoCapture = new StereoPairCapture(device, context, source.Width, source.Height, source.Format,
                            stereoCaptureDirectory, bursts, sampleStep: grabCapture ? 3 : compact ? 2 : 1,
                            compact: compact, grabCapture: grabCapture);
                    }
                    catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException)
                    {
                        Console.WriteLine($"Stereo image capture unavailable. {error.Message}");
                    }
                }
                if ((sharpenScene || linearCapture) && source.Format == 28)
                {
                    try
                    {
                        sharpening = new SceneSharpening(device, context, source.Resource, (uint)source.Width, (uint)source.Height, linearCapture);
                        Console.WriteLine(linearCapture
                            ? "Fixed display curve active for the linear capture."
                            : "Scene processing resources initialized at the original stereo frame size.");
                    }
                    catch (COMException error)
                    {
                        Console.WriteLine($"Using the normal stereo copy. {error.Message}");
                    }
                    catch (DllNotFoundException)
                    {
                        Console.WriteLine("Using the normal stereo copy. The system shader compiler was unavailable.");
                    }
                }
            }

            lab?.Poll();
            lab?.ReadMirror();
            stereoCapture?.ReadPending(); saveFrame.Poll(context);
            ConfigureSmaa();
            // Allow a just-finishing stereo pair up to 1 ms before reusing an old frame.
            if (source.TryAcquire(paced && live && bridge.DeferForHands && uploaded ? 1u : 0u))
            {
                try
                {
                    var sample = (Left: saved[0], Right: saved[1], DisplayTime: 0L);
                    bool matched = source.IsCurrent() &&
                        (source.Flat || (live ? recent.TryGetValue(source.EyeKey, out sample) : source.ObservedEyeTick >= firstTick));
                    if (matched)
                    {
                        var pair = (sample.Left, sample.Right);
                        if (scopeFadeEnabled && source.Scoped)
                        {
                            if (UpdateWeaponLens(default))
                            {
                                menuDepth?.Clear();
                                ImmersiveScopeFrame = true;
                                immersiveApertureTangent = HalfViewScopeTangent(pair.Left, pair.Right);
                                FlatImage = false;
                                LastFreshSerial = source.LastSerial;
                                LastFreshPoseKey = source.EyeKey;
                                LastFreshDisplayTime = sample.DisplayTime;
                                Fresh++;
                            }
                        }
                        else if (!CaptureWeaponLens())
                        {
                            Upload(pair);
                            ImmersiveScopeFrame = false;
                            if (weaponLensEnabled && scopeCropEnabled && ScopeZoomHeld && !source.Flat &&
                                scopeWeapon is Pose weapon && scopeOptic is ScopeMount optic &&
                                TryGetScopeCrop(CreateProjectionView(1, pair.Right), weapon, optic, out Vector4 crop) &&
                                UpdateWeaponLens(crop))
                                lastCropSerial = source.LastSerial;
                            uploaded = true;
                            ScopeImage = source.Scoped;
                            FlatImage = source.Flat;
                            flatImageWidth = source.FlatImageWidth;
                            flatCanvasWidth = source.FlatCanvasWidth;
                            presented = pair;
                            PresentedForearm = source.Forearm;
                            Pose sceneEye = pair.Left.Pose;
                            PresentedMenuHand = source.MenuHand?.InTrackingSpace(
                                new Vector3(sceneEye.X, sceneEye.Y, sceneEye.Z),
                                new Quaternion(sceneEye.Qx, sceneEye.Qy, sceneEye.Qz, sceneEye.Qw));
                            if (source.MenuDepth.HasValue)
                            {
                                menuDepth ??= new WeaponMenuSceneDepth(device, context);
                                menuDepth.Copy(source);
                            }
                            else menuDepth?.Clear();
                            LastFreshPoseKey = source.EyeKey;
                            LastFreshDisplayTime = sample.DisplayTime;
                            LastFreshSerial = source.LastSerial;
                            Fresh++;
                        }
                    }
                    else Unmatched++;
                }
                finally { source.Release(context); }
            }
            if (!uploaded) return false;
            if (FlatImage) return true;

            for (int eye = 0; eye < 2; eye++)
            {
                ProjectionView view = CreateProjectionView(eye, eye == 0 ? presented.Left : presented.Right);
                if (symmetricEyes && Submitted == 0)
                    Console.WriteLine($"Eye {eye + 1} centered render crop: {view.Image.Width} x {view.Image.Height} at ({view.Image.X}, {view.Image.Y}).");
                views[eye] = view;
            }
            *layer = new ProjectionLayer { Type = 35, Space = space, Count = 2, Views = views };
            return true;
        }

        private ProjectionView CreateProjectionView(int eye, EyeView data)
        {
            int half = source.Width / 2;
            var view = new ProjectionView
            {
                Type = 48, Pose = data.Pose,
                Left = data.Left, Right = data.Right, Up = data.Up, Down = data.Down,
                Image = new SubImage { Swapchain = chain, X = (1 - eye) * half, Width = half, Height = source.Height }
            };
            if (!symmetricEyes) return view;
            if (lab?.Settings.Crop != false) CropSymmetricEye(ref view);
            else
            {
                view.Right = Math.Max(-data.Left, data.Right);
                view.Left = -view.Right;
                view.Up = Math.Max(-data.Down, data.Up);
                view.Down = -view.Up;
            }
            return view;
        }

        private static void CropSymmetricEye(ref ProjectionView view)
        {
            // Match the centered envelope rendered by SetSymmetricEyeLens.
            float left = MathF.Tan(view.Left), right = MathF.Tan(view.Right);
            float up = MathF.Tan(view.Up), down = MathF.Tan(view.Down);
            float horizontal = MathF.Max(-left, right), vertical = MathF.Max(-down, up);
            int width = view.Image.Width, height = view.Image.Height;
            int x0 = Math.Clamp((int)MathF.Floor((left + horizontal) * width / (2 * horizontal)), 0, width - 1);
            int x1 = Math.Clamp((int)MathF.Ceiling((right + horizontal) * width / (2 * horizontal)), x0 + 1, width);
            int y0 = Math.Clamp((int)MathF.Floor((vertical - up) * height / (2 * vertical)), 0, height - 1);
            int y1 = Math.Clamp((int)MathF.Ceiling((vertical - down) * height / (2 * vertical)), y0 + 1, height);

            view.Image.X += x0;
            view.Image.Y += y0;
            view.Image.Width = x1 - x0;
            view.Image.Height = y1 - y0;
            view.Left = MathF.Atan((2f * x0 / width - 1) * horizontal);
            view.Right = MathF.Atan((2f * x1 / width - 1) * horizontal);
            view.Up = MathF.Atan((1 - 2f * y0 / height) * vertical);
            view.Down = MathF.Atan((1 - 2f * y1 / height) * vertical);
        }

        public void PrepareCinema(nint space, Pose headPose, Quad* panel, bool fromStereo = false, bool nativeMenu = false)
        {
            if (!cinemaScreen.HasValue || cinemaUsesStereo != fromStereo)
            {
                var headOrientation = new Quaternion(headPose.Qx, headPose.Qy, headPose.Qz, headPose.Qw);
                var forward = Vector3.Transform(-Vector3.UnitZ, headOrientation);
                float yaw = MathF.Atan2(-forward.X, -forward.Z);
                var upright = Quaternion.CreateFromYawPitchRoll(yaw, 0, 0);
                var direction = Vector3.Transform(-Vector3.UnitZ, upright);
                var center = new Vector3(headPose.X, headPose.Y - 0.12f, headPose.Z) + direction * 2.2f;
                cinemaScreen = new Pose { X = center.X, Y = center.Y, Z = center.Z, Qx = upright.X, Qy = upright.Y, Qz = upright.Z, Qw = upright.W };
                cinemaUsesStereo = fromStereo;
            }
            const float width = 1.72f;
            int pixelsWide=fromStereo ? source.Width/2 : flatImageWidth;
            int canvasWide=fromStereo ? source.Width/2 : flatCanvasWidth;
            int pixelsHigh=source.Height, y=0;
            if (nativeMenu && pixelsHigh>pixelsWide*9/16)
            {
                pixelsHigh=pixelsWide*9/16;
                y=(source.Height-pixelsHigh)/2;
            }
            *panel = new Quad
            {
                Type = 36, Space = space, Eye = 0, Pose = cinemaScreen.Value,
                Width = width, Height = nativeMenu ? width*pixelsHigh/pixelsWide : width*source.Height/canvasWide,
                Image = new SubImage { Swapchain = chain, Y=y, Width=pixelsWide, Height=pixelsHigh }
            };
        }

        public Vector2 DesktopMenuPoint(Quad panel, Vector2 point)
            => new(point.X, (panel.Image.Y + point.Y * panel.Image.Height) / source.Height);

        public void ResetCinema() => cinemaScreen = null;

        private bool CaptureWeaponLens()
        {
            if (!weaponLensEnabled || !source.Scoped) return false;
            if (!scopeCropEnabled && uploaded && !FlatImage && !ScopeImage)
                UpdateWeaponLens(default);
            return true;
        }

        private bool UpdateWeaponLens(Vector4 crop)
        {
            if (scopeLensUnavailable) return false;
            try
            {
                scopeLens ??= new WeaponScopeLens(instance, session, device, context, source.Resource, scopeCropEnabled, scopeFadeEnabled);
                scopeLens.Capture(Environment.TickCount64, crop);
                LensUpdates++;
                return true;
            }
            catch (Exception error) when (error is COMException or InvalidOperationException or DllNotFoundException)
            {
                scopeLens?.Dispose();
                scopeLens = null;
                scopeLensUnavailable = true;
                Console.WriteLine($"Weapon lens texture unavailable. {error.Message}");
                return false;
            }
        }

        public bool PrepareWeaponLens(nint space, Pose? head, Pose? weapon, ScopeMount? mount, long now, Quad* quad) =>
            !scopeFadeEnabled && ScopeZoomHeld && (!scopeCropEnabled || lastCropSerial == LastFreshSerial) &&
            head is Pose view && weapon is Pose grip &&
            mount is ScopeMount { Kind: 1 or 2 } lens && scopeLens?.Prepare(space, view, grip, lens, now, quad) == true;

        public bool PrepareImmersiveLens(nint space, Pose? head, Pose? weapon, ScopeMount? mount, long now, Quad* quad) =>
            ImmersiveScopeFrame && head is Pose view && weapon is Pose grip &&
            mount is ScopeMount { Kind: 1 or 2 } lens &&
            scopeLens?.Prepare(space, view, grip, lens, now, quad, immersiveApertureTangent) == true;

        public int PrepareHoloDots(nint space, EyeView* eyes, Pose? weapon, ScopeMount? mount, Quad* quads)
        {
            if (!weaponLensEnabled || holoDotUnavailable || weapon is not Pose grip ||
                mount is not ScopeMount { Kind: 3 } lens) return 0;

            int count = 0;
            for (int eye = 0; eye < 2; ++eye)
            {
                if (!TryProjectHoloDot(eyes[eye].Pose, grip, lens, out Pose placement, out float extent))
                    continue;
                if (holoDot == null)
                {
                    try
                    {
                        using var image = CreateHoloDot();
                        holoDot = new VrQuadTexture(instance, session, context, image.Width, image.Height);
                        holoDot.Upload(image);
                    }
                    catch (Exception error) when (error is COMException or InvalidOperationException or DllNotFoundException)
                    {
                        holoDot?.Dispose();
                        holoDot = null;
                        holoDotUnavailable = true;
                        Console.WriteLine($"Holo reticle layer unavailable. {error.Message}");
                        return 0;
                    }
                }
                Quad quad = holoDot.Place(space, placement, extent, extent);
                quad.Eye = eye == 0 ? 1 : 2;
                quads[count++] = quad;
            }
            return count;
        }

        public void PrepareScope(nint space, Pose head, Pose? weaponHand, Quad* panel)
        {
            var orientation = new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw);
            var forward = Vector3.Transform(-Vector3.UnitZ, orientation);
            var eye = new Vector3(head.X, head.Y, head.Z);
            var position = eye + forward * 0.58f;
            if (weaponHand is Pose hand)
            {
                var desired = new Vector3(hand.X, hand.Y + 0.13f, hand.Z);
                Vector3 offset = desired - eye;
                float length = offset.Length();
                if (length > 0.12f && Vector3.Dot(offset, forward) > 0.14f)
                    position = eye + offset * (Math.Clamp(length, 0.45f, 0.75f) / length);
            }
            var look = Vector3.Normalize(position - eye);
            float yaw = MathF.Atan2(-look.X, -look.Z);
            float pitch = MathF.Asin(Math.Clamp(look.Y, -1f, 1f));
            var q = Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0);
            Pose pose = new() { X = position.X, Y = position.Y, Z = position.Z, Qx = q.X, Qy = q.Y, Qz = q.Z, Qw = q.W };
            int side = Math.Min(source.Width / 2, source.Height);
            const float size = 0.265f;
            *panel = new Quad
            {
                Type = 36, Space = space, Pose = pose, Width = size, Height = size,
                Image = new SubImage
                {
                    Swapchain = chain, X = (source.Width / 2 - side) / 2,
                    Y = (source.Height - side) / 2, Width = side, Height = side
                }
            };
            pose.X -= look.X * 0.002f;
            pose.Y -= look.Y * 0.002f;
            pose.Z -= look.Z * 0.002f;
            scopeReticle ??= new ScopeReticle(instance, session, context);
            scopeReticle.Prepare(space, pose, size, panel + 1);
        }

        private void ConfigureSmaa()
        {
            if (!EnableSmaa || linearCapture)
            {
                smaa?.Dispose();
                smaa = null;
                smaaFailed = false;
                return;
            }
            if (smaa != null || smaaFailed) return;
            try
            {
                smaa = new StereoSmaa(device, context, source.Width, source.Height, source.Format);
                Console.WriteLine($"SMAA 1x High ready, {source.Width / 2} x {source.Height} per eye.");
            }
            catch (Exception e) when (e is COMException or ArgumentException or InvalidDataException or InvalidOperationException or OutOfMemoryException)
            {
                SmaaFallback(e);
            }
        }
        private void SmaaFallback(Exception e)
        {
            smaa?.Dispose();
            smaa = null;
            smaaFailed = true;
            Console.Error.WriteLine($"SMAA unavailable. Using original scene path. {e.Message}");
        }
        private void OpenImages()
        {
            Check(xrEnumerateSwapchainFormats(session, 0, out uint count, null), "Projection format count", instance);
            if (count == 0 || count > 256) throw new InvalidOperationException("Unexpected projection format count.");
            long* formats = stackalloc long[(int)count];
            Check(xrEnumerateSwapchainFormats(session, count, out count, formats), "Projection formats", instance);
            long srgb = source.Format is 28 or 29 ? 29 : 91;
            long format = new ReadOnlySpan<long>(formats, (int)count).Contains(srgb) ? srgb : source.Format;
            if (!new ReadOnlySpan<long>(formats, (int)count).Contains(format))
                throw new InvalidOperationException("No OpenXR format compatible with the game backbuffer.");
            SwapchainInfo info = new()
            {
                Type = 9, Usage = ImageUsage, Format = format, Samples = 1, Width = (uint)source.Width,
                Height = (uint)source.Height, Faces = 1, ArraySize = 1, Mips = 1
            };
            xrFormat=(uint)format;
            Check(xrCreateSwapchain(session, &info, out chain), "Projection swapchain", instance);
            Check(xrEnumerateSwapchainImages(chain, 0, out count, null), "Projection image count", instance);
            if (count == 0 || count > 64) throw new InvalidOperationException("Unexpected projection image count.");
            images = new SwapImage[count];
            for (int i = 0; i < images.Length; i++) images[i].Type = 1000027001;
            fixed (SwapImage* output = images)
                Check(xrEnumerateSwapchainImages(chain, count, out count, output), "Projection images", instance);
        }

        private void Upload((EyeView Left, EyeView Right) pair)
        {
            FrameInfo acquire = new() { Type = 55 };
            Check(xrAcquireSwapchainImage(chain, &acquire, out uint index), "Acquire projection image", instance);
            WaitImage wait = new() { Type = 56, Timeout = long.MaxValue };
            Check(xrWaitSwapchainImage(chain, &wait), "Wait for projection image", instance);
            try
            {
                nint image = images[index].Texture;
                bool immersive = !source.Scoped && !source.Flat;
                bool sharpen = immersive && sharpening != null && ((EnableSharpening && Sharpness > 0) || linearCapture) && lab?.Settings.Sharpen != false;
                bool filtered = false;
                bool visor=immersive && sharpening!=null && VisorTime>=0;
                if(visor) sharpening.CopySharpened(0,strength:0,visor:VisorTime);
                if (immersive && smaa != null)
                {
                    try
                    {
                        smaa.Render(visor ? sharpening.VisorOutput : source.Resource, image, EnableSharpening && lab?.Settings.Sharpen != false ? Sharpness : 0);
                        filtered = true;
                    }
                    catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or OutOfMemoryException)
                    { SmaaFallback(e); }
                }
                if (!filtered)
                {
                    if(visor)sharpening.CopyOutput(image);
                    else if (sharpen) sharpening.CopySharpened(image, strength: Sharpness, temporal: IsTemporalAA);
                    else source.CopyAcquired(context, image);
                }
                if (immersive)
                {
                    saveFrame.Capture(device,context,image,source.Width,source.Height,source.Format);
                    if (!grabCapture || (stereoCapture != null && Environment.TickCount64 <= grabCaptureUntil))
                        stereoCapture?.Queue(image, source.LastSerial, source.EyeKey);
                    lab?.Tap(device, context, source, image, CreateProjectionView(0, pair.Left).Image,
                        CreateProjectionView(1, pair.Right).Image);
                }
                else if (source.Flat && lab?.Settings.CaptureMirrors == true)
                {
                    var screen = new SubImage { Width = source.FlatImageWidth, Height = source.Height };
                    lab.Tap(device, context, source, image, screen, screen);
                }
                mixer?.Keep(chain,image,xrFormat);
                if (lab?.Settings.FlushBeforeRelease == true)
                    ((delegate* unmanaged<nint, void>)(*(nint**)context)[111])(context);
            }
            finally
            {
                FrameInfo release = new() { Type = 57 };
                Check(xrReleaseSwapchainImage(chain, &release), "Release projection image", instance);
            }
        }

        public void MarkSubmitted()
        {
            Submitted++;
            if (!FlatImage && !immersiveLogged)
            {
                immersiveLogged = true;
                Console.WriteLine("First immersive projection frame accepted by OpenXR.");
            }
        }

        public void Dispose()
        {
            scopeReticle?.Dispose();
            holoDot?.Dispose();
            holoDot = null;
            ReleaseImages();
            bridge.Dispose();
        }

        private void ReleaseImages()
        {
            menuDepth?.Dispose();
            menuDepth = null;
            scopeLens?.Dispose();
            scopeLens = null;
            scopeLensUnavailable = false;
            lastCropSerial = 0;
            ImmersiveScopeFrame = false;
            if (chain != 0) { mixer?.Forget(chain); xrDestroySwapchain(chain); }
            saveFrame.Dispose(); stereoCapture?.Dispose();
            stereoCapture=null;
            chain=0;
            smaa?.Dispose();
            smaa=null;
            smaaFailed=false;
            sharpening?.Dispose();
            sharpening=null;
            source?.Dispose();
            source=null;
        }
    }
}




