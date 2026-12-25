using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;

internal static unsafe partial class Program
{
    private sealed class WeaponScopeLens : IDisposable
    {
        private readonly uint pixels;
        private uint xrFormat;
        private readonly nint instance, chain;
        private readonly SwapImage[] images;
        private readonly SceneSharpening filter;
        private long receivedAt;

        public WeaponScopeLens(nint instance, nint session, nint device, nint context, nint texture,
            bool cropped = false, bool immersive = false)
        {
            this.instance = instance;
            pixels = immersive ? 1024u : cropped ? 512u : 768u;
            Check(xrEnumerateSwapchainFormats(session, 0, out uint formatsCount, null), "Count scope formats", instance);
            if (formatsCount == 0 || formatsCount > 256) throw new InvalidOperationException("Invalid scope format count.");
            long* formats = stackalloc long[(int)formatsCount];
            Check(xrEnumerateSwapchainFormats(session, formatsCount, out formatsCount, formats), "Get scope formats", instance);
            var supported = new ReadOnlySpan<long>(formats, (int)formatsCount);
            long format = supported.Contains(29L) ? 29 : supported.Contains(28L) ? 28 : 0;
            if (format == 0) throw new InvalidOperationException("No RGBA format for the weapon lens.");
            SwapchainInfo info = new()
            {
                Type = 9, Usage = ImageUsage, Format = format, Samples = 1,
                Width = pixels, Height = pixels, Faces = 1, ArraySize = 1, Mips = 1
            };
            xrFormat=(uint)format;
            Check(xrCreateSwapchain(session, &info, out chain), "Create scope lens swapchain", instance);
            try
            {
                Check(xrEnumerateSwapchainImages(chain, 0, out uint count, null), "Count magnified scope images", instance);
                if (count == 0 || count > 64) throw new InvalidOperationException("Invalid magnified scope image count.");
                images = new SwapImage[count];
                for (int i = 0; i < images.Length; i++) images[i].Type = 1000027001;
                fixed (SwapImage* output = images)
                    Check(xrEnumerateSwapchainImages(chain, count, out count, output), "Get magnified scope images", instance);
                filter = new SceneSharpening(device, context, texture, pixels, pixels,
                    scopeLens: true, blackScopeBorder: immersive);
            }
            catch
            {
                mixer?.Forget(chain); xrDestroySwapchain(chain);
                throw;
            }
        }

        public void Capture(long now, Vector4 crop = default)
        {
            FrameInfo acquire = new() { Type = 55 };
            Check(xrAcquireSwapchainImage(chain, &acquire, out uint index), "Acquire magnified scope image", instance);
            WaitImage wait = new() { Type = 56, Timeout = long.MaxValue };
            Check(xrWaitSwapchainImage(chain, &wait), "Wait for magnified scope image", instance);
            try { filter.CopySharpened(images[index].Texture, crop); mixer?.Keep(chain,images[index].Texture,xrFormat); }
            finally
            {
                FrameInfo release = new() { Type = 57 };
                Check(xrReleaseSwapchainImage(chain, &release), "Release magnified scope image", instance);
            }
            receivedAt = now;
        }

        public bool Prepare(nint space, Pose head, Pose weapon, ScopeMount mount, long now, Quad* quad,
            float apertureTangent = 0)
        {
            if (receivedAt == 0 || now - receivedAt > 180 || !TryPlaceScopeLens(head, weapon, mount, out Pose placement)) return false;
            float diameter = apertureTangent > 0
                ? ImmersiveLensDiameter(head, placement, apertureTangent) : mount.Diameter;
            *quad = new Quad
            {
                Type = 36, Flags = 0x2 | 0x4, Space = space, Pose = placement,
                Width = diameter, Height = diameter,
                Image = new SubImage { Swapchain = chain, Width = (int)pixels, Height = (int)pixels }
            };
            return true;
        }

        public void Dispose()
        {
            filter.Dispose();
            mixer?.Forget(chain); xrDestroySwapchain(chain);
        }
    }

    private static float HalfViewScopeTangent(EyeView left, EyeView right) =>
        0.125f * (MathF.Tan(left.Right) - MathF.Tan(left.Left) +
                  MathF.Tan(right.Right) - MathF.Tan(right.Left));

