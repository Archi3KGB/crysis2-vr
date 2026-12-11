internal static unsafe partial class Program
{
    private sealed class ScopeReticle : IDisposable
    {
        private const int Size = 257;
        private readonly nint chain;

        public ScopeReticle(nint instance, nint session, nint context)
        {
            chain = CreateTestSwapchain(instance, session, Size, Size, false, out _);
            try
            {
                Check(xrEnumerateSwapchainImages(chain, 0, out uint count, null), "Count scope reticle images", instance);
                if (count == 0 || count > 64) throw new InvalidOperationException("Invalid scope reticle image count.");
                var images = new SwapImage[count];
                for (int i = 0; i < images.Length; i++) images[i].Type = 1000027001;
                fixed (SwapImage* target = images)
                    Check(xrEnumerateSwapchainImages(chain, count, out count, target), "Find scope reticle images", instance);
                Upload(instance, context, images);
            }
            catch
            {
                xrDestroySwapchain(chain);
                throw;
            }
        }

        private void Upload(nint instance, nint context, SwapImage[] images)
        {
            var pixels = new uint[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    int a = Math.Abs(x - Size / 2), b = Math.Abs(y - Size / 2);
                    int narrow = Math.Min(a, b), wide = Math.Max(a, b);
                    float radius = MathF.Sqrt(a * a + b * b) / (Size / 2);
                    int shade = (int)(255 * Math.Clamp((radius - 0.88f) / 0.09f, 0f, 1f));
                    uint pixel = (uint)shade << 24;
                    if (wide <= 1 || (narrow <= 1 && wide is >= 6 and <= 38))
                        pixel = narrow == 0 ? 0xFFF2F2F2 : 0xE6000000;
                    pixels[y * Size + x] = pixel;
                }
            }
            FrameInfo acquire = new() { Type = 55 };
            Check(xrAcquireSwapchainImage(chain, &acquire, out uint index), "Acquire scope reticle image", instance);
            WaitImage wait = new() { Type = 56, Timeout = long.MaxValue };
            Check(xrWaitSwapchainImage(chain, &wait), "Wait for scope reticle image", instance);
            try
            {
                var update = (delegate* unmanaged<nint, nint, uint, nint, nint, uint, uint, void>)(*(nint**)context)[48];
                fixed (uint* data = pixels)
                    update(context, images[index].Texture, 0, 0, (nint)data, Size * sizeof(uint), 0);
            }
            finally
            {
                FrameInfo release = new() { Type = 57 };
                Check(xrReleaseSwapchainImage(chain, &release), "Release scope reticle image", instance);
            }
        }

        public void Prepare(nint space, Pose pose, float width, Quad* panel)
        {
            *panel = new Quad
            {
                Type = 36, Flags = 0x2 | 0x4, Space = space, Pose = pose,
                Width = width, Height = width,
                Image = new SubImage { Swapchain = chain, Width = Size, Height = Size }
            };
        }

        public void Dispose() => xrDestroySwapchain(chain);
    }
}
