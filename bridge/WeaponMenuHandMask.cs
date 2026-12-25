using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private sealed partial class UpgradesOverlay
    {
        private Bitmap weaponArt, maskWork;
        private readonly VrQuadTexture[] maskedMenu = new VrQuadTexture[2];

        private int PrepareHandDepth(nint space, Quad* layers, RenderedMenuHand hand, ProjectionView* eyes)
        {
            using var leftMask = MakeHandMask(hand, eyes[0].Pose, Sections);
            using var rightMask = MakeHandMask(hand, eyes[1].Pose, Sections);
            if (leftMask == null && rightMask == null) return 0;

            int count = 0;
            for (int i = 0; i < 2; i++)
            {
                Region mask = i == 0 ? leftMask : rightMask;
                VrQuadTexture texture = menuTexture;
                if (!nativePimax && mask != null)
                {
                    texture = maskedMenu[i] ??= new VrQuadTexture(instance, session, context, Width, Height);
                    maskWork ??= new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
                    PaintMaskedArt(weaponArt, maskWork, mask);
                    texture.UploadFormattedBitmap(maskWork);
                }
                for(int card=0;card<sectionCount;card++)
                {
                    layers[count] = nativePimax ? PlaceTile(space,card,i,mask) : PlaceSection(space, sections[card], texture);
                    layers[count++].Eye = i + 1;
                }
                if (pointer is not MenuHit hit) continue;
                Vector2 pixel = hit.MenuPoint * new Vector2(Width, Height);
                if (mask?.IsVisible(pixel.X, pixel.Y) == true) continue;
                layers[count] = PlaceCursor(space, hit);
                layers[count++].Eye = i + 1;
            }
            return count;
        }

        private static void PaintMaskedArt(Bitmap art, Bitmap destination, Region mask)
        {
            using var graphics = Graphics.FromImage(destination);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImageUnscaled(art, 0, 0);
            if (mask == null) return;
            graphics.SetClip(mask, CombineMode.Replace);
            graphics.FillRectangle(Brushes.Transparent, 0, 0, Width, Height);
        }

        private static Region MakeHandMask(RenderedMenuHand hand, Pose eye, ReadOnlySpan<MenuSection> sections)
        {
            Region mask = null;
            foreach (var section in sections)
            {
                using var path = ProjectHandMask(hand, eye, section);
                if (path.PointCount == 0) continue;
                using var patch = new Region(path);
                patch.Intersect(section.Bounds);
                if (mask == null) mask = patch.Clone();
                else mask.Union(patch);
            }
            return mask;
        }

        private static GraphicsPath ProjectHandMask(RenderedMenuHand hand, Pose eye, MenuSection section)
        {
            var mask = new GraphicsPath(FillMode.Winding);
            Pose panel = section.Pose;
            var center = new Vector3(panel.X, panel.Y, panel.Z);
            var inverse = Quaternion.Conjugate(new Quaternion(panel.Qx, panel.Qy, panel.Qz, panel.Qw));
            Vector3 view = Vector3.Transform(new Vector3(eye.X, eye.Y, eye.Z) - center, inverse);
            if (!(view.Z > 0.04f)) return mask;
            Span<Vector3> joints = stackalloc Vector3[RenderedMenuHand.JointCount];
            for (int i = 0; i < joints.Length; ++i)
                joints[i] = Vector3.Transform(hand.Joints[i] - center, inverse);

            Vector3 wrist = joints[0];
            Vector3 palm = (joints[5] + joints[17]) * 0.5f;
            Vector3 elbow = Vector3.Transform(hand.Elbow - center, inverse);
            AddHandCapsule(mask, section, view, elbow, wrist, 0.038f * hand.Scale, 0.023f * hand.Scale);
            AddHandCapsule(mask, section, view, wrist, palm, 0.023f * hand.Scale, 0.025f * hand.Scale);
            for (int digit = 0; digit < 5; ++digit)
            {
                int start = 1 + digit * 4;
                AddHandCapsule(mask, section, view, digit == 0 ? wrist : palm, joints[start],
                    0.017f * hand.Scale, 0.014f * hand.Scale);
                float radius = (digit == 0 ? 0.012f : digit == 4 ? 0.009f : 0.0105f) * hand.Scale;
                for (int segment = 0; segment < 3; ++segment)
                    AddHandCapsule(mask, section, view, joints[start + segment], joints[start + segment + 1],
                        radius * (1 - 0.10f * segment), radius * (0.90f - 0.10f * segment));
            }
            return mask;
        }

        private static void AddHandCapsule(GraphicsPath mask, MenuSection section, Vector3 eye,
            Vector3 a, Vector3 b, float radiusA, float radiusB)
        {
            const float front = 0.001f;
            if (a.Z < front && b.Z < front) return;
            if (a.Z < front) a = Vector3.Lerp(a, b, (front - a.Z) / (b.Z - a.Z));
            if (b.Z < front) b = Vector3.Lerp(b, a, (front - b.Z) / (a.Z - b.Z));
            if (eye.Z - MathF.Max(a.Z, b.Z) < 0.025f) return;
            float pixelsPerMeter = section.Pixels / section.Width;

            Vector2 Project(Vector3 p, ref float radius)
            {
                float magnification = eye.Z / (eye.Z - p.Z);
                Vector3 hit = eye + (p - eye) * magnification;
                radius *= pixelsPerMeter * magnification;
                return new Vector2(section.Start + section.Pixels * (0.5f + hit.X / section.Width),
                    section.Top + section.Rows * (0.5f - hit.Y / section.Height));
            }

            Vector2 start = Project(a, ref radiusA), end = Project(b, ref radiusB);
            if (MathF.Max(start.X + radiusA, end.X + radiusB) < section.Start ||
                MathF.Min(start.X - radiusA, end.X - radiusB) > section.Start + section.Pixels ||
                MathF.Max(start.Y + radiusA, end.Y + radiusB) < section.Top ||
                MathF.Min(start.Y - radiusA, end.Y - radiusB) > section.Top + section.Rows) return;
            Vector2 line = end - start;
            if (line.LengthSquared() > 0.01f)
            {
                Vector2 side = Vector2.Normalize(new Vector2(-line.Y, line.X));
                static PointF ToPoint(Vector2 p) => new(p.X, p.Y);
                mask.AddPolygon(new[] { ToPoint(start + side * radiusA), ToPoint(start - side * radiusA),
                    ToPoint(end - side * radiusB), ToPoint(end + side * radiusB) });
            }
            mask.AddEllipse(start.X - radiusA, start.Y - radiusA, 2 * radiusA, 2 * radiusA);
            mask.AddEllipse(end.X - radiusB, end.Y - radiusB, 2 * radiusB, 2 * radiusB);
        }

        private static void CheckWeaponHandDepth()
        {
            var section = new MenuSection(new Pose { Qw = 1 }, 0, Width, 0.6f, 0.375f);
            var a = new Vector3(0, 0, 0.10f);
            var b = new Vector3(0, 0.025f, 0.10f);
            var firstEye = new Vector3(-0.032f, 0, 0.40f);
            var secondEye = new Vector3(0.032f, 0, 0.40f);
            using var first = new GraphicsPath(FillMode.Winding);
            using var second = new GraphicsPath(FillMode.Winding);
            AddHandCapsule(first, section, firstEye, a, b, 0.006f, 0.006f);
            AddHandCapsule(second, section, secondEye, a, b, 0.006f, 0.006f);
            if (first.PointCount == 0 || second.PointCount == 0 ||
                first.GetBounds().Left - second.GetBounds().Left < 48 ||
                !first.IsVisible(first.GetBounds().Left + first.GetBounds().Width / 2, Height * 0.46f))
                throw new InvalidOperationException("The hand mask did not cover points in front of the menu for each eye.");
            first.Reset();
            AddHandCapsule(first, section, firstEye, a - 0.20f * Vector3.UnitZ, b - 0.20f * Vector3.UnitZ, 0.006f, 0.006f);
            if (first.PointCount != 0)
                throw new InvalidOperationException("A hand behind Weapon Setup masked part of the menu.");
        }

        public static bool DrawWeaponMenuProof(Bitmap scene, UpgradeSnapshot state, Pose head, Pose weapon,
            EyeView leftEye, EyeView rightEye, RenderedMenuHand renderedHand, VrLanguage language,
            nint device, nint context, WeaponMenuSceneDepth sceneDepth, WeaponMenuMounts? mounts)
        {
            Span<MenuSection> sections = stackalloc MenuSection[5];
            int count = PlaceWeaponSections(head, weapon, mounts, state, sections);
            if (count == 0) return false;
            sections = sections[..count];
            var leftRotation = new Quaternion(leftEye.Pose.Qx, leftEye.Pose.Qy, leftEye.Pose.Qz, leftEye.Pose.Qw);
            var leftPosition = new Vector3(leftEye.Pose.X, leftEye.Pose.Y, leftEye.Pose.Z);
            RenderedMenuHand hand = renderedHand.InTrackingSpace(leftPosition, leftRotation);
            using var art = DrawMenu(state, NoTarget, NoTarget, language);
            using var masked = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            MenuDepthPair? lenses = sceneDepth.Eyes;
            using var painter = lenses.HasValue ? new WeaponMenuDepthPainter(device, context) : null;
            painter?.UploadArt(art);
            var scenePixels = scene.LockBits(new Rectangle(0, 0, scene.Width, scene.Height),
                ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                for (int eye = 0; eye < 2; ++eye)
                {
                    EyeView view = eye == 0 ? leftEye : rightEye;
                    if (lenses is MenuDepthPair depth)
                    {
                        nint pixels = painter.Draw(sceneDepth.View, view.Pose, eye == 0 ? depth.Left : depth.Right,
                            eye, sections, null);
                        ReadMenuDepthProof(device, context, pixels, masked);
                    }
                    else
                    {
                        using var mask = MakeHandMask(hand, view.Pose, sections);
                        PaintMaskedArt(art, masked, mask);
                    }
                    var texture = masked.LockBits(new Rectangle(0, 0, Width, Height),
                        ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        foreach (var section in sections)
                            DrawMenuSectionProof(scenePixels, texture, scene.Width / 2, scene.Height,
                                (1 - eye) * scene.Width / 2, view, section);
                    }
                    finally { masked.UnlockBits(texture); }
                }
            }
            finally { scene.UnlockBits(scenePixels); }
            return true;
        }

        private static void ReadMenuDepthProof(nint device, nint context, nint pixels, Bitmap bitmap)
        {
            SharedTextureDesc desc = new()
            {
                Width = Width, Height = Height, Mips = 1, ArraySize = 1, Format = 28,
                Samples = 1, Usage = 3, CpuAccess = 0x20000
            };
            var create = (delegate* unmanaged<nint, SharedTextureDesc*, nint, out nint, int>)(*(nint**)device)[5];
            Marshal.ThrowExceptionForHR(create(device, &desc, 0, out nint staging));
            try
            {
                var methods = *(nint**)context;
                var copy = (delegate* unmanaged<nint, nint, nint, void>)methods[47];
                var map = (delegate* unmanaged<nint, nint, uint, uint, uint, SharedMappedTexture*, int>)methods[14];
                var unmap = (delegate* unmanaged<nint, nint, uint, void>)methods[15];
                SharedMappedTexture mapped;
                copy(context, staging, pixels);
                Marshal.ThrowExceptionForHR(map(context, staging, 0, 1, 0, &mapped));
                try
                {
                    using var image = new Bitmap(Width, Height, (int)mapped.RowPitch, PixelFormat.Format32bppArgb, mapped.Data);
                    using var graphics = Graphics.FromImage(bitmap);
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.DrawImageUnscaled(image, 0, 0);
                }
                finally { unmap(context, staging, 0); }
            }
            finally { Marshal.Release(staging); }
        }

        private static void DrawMenuSectionProof(BitmapData scene, BitmapData texture, int eyeWidth, int height,
            int startX, EyeView eye, MenuSection section)
        {
            Pose panel = section.Pose;
            Quaternion inverse = Quaternion.Conjugate(new Quaternion(panel.Qx, panel.Qy, panel.Qz, panel.Qw));
            Quaternion rotateRay = inverse * new Quaternion(eye.Pose.Qx, eye.Pose.Qy, eye.Pose.Qz, eye.Pose.Qw);
            Vector3 origin = Vector3.Transform(new Vector3(eye.Pose.X - panel.X, eye.Pose.Y - panel.Y, eye.Pose.Z - panel.Z), inverse);
            // The game texture contains the symmetric render envelope before OpenXR crops it.
            float horizontal = MathF.Max(-MathF.Tan(eye.Left), MathF.Tan(eye.Right));
            float vertical = MathF.Max(MathF.Tan(eye.Up), -MathF.Tan(eye.Down));
            Vector3 step = Vector3.Transform(new Vector3(2 * horizontal / eyeWidth, 0, 0), rotateRay);
            for (int y = 0; y < height; y++)
            {
                float v = vertical * (1 - 2 * (y + 0.5f) / height);
                Vector3 ray = Vector3.Transform(new Vector3(-horizontal, v, -1), rotateRay) + step * 0.5f;
                uint* row = (uint*)((byte*)scene.Scan0 + y * scene.Stride) + startX;
                for (int x = 0; x < eyeWidth; x++, ray += step)
                {
                    if (!(ray.Z < -0.001f)) continue;
                    float depth = -origin.Z / ray.Z;
                    if (!(depth > 0)) continue;
                    Vector3 hit = origin + ray * depth;
                    float u = 0.5f + hit.X / section.Width;
                    float t = 0.5f - hit.Y / section.Height;
                    if (!(u is >= 0 and < 1 && t is >= 0 and < 1)) continue;
                    int texX = section.Start + (int)(u * section.Pixels);
                    int texY = section.Top + (int)(t * section.Rows);
                    uint foreground = ((uint*)((byte*)texture.Scan0 + texY * texture.Stride))[texX];
                    int opacity = (int)(foreground >> 24);
                    if (opacity == 0) continue;
                    uint background = row[x];
                    uint blended = 0xff000000;
                    for (int shift = 0; shift < 24; shift += 8)
                    {
                        int channel = ((int)((foreground >> shift) & 255) * opacity +
                            (int)((background >> shift) & 255) * (255 - opacity) + 127) / 255;
                        blended |= (uint)channel << shift;
                    }
                    row[x] = blended;
                }
            }
        }

        private void DisposeHandDepth()
        {
            menuDepthPainter?.Dispose();
            foreach (var texture in maskedMenu) texture?.Dispose();
            weaponArt?.Dispose();
            maskWork?.Dispose();
        }
    }
}
