using System.Numerics;

internal static unsafe partial class Program
{
    // All coordinates are in the socket's local frame. This is the shape *after*
    // the game applied arm IK and world contact, not the controller's origin.
    private readonly record struct DockShape(uint Item, long Tick, Vector3 Half, Vector3 Center, Quaternion Rotation)
    {
        public Vector3 Up => Vector3.Transform(Vector3.UnitY, Rotation);
        private Vector3 Cap => Center + Up * (0.78f * Half.Y);

        // Sweep the leading portion of the held mesh through a flared receiver.
        // Test the three axes of each box and all nine cross products. Project
        // time onto each separating axis so fast motion cannot skip the opening.
        public bool TouchesMouth(DockShape? previous)
        {
            if (Up.Y < 0.20f) return false;
            var from = Cap;
            if (previous is DockShape p && p.Item == Item && Tick >= p.Tick && Tick - p.Tick <= 70 &&
                p.Up.Y >= 0.20f && MathF.Abs(Quaternion.Dot(p.Rotation, Rotation)) > 0.94f)
                from = p.Cap;
            Vector3 receiver = new(0, -0.52f * Half.Y, 0);
            Vector3 opening = new(Half.X + 0.62f * Half.Z, Half.Y * 0.43f, Half.Z * 1.10f);
            Vector3 capHalf = new(Half.X, Half.Y * 0.22f, Half.Z);
            Vector3 x = Vector3.Transform(Vector3.UnitX, Rotation), y = Up, z = Vector3.Transform(Vector3.UnitZ, Rotation);
            Vector3 delta = from - receiver, motion = Cap - from;
            float enter = 0, exit = 1;
            bool Overlap(Vector3 axis)
            {
                if (axis.LengthSquared() < 1e-8f) return true;
                float radius = Vector3.Dot(opening, Vector3.Abs(axis)) +
                    capHalf.X * MathF.Abs(Vector3.Dot(x, axis)) + capHalf.Y * MathF.Abs(Vector3.Dot(y, axis)) +
                    capHalf.Z * MathF.Abs(Vector3.Dot(z, axis));
                float projected = Vector3.Dot(delta, axis), speed = Vector3.Dot(motion, axis);
                if (MathF.Abs(speed) < 1e-7f) return MathF.Abs(projected) <= radius;
                float a = (-radius - projected) / speed, b = (radius - projected) / speed;
                enter = MathF.Max(enter, MathF.Min(a, b));
                exit = MathF.Min(exit, MathF.Max(a, b));
                return enter <= exit;
            }
            if (!Overlap(x) || !Overlap(y) || !Overlap(z)) return false;
            for (int i = 0; i < 3; i++)
            {
                var axis = i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ;
                if (!Overlap(axis) || !Overlap(Vector3.Cross(axis, x)) ||
                    !Overlap(Vector3.Cross(axis, y)) || !Overlap(Vector3.Cross(axis, z))) return false;
            }
            return true;
        }

        // Confirm that both ends of the rendered centerline are inside the
        // receiving shape, including its depth stop. A palm alone cannot seat it.
        public bool AtStop()
        {
            if (Up.Y < 0.96f || Vector3.Transform(Vector3.UnitZ, Rotation).Z < 0.90f) return false;
            Vector3 error = Vector3.Abs(Center) + Vector3.Abs(Up - Vector3.UnitY) * Half.Y;
            return error.X <= Half.X && error.Y <= 0.25f * Half.Y && error.Z <= 0.5f * Half.Z;
        }
    }

    private struct ScarabGuide
    {
        private DockShape? previous;
        private Vector3 gripAtContact, localAtContact, axis;
        private Vector3 priorGrip, priorLocal;
        private float travel;
        private long began, lastPush;
        private uint pushItem;
        private bool withdrawn;
        public bool Attached { get; private set; }
        public bool Stop { get; private set; }
        public Pose? VisualGrip { get; private set; }

