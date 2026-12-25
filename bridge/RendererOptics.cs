using System.Diagnostics;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct XrSystemProperties
    {
        public int Type;
        public nint Next;
        public ulong System;
        public uint Vendor;
        public fixed byte Name[256];
        public uint MaxSwapchainHeight, MaxSwapchainWidth, MaxLayers;
        public uint OrientationTracking, PositionTracking;
    }

    [DllImport("openxr_loader.dll")]
    private static extern int xrGetSystemProperties(nint instance, ulong system, XrSystemProperties* properties);

    private readonly record struct RendererTarget(int Width, int Height);

    private static RendererTarget FitRendererTarget(View* views, EyeView* eyes, int scalePercent,
        uint maxPackedWidth, uint maxHeight)
    {
        double targetWidth = 0, targetHeight = 0;
        double scale = Math.Clamp(scalePercent, VrFitProfile.MinRenderScale, VrFitProfile.MaxRenderScale) / 100.0;
        for (int i = 0; i < 2; i++)
        {
            EyeView eye = eyes[i];
            EyeProjection.Verify(eye.Left, eye.Right, eye.Up, eye.Down);
            double left = Math.Tan(eye.Left), right = Math.Tan(eye.Right);
            double up = Math.Tan(eye.Up), down = Math.Tan(eye.Down);
            double visibleWidth = (right - left) / (2 * Math.Max(-left, right));
            double visibleHeight = (up - down) / (2 * Math.Max(-down, up));
            targetWidth = Math.Max(targetWidth, Math.Min(views[i].Width * scale, views[i].MaxWidth) / visibleWidth);
            targetHeight = Math.Max(targetHeight, Math.Min(views[i].Height * scale, views[i].MaxHeight) / visibleHeight);
        }

        // Minimum campaign size. CryEngine widens small images to 512 on its own.
        // Keep the aspect ratio and tell AA and both views the same actual dimensions.
        double minimum = Math.Max(1.0, Math.Max(512.0/targetWidth,384.0/targetHeight));
        targetWidth *= minimum;
        targetHeight *= minimum;
        // Both eyes use one target size. Restrict it to the smaller per-view limits
        // and the packed swapchain size, preserving angular density proportions.
        double limit = Math.Min(1.0, Math.Min(
            Math.Min(views[0].MaxWidth, views[1].MaxWidth) / targetWidth,
            Math.Min(views[0].MaxHeight, views[1].MaxHeight) / targetHeight));
        limit = Math.Min(limit, Math.Min(
            (Math.Min(maxPackedWidth, 16384u) / 4 * 2) / targetWidth,
            (Math.Min(maxHeight, 16384u) / 2 * 2) / targetHeight));
        int width = 2 * (int)Math.Ceiling(targetWidth * limit / 2 - 1e-9);
        int height = 2 * (int)Math.Ceiling(targetHeight * limit / 2 - 1e-9);
        // Some runtimes advertise odd maxima. An even packed target must round down at the limit.
        width = Math.Min(width, (int)Math.Min(views[0].MaxWidth, views[1].MaxWidth) / 2 * 2);
        height = Math.Min(height, (int)Math.Min(views[0].MaxHeight, views[1].MaxHeight) / 2 * 2);
        if (width < 512 || height < 384)
            throw new InvalidOperationException("OpenXR reported unusable render dimensions.");
        return new(width, height);
    }

    private static int CheckRendererOptics()
    {
        View* views = stackalloc View[2];
        EyeView* eyes = stackalloc EyeView[2];
        for (int i = 0; i < 2; i++)
        {
            views[i] = new() { Width = 1852, Height = 2056, MaxWidth = 4095, MaxHeight = 4095 };
            eyes[i] = new() { Left = -0.785f, Right = 0.785f, Down = -0.785f, Up = 0.785f };
        }
        if (FitRendererTarget(views, eyes, 100, 8192, 4096) != new RendererTarget(1852, 2056))
            throw new InvalidOperationException("Symmetric optics modified the recommended dimensions.");

        for(int i=0;i<2;i++) views[i].Width=views[i].Height=480;
        if(FitRendererTarget(views,eyes,90,4096,4096)!=new RendererTarget(512,512))
            throw new InvalidOperationException("Campaign target below CryEngine minimum.");
        for(int i=0;i<2;i++){views[i].Width=1852;views[i].Height=2056;}
        RenderLab.SetQuestFieldOfView(eyes);
        var asymmetric = FitRendererTarget(views, eyes, 100, 8192, 4096);
        if (asymmetric.Width <= 1852 || asymmetric.Height <= 2056)
            throw new InvalidOperationException("Asymmetric optics did not account for the projection crop.");
        var limited = FitRendererTarget(views, eyes, 100, 4001, 2055);
        if (limited.Width * 2 > 4001 || limited.Height > 2055 || limited.Width % 2 != 0 || limited.Height % 2 != 0)
            throw new InvalidOperationException("The render target exceeds the packed swapchain limits.");
        views[1].Height = 2300;
        var tallerEye = FitRendererTarget(views, eyes, 100, 8192, 4096);
        if (tallerEye.Height <= asymmetric.Height || tallerEye.Width != asymmetric.Width)
            throw new InvalidOperationException("The common target ignored the larger recommended eye height.");
        Console.WriteLine($"Symmetric, asymmetric, per-eye and packed swapchain sizing passed. Sample crop-adjusted render target: {asymmetric.Width} x {asymmetric.Height}.");
        return 0;
    }

    private static int QueryRendererTarget(nint instance, ulong system, nint session, View* views, string[] options)
    {
        int scaleIndex = Array.IndexOf(options, "--render-scale");
        int scale = 100;
        if (scaleIndex >= 0 && (scaleIndex == options.Length - 1 || !int.TryParse(options[scaleIndex + 1], out scale)))
            throw new InvalidOperationException("Supply the render scale as a whole percentage.");

        XrSystemProperties properties = new() { Type = 5 };
        Check(xrGetSystemProperties(instance, system, &properties), "OpenXR render limits", instance);
        nint space = CreateSpace(instance, session, 2);
        byte* eventData = stackalloc byte[4096];
        EyeView* eyes = stackalloc EyeView[2];
        bool running = false, haveTarget = false;
        RendererTarget target = default;
        var timer = Stopwatch.StartNew();
        try
        {
            while (timer.Elapsed < TimeSpan.FromSeconds(haveTarget ? 16 : 12))
            {
                *(int*)eventData = 16;
                while (xrPollEvent(instance, eventData) == 0)
                {
                    if (*(int*)eventData == 17)
                        throw new InvalidOperationException("OpenXR was lost during the optics check.");
                    if (*(int*)eventData == 18)
                    {
                        int state = ((SessionEvent*)eventData)->State;
                        if (state == 2)
                        {
                            BeginInfo begin = new() { Type = 10, Configuration = 2 };
                            Check(xrBeginSession(session, &begin), "Begin optics session", instance);
                            running = true;
                        }
                        else if (state == 6)
                        {
                            Check(xrEndSession(session), "End optics session", instance);
                            running = false;
                            if (haveTarget)
                            {
                                Console.WriteLine($"Renderer target: {target.Width} {target.Height}");
                                return 0;
                            }
                        }
                        else if (state is 7 or 8)
                            throw new InvalidOperationException("The headset session ended during the optics check.");
                    }
                    *(int*)eventData = 16;
                }
                if (!running)
                {
                    Thread.Sleep(25);
                    continue;
                }

                FrameState frame = new() { Type = 44 };
                FrameInfo wait = new() { Type = 33 };
                Check(xrWaitFrame(session, (nint)(&wait), &frame), "Wait for optics frame", instance);
                FrameInfo beginFrame = new() { Type = 46 };
                int begun = xrBeginFrame(session, (nint)(&beginFrame));
                if (begun < 0) Check(begun, "Begin optics frame", instance);
                try
                {
                    if (!haveTarget)
                    {
                        eyes[0] = new() { Type = 7 };
                        eyes[1] = new() { Type = 7 };
                        ViewLocateInfo locate = new() { Type = 6, Configuration = 2, DisplayTime = frame.DisplayTime, Space = space };
                        ViewState state = new() { Type = 11 };
                        Check(xrLocateViews(session, &locate, &state, 2, out uint count, eyes), "Read runtime optics", instance);
                        if (count == 2 && (state.Flags & 3) == 3)
                        {
                            if (options.Contains("--lab-quest-optics")) RenderLab.SetQuestFieldOfView(eyes);
                            target = FitRendererTarget(views, eyes, scale, properties.MaxSwapchainWidth, properties.MaxSwapchainHeight);
                            for (int i = 0; i < 2; i++)
                                Console.WriteLine(FormattableString.Invariant(
                                    $"Optics eye {i + 1}: recommended {views[i].Width} x {views[i].Height}, FOV {eyes[i].Left:F4} {eyes[i].Right:F4} {eyes[i].Up:F4} {eyes[i].Down:F4}."));
                        }
                    }
                }
                finally
                {
                    EndInfo end = new() { Type = 12, DisplayTime = frame.DisplayTime, BlendMode = 1 };
                    int ended = xrEndFrame(session, &end);
                    if (ended < 0) Check(ended, "End optics frame", instance);
                }
                if (!haveTarget && target.Width > 0)
                {
                    Check(xrRequestExitSession(session), "Close optics session", instance);
                    haveTarget = true;
                }
            }
            throw new InvalidOperationException("The headset did not finish the OpenXR optics check in time.");
        }
        finally { xrDestroySpace(space); }
    }

    private static RendererTarget ProbeRendererTarget(string bridgeExe, string runtime, int scale, bool questOptics = false)
    {
        var start = new ProcessStartInfo(bridgeExe)
        {
            WorkingDirectory = Path.GetDirectoryName(bridgeExe),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (runtime != null) start.Environment["XR_RUNTIME_JSON"] = runtime;
        start.ArgumentList.Add("--query-render-optics");
        start.ArgumentList.Add("--render-scale");
        start.ArgumentList.Add(scale.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (questOptics) start.ArgumentList.Add("--lab-quest-optics");
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the OpenXR optics check.");
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(20000))
        {
            child.Kill();
            child.WaitForExit(2000);
            throw new InvalidOperationException("The OpenXR runtime did not respond to the optics check.");
        }
        string messages = output.GetAwaiter().GetResult();
        Console.Write(messages);
        if (child.ExitCode != 0)
            throw new InvalidOperationException($"OpenXR optics check failed. {errors.GetAwaiter().GetResult().Trim()}");
        const string prefix = "Renderer target: ";
        string line = messages.Split('\n').LastOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        string[] size = line?[prefix.Length..].Trim().Split(' ');
        if (size?.Length != 2 || !int.TryParse(size[0], out int width) || !int.TryParse(size[1], out int height))
            throw new InvalidOperationException("The OpenXR optics check did not return a render size.");
        return new(width, height);
    }
}

