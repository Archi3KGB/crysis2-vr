using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static unsafe partial class Program
{
    private sealed class RenderLabSettings
    {
        public bool Sharpen { get; set; } = true;
        public bool Crop { get; set; } = true;
        public bool FlushBeforeRelease { get; set; }
        public int CaptureBurst { get; set; }
        public int MotionPhase { get; set; }
        public bool NativePixels { get; set; }
        public bool CaptureMirrors { get; set; } = true;
    }

    private sealed class RenderLab : IDisposable
    {
        private readonly string folder, configPath;
        private readonly StreamWriter frames;
        private DateTime configTime;
        private long nextPoll;
        private long previousSerial, firstWorldTick;
        private readonly bool sweep, questOptics;
        private RenderLabMirror mirror;
        public RenderLabSettings Settings { get; private set; } = new();

        private RenderLab(string folder, bool sweep, bool questOptics)
        {
            this.folder = Directory.CreateDirectory(folder).FullName;
            this.sweep = sweep;
            this.questOptics = questOptics;
            if (questOptics) Console.WriteLine("Replaying recorded Quest optical geometry: 61.3 mm baseline and asymmetric field of view.");
            configPath = Path.Combine(folder, "render-lab.json");
            frames = new StreamWriter(Path.Combine(folder, "xr-frames.csv"), append: false);
            frames.WriteLine("tick,qpc,displayTime,period,shouldRender,layers,result,kind,serial,poseKey,sourceUse,leftX,leftY,leftW,leftH,rightX,rightY,rightW,rightH,renderDisplayTime,requestAgeMs,opticKind,lensUpdates");
            Poll();
        }

        public static RenderLab Create(string[] options)
        {
            int index = Array.IndexOf(options, "--render-lab-dir");
            return index < 0 || index + 1 == options.Length ? null : new RenderLab(options[index + 1], options.Contains("--lab-sweep"), options.Contains("--lab-quest-optics"));
        }

        public void ApplyRecordedOptics(EyeView* views)
        {
            if (!questOptics) return;
            var left = new Vector3(views[0].Pose.X, views[0].Pose.Y, views[0].Pose.Z);
            var right = new Vector3(views[1].Pose.X, views[1].Pose.Y, views[1].Pose.Z);
            var shift = right - left;
            if (shift.LengthSquared() < .001f) return;
            var midpoint = (left + right) * .5f;
            var half = Vector3.Normalize(shift) * .03065f;
            for (int eye = 0; eye < 2; eye++)
            {
                var position = eye == 0 ? midpoint - half : midpoint + half;
                views[eye].Pose.X = position.X;
                views[eye].Pose.Y = position.Y;
                views[eye].Pose.Z = position.Z;
            }
            SetQuestFieldOfView(views);
        }

        public static void SetQuestFieldOfView(EyeView* views)
        {
            for (int eye = 0; eye < 2; eye++)
            {
                views[eye].Left = eye == 0 ? -.942f : -.698f;
                views[eye].Right = eye == 0 ? .698f : .942f;
                views[eye].Up = .768f;
                views[eye].Down = -.960f;
            }
        }

        public Pose SimulateLook(Pose head, EyeView* views, EyeView* output)
        {
            output[0] = views[0];
            output[1] = views[1];
            if (!sweep || firstWorldTick == 0) return head;

            float seconds = (Environment.TickCount64 - firstWorldTick) / 1000f;
            float blend = Math.Clamp((seconds - 8f) / 2f, 0f, 1f);
            float cycle = (seconds - 8f) * (2f * MathF.PI / 12f);
            float yaw = blend * (35f * MathF.PI / 180f) * MathF.Sin(cycle);
            float pitch = blend * (7f * MathF.PI / 180f) * MathF.Sin(cycle * 2f);
            var tilt = Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0);
            var center = new Vector3(head.X, head.Y, head.Z);
            var lean = new Vector3(0.065f * blend * MathF.Sin(cycle), 0, 0);
            output[0].Pose = Transform(views[0].Pose, center, lean, tilt);
            output[1].Pose = Transform(views[1].Pose, center, lean, tilt);
            return Transform(head, center, lean, tilt);
        }

        private static Pose Transform(Pose pose, Vector3 center, Vector3 lean, Quaternion tilt)
        {
            var location = center + lean + Vector3.Transform(new Vector3(pose.X, pose.Y, pose.Z) - center, tilt);
            var rotation = Quaternion.Normalize(tilt * new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw));
            return new Pose
            {
                X = location.X, Y = location.Y, Z = location.Z,
                Qx = rotation.X, Qy = rotation.Y, Qz = rotation.Z, Qw = rotation.W
            };
        }

        public void Poll()
        {
            long now = Environment.TickCount64;
            if (now < nextPoll) return;
            nextPoll = now + 200;
            var info = new FileInfo(configPath);
            if (!info.Exists || info.Length > 4096 || info.LastWriteTimeUtc == configTime) return;
            try
            {
                var settings = JsonSerializer.Deserialize<RenderLabSettings>(File.ReadAllText(configPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (settings == null) return;
                Settings = settings;
                configTime = info.LastWriteTimeUtc;
                Console.WriteLine($"Render lab tick={now}: sharpen={settings.Sharpen}, crop={settings.Crop}, flush={settings.FlushBeforeRelease}.");
            }
            catch (IOException) { }
            catch (JsonException) { }
        }

        public void Tap(nint device, nint context, SharedStereoFrame source, nint submitted, SubImage left, SubImage right)
        {
            if (!Settings.CaptureMirrors) return;
            try
            {
                mirror ??= new RenderLabMirror(folder, device, context, source.Width, source.Height, source.Format);
                mirror.Queue(source.Resource, submitted, source.LastSerial, source.EyeKey, left, right, Settings.CaptureBurst, Settings.MotionPhase, Settings.NativePixels);
            }
            catch (COMException error)
            {
                Console.WriteLine($"Render lab mirror could not acquire the texture. {error.Message}");
            }
        }

        public void ReadMirror() => mirror?.ReadPending();

        public void Record(FrameState frame, EndInfo end, int result, string kind, long serial, long key, long renderDisplayTime,
            SubImage left, SubImage right, uint opticKind, long lensUpdates)
        {
            string use = kind == "empty" ? "none" : previousSerial == serial ? "reused" : "fresh";
            if (kind != "empty") previousSerial = serial;
            long tick = Environment.TickCount64;
            if (kind == "world" && result == 0 && firstWorldTick == 0) firstWorldTick = tick;
            long submittedAt = Stopwatch.GetTimestamp();
            double requestAge = kind == "world" && renderDisplayTime > 0 && key > 0
                ? 1000d * (submittedAt - key) / Stopwatch.Frequency : 0;
            frames.WriteLine(FormattableString.Invariant(
                $"{tick},{submittedAt},{end.DisplayTime},{frame.Period},{frame.ShouldRender},{end.LayerCount},{result},{kind},{serial},{key},{use},{left.X},{left.Y},{left.Width},{left.Height},{right.X},{right.Y},{right.Width},{right.Height},{renderDisplayTime},{requestAge:F3},{opticKind},{lensUpdates}"));
        }

        public void Dispose()
        {
            mirror?.Dispose();
            frames.Dispose();
        }
    }

    private sealed class RenderLabMirror : IDisposable
    {
        private readonly string folder;
        private readonly nint context;
        private readonly int width, height;
        private readonly bool rgba;
        private nint original, uploaded;
        private long next, serial, key, tick;
        private bool pending, nativePixels;
        private int lastBurst, remaining, motionPhase;
        private RenderLabMotion motion;
        private readonly Dictionary<int, int> worstMotion = new();
        private string imageFolder;
        private SubImage left, right;

        public RenderLabMirror(string folder, nint device, nint context, int width, int height, int format)
        {
            this.folder = folder;
            this.context = context;
            this.width = width;
            this.height = height;
            rgba = format is 28 or 29;
            var desc = new SharedTextureDesc
            {
                Width = (uint)width, Height = (uint)height, Mips = 1, ArraySize = 1, Format = (uint)format,
                Samples = 1, Usage = 3, CpuAccess = 0x20000
            };
            var create = (delegate* unmanaged<nint, SharedTextureDesc*, nint, out nint, int>)(*(nint**)device)[5];
            try
            {
                Marshal.ThrowExceptionForHR(create(device, &desc, 0, out original));
                Marshal.ThrowExceptionForHR(create(device, &desc, 0, out uploaded));
            }
            catch { Dispose(); throw; }
        }

        public void Queue(nint raw, nint source, long serial, long key, SubImage left, SubImage right, int burst, int phase, bool captureNativePixels)
        {
            long now = Environment.TickCount64;
            if (pending) return;
            if (burst > lastBurst && burst <= 4)
            {
                lastBurst = burst;
                remaining = 12;
                Directory.CreateDirectory(Path.Combine(folder, $"burst-{burst:000}"));
            }
            if (phase <= 0 && remaining == 0 && now < next) return;
            motionPhase = phase;
            nativePixels = captureNativePixels;
            imageFolder = remaining > 0
                ? Directory.CreateDirectory(Path.Combine(folder, $"burst-{lastBurst:000}", $"{13 - remaining:00}-{serial}")).FullName
                : folder;
            if (remaining > 0) remaining--;
            var copy = (delegate* unmanaged<nint, nint, nint, void>)(*(nint**)context)[47];
            copy(context, original, raw);
            copy(context, uploaded, source);
            this.serial = serial;
            this.key = key;
            this.left = left;
            this.right = right;
            tick = now;
            next = now + (nativePixels ? 15000 : 750);
            pending = true;
        }

        public void ReadPending()
        {
            if (!pending) return;
            var map = (delegate* unmanaged<nint, nint, uint, uint, uint, SharedMappedTexture*, int>)(*(nint**)context)[14];
            var unmap = (delegate* unmanaged<nint, nint, uint, void>)(*(nint**)context)[15];
            SharedMappedTexture before, after;
            if (map(context, original, 0, 1, 0x100000, &before) != 0) return;
            try
            {
                if (map(context, uploaded, 0, 1, 0x100000, &after) != 0) return;
                try
                {
                    if (motionPhase > 0)
                    {
                        motion ??= new RenderLabMotion(folder);
                        int score = motion.Sample(before, after, width / 2, height, motionPhase, tick, serial);
                        if (score < 2 || score <= worstMotion.GetValueOrDefault(motionPhase)) return;
                        worstMotion[motionPhase] = score;
                        imageFolder = Directory.CreateDirectory(Path.Combine(folder, $"worst-motion-{motionPhase:000}")).FullName;
                    }
                    var rawLeft = new SubImage { X = width / 2, Width = width / 2, Height = height };
                    var rawRight = new SubImage { Width = width / 2, Height = height };
                    Save(before, rawLeft, rawRight, "engine-eyes.png");
                    Save(after, left, right, "submitted-eyes.png");
                    File.WriteAllText(Path.Combine(imageFolder, "mirror.json"),
                        JsonSerializer.Serialize(new { Serial = serial, PoseKey = key, Tick = tick,
                            Left = new { left.X, left.Y, left.Width, left.Height },
                            Right = new { right.X, right.Y, right.Width, right.Height } }));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                finally { unmap(context, uploaded, 0); pending = false; }
            }
            finally { unmap(context, original, 0); }
        }

        private void Save(SharedMappedTexture source, SubImage first, SubImage second, string name)
        {
            int eyeHeight = nativePixels ? Math.Max(first.Height, second.Height) : 450;
            int imageWidth = nativePixels ? first.Width + second.Width : 800;
            using var image = new Bitmap(imageWidth, eyeHeight, PixelFormat.Format32bppRgb);
            var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int eye = 0; eye < 2; eye++)
                {
                    SubImage view = eye == 0 ? first : second;
                    if (view.X < 0 || view.Y < 0 || view.Width < 1 || view.Height < 1 ||
                        view.X + view.Width > width || view.Y + view.Height > height)
                        throw new InvalidOperationException("Render lab crop exceeds the captured image.");
                    int eyeWidth = nativePixels ? view.Width : 400;
                    int targetX = eye == 0 ? 0 : nativePixels ? first.Width : 400;
                    int rows = nativePixels ? view.Height : eyeHeight;
                    for (int y = 0; y < rows; y++)
                    {
                        int sy = nativePixels ? view.Y + y : view.Y + y * view.Height / eyeHeight;
                        uint* row = (uint*)((byte*)source.Data + sy * (long)source.RowPitch) + view.X;
                        uint* target = (uint*)((byte*)data.Scan0 + y * data.Stride) + targetX;
                        for (int x = 0; x < eyeWidth; x++)
                        {
                            uint c = row[x * view.Width / eyeWidth];
                            if (rgba) c = (c & 0xff00ff00) | ((c & 255) << 16) | ((c >> 16) & 255);
                            target[x] = c | 0xff000000;
                        }
                    }
                }
            }
            finally { image.UnlockBits(data); }
            string file = Path.Combine(imageFolder, name);
            image.Save(file + ".tmp", ImageFormat.Png);
            File.Move(file + ".tmp", file, overwrite: true);
        }

        public void Dispose()
        {
            motion?.Dispose();
            if (original != 0) Marshal.Release(original);
            if (uploaded != 0) Marshal.Release(uploaded);
        }
    }
}
