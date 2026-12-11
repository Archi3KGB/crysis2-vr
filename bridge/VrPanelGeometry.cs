using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;

internal static unsafe partial class Program
{
    private static bool PlaceLevelPanel(Pose head, float distance, float heightOffset, out Pose panel, out Vector3 right)
    {
        panel = default;
        right = default;
        var rotation = new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw);
        float length = rotation.LengthSquared();
        if (!float.IsFinite(length) || length < 0.5f) return false;
        right = Vector3.Transform(Vector3.UnitX, Quaternion.Normalize(rotation));
        right.Y = 0;
        if (right.LengthSquared() < 0.01f) return false;
        right = Vector3.Normalize(right);
        var forward = Vector3.Cross(Vector3.UnitY, right);
        var level = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-right.Z, right.X));
        var center = new Vector3(head.X, head.Y + heightOffset, head.Z) + distance * forward;
        if (!float.IsFinite(center.LengthSquared())) return false;
        panel = new Pose { Qy = level.Y, Qw = level.W, X = center.X, Y = center.Y, Z = center.Z };
        return true;
    }

    private static Vector2? PointAtPanel(Pose panel, Pose aim, float width, float height, out float distance)
    {
        distance = float.PositiveInfinity;
        var rotation = new Quaternion(aim.Qx, aim.Qy, aim.Qz, aim.Qw);
        if (!(rotation.LengthSquared() >= 0.5f) || !float.IsFinite(rotation.LengthSquared())) return null;
        var inverse = Quaternion.Conjugate(new Quaternion(panel.Qx, panel.Qy, panel.Qz, panel.Qw));
        var start = Vector3.Transform(new Vector3(aim.X - panel.X, aim.Y - panel.Y, aim.Z - panel.Z), inverse);
        var direction = Vector3.Transform(Vector3.Transform(-Vector3.UnitZ, Quaternion.Normalize(rotation)), inverse);
        if (!(direction.Z < -0.001f)) return null;
        float depth = -start.Z / direction.Z;
        if (!(depth > 0)) return null;
        var hit = start + depth * direction;
        var screen = new Vector2(0.5f + hit.X / width, 0.5f - hit.Y / height);
        if (!(screen.X >= 0 && screen.X <= 1 && screen.Y >= 0 && screen.Y <= 1)) return null;
        distance = depth;
        return screen;
    }
    private struct MenuTriggerLatch
    {
        private bool armed;

        public bool TryPress(bool active, bool pressed)
        {
            if (!active) { armed = false; return false; }
            if (!pressed) { armed = true; return false; }
            bool confirmed = armed;
            armed = false;
            return confirmed;
        }
    }

    private static Bitmap DrawVrPointer()
    {
        var image = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var outer = new Pen(Color.FromArgb(235, 5, 13, 14), 9);
        using var inner = new Pen(Color.FromArgb(248, 225, 255, 243), 4);
        graphics.DrawEllipse(outer, 13, 13, 38, 38);
        graphics.DrawEllipse(inner, 13, 13, 38, 38);
        graphics.FillEllipse(Brushes.White, 29, 29, 6, 6);
        return image;
    }
}
