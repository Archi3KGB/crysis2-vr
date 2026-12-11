using System.Numerics;

internal static unsafe partial class Program
{
    private struct TurretGripAim
    {
        private const float HandDeadband = 0.0035f;
        private const float FullSpeedMetersPerSecond = 0.42f;
        private bool ready;
        private long previousTick;
        private Vector3 rightAxis, previousMidpoint;
        private Vector2 position;

        public Vector2 Update(bool tracked, bool bothGrips, Vector3 midpoint, Vector3 headRight, long now)
        {
            if (!tracked)
            {
                this = default;
                return Vector2.Zero;
            }

            if (!bothGrips)
            {
                ready = true;
                previousTick = 0;
                return Vector2.Zero;
            }

            if (!ready) return Vector2.Zero;
            if (previousTick == 0)
            {
                headRight.Y = 0;
                if (headRight.LengthSquared() < 0.01f) return Vector2.Zero;
                rightAxis = Vector3.Normalize(headRight);
                previousMidpoint = midpoint;
                position = new(Vector3.Dot(midpoint, rightAxis), midpoint.Y);
                previousTick = now;
                return Vector2.Zero;
            }

            long elapsed = now - previousTick;
            if (elapsed == 0) return Vector2.Zero;
            if (elapsed < 0 || elapsed > 120 || Vector3.DistanceSquared(midpoint, previousMidpoint) > 0.20f * 0.20f)
            {
                this = default;
                return Vector2.Zero;
            }

            Vector2 measured = new(Vector3.Dot(midpoint, rightAxis), midpoint.Y);
            Vector2 bounded = Vector2.Clamp(position, measured - new Vector2(HandDeadband), measured + new Vector2(HandDeadband));
            Vector2 velocity = (position - bounded) * (1000f / elapsed / FullSpeedMetersPerSecond);
            position = bounded;
            previousMidpoint = midpoint;
            previousTick = now;
            return new(StickAxis(velocity.X), StickAxis(velocity.Y));
        }

        // The game filters its stick center. Only send a value when the grips actually moved.
        private static float StickAxis(float value) => value == 0 ? 0 :
            MathF.CopySign(0.18f + 0.82f * MathF.Min(MathF.Abs(value), 1), value);
    }

    private static int VerifyTurretGrip()
    {
        var aim = new TurretGripAim();
        var start = new Vector3(0, 1.15f, -0.4f);
        var down = start - new Vector3(0, 0.025f, 0);
        var right = down + new Vector3(0.02f, 0, 0);
        if (aim.Update(true, true, start, Vector3.UnitX, 100) != Vector2.Zero ||
            aim.Update(true, false, start, Vector3.UnitX, 120) != Vector2.Zero ||
            aim.Update(true, true, start, Vector3.UnitX, 140) != Vector2.Zero ||
            aim.Update(true, true, down, Vector3.UnitZ, 160).Y <= 0 ||
            aim.Update(true, true, down, Vector3.UnitZ, 180) != Vector2.Zero ||
            aim.Update(true, true, right, Vector3.UnitZ, 200).X >= 0 ||
            aim.Update(true, false, right, Vector3.UnitZ, 220) != Vector2.Zero ||
            aim.Update(true, true, start, Vector3.UnitX, 240) != Vector2.Zero ||
            aim.Update(false, true, start, Vector3.UnitX, 260) != Vector2.Zero ||
            aim.Update(true, true, down, Vector3.UnitX, 280) != Vector2.Zero)
            throw new InvalidOperationException("Grip aim direction, hold, release, or tracking reset failed.");

        aim.Update(true, false, start, Vector3.UnitX, 300);
        aim.Update(true, true, start, Vector3.UnitX, 320);
        if (aim.Update(true, true, start + new Vector3(0, 0.002f, 0), Vector3.UnitX, 340) != Vector2.Zero ||
            aim.Update(true, true, start + new Vector3(0, 0.30f, 0), Vector3.UnitX, 360) != Vector2.Zero ||
            aim.Update(true, true, down, Vector3.UnitX, 380) != Vector2.Zero)
            throw new InvalidOperationException("Grip aim accepted jitter or a tracking jump.");

        Console.WriteLine("Two-hand aiming passed pitch, yaw, stable hold, re-grab, one-hand release, and tracking-loss checks.");
        return 0;
    }
}