        public void Update(uint item, DockShape? sample, Vector3 socket, Quaternion rotation,
            Vector3 palm, Quaternion wrist, long now, bool returning = false, Vector3? palmOffset = null)
        {
            VisualGrip = null;
            if (sample is not DockShape shape || shape.Item != item || now - shape.Tick > 125)
            {
                this = default;
                return;
            }
            Vector3 raw = HoldMagazineInPalm(palm, wrist, palmOffset: palmOffset).Position;
            Vector3 local = Vector3.Transform(raw - socket, Quaternion.Conjugate(rotation));
            if (!Attached)
            {
                if (previous?.Tick == shape.Tick) return;
                var prior = previous;
                Vector3 lastGrip = priorGrip, lastLocal = priorLocal;
                previous = shape;
                priorGrip = palm;
                priorLocal = local;
                if (returning && !withdrawn)
                {
                    // Ignore the initial overlap while the held prop leaves.
                    // Require movement away, then a separate inward crossing.
                    withdrawn = shape.Center.Y < -.60f * shape.Half.Y ||
                        MathF.Abs(shape.Center.X) > shape.Half.X + shape.Half.Z ||
                        MathF.Abs(shape.Center.Z) > 1.6f * shape.Half.Z;
                    return;
                }
                // The leading face must be entering. A downward pass from the
                // shoulder can briefly cross both boxes in the wrong direction.
                if (prior is DockShape old)
                {
                    // The controller can advance one frame before the rendered magazine.
                    // Keep that inward edge briefly, but never through a reversal or switch.
                    float dy = local.Y - lastLocal.Y;
                    if (old.Item != item || dy < -0.0001f || shape.Center.Y < old.Center.Y - 0.0001f)
                    { lastPush = 0; return; }
                    if (dy > 0) { lastPush = now; pushItem = item; }
                    if (shape.Center.Y <= old.Center.Y || lastPush == 0 || pushItem != item ||
                        now < lastPush || now - lastPush > 45) return;
                }
                if (!shape.TouchesMouth(prior)) return;
                // Contact only captures the prop. The tracked hand drives the
                // remaining motion, independent of the glove's curl animation.
                // Retain the portion of a quick continuous push that already
                // crossed the opening between two game frames.
                float swept = 0;
                if (prior is DockShape before && shape.Tick - before.Tick <= 70 &&
                    before.Center.Y < -shape.Half.Y && shape.Center.Y > -shape.Half.Y)
                    swept = (shape.Center.Y + shape.Half.Y) / (shape.Center.Y - before.Center.Y);
                gripAtContact = Vector3.Lerp(palm, lastGrip, swept);
                localAtContact = Vector3.Lerp(local, lastLocal, swept);
                axis = Vector3.Transform(Vector3.UnitY, rotation);
                travel = Math.Clamp(-shape.Center.Y, 0.55f * shape.Half.Y, 1.55f * shape.Half.Y);
                began = now;
                Attached = true;
                Console.WriteLine($"VR inventory socket contact tick={now} item={item} center={shape.Center} orientation={shape.Up.Y:F2}");
            }
            Vector3 drag = local - localAtContact;
            float tracked = Vector3.Dot(palm - gripAtContact, axis);
            if (drag.Y < -shape.Half.Y * 0.62f || MathF.Abs(drag.X) > shape.Half.Z * 2.5f ||
                MathF.Abs(drag.Z) > shape.Half.Z * 2.75f || Vector3.Dot(axis, Vector3.Transform(Vector3.UnitY, rotation)) < 0.45f)
            {
                Console.WriteLine($"VR inventory socket disengaged tick={now} item={item} drag={drag}");
                this = default;
                return;
            }

            float t = Math.Clamp((now - began) / 72f, 0, 1);
            t = t * t * (3 - 2 * t);
            float pushed = Math.Clamp(MathF.Min(drag.Y, tracked * 1.5f) / (travel * 0.64f), 0, 1);
            Vector3 guided = socket - Vector3.Transform(Vector3.UnitY, rotation) * (travel * (1 - pushed));
            Quaternion targetWrist = Quaternion.Normalize(rotation * Quaternion.Conjugate(MagazineInGrip));
            Quaternion shown = Quaternion.Slerp(wrist, targetWrist, t);
            Vector3 hand = Vector3.Lerp(raw, guided, t) - HoldMagazineInPalm(Vector3.Zero, shown, palmOffset: palmOffset).Position;
            VisualGrip = new Pose { X = hand.X, Y = hand.Y, Z = hand.Z,
                Qx = shown.X, Qy = shown.Y, Qz = shown.Z, Qw = shown.W };
            Stop = t >= 1 && pushed >= 1 && shape.Tick >= began && shape.AtStop();
        }
    }
}
