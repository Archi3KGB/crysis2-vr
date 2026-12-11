using System.Numerics;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private struct CampaignLookTutorial
    {
        private Vector3? origin;
        private bool sent;

        public bool Observe(bool hintActive, Pose? pose, out int mouseX)
        {
            mouseX = 0;
            if (!hintActive) { this = default; return false; }
            if (!pose.HasValue) { origin = null; return false; }
            if (sent) return false;

            var p = pose.Value;
            Vector3 direction = Vector3.Transform(-Vector3.UnitZ, new Quaternion(p.Qx, p.Qy, p.Qz, p.Qw));
            direction.Y = 0;
            if (direction.LengthSquared() < 0.1f) return false;
            direction = Vector3.Normalize(direction);
            if (!origin.HasValue) { origin = direction; return false; }
            Vector3 initial = origin.Value;
            if (Vector3.Dot(initial, direction) > 0.9781476f) return false; // 12 degrees

            mouseX = Vector3.Cross(initial, direction).Y < 0 ? 18 : -18;
            sent = true;
            return true;
        }
    }

    private static int CheckOpeningLook()
    {
        var tutorial = new CampaignLookTutorial();
        static Pose AtYaw(float yaw) => new() { Qy = MathF.Sin(yaw / 2), Qw = MathF.Cos(yaw / 2) };
        if (tutorial.Observe(false, AtYaw(0.55f), out _) ||
            tutorial.Observe(true, AtYaw(0), out _) || tutorial.Observe(true, AtYaw(0.15f), out _) ||
            !tutorial.Observe(true, AtYaw(0.30f), out int left) || left >= 0 ||
            tutorial.Observe(true, AtYaw(-0.30f), out _) ||
            tutorial.Observe(false, AtYaw(0), out _) ||
            tutorial.Observe(true, AtYaw(0), out _) || tutorial.Observe(true, null, out _) ||
            tutorial.Observe(true, AtYaw(-0.25f), out _) ||
            !tutorial.Observe(true, AtYaw(-0.55f), out int right) || right <= 0 ||
            sizeof(CampaignMouseInput) != 40)
            throw new InvalidOperationException("The opening head-turn prompt did not isolate its single look input.");
        Console.WriteLine("Opening look tutorial passed inactive state, threshold, direction, single input, rearm and tracking loss.");
        return 0;
    }

    private static int CheckOpeningLookInGame(uint gamePid)
    {
        using var source = new CampaignInterfaceSource();
        for (int i = 0; i < 1000 && source.ActivePrompt(Environment.TickCount64) != CampaignPrompt.Look; i++) Thread.Sleep(100);
        if (source.ActivePrompt(Environment.TickCount64) != CampaignPrompt.Look) throw new InvalidOperationException("No opening look prompt was active.");
        var tutorial = new CampaignLookTutorial();
        tutorial.Observe(true, new Pose { Qw = 1 }, out _);
        if (!tutorial.Observe(true, new Pose { Qy = 0.16f, Qw = MathF.Sqrt(1 - 0.16f * 0.16f) }, out int mouseX) ||
            !SubmitLookTutorialMouse(gamePid, mouseX))
            throw new InvalidOperationException("The campaign window was unavailable for the opening look input.");
        for (int i = 0; i < 30 && source.ActivePrompt(Environment.TickCount64) == CampaignPrompt.Look; i++) Thread.Sleep(100);
        if (source.ActivePrompt(Environment.TickCount64) == CampaignPrompt.Look)
            throw new InvalidOperationException("Crysis did not acknowledge the simulated head turn.");
        Console.WriteLine("Crysis cleared the opening look prompt after the simulated head turn.");
        return 0;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct CampaignMouseInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort VirtualKey;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public uint KeyFlags;
        [FieldOffset(20)] public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, in CampaignMouseInput input, int size);

    private static bool SubmitLookTutorialMouse(uint gamePid, int mouseX)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint owner);
        if (gamePid == 0 || owner != gamePid) return false;
        CampaignMouseInput input = new() { X = mouseX, Flags = 0x0001 };
        if (SendInput(1, in input, sizeof(CampaignMouseInput)) != 1) return false;
        Console.WriteLine("Head turn sent the opening look-around tutorial input.");
        return true;
    }
}
