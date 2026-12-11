using System.Numerics;

internal static unsafe partial class Program
{
    private static int CheckSuitSelector(string[] args)
    {
        Pose head = new() { Qw = 1 };
        Vector3 armor = new(-0.08f, 0, 0);
        Vector3 cloak = new(0.06f, -0.09f, 0);
        Vector3 upgrades = new(0, 0.08f, 0);

        foreach (var test in new[]
        {
            (Move: armor, Choice: SuitChoice.Armor, Mask: 0x0100u),
            (Move: cloak, Choice: SuitChoice.Cloak, Mask: 0x0200u),
            (Move: upgrades, Choice: SuitChoice.Upgrades, Mask: 0x0020u),
            (Move: new Vector3(0, 0, -0.14f), Choice: SuitChoice.None, Mask: 0u)
        })
        {
            SuitGesture selection = default;
            selection.Update(true, false, 0, Vector3.Zero, head, false, false);
            selection.Update(true, true, 10, Vector3.Zero, head, false, false);
            uint held = selection.Update(true, true, 175, test.Move, head, false, false);
            if (!selection.Panel.HasValue || selection.Choice != test.Choice || held != 0)
                throw new InvalidOperationException($"The {test.Choice} gesture did not highlight while held.");
            uint released = selection.Update(true, false, 200, test.Move, head, false, false);
            bool flash = test.Choice is SuitChoice.Armor or SuitChoice.Cloak;
            if (released != test.Mask || selection.Panel.HasValue != flash || selection.Confirmed != flash ||
                selection.Update(true, false, 301, test.Move, head, false, false) != 0 ||
                selection.Update(true, false, 381, test.Move, head, false, false) != 0 ||
                selection.Panel.HasValue || selection.Confirmed)
                throw new InvalidOperationException($"The {test.Choice} gesture did not release cleanly.");
        }

        uint modulesOnly = QuestMovement.SequenceSuitButtons(CampaignPrompt.SuitModules);
        if (modulesOnly != 0x0020 || (modulesOnly & 0x0300) != 0 ||
            QuestMovement.SequenceSuitButtons(CampaignPrompt.None) != 0)
            throw new InvalidOperationException("The Modules prompt did not allow only the Upgrades gesture.");

        SuitGesture quick = default;
        if (quick.Update(true, true, 10, Vector3.Zero, head, false, false) != 0 ||
            quick.Update(true, false, 85, Vector3.Zero, head, false, false) != 0 ||
            quick.Update(true, true, 100, Vector3.Zero, head, false, false) != 0 ||
            quick.Update(true, false, 165, Vector3.Zero, head, false, false) != 0x0100)
            throw new InvalidOperationException("The Armor tap did not arm and release correctly.");

        SuitGesture turned = default;
        float halfYaw = MathF.PI / 4;
        Pose side = new() { Qy = MathF.Sin(halfYaw), Qw = MathF.Cos(halfYaw) };
        turned.Update(true, false, 0, Vector3.Zero, side, false, false);
        turned.Update(true, true, 10, Vector3.Zero, side, false, false);
        Vector3 left = new(0, 0, 0.08f);
        turned.Update(true, true, 175, left, side, false, false);
        if (turned.Choice != SuitChoice.Armor || !turned.Panel.HasValue || turned.Panel.Value.X > -1.3f)
            throw new InvalidOperationException("The selector did not follow the player's heading at activation.");
        turned.Update(true, true, 190, null, side, false, false);
        if (turned.Panel.HasValue || turned.Update(true, false, 205, left, side, false, false) != 0)
            throw new InvalidOperationException("A controller tracking interruption committed a gesture.");

        SuitGesture native = default;
        native.Update(true, false, 0, Vector3.Zero, head, true, true);
        native.Update(true, true, 10, Vector3.Zero, head, true, true);
        if (native.Panel.HasValue || native.Update(true, false, 60, Vector3.Zero, head, true, true) != 0x0020)
            throw new InvalidOperationException("The suit click did not close native Upgrades.");

        SuitSelectorOverlay.CheckBadgeEdges();

        if (args.Length > 1)
        {
            SuitChoice preview = SuitChoice.Cloak;
            if (args.Length > 2 && (!Enum.TryParse(args[2], true, out preview) || !Enum.IsDefined(preview)))
                throw new ArgumentException("Preview choice must be None, Armor, Cloak, or Upgrades.");
            using var bitmap = SuitSelectorOverlay.DrawMenu(preview);
            bitmap.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
        }
        Console.WriteLine("Suit selector directions, release, Armor tap, menu close, tracking loss, and equal badge sides passed.");
        return 0;
    }

    private static int PublishSyntheticSuit(string[] args)
    {
        if (args.Length < 2 || !Enum.TryParse(args[1], true, out SuitChoice choice) || choice == SuitChoice.None)
            return 1;
        Vector3 delta = choice switch
        {
            SuitChoice.Armor => new(-0.08f, 0, 0),
            SuitChoice.Cloak => new(0.06f, -0.09f, 0),
            _ => new(0, 0.08f, 0)
        };
        using var stick = new QuestStickPublisher();
        SuitGesture gesture = default;
        Pose head = new() { Qw = 1 };
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 1950)
        {
            long elapsed = timer.ElapsedMilliseconds;
            bool pressed = elapsed is >= 900 and < 1350;
            uint buttons = gesture.Update(true, pressed, elapsed, elapsed >= 1050 ? delta : Vector3.Zero, head, false, false);
            stick.Write(0, 0, 0, buttons, true);
            Thread.Sleep(12);
        }
        return 0;
    }
}
