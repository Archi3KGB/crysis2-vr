using System.Drawing;

internal static unsafe partial class Program
{
    // One session per variant. No game process, synthetic dark SBS frame and real tracked views.
    private static int ProbePimax(nint instance, nint session, nint context, nint local, nint head, string[] options)
    {
        string mode = options.Single(s => s.StartsWith("--case=")).Substring(7);
        string[] variants = mode.Split('-');
        mode = variants[0];
        probeLegacy = variants.Contains("legacy");
        probeFlush = variants.Contains("flush");
        bool small = variants.Contains("small");
        if (mode is not ("shared" or "separate" or "single" or "world" or "hud2" or "only" or "full" or "menu"))
            throw new ArgumentException("Unknown test case.");
        bool world = mode is "world" or "hud2";
        using var controls = new QuestMovement(instance, session, true, true, true, false);
        using var scene = new VrQuadTexture(instance, session, context, small ? 2048 : 12308, small ? 1024 : 5088);
        if (variants.Contains("flat")) singleMenu = true;
        using var menu = mode == "menu" ? new PauseOverlay(instance, session, context,
            Path.Combine(AppContext.BaseDirectory, "probe-fit.json")) : null;
        using var image = world ? CampaignInterfaceLayout.Draw(new(CampaignPrompt.Grab, 0, "OpenXR"), VrLanguage.English)
            : new Bitmap(1140, 720);
        if (!world) { using var g = Graphics.FromImage(image); g.Clear(Color.FromArgb(220, 14, 26, 34)); }
        using var wrist = world ? WristHud.Draw(new(true, 18, 92, 2, true, 67), default, 67) : null;
        using var panel = new VrQuadTexture(instance, session, context, image.Width, image.Height);
        using var second = new VrQuadTexture(instance, session, context, wrist?.Width ?? 1140, wrist?.Height ?? 720);
        var origin = new Pose { Qw = 1, Y = -0.03f, Z = -1.48f };
        var geometry = FoldedMenu.Create(origin, 264, .98f, .98f * 720 / 1140, 0);
        Quad cinema = scene.Place(local, new Pose { Qw = 1, Z = -2.2f, Y = -.12f }, 1.72f, 1.42f);
        cinema.Flags = 0;
        cinema.Image.Width = small ? 1024 : 6154;
        Quad a = panel.Place(local, origin, .98f, .98f * 720 / 1140);
        Quad b = second.Place(local, origin with { Y = -.5f }, .42f, .26f);
        if (world)
        {
            a = panel.Place(head, new Pose { Qw = 1, Y = -.15f, Z = -1.15f }, .96f, .54f);
            b = second.Place(local, origin with { Y = -.5f }, WristHud.WidthMeters, WristHud.HeightMeters);
        }
        if (mode is "shared" or "separate")
        {
            a = geometry.Left.Place(local, panel);
            b = geometry.Right.Place(local, mode == "shared" ? panel : second);
        }
        if (variants.Contains("opaque")) a.Flags = b.Flags = 0;
        if (variants.Contains("premul")) a.Flags = b.Flags = 2;
        EyeView* eyes = stackalloc EyeView[2];
        ProjectionView* views = stackalloc ProjectionView[2];
        ProjectionLayer projection = new() { Type = 35, Space = local, Count = 2, Views = views };
        Quad* menuQuads = stackalloc Quad[5];
        nint* layers = stackalloc nint[6];
        layers[0] = world ? (nint)(&projection) : (nint)(&cinema);
        layers[1] = (nint)(&a);
        layers[2] = (nint)(&b);
        if (menu != null)
            for (int i = 0; i < 5; ++i) layers[i + 1] = (nint)(menuQuads + i);
        byte* data = stackalloc byte[4096];
        bool running = false, quitting = false;
        int frames = 0;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 18)
        {
            new Span<byte>(data, 4096).Clear();
            *(int*)data = 16;
            int poll = xrPollEvent(instance, data);
            if (poll == 0)
            {
                var state = (SessionEvent*)data;
                if (state->Type != 18 || state->Session != session) continue;
                Console.WriteLine($"Session state={state->State}");
                if (state->State == 5) controls.TraceBindings(true);
                if (state->State == 2)
                {
                    BeginInfo start = new() { Type = 10, Configuration = 2 };
                    Check(xrBeginSession(session, &start), "Begin probe", instance);
                    running = true;
                }
                if (state->State == 6)
                {
                    Check(xrEndSession(session), "End probe", instance);
                    break;
                }
                if (state->State is 7 or 8) break;
                continue;
            }
            if (poll != 4) Check(poll, "Poll probe", instance);
            if (!running || quitting) { Thread.Sleep(10); continue; }
            FrameState frame = new() { Type = 44 };
            FrameInfo wait = new() { Type = 33 }, begin = new() { Type = 46 };
            Check(xrWaitFrame(session, (nint)(&wait), &frame), "Wait probe", instance);
            Check(xrBeginFrame(session, (nint)(&begin)), "Begin probe frame", instance);
            EndInfo end = new() { Type = 12, DisplayTime = frame.DisplayTime, BlendMode = 1 };
            int result;
            try
            {
                if (frame.ShouldRender != 0)
                {
                    if (frames >= 3) controls.TraceBindings(true);
                    if (world)
                    {
                        ViewLocateInfo locate = new() { Type = 6, Configuration = 2, DisplayTime = frame.DisplayTime, Space = local };
                        ViewState state = new() { Type = 11 };
                        eyes[0] = eyes[1] = new EyeView { Type = 7 };
                        Check(xrLocateViews(session, &locate, &state, 2, out uint count, eyes), "Locate probe", instance);
                        if (count != 2 || (state.Flags & 3) != 3) continue;
                        for (int i = 0; i < 2; ++i)
                        {
                            EyeView e = eyes[i];
                            views[i] = new ProjectionView { Type = 48, Pose = e.Pose, Left = e.Left, Right = e.Right,
                                Up = e.Up, Down = e.Down, Image = cinema.Image with { X = (1 - i) * cinema.Image.Width } };
                        }
                    }
                    if (frames == 0 || (frames == 5 && variants.Contains("fresh"))) scene.SubmitPixels();
                    if (frames == 5 && menu == null)
                    {
                        panel.Upload(image);
                        if (mode is "separate" or "hud2" or "full") second.Upload(wrist ?? image);
                    }
                    end.Layers = (nint)layers;
                    end.LayerCount = frames < 5 ? 1u : menu != null ? 1u + (uint)menu.ProbeMenu(local, menuQuads, origin, frames - 5)
                        : mode is "single" or "world" ? 2u : 3u;
                    if (frames >= 5 && mode == "only") { end.LayerCount = 1; end.Layers = (nint)(layers + 1); }
                    ++frames;
                }
            }
            finally
            {
                result = SubmitLimited(session, &end, local, head);
                TraceLayers(end, result, mode, frames == 6);
            }
            if (result < 0) endFailureCode = ClassifyEndFailure(result, nativePimax, menu != null, singleMenu);
            Check(result, "Probe xrEndFrame", instance);
            if (frames == 25)
            {
                Check(xrRequestExitSession(session), "Request probe exit", instance);
                quitting = true;
            }
        }
        Console.WriteLine($"probe={mode} accepted={frames} rendered frames");
        return frames == 25 ? 0 : 1;
    }
    private static bool probeLegacy, probeFlush;
}
