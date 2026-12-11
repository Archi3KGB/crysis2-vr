using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private struct ScopeFadeState
    {
        public bool RequestScope { get; private set; }
        public float Cover { get; private set; }
        private long previous, requestedAt;
        private bool unavailable;

        public void Update(bool aim, bool scopeFrame, long now)
        {
            float elapsed = previous == 0 ? 0 : Math.Clamp(now - previous, 0, 50);
            previous = now;
            if (!aim) unavailable = false;
            if (RequestScope && !scopeFrame && now - requestedAt > 550)
            {
                RequestScope = false;
                unavailable = true;
            }
            bool desired = aim && !unavailable;
            if (desired != RequestScope)
            {
                Cover = Math.Min(1, Cover + elapsed / (desired ? 145f : 105f));
                if (Cover >= 1)
                {
                    RequestScope = desired;
                    requestedAt = now;
                }
            }
            else if (scopeFrame == RequestScope)
                Cover = Math.Max(0, Cover - elapsed / (scopeFrame ? 115f : 165f));
        }
    }

    private static bool ScopeEyeIsAligned(Pose head, Pose weapon, ScopeMount lens, bool alreadyAiming, out Vector2 center)
    {
        center = default;
        if (lens.Kind is not (1 or 2) || !TryPlaceScopeLens(head, weapon, lens, out Pose placement)) return false;
        var direction = new Vector3(placement.X - head.X, placement.Y - head.Y, placement.Z - head.Z);
        if (direction.LengthSquared() > (alreadyAiming ? 0.43f * 0.43f : 0.33f * 0.33f)) return false;
        var headRotation = new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw);
        var inHead = Vector3.Transform(Vector3.Normalize(direction), Quaternion.Conjugate(headRotation));
        if (-inHead.Z <= (alreadyAiming ? 0.88f : 0.94f)) return false;
        center = new Vector2(inHead.X, inHead.Y) * (-0.35f / inHead.Z);
        return true;
    }

    private sealed class ImmersiveScopeFade : IDisposable
    {
        private const int Size = 128;
        private readonly nint instance, session, context;
        private readonly Bitmap bitmap = new(Size, Size, PixelFormat.Format32bppArgb);
        private readonly int[] row = new int[Size];
        private VrQuadTexture mask;
        private int lastOpacity = -1;
        private bool lastScoped, aligned;
        private long lastAligned;
        private Vector2 maskCenter;
        private ScopeFadeState state;

        public ImmersiveScopeFade(nint instance, nint session, nint context) =>
            (this.instance, this.session, this.context) = (instance, session, context);

        public bool Update(bool held, Pose? view, Pose? aim, ScopeMount? optic, bool scopeFrame, long now)
        {
            if (held && view is Pose head && aim is Pose weapon && optic is ScopeMount lens)
            {
                aligned = ScopeEyeIsAligned(head, weapon, lens, aligned, out Vector2 center);
                if (aligned)
                {
                    lastAligned = now;
                    maskCenter = center;
                }
            }
            else if (!held || now - lastAligned > 85)
                aligned = false;
            bool previous = state.RequestScope;
            state.Update(held && aligned, scopeFrame, now);
            if (previous != state.RequestScope)
                Console.WriteLine(state.RequestScope ? "Scope fade switched to the magnified camera." :
                    "Scope fade switched back to the world camera.");
            return state.RequestScope;
        }

        public bool PrepareMask(nint head, bool scoped, Quad* target)
        {
            int opacity = (int)MathF.Round(state.Cover * 20);
            if (opacity <= 0) return false;
            mask ??= new VrQuadTexture(instance, session, context, Size, Size);
            if (opacity != lastOpacity || scoped != lastScoped)
            {
                DrawMask(opacity / 20f, scoped);
                mask.Upload(bitmap);
                lastOpacity = opacity;
                lastScoped = scoped;
            }
            *target = mask.Place(head, new Pose { Qw = 1, X = maskCenter.X, Y = maskCenter.Y, Z = -0.35f }, 1.75f, 1.75f);
            return true;
        }

        private void DrawMask(float cover, bool scoped)
        {
            var pixels = bitmap.LockBits(new Rectangle(0, 0, Size, Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                float center = scoped ? cover : Math.Clamp((cover - 0.66f) / 0.34f, 0, 1);
                for (int y = 0; y < Size; ++y)
                {
                    float dy = (y + 0.5f) * 2 / Size - 1;
                    for (int x = 0; x < Size; ++x)
                    {
                        float dx = (x + 0.5f) * 2 / Size - 1;
                        float distance = MathF.Sqrt(dx * dx + dy * dy);
                        float edge = Math.Clamp((distance - 0.07f) / 0.36f, 0, 1);
                        float alpha = Math.Clamp(center + (cover - center) * edge, 0, 1);
                        row[x] = (int)MathF.Round(alpha * 255) << 24;
                    }
                    Marshal.Copy(row, 0, pixels.Scan0 + y * pixels.Stride, Size);
                }
            }
            finally { bitmap.UnlockBits(pixels); }
        }

        public void Dispose()
        {
            mask?.Dispose();
            bitmap.Dispose();
        }
    }

    private static void VerifyScopeFade()
    {
        ScopeFadeState fade = default;
        fade.Update(true, false, 1000);
        fade.Update(true, false, 1050);
        if (fade.RequestScope || fade.Cover is <= 0 or >= 1)
            throw new InvalidOperationException("Scope changed before the fade covered the world.");
        fade.Update(true, false, 1100);
        fade.Update(true, false, 1150);
        fade.Update(true, false, 1200);
        if (!fade.RequestScope || fade.Cover != 1)
            throw new InvalidOperationException("Scope fade opened before the first magnified frame.");
        fade.Update(true, true, 1250);
        if (!fade.RequestScope || fade.Cover is <= 0 or >= 1)
            throw new InvalidOperationException("First magnified frame did not begin the reveal.");
        fade.Update(true, true, 1300);
        fade.Update(true, true, 1350);
        fade.Update(false, true, 1400);
        if (!fade.RequestScope || fade.Cover <= 0)
            throw new InvalidOperationException("Scope dropped before the exit fade.");
        fade.Update(false, true, 1450);
        fade.Update(false, true, 1500);
        if (fade.RequestScope || fade.Cover != 1)
            throw new InvalidOperationException("Scope waited past the exit fade.");
        fade.Update(false, false, 1550);
        if (fade.RequestScope || fade.Cover is <= 0 or >= 1)
            throw new InvalidOperationException("The world did not reveal after its first frame.");

        fade = default;
        for (long now = 2000; now <= 3000; now += 50) fade.Update(true, false, now);
        if (fade.RequestScope || fade.Cover != 0)
            throw new InvalidOperationException("Missing magnified frames left the view black.");
    }
}