    private static float ImmersiveLensDiameter(Pose head, Pose lens, float apertureTangent)
    {
        var rotation = new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw);
        var forward = Vector3.Transform(-Vector3.UnitZ, rotation);
        var eyeToLens = new Vector3(lens.X - head.X, lens.Y - head.Y, lens.Z - head.Z);
        return 2 * apertureTangent * MathF.Max(0.055f, Vector3.Dot(eyeToLens, forward));
    }

    private static bool TryGetScopeCrop(ProjectionView eye, Pose weapon, ScopeMount mount, out Vector4 crop)
    {
        crop = default;
        if (mount.Kind is not (1 or 2) || !TryPlaceScopeLens(eye.Pose, weapon, mount, out Pose placement))
            return false;

        var weaponRotation = Quaternion.Normalize(new Quaternion(weapon.Qx, weapon.Qy, weapon.Qz, weapon.Qw));
        var eyeRotation = Quaternion.Normalize(new Quaternion(eye.Pose.Qx, eye.Pose.Qy, eye.Pose.Qz, eye.Pose.Qw));
        var eyePosition = new Vector3(eye.Pose.X, eye.Pose.Y, eye.Pose.Z);
        var lensPosition = new Vector3(placement.X, placement.Y, placement.Z);
        // Aim down the optic while retaining the head camera's perspective at range.
        var target = lensPosition + Vector3.Transform(new Vector3(0, 0, -35), weaponRotation);
        var ray = Vector3.Transform(target - eyePosition, Quaternion.Conjugate(eyeRotation));
        if (!(ray.Z < -1f)) return false;

        float left = MathF.Tan(eye.Left), right = MathF.Tan(eye.Right);
        float top = MathF.Tan(eye.Up), bottom = MathF.Tan(eye.Down);
        float pxPerTangentX = eye.Image.Width / (right - left);
        float pxPerTangentY = eye.Image.Height / (top - bottom);
        float x = eye.Image.X + (ray.X / -ray.Z - left) * pxPerTangentX;
        float y = eye.Image.Y + (top - ray.Y / -ray.Z) * pxPerTangentY;
        float halfAngleTangent = mount.Kind == 1 ? 0.062f : 0.105f;
        float halfWidth = halfAngleTangent * pxPerTangentX;
        float halfHeight = halfAngleTangent * pxPerTangentY;
        // Keep interpolation inside the submitted eye rectangle and away from the other eye.
        if (!(x - halfWidth >= eye.Image.X + 1 && x + halfWidth < eye.Image.X + eye.Image.Width - 1 &&
              y - halfHeight >= eye.Image.Y + 1 && y + halfHeight < eye.Image.Y + eye.Image.Height - 1))
            return false;

        crop = new Vector4(x, y, halfWidth, halfHeight);
        return true;
    }

    private static Bitmap CreateHoloDot()
    {
        const int size = 33;
        const int center = size / 2;
        var dot = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        for (int y = 0; y < size; ++y)
        {
            for (int x = 0; x < size; ++x)
            {
                float radius = MathF.Sqrt((x - center) * (x - center) + (y - center) * (y - center));
                // A broad warm center survives downsampling to a few headset pixels.
                float hot = Math.Clamp((6f - radius) / 2.5f, 0f, 1f);
                float glow = Math.Clamp((16f - radius) / 9f, 0f, 1f);
                int alpha = (int)MathF.Round(255f * glow * glow);
                int green = 22 + (int)(226 * hot);
                int blue = 12 + (int)(202 * hot);
                dot.SetPixel(x, y, Color.FromArgb(alpha, 255, green, blue));
            }
        }
        return dot;
    }

    private static bool TryProjectHoloDot(Pose eye, Pose weapon, ScopeMount mount,
        out Pose placement, out float extent)
    {
        extent = 0;
        if (!TryPlaceScopeLens(eye, weapon, mount, out placement)) return false;
        var rotation = Quaternion.Normalize(new Quaternion(weapon.Qx, weapon.Qy, weapon.Qz, weapon.Qw));
        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, rotation);
        Vector3 right = Vector3.Transform(Vector3.UnitX, rotation);
        Vector3 up = Vector3.Transform(Vector3.UnitY, rotation);
        Vector3 glass = new(placement.X, placement.Y, placement.Z);
        Vector3 viewer = new(eye.X, eye.Y, eye.Z);
        Vector3 toGlass = glass - viewer;
        float depth = Vector3.Dot(toGlass, forward);

        // Intersect this eye's line to the shared game prediction with the glass.
        // Project the relative vector with the latest pose, including weapon roll.
        Vector3 target = mount.ReflexTarget;
        if (mount.Kind != 3 || !float.IsFinite(target.LengthSquared()) ||
            target.Z is not (< 0f and >= -3010f)) return false;
        Vector3 sightRay = toGlass + Vector3.Transform(target, rotation);
        Vector3 dot = viewer + sightRay * (depth / (depth - target.Z));
        Vector3 offset = dot - glass;
        extent = depth * 0.0096f;

        // Clip the center, not the outer transparent glow. Ratios from the EoTech model's clear window, with an inset for its bevel.
        if (MathF.Abs(Vector3.Dot(offset, right)) > mount.Diameter * 0.38f ||
            MathF.Abs(Vector3.Dot(offset, up)) > mount.Diameter * 0.25f)
            return false;

        // The engine narrows both eye frusta on zoom. OpenXR quad layers remain unzoomed.
        // Clip against the real sight window first, then project the ray through the rendered lens.
        if(mount.ViewScale is >=0.1f and <1f){
            var q = new Quaternion(eye.Qx,eye.Qy,eye.Qz,eye.Qw);
            if(q.LengthSquared() is not (>=0.9f and <=1.1f))return false;
            var axis=Vector3.Transform(-Vector3.UnitZ,Quaternion.Normalize(q));
            var ray=dot-viewer;
            var axial=axis*Vector3.Dot(axis,ray);
            dot=viewer+axial+(ray-axial)/mount.ViewScale;
        }
        placement.X = dot.X;
        placement.Y = dot.Y;
        placement.Z = dot.Z;
        return true;
    }

    private static bool TryPlaceScopeLens(Pose head, Pose weapon, ScopeMount mount, out Pose placement)
    {
        placement = weapon;
        var rotation = new Quaternion(weapon.Qx, weapon.Qy, weapon.Qz, weapon.Qw);
        if (rotation.LengthSquared() is not (>= 0.9f and <= 1.1f)) return false;
        rotation = Quaternion.Normalize(rotation);
        var center = new Vector3(weapon.X, weapon.Y, weapon.Z) +
            Vector3.Transform(mount.Offset, rotation);
        var toGlass = center - new Vector3(head.X, head.Y, head.Z);
        float distance = toGlass.Length();
        var forward = Vector3.Transform(-Vector3.UnitZ, rotation);
        if (distance is not (>= 0.055f and <= 0.75f) || Vector3.Dot(toGlass, forward) < 0.90f * distance)
            return false;
        placement.X = center.X;
        placement.Y = center.Y;
        placement.Z = center.Z;
        return true;
    }
}

