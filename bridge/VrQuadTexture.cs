using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private sealed class VrQuadTexture : IDisposable
    {
        private uint xrFormat;
        private readonly nint instance, context, chain;
        private readonly SwapImage[] images;
        private readonly byte[] pixels;
        private readonly int width, height;
        private readonly bool rgba;
        public bool UsesRgba => rgba;

        public VrQuadTexture(nint instance, nint session, nint context, int width, int height)
        {
            this.instance = instance;
            this.context = context;
            this.width = width;
            this.height = height;
            pixels = new byte[width * height * 4];
            chain = CreateTestSwapchain(instance, session, (uint)width, (uint)height, false, out long format);
            xrFormat=(uint)format;
            rgba = format is 28 or 29;
            try
            {
                Check(xrEnumerateSwapchainImages(chain, 0, out uint count, null), "Count VR layer images", instance);
                if (count is 0 or > 64) throw new InvalidOperationException("Invalid VR layer image count.");
                images = new SwapImage[count];
                for (int i = 0; i < images.Length; ++i) images[i].Type = 1000027001;
                fixed (SwapImage* target = images)
                    Check(xrEnumerateSwapchainImages(chain, count, out count, target), "Find VR layer images", instance);
            }
            catch
            {
                xrDestroySwapchain(chain);
                throw;
            }
        }

        public void Upload(Bitmap image, int opacity = 100)
        {
            var bits = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; ++y)
                    Marshal.Copy(bits.Scan0 + y * bits.Stride, pixels, y * width * 4, width * 4);
            }
            finally { image.UnlockBits(bits); }
            if (opacity < 100)
                for (int i = 3; i < pixels.Length; i += 4)
                    pixels[i] = (byte)((pixels[i] * opacity + 50) / 100);
            if (rgba)
                for (int i = 0; i < pixels.Length; i += 4)
                    (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);

            SubmitPixels();
        }
        public void SubmitPixels()
        {
            fixed (byte* data = pixels)
                UploadPixels((nint)data, (uint)(width * 4));
        }

        // The menu's eye-specific cutouts reuse the pixel layout already uploaded to its base layer.
        public Bitmap CopyUploadBitmap()
        {
            var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var bits = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; ++y)
                    Marshal.Copy(pixels, y * width * 4, bits.Scan0 + y * bits.Stride, width * 4);
            }
            finally { image.UnlockBits(bits); }
            return image;
        }

        public void UploadFormattedBitmap(Bitmap image)
        {
            var bits = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { UploadPixels(bits.Scan0, (uint)bits.Stride); }
            finally { image.UnlockBits(bits); }
        }

        public void UploadCrop(nint source, Rectangle r)
        {
            if(r.Width!=width || r.Height!=height || r.Left<0 || r.Top<0) throw new ArgumentException("Invalid card bounds");
            FrameInfo acquire = new() { Type=55 };
            Check(xrAcquireSwapchainImage(chain,&acquire,out uint index),"Acquire menu card",instance);
            WaitImage wait = new() { Type=56,Timeout=long.MaxValue };
            Check(xrWaitSwapchainImage(chain,&wait),"Wait menu card",instance);
            try {
                int* box=stackalloc int[6]{r.Left,r.Top,0,r.Right,r.Bottom,1};
                var copy=(delegate* unmanaged<nint,nint,uint,uint,uint,uint,nint,uint,int*,void>)(*(nint**)context)[46];
                copy(context,images[index].Texture,0,0,0,0,source,0,box);
                mixer?.Keep(chain,images[index].Texture,xrFormat);
            }finally{
                FrameInfo release=new(){Type=57};
                Check(xrReleaseSwapchainImage(chain,&release),"Release menu card",instance);
            }
        }

        public void CopyFromGpu(nint source)
        {
            FrameInfo acquire = new() { Type = 55 };
            Check(xrAcquireSwapchainImage(chain, &acquire, out uint index), "Acquire VR layer image", instance);
            WaitImage wait = new() { Type = 56, Timeout = long.MaxValue };
            Check(xrWaitSwapchainImage(chain, &wait), "Wait for VR layer image", instance);
            try
            {
                var copy = (delegate* unmanaged<nint, nint, nint, void>)(*(nint**)context)[47];
                copy(context, images[index].Texture, source);
                mixer?.Keep(chain,images[index].Texture,xrFormat);
            }
            finally
            {
                FrameInfo release = new() { Type = 57 };
                Check(xrReleaseSwapchainImage(chain, &release), "Release VR layer image", instance);
            }
        }

        private void UploadPixels(nint data, uint pitch)
        {
            FrameInfo acquire = new() { Type = 55 };
            Check(xrAcquireSwapchainImage(chain, &acquire, out uint index), "Acquire VR layer image", instance);
            WaitImage wait = new() { Type = 56, Timeout = long.MaxValue };
            Check(xrWaitSwapchainImage(chain, &wait), "Wait for VR layer image", instance);
            try
            {
                var update = (delegate* unmanaged<nint, nint, uint, nint, nint, uint, uint, void>)(*(nint**)context)[48];
                update(context, images[index].Texture, 0, 0, data, pitch, 0);
                mixer?.Keep(chain,images[index].Texture,xrFormat);
                if (probeFlush) ((delegate* unmanaged<nint,void>)(*(nint**)context)[111])(context);
                if(nativePimax)TraceTransfer(chain,index,"UpdateSubresource",probeFlush);
            }
            finally
            {
                FrameInfo release = new() { Type = 57 };
                Check(xrReleaseSwapchainImage(chain, &release), "Release VR layer image", instance);
            }
        }

        public Quad Place(nint space, Pose pose, float widthMeters, float heightMeters) => new()
        {
            Type = 36, Flags = 0x2 | 0x4, Space = space, Eye = 0, Pose = pose,
            Width = widthMeters, Height = heightMeters,
            Image = new SubImage { Swapchain = chain, Width = width, Height = height }
        };

        public void Dispose() { mixer?.Forget(chain); transfers.Remove(chain); xrDestroySwapchain(chain); }
    }
}
