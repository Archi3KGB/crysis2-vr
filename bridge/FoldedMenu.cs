using System.Drawing;
using System.Numerics;

internal static unsafe partial class Program
{
    private readonly record struct MenuPlane(Pose Pose, int First, int Pixels, float Width, float Height)
    {
        public Pose Point(Vector2 local, float depth)
        {
            var rotation = new Quaternion(Pose.Qx, Pose.Qy, Pose.Qz, Pose.Qw);
            var offset = Vector3.Transform(new Vector3((local.X - 0.5f) * Width,
                (0.5f - local.Y) * Height, depth), rotation);
            return Pose with { X = Pose.X + offset.X, Y = Pose.Y + offset.Y, Z = Pose.Z + offset.Z };
        }

        public Quad Place(nint space, VrQuadTexture texture)
        {
            Quad quad = texture.Place(space, Pose, Width, Height);
            quad.Image.X = First;
            quad.Image.Width = Pixels;
            return quad;
        }

        public bool PlaceGlow(nint space, VrQuadTexture texture, RectangleF glow, out Quad quad)
        {
            quad = default;
            float left = MathF.Max(First, glow.Left), right = MathF.Min(First + Pixels, glow.Right);
            if (right - left < 1) return false;
            var center = new Vector2(((left + right) * 0.5f - First) / Pixels,
                (glow.Top + glow.Height * 0.5f) / VrMenuSurface.Height);
            quad = texture.Place(space, Point(center, 0.002f),
                Width * (right - left) / Pixels, Height * glow.Height / VrMenuSurface.Height);
            int start = Math.Clamp((int)((left - glow.Left) * VrMenuSurface.GlowWidth / glow.Width),
                0, VrMenuSurface.GlowWidth - 1);
            int end = Math.Clamp((int)MathF.Ceiling((right - glow.Left) * VrMenuSurface.GlowWidth / glow.Width),
                start + 1, VrMenuSurface.GlowWidth);
            quad.Image.X = start;
            quad.Image.Width = end - start;
            return true;
        }
    }

    private readonly record struct FoldedMenu(MenuPlane Left, MenuPlane Right)
    {
        public bool Single => Right.Pixels == 0;

        public static FoldedMenu Create(Pose anchor, int fold, float width, float height, long elapsed, bool flat = false, bool single = false)
        {
            float remaining = 1 - Math.Clamp(elapsed / 250f, 0, 1);
            float ease = remaining * remaining * remaining;
            float meters = width * (1 - 0.07f * ease) / VrMenuSurface.Width;
            var orientation = new Quaternion(anchor.Qx, anchor.Qy, anchor.Qz, anchor.Qw);
            Vector3 seam = new Vector3(anchor.X, anchor.Y, anchor.Z) + Vector3.Transform(
                new Vector3((fold - VrMenuSurface.Width * 0.5f) * meters, 0, -0.065f * ease), orientation);
            float planeHeight = height * (1 - 0.07f * ease);
            if (single)
                return new(Bend(seam, orientation, 0, VrMenuSurface.Width, 0, fold, meters, planeHeight), default);
            return new(Bend(seam, orientation, 0, fold, flat ? 0 : -2, fold, meters, planeHeight),
                Bend(seam, orientation, fold, VrMenuSurface.Width - fold, flat ? 0 : -8 - 6 * ease, fold, meters, planeHeight));
        }

        private static MenuPlane Bend(Vector3 seam, Quaternion orientation, int start, int pixels,
            float degrees, int fold, float meters, float height)
        {
            Quaternion rotation = Quaternion.Normalize(orientation *
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180));
            Vector3 center = seam + Vector3.Transform(new Vector3((start + pixels * 0.5f - fold) * meters, 0, 0),
                rotation);
            return new(new Pose { X = center.X, Y = center.Y, Z = center.Z, Qx = rotation.X,
                Qy = rotation.Y, Qz = rotation.Z, Qw = rotation.W }, start, pixels, meters * pixels, height);
        }

        public (Vector2 Point, Pose Cursor)? Hit(Pose ray)
        {
            var left = PointAtPanel(Left.Pose, ray, Left.Width, Left.Height, out float leftDistance);
            if (Single) return left is Vector2 point ? Hit(Left, point) : null;
            var right = PointAtPanel(Right.Pose, ray, Right.Width, Right.Height, out float rightDistance);
            if (right is Vector2 r && rightDistance < leftDistance) return Hit(Right, r);
            return left is Vector2 l ? Hit(Left, l) : null;
        }

        private static (Vector2 Point, Pose Cursor) Hit(MenuPlane pane, Vector2 local) =>
            (new((pane.First + local.X * pane.Pixels) / VrMenuSurface.Width, local.Y), pane.Point(local, 0.006f));

        public Pose AimAt(Vector2 logical)
        {
            float x = logical.X * VrMenuSurface.Width;
            var pane = Single || x < Right.First ? Left : Right;
            return pane.Point(new((x - pane.First) / pane.Pixels, logical.Y), 0.65f);
        }
    }
}
