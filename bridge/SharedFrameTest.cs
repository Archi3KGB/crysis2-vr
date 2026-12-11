using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private static int RunSharedFrameTest(bool expectFlat = false)
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out nint device, out _, out nint context));
        try
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            SharedStereoFrame source = null;
            while (source == null && timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                try { source = new SharedStereoFrame(device); }
                catch (FileNotFoundException) { Thread.Sleep(20); }
            }
            using (source)
            {
                if (source == null) return 1;
                Console.WriteLine($"Shared frame source {source.Width} x {source.Height}, DXGI {source.Format}.");
                return CheckSharedFrames(source, device, context, expectFlat);
            }
        }
        finally { Marshal.Release(context); Marshal.Release(device); }
    }

    private static int CheckCampaignMovieInGame(string gameLog)
    {
        using var hud = new CampaignHudState(gameLog, reportVideo: true);
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromMinutes(2))
        {
            hud.Poll();
            if (hud.VideoPlaying && File.ReadLines(gameLog)
                .Any(line => line.Contains("'/videos/fb1.usm'", StringComparison.OrdinalIgnoreCase)))
                break;
            Thread.Sleep(125);
        }
        if (!hud.VideoPlaying) throw new InvalidOperationException("Battery Park's fullscreen film did not begin.");
        Console.WriteLine("The stock Game.log reported the Battery Park film. The frame check is using the campaign's movie signal.");
        using var done = new CancellationTokenSource();
        var publish = Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
            {
                hud.Poll();
                Thread.Sleep(85);
            }
        });
        try
        {
            Thread.Sleep(350);
            return RunSharedFrameTest(expectFlat: true);
        }
        finally
        {
            done.Cancel();
            publish.GetAwaiter().GetResult();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SharedTextureDesc
    {
        public uint Width, Height, Mips, ArraySize, Format, Samples, Quality, Usage, BindFlags, CpuAccess, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SharedMappedTexture { public nint Data; public uint RowPitch, DepthPitch; }

    private static int CheckSharedFrames(SharedStereoFrame source, nint device, nint context, bool expectFlat)
    {
        SharedTextureDesc desc = new()
        {
            Width = (uint)source.Width, Height = (uint)source.Height, Mips = 1, ArraySize = 1,
            Format = (uint)source.Format, Samples = 1, Usage = 3, CpuAccess = 0x20000
        };
        var create = (delegate* unmanaged<nint, SharedTextureDesc*, nint, nint*, int>)(*(nint**)device)[5];
        nint staging;
        Marshal.ThrowExceptionForHR(create(device, &desc, 0, &staging));
        try
        {
            bool displayCurve = Environment.GetEnvironmentVariable("CRYSIS2_TEST_DISPLAY_CURVE") == "1";
            using var displayFilter = displayCurve
                ? new SceneSharpening(device, context, source.Resource, (uint)source.Width, (uint)source.Height, linearCapture: true)
                : null;
            if (displayFilter != null) Console.WriteLine("Fixed display curve active for the linear capture.");
            int frames = 0, unequal = 0, litLeft = 0, litRight = 0, sampleCount = 0;
            int flatFrames = 0, packedMovieFrames = 0;
            int forearms = 0, visibleForearms = 0;
            bool requireForearm = Environment.GetEnvironmentVariable("CRYSIS2_REQUIRE_FOREARM") == "1";
            string output = Environment.GetEnvironmentVariable("CRYSIS2_TEST_FRAME_BMP");
            string series = Environment.GetEnvironmentVariable("CRYSIS2_TEST_FRAME_SERIES");
            if (!string.IsNullOrEmpty(series)) Directory.CreateDirectory(series);
            string dense = Environment.GetEnvironmentVariable("CRYSIS2_TEST_DENSE_SERIES");
            var samples = new List<(long Serial, long Key, byte[] Pixels)>();
            const int stride = 6;
            int eyeWidth = source.Width / 2;
            int sampleEyeWidth = eyeWidth / stride;
            int sampleWidth = sampleEyeWidth * 2;
            int sampleHeight = source.Height / stride;
            long previous = 0;
            int seconds = int.TryParse(Environment.GetEnvironmentVariable("CRYSIS2_TEST_SECONDS"), out int requested)
                ? Math.Clamp(requested, 6, 120) : 6;
            int interval = seconds > 6 ? 270 : 0;
            long nextDense = 0, nextFull = 0;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(seconds))
            {
                if (!source.TryAcquire()) { Thread.Sleep(2); continue; }
                try
                {
                    if (source.LastSerial <= previous || source.ObservedEyeTick <= 0)
                        throw new InvalidOperationException("Shared texture metadata was stale.");
                    previous = source.LastSerial;
                    if (!source.IsCurrent()) continue;
                    if (requireForearm && source.Forearm is StereoForearmPose arm)
                    {
                        forearms++;
                        if (forearms % 70 == 1) Console.WriteLine($"Forearm alignment wrist={arm.Wrist} elbow={arm.Elbow} normal={arm.Dorsal}.");
                        if (WristHud.TryPlace(new Pose { Qw = 1 }, arm, out _)) visibleForearms++;
                    }
                    if (source.Flat) flatFrames++;
                    if (source.PackedFlat) packedMovieFrames++;
                    Console.WriteLine($"Frame eye key: {source.EyeKey}");
                    if (displayFilter != null && !source.Flat)
                        displayFilter.CopySharpened(staging);
                    else
                        source.CopyAcquired(context, staging);
                }
                finally { source.Release(context); }
                frames++;
                bool sample = frames == 10;
                long now = timer.ElapsedMilliseconds;
                bool saveSeries = !string.IsNullOrEmpty(series) && (seconds > 6
                    ? now >= nextFull
                    : frames >= 10 && frames % 12 == 0 && frames <= 240);
                bool saveDense = !string.IsNullOrEmpty(dense) && !source.Flat && samples.Count < 500 && now >= nextDense;
                if (saveSeries) nextFull = now + 10000;
                if (saveDense) nextDense = now + interval;
                if (sample || saveSeries || saveDense)
                {
                    var map = (delegate* unmanaged<nint, nint, uint, uint, uint, SharedMappedTexture*, int>)(*(nint**)context)[14];
                    var unmap = (delegate* unmanaged<nint, nint, uint, void>)(*(nint**)context)[15];
                    SharedMappedTexture pixels;
                    Marshal.ThrowExceptionForHR(map(context, staging, 0, 1, 0, &pixels));
                    try
                    {
                        if (sample && !string.IsNullOrEmpty(output))
                            SaveSharedBitmap(output, source, pixels);
                        if (saveSeries)
                            SaveSharedBitmap(Path.Combine(series, $"{frames:D4}-{source.EyeKey}.bmp"), source, pixels);
                        if (saveDense)
                        {
                            var thumbnail = new byte[sampleWidth * sampleHeight * sizeof(uint)];
                            fixed (byte* buffer = thumbnail)
                            {
                                uint* outputPixels = (uint*)buffer;
                                for (int y = 0; y < sampleHeight; ++y)
                                {
                                    uint* row = (uint*)((byte*)pixels.Data + y * stride * pixels.RowPitch);
                                    for (int x = 0; x < sampleEyeWidth; ++x)
                                    {
                                        outputPixels[y * sampleWidth + x] = row[x * stride];
                                        outputPixels[y * sampleWidth + sampleEyeWidth + x] = row[eyeWidth + x * stride];
                                    }
                                }
                            }
                            samples.Add((source.LastSerial, source.EyeKey, thumbnail));
                        }
                        if (!sample) continue;
                        for (int y = 0; y < source.Height; y += 4)
                        {
                            uint* row = (uint*)((byte*)pixels.Data + y * pixels.RowPitch);
                            for (int x = 0; x < source.Width / 2; x += 4)
                            {
                                uint left = row[x] & 0xffffff;
                                uint right = row[x + source.Width / 2] & 0xffffff;
                                if (left != right) unequal++;
                                if (left != 0) litLeft++;
                                if (right != 0) litRight++;
                                sampleCount++;
                            }
                        }
                    }
                    finally { unmap(context, staging, 0); }
                }
            }
            if (samples.Count != 0)
            {
                Directory.CreateDirectory(dense);
                foreach (var snapshot in samples)
                {
                    using var bmp = new BinaryWriter(File.Create(Path.Combine(dense, $"{snapshot.Serial:D6}-{snapshot.Key}.bmp")));
                    WriteBitmapHeader(bmp, sampleWidth, sampleHeight);
                    bmp.Write(snapshot.Pixels);
                }
                Console.WriteLine($"Saved {samples.Count} raw stereo thumbnails.");
            }
            Console.WriteLine($"Capture elapsed: {timer.Elapsed.TotalSeconds:F2} seconds.");
            Console.WriteLine($"Presentation counts: flat={flatFrames}, packed 2D movies={packedMovieFrames}, stereo or scope={frames - flatFrames}.");
            Console.WriteLine($"Received {frames} increasing frame serials. Unequal stereo pixel samples: {unequal}. Nonblack left/right: {litLeft}/{litRight} of {sampleCount}.");
            if (requireForearm)
                Console.WriteLine($"Frame-matched forearms: {forearms}; visible from the left eye: {visibleForearms}.");
            if (expectFlat) return frames > 10 && flatFrames == frames && litLeft > sampleCount / 10 ? 0 : 1;
            return frames > 10 && unequal > 100 && litLeft > sampleCount / 10 && litRight > sampleCount / 10 &&
                (!requireForearm || forearms > 10 && visibleForearms > 0) ? 0 : 1;
        }
        finally { Marshal.Release(staging); }
    }

    private static void SaveSharedBitmap(string path, SharedStereoFrame source, SharedMappedTexture pixels)
    {
        using var bmp = new BinaryWriter(File.Create(path));
        int stride = source.Width * sizeof(uint);
        WriteBitmapHeader(bmp, source.Width, source.Height);
        for (int row = 0; row < source.Height; row++)
            bmp.Write(new ReadOnlySpan<byte>((byte*)pixels.Data + row * pixels.RowPitch, stride));
    }

    private static void WriteBitmapHeader(BinaryWriter bmp, int width, int height)
    {
        bmp.Write((ushort)0x4d42);
        bmp.Write(54 + width * sizeof(uint) * height);
        bmp.Write(0); bmp.Write(54); bmp.Write(40);
        bmp.Write(width); bmp.Write(-height);
        bmp.Write((ushort)1); bmp.Write((ushort)32);
        for (int field = 0; field < 6; field++) bmp.Write(0);
    }
}
