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
            selection.Update(true, false, 0, Vector3.Zero, head, false, false, allowArmorTap: false);
            selection.Update(true, true, 10, Vector3.Zero, head, false, false, allowArmorTap: false);
            uint held = selection.Update(true, true, 175, test.Move, head, false, false, allowArmorTap: false);
            if (!selection.PanelRotation.HasValue || selection.Choice != test.Choice || held != 0)
                throw new InvalidOperationException($"The {test.Choice} gesture did not highlight while held.");
            uint released = selection.Update(true, false, 200, test.Move, head, false, false, allowArmorTap: false);
            bool flash = test.Choice is SuitChoice.Armor or SuitChoice.Cloak;
            if (released != test.Mask || selection.PanelRotation.HasValue != flash || selection.Confirmed != flash ||
                selection.Update(true, false, 301, test.Move, head, false, false) != 0 ||
                selection.ConfirmationBlocksInput(301) != flash ||
                selection.Update(true, false, 381, test.Move, head, false, false) != 0 ||
                selection.ConfirmationBlocksInput(381) || selection.PanelRotation.HasValue != flash ||
                selection.Update(true, false, 800, test.Move, head, false, false) != 0 ||
                selection.PanelRotation.HasValue || selection.Confirmed)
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

        SuitGesture resting = default;
        resting.Update(true, false, 0, Vector3.Zero, head, false, false, allowArmorTap: false);
        resting.Update(true, true, 10, Vector3.Zero, head, false, false, allowArmorTap: false);
        if (resting.Update(true, false, 85, Vector3.Zero, head, false, false, allowArmorTap: false) != 0)
            throw new InvalidOperationException("Brief thumb contact applied Armor.");
        resting.Update(true, true, 100, Vector3.Zero, head, false, false, allowArmorTap: false);
        resting.Update(true, true, 270, Vector3.Zero, head, false, false, allowArmorTap: false);
        if (resting.Update(true, false, 320, Vector3.Zero, head, false, false, allowArmorTap: false) != 0)
            throw new InvalidOperationException("Resting the thumb without waving selected a suit mode.");

        SuitGesture turned = default;
        float halfYaw = MathF.PI / 4;
        Pose side = new() { Qy = MathF.Sin(halfYaw), Qw = MathF.Cos(halfYaw) };
        turned.Update(true, false, 0, Vector3.Zero, side, false, false);
        turned.Update(true, true, 10, Vector3.Zero, side, false, false);
        Vector3 left = new(0, 0, 0.08f);
        turned.Update(true, true, 175, left, side, false, false);
        if (turned.Choice != SuitChoice.Armor || turned.PanelRotation is not Quaternion heading ||
            Vector3.Distance(Vector3.Transform(Vector3.UnitX, heading), -Vector3.UnitZ) > 0.001f)
            throw new InvalidOperationException("The selector did not follow the player's heading at activation.");
        var grip = new Pose { X = -0.24f, Y = 1.18f, Z = -0.49f, Qw = 1 };
        var moved = grip with { X = -0.43f, Y = 1.26f, Z = -0.63f, Qw = 0f, Qz = 1f };
        if (!SuitSelectorOverlay.TryPlaceOverHand(grip, heading, 0, out Pose panel) ||
            !SuitSelectorOverlay.TryPlaceOverHand(moved, heading, 0, out Pose followed) ||
            !SuitSelectorOverlay.TryPlaceOverHand(moved, heading, 12, out Pose raised) ||
            SuitSelectorOverlay.TryPlaceOverHand(null, heading, 0, out _) ||
            MathF.Abs(panel.Y - grip.Y - 0.10f) > 0.001f || MathF.Abs(followed.Y - moved.Y - 0.10f) > 0.001f ||
            panel.X != grip.X || panel.Z != grip.Z || followed.X != moved.X || followed.Z != moved.Z ||
            MathF.Abs(raised.Y - followed.Y - 0.12f) > 0.001f || raised.X != followed.X || raised.Z != followed.Z ||
            panel.Qx != followed.Qx || panel.Qy != followed.Qy || panel.Qz != followed.Qz || panel.Qw != followed.Qw)
            throw new InvalidOperationException("The selector must follow the displayed left hand without rolling with the wrist.");
        turned.Update(true, true, 190, null, side, false, false);
        if (turned.PanelRotation.HasValue || turned.Update(true, false, 205, left, side, false, false) != 0)
            throw new InvalidOperationException("A controller tracking interruption committed a gesture.");

        SuitGesture native = default;
        native.Update(true, false, 0, Vector3.Zero, head, true, true);
        native.Update(true, true, 10, Vector3.Zero, head, true, true);
        if (native.PanelRotation.HasValue || native.Update(true, false, 60, Vector3.Zero, head, true, true) != 0x0020)
            throw new InvalidOperationException("The suit click did not close native Upgrades.");

        SuitSelectorOverlay.CheckBadgeEdges();
        SuitSelectorOverlay.CheckActivationFrames();

        if (args.Length > 1)
        {
            SuitChoice preview = SuitChoice.Cloak;
            if (args.Length > 2 && (!Enum.TryParse(args[2], true, out preview) || !Enum.IsDefined(preview)))
                throw new ArgumentException("Preview choice must be None, Armor, Cloak, or Upgrades.");
            using var bitmap = SuitSelectorOverlay.DrawMenu(preview);
            bitmap.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
        }
        Console.WriteLine("Left-hand placement, activation art, gesture timing, stick fallback, tracking loss, and menu close passed.");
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
