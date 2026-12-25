using System.Runtime.InteropServices;
using System.Text;

internal static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RuntimeProperties
    {
        public int Type; public nint Next; public ulong Version;
        public fixed byte Name[128];
    }
    [DllImport("openxr_loader.dll")] private static extern int xrGetInstanceProperties(nint instance, RuntimeProperties* info);

    private static bool nativePimax, singleMenu;
    // PiOpenXR creates a D3D11 RTV when converting alpha for additional layers.
    private const ulong TransferDst = 0x10, ColorAttachment = 0x01;
    private static ulong ImageUsage => nativePimax && !probeLegacy ? TransferDst | ColorAttachment : TransferDst;
    private static uint maxLayers;
    private static bool IsPimax(string name) =>
        name.StartsWith("Pimax", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("PiOpenXR", StringComparison.OrdinalIgnoreCase);

    private static void ReadRuntime(nint instance, ulong system)
    {
        RuntimeProperties runtime = new() { Type = 32 };
        XrSystemProperties props = new() { Type = 5 };
        if (xrGetInstanceProperties(instance, &runtime) < 0) return;
        
        string name = Marshal.PtrToStringUTF8((nint)runtime.Name);
        nativePimax = IsPimax(name);
        if (!nativePimax) return;
        Check(xrGetSystemProperties(instance, system, &props), "xrGetSystemProperties", instance);
        maxLayers = Math.Max(1u,props.MaxLayers);
        ulong v = runtime.Version;
        singleMenu = nativePimax && (maxLayers < 6 || Environment.GetEnvironmentVariable("CRYSIS2VR_PIMAX_SINGLE_QUAD") == "1");
        Console.WriteLine($"PimaxFix V1 runtime={name} version={v >> 48}.{(v >> 32) & 65535}.{(uint)v} system={Marshal.PtrToStringUTF8((nint)props.Name)} MaxLayers={maxLayers} maxSwapchain={props.MaxSwapchainWidth}x{props.MaxSwapchainHeight} nativePimax={nativePimax} singleMenu={singleMenu}");
    }

    private readonly record struct Transfer(uint Index, string Op, bool Flush, long Tick);
    private static readonly Dictionary<nint,Transfer> transfers = new();
    private static void TraceTransfer(nint chain, uint index, string op, bool flush)
    {
        if (nativePimax) transfers[chain] = new(index, op, flush, Environment.TickCount64);
    }

    private static string Describe(SubImage image)
    {
        string sync = transfers.TryGetValue(image.Swapchain, out var transfer)
            ? $" D3D11=acquire[{transfer.Index}]/wait/{transfer.Op}/flush={transfer.Flush}/release tick={transfer.Tick}" : "";
        return $"swapchain=0x{image.Swapchain:X}[{image.ArrayIndex}] rect={image.X},{image.Y}+{image.Width}x{image.Height}{sync}";
    }
    private static string Describe(Pose p) => FormattableString.Invariant(
        $"xyz=({p.X:F4},{p.Y:F4},{p.Z:F4}) q=({p.Qx:F5},{p.Qy:F5},{p.Qz:F5},{p.Qw:F5})");

    private static ulong previousLayout = ulong.MaxValue;
    private static void TraceLayers(EndInfo end, int result, string kind, bool force = false)
    {
        if (!nativePimax && !force && result >= 0) return;
        nint* layers = (nint*)end.Layers;
        ulong layout = end.LayerCount;
        for (int i = 0; i < end.LayerCount; ++i)
        {
            Quad* q = (Quad*)layers[i];
            layout = unchecked(layout * 397 ^ (ulong)q->Type ^ (q->Type == 36 ? (ulong)q->Image.Swapchain : 0));
        }
        if (!force && result >= 0 && previousLayout == layout) return;
        previousLayout = layout;
        Console.WriteLine($"xrEndFrame {kind} time={end.DisplayTime} blend={end.BlendMode} layers={end.LayerCount} result={result}");
        for (int i = 0; i < end.LayerCount; ++i)
        {
            Quad* q = (Quad*)layers[i];
            string prefix = $" [{i}] space=0x{q->Space:X} flags=0x{q->Flags:X}";
            if (q->Type == 36)
                Console.WriteLine($"{prefix} Quad eye={q->Eye} {Describe(q->Image)} {Describe(q->Pose)} meters={q->Width:F4}x{q->Height:F4}");
            if (q->Type == 35)
            {
                ProjectionLayer* projection = (ProjectionLayer*)q;
                for (int eye = 0; eye < projection->Count; ++eye)
                {
                    var view = projection->Views[eye];
                    Console.WriteLine($"{prefix} Projection eye={eye} {Describe(view.Image)} {Describe(view.Pose)} fov={view.Left:F4}/{view.Right:F4}/{view.Up:F4}/{view.Down:F4}");
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProfileState { public int Type; public nint Next; public ulong Profile; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BoundInfo { public int Type; public nint Next, Action; }
    [DllImport("openxr_loader.dll")] private static extern int xrGetCurrentInteractionProfile(nint session, ulong path, ProfileState* state);
    [DllImport("openxr_loader.dll")] private static extern int xrPathToString(nint instance, ulong path, uint size, out uint count, byte* buffer);
    [DllImport("openxr_loader.dll")] private static extern int xrEnumerateBoundSourcesForAction(nint session, BoundInfo* info, uint capacity, out uint count, ulong* paths);

    private sealed partial class QuestMovement
    {
        private string PathName(ulong path)
        {
            byte* name = stackalloc byte[256];
            if (path == 0) return "inactive";
            return xrPathToString(instance, path, 256, out _, name) == 0 ? Marshal.PtrToStringUTF8((nint)name) : "unknown";
        }

        private long nextProfileCheck;
        private string lastProfiles;
        public void TraceBindings(bool probe = false)
        {
            if (!nativePimax || Environment.TickCount64 < nextProfileCheck) return;
            nextProfileCheck = Environment.TickCount64 + 2000;
            if (probe)
            {
                var active = new ActiveActionSet { Set = actionSet };
                var sync = new SyncActionSets { Type = 61, Count = 1, Sets = &active };
                int result = xrSyncActions(session, &sync);
                Console.WriteLine($"Probe xrSyncActions={result}");
                if (result != 0 && result != 8) return;
            }
            string Profile(string side)
            {
                ProfileState state = new() { Type = 53 };
                int result = xrGetCurrentInteractionProfile(session, ToPath("/user/hand/" + side), &state);
                return result == 0 ? PathName(state.Profile) : $"error({result})";
            }
            string profiles = $"left={Profile("left")} right={Profile("right")}";
            if (profiles == lastProfiles) return;
            lastProfiles = profiles;
            Console.WriteLine("Controller profiles " + profiles);
            void Sources(string label, nint action)
            {
                if (action == 0) return;
                BoundInfo info = new() { Type = 62, Action = action };
                ulong* paths = stackalloc ulong[32];
                int result = xrEnumerateBoundSourcesForAction(session, &info, 32, out uint count, paths);
                var names = new StringBuilder();
                if (result == 0 && count <= 32)
                    for (int i = 0; i < count; ++i) names.Append(' ').Append(PathName(paths[i]));
                Console.WriteLine($"Binding {label} result={result} count={count}{names}");
            }
            Sources("move", moveAction);
            Sources("turn", turnAction);
            Sources("stickClick", rightStickClickAction);
            Sources("aim", aimAction);
            Sources("rightGrip", gripAction);
            Sources("leftGrip", supportAction);
            Sources("hapticL", leftHaptic);
            Sources("hapticR", rightHaptic);
            for (int i = 0; i < Buttons.Length; ++i) Sources(Buttons[i].Name, buttonActions[i]);
            if (fingerBindings)
                for (int i = 0; i < 2; ++i)
                {
                    Sources($"indexTravel{i}", indexTravel[i]);
                    Sources($"indexTouch{i}", indexTouch[i]);
                    Sources($"thumbTouch{i}", thumbTouch[i]);
                }
        }
    }
}
