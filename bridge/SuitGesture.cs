using System.Numerics;

internal static unsafe partial class Program
{
    private enum SuitChoice { None, Armor, Cloak, Upgrades }

    private struct SuitGesture
    {
        private const long HoldMilliseconds = 150;
        private const float SelectDistance = 0.05f;
        private const float ClearDistance = 0.035f;
        private static readonly Vector2 CloakDirection = Vector2.Normalize(new(2, -3));
        private bool armed, canSelect, closingUpgrades;
        private long pressedAt, pulseUntil, confirmationUntil;
        private uint pulse;
        private Vector3 origin, right;
        private Pose anchor;
        public bool Held { get; private set; }
        public Pose? Panel { get; private set; }
        public SuitChoice Choice { get; private set; }
        public bool Confirmed => confirmationUntil != 0;

        public uint Update(bool active, bool pressed, long now, Vector3? hand, Pose? head,
            bool menuOpen, bool upgradesOpen)
        {
            if (!active || (menuOpen && !upgradesOpen)) { this = default; return 0; }
            if (Confirmed && (pressed || now >= confirmationUntil || menuOpen))
            {
                confirmationUntil = 0;
                Panel = null;
                Choice = SuitChoice.None;
            }
            if (!pressed) armed = true;
            if (!armed) return 0;

            if (pressed && !Held)
            {
                Held = true;
                pressedAt = now;
                closingUpgrades = upgradesOpen;
                canSelect = !menuOpen && hand.HasValue && head.HasValue &&
                    PlaceLevelPanel(head.Value, 1.35f, -0.08f, out anchor, out right);
                if (canSelect) origin = hand.Value;
            }

            if (Held && (!hand.HasValue || !head.HasValue))
            {
                canSelect = false;
                Panel = null;
                Choice = SuitChoice.None;
            }

            long elapsed = now - pressedAt;
            if (pressed && Held && canSelect && elapsed >= HoldMilliseconds)
            {
                Panel = anchor;
                var movement = hand.Value - origin;
                var delta = new Vector2(Vector3.Dot(movement, right), movement.Y);
                Choice = Pick(delta, Choice);
            }

            if (Held && !pressed)
            {
                if (closingUpgrades)
                {
                    if (upgradesOpen) Emit(SuitChoice.Upgrades, now);
                }
                else if (!menuOpen && elapsed < HoldMilliseconds) Emit(SuitChoice.Armor, now);
                else if (!menuOpen && canSelect) Emit(Choice, now);
                Held = false;
                if (!menuOpen && Panel.HasValue && Choice is SuitChoice.Armor or SuitChoice.Cloak)
                    confirmationUntil = now + 180;
                else
                {
                    Panel = null;
                    Choice = SuitChoice.None;
                }
            }
            return now < pulseUntil ? pulse : 0;
        }

        private static SuitChoice Pick(Vector2 delta, SuitChoice previous)
        {
            float distance = delta.Length();
            if (distance < ClearDistance) return SuitChoice.None;
            if (distance < SelectDistance) return previous;
            var direction = delta / distance;
            const float sectorEdge = 0.77f;
            if (-direction.X >= sectorEdge) return SuitChoice.Armor;
            if (direction.Y >= sectorEdge) return SuitChoice.Upgrades;
            if (Vector2.Dot(direction, CloakDirection) >= sectorEdge) return SuitChoice.Cloak;
            return SuitChoice.None;
        }

        private void Emit(SuitChoice selection, long now)
        {
            pulse = selection switch
            {
                SuitChoice.Armor => 0x0100, // XInput left bumper
                SuitChoice.Cloak => 0x0200, // XInput right bumper
                SuitChoice.Upgrades => 0x0020, // XInput back
                _ => 0
            };
            pulseUntil = now + 100;
            if (pulse != 0) Console.WriteLine($"Quest suit action: {selection} (0x{pulse:X4}).");
        }
    }
}
