using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)] private struct SwapImage { public int Type; public nint Next, Texture; }
    [StructLayout(LayoutKind.Sequential)] private struct WaitImage { public int Type; public nint Next; public long Timeout; }
    [StructLayout(LayoutKind.Sequential)] private struct SubImage { public nint Swapchain; public int X, Y, Width, Height; public uint ArrayIndex; }
    [StructLayout(LayoutKind.Sequential)] private struct Quad
    {
        public int Type;
        public nint Next;
        public ulong Flags;
        public nint Space;
        public int Eye;
        public SubImage Image;
        public Pose Pose;
        public float Width, Height;
    }

    [DllImport("openxr_loader.dll")] private static extern int xrEnumerateSwapchainImages(nint swapchain, uint capacity, out uint count, SwapImage* images);
    [DllImport("openxr_loader.dll")] private static extern int xrAcquireSwapchainImage(nint swapchain, FrameInfo* info, out uint index);
    [DllImport("openxr_loader.dll")] private static extern int xrWaitSwapchainImage(nint swapchain, WaitImage* info);
    [DllImport("openxr_loader.dll")] private static extern int xrReleaseSwapchainImage(nint swapchain, FrameInfo* info);

    private sealed class StereoPreview
    {
        private readonly TestPadCapture capture;
        private readonly GpuTestPadCapture gpuCapture;
        private readonly int width, height;
        private readonly nint instance, chain, context;
        private readonly bool rgba;
        private readonly SwapImage[] images;
        private int frames;
        private bool hasImage;
        private Pose? screen;
        public int HeldFrames { get; private set; }
        public bool HoldsImage { get; private set; }

        public void PlaceScreen(Pose head)
        {
            if (screen.HasValue) return;
            var orientation = new System.Numerics.Quaternion(head.Qx, head.Qy, head.Qz, head.Qw);
            var forward = System.Numerics.Vector3.Transform(-System.Numerics.Vector3.UnitZ, orientation);
            forward.Y = 0;
            if (!(forward.LengthSquared() > 0.01f)) return;
            forward = System.Numerics.Vector3.Normalize(forward);
            float yaw = MathF.Atan2(-forward.X, -forward.Z);
            screen = new Pose
            {
                Qy = MathF.Sin(yaw / 2), Qw = MathF.Cos(yaw / 2),
                X = head.X + forward.X * 2.5f, Y = head.Y, Z = head.Z + forward.Z * 2.5f
            };
        }
        public int Frames => frames;
        public int CaptureMisses { get; private set; }

        public StereoPreview(TestPadCapture capture, GpuTestPadCapture gpuCapture, nint instance, nint chain, nint context, long format)
        {
            this.capture = capture;
            this.gpuCapture = gpuCapture;
            width = gpuCapture?.ClientWidth ?? capture.Width;
            height = gpuCapture?.ClientHeight ?? capture.Height;
            this.instance = instance;
            this.chain = chain;
            this.context = context;
            rgba = format is 28 or 29;
            Check(xrEnumerateSwapchainImages(chain, 0, out uint count, null), "Swapchain image count", instance);
            if (count == 0 || count > 64) throw new InvalidOperationException($"Unexpected image count: {count}.");
            images = new SwapImage[count];
            for (int i = 0; i < images.Length; i++) images[i].Type = 1000027001;
            fixed (SwapImage* output = images)
                Check(xrEnumerateSwapchainImages(chain, count, out count, output), "Swapchain images", instance);
        }

        public bool Prepare(nint space, Quad* quads)
        {
            if (!screen.HasValue) return false;
            using var frame = gpuCapture?.NextFrame();
            HoldsImage = gpuCapture != null ? frame == null || !gpuCapture.CanCopy(frame) : !capture.Capture(rgba);
            if (HoldsImage)
            {
                CaptureMisses++;
                if (!hasImage) return false;
            }
            else
            {
                UploadImage(frame);
                hasImage = true;
            }

            int eyeWidth = width / 2;
            for (int eye = 0; eye < 2; eye++)
                quads[eye] = new Quad
                {
                    Type = 36, Space = space, Eye = eye + 1,
                    Image = new SubImage { Swapchain = chain, X = eye * eyeWidth, Width = eyeWidth, Height = height },
                    Pose = screen.Value,
                    Width = 2.0f, Height = 2.0f * height / width
                };
            return true;
        }

        private void UploadImage(Windows.Graphics.Capture.Direct3D11CaptureFrame frame)
        {
            FrameInfo acquire = new() { Type = 55 };
            Check(xrAcquireSwapchainImage(chain, &acquire, out uint index), "Acquire preview image", instance);
            WaitImage wait = new() { Type = 56, Timeout = long.MaxValue };
            Check(xrWaitSwapchainImage(chain, &wait), "Wait for preview image", instance);
            try
            {
                if (gpuCapture != null)
                {
                    if (!gpuCapture.CopyClient(frame, context, images[index].Texture))
                        throw new InvalidOperationException("The TestPad client resized during capture.");
                }
                else
                {
                    // ID3D11DeviceContext::UpdateSubresource.
                    var upload = (delegate* unmanaged<nint, nint, uint, nint, nint, uint, uint, void>)(*(nint**)context)[48];
                    upload(context, images[index].Texture, 0, 0, capture.Pixels, (uint)(width * 4), 0);
                }
            }
            finally
            {
                FrameInfo release = new() { Type = 57 };
                Check(xrReleaseSwapchainImage(chain, &release), "Release preview image", instance);
            }

        }

        public void MarkSubmitted()
        {
            if (HoldsImage) HeldFrames++;
            if (++frames == 1) Console.WriteLine("First TestPad stereo frame accepted by OpenXR.");
        }
    }
}




