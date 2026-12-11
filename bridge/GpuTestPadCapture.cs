using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

internal sealed unsafe class GpuTestPadCapture : IDisposable
{
    private static readonly Guid CaptureInteropId = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid CaptureItemId = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid DxgiDeviceId = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid SurfaceAccessId = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
    private static readonly Guid TextureId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, uint length, out nint handle);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint handle);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint name, in Guid type, out nint factory);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device, out nint result);

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public uint Left, Top, Front, Right, Bottom, Back; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out Rect rect, uint size);

    private readonly nint window;
    private readonly Direct3D11CaptureFramePool pool;
    private readonly GraphicsCaptureSession session;
    public readonly int Width, Height, ClientWidth, ClientHeight;

    public GpuTestPadCapture(nint device)
    {
        if (!GraphicsCaptureSession.IsSupported())
            throw new InvalidOperationException("Windows Graphics Capture is unavailable.");
        window = TestPadCapture.GetGameWindow();
        var item = CreateItem(window);
        if (!GetClientRect(window, out Rect client) || client.Right < 2 || (client.Right & 1) != 0 || client.Bottom < 1)
            throw new InvalidOperationException("The TestPad client area is unavailable or has an odd width.");
        ClientWidth = client.Right;
        ClientHeight = client.Bottom;
        Width = item.Size.Width;
        Height = item.Size.Height;
        var dxgiId = DxgiDeviceId;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref dxgiId, out nint dxgi));
        IDirect3DDevice captureDevice;
        try
        {
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out nint inspectable));
            try { captureDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
            finally { Marshal.Release(inspectable); }
        }
        finally { Marshal.Release(dxgi); }

        pool = Direct3D11CaptureFramePool.CreateFreeThreaded(captureDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        try
        {
            session = pool.CreateCaptureSession(item);
            try
            {
                session.IsCursorCaptureEnabled = false;
                session.StartCapture();
            }
            catch { session.Dispose(); throw; }
        }
        catch { pool.Dispose(); throw; }
    }

    private static GraphicsCaptureItem CreateItem(nint window)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, (uint)className.Length, out nint name));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, in CaptureInteropId, out nint factory));
            try
            {
                var iid = CaptureItemId;
                var create = (delegate* unmanaged<nint, nint, Guid*, nint*, int>)(*(nint**)factory)[3];
                nint value;
                Marshal.ThrowExceptionForHR(create(factory, window, &iid, &value));
                try { return GraphicsCaptureItem.FromAbi(value); }
                finally { Marshal.Release(value); }
            }
            finally { Marshal.Release(factory); }
        }
        finally { WindowsDeleteString(name); }
    }

    public Direct3D11CaptureFrame NextFrame() => pool.TryGetNextFrame();

    public static nint GetTexture(Direct3D11CaptureFrame frame)
    {
        using var surface = MarshalInterface<IDirect3DSurface>.CreateMarshaler(frame.Surface);
        nint abi = surface.ThisPtr;
        var iid = SurfaceAccessId;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(abi, ref iid, out nint access));
        try
        {
            var textureId = TextureId;
            var get = (delegate* unmanaged<nint, Guid*, nint*, int>)(*(nint**)access)[3];
            nint texture;
            Marshal.ThrowExceptionForHR(get(access, &textureId, &texture));
            return texture;
        }
        finally { Marshal.Release(access); }
    }

    public bool CanCopy(Direct3D11CaptureFrame frame)
    {
        return TryGetClientBox(frame, out _);
    }

    private bool TryGetClientBox(Direct3D11CaptureFrame frame, out Box box)
    {
        box = default;
        var origin = new Point();
        if (!GetClientRect(window, out Rect client) ||
            client.Right != ClientWidth || client.Bottom != ClientHeight ||
            !ClientToScreen(window, ref origin) ||
            DwmGetWindowAttribute(window, 9, out Rect visible, 16) < 0) return false;

        int left = origin.X - visible.Left;
        int top = origin.Y - visible.Top;
        int right = left + ClientWidth;
        int bottom = top + ClientHeight;
        if (left < 0 || top < 0 || right > Math.Min(Width, frame.ContentSize.Width) ||
            bottom > Math.Min(Height, frame.ContentSize.Height)) return false;
        box = new Box { Left = (uint)left, Top = (uint)top, Right = (uint)right, Bottom = (uint)bottom, Back = 1 };
        return true;
    }

    public bool CopyClient(Direct3D11CaptureFrame frame, nint context, nint destination)
    {
        if (!TryGetClientBox(frame, out Box box)) return false;
        nint source = GetTexture(frame);
        try
        {
            // ID3D11DeviceContext::CopySubresourceRegion.
            var copy = (delegate* unmanaged<nint, nint, uint, uint, uint, uint, nint, uint, Box*, void>)(*(nint**)context)[46];
            copy(context, destination, 0, 0, 0, 0, source, 0, &box);
            return true;
        }
        finally { Marshal.Release(source); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDesc
    {
        public uint Width, Height, Mips, ArraySize, Format, Samples, Quality, Usage, BindFlags, CpuAccess, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedTexture
    {
        public nint Data;
        public uint RowPitch, DepthPitch;
    }

    public bool VerifyClientPixels(Direct3D11CaptureFrame frame, nint device, nint context)
    {
        TextureDesc desc = new()
        {
            Width = (uint)ClientWidth, Height = (uint)ClientHeight, Mips = 1, ArraySize = 1,
            Format = 87, Samples = 1, Usage = 3, CpuAccess = 0x20000
        };
        var create = (delegate* unmanaged<nint, TextureDesc*, nint, nint*, int>)(*(nint**)device)[5];
        nint staging;
        Marshal.ThrowExceptionForHR(create(device, &desc, 0, &staging));
        try
        {
            if (!CopyClient(frame, context, staging)) return false;
            var map = (delegate* unmanaged<nint, nint, uint, uint, uint, MappedTexture*, int>)(*(nint**)context)[14];
            var unmap = (delegate* unmanaged<nint, nint, uint, void>)(*(nint**)context)[15];
            MappedTexture mapped;
            Marshal.ThrowExceptionForHR(map(context, staging, 0, 1, 0, &mapped));
            try
            {
                int eyeWidth = ClientWidth / 2;
                int different = 0;
                uint first = *(uint*)mapped.Data & 0xffffff;
                int textured = 0;
                for (int y = 0; y < ClientHeight; y += 4)
                {
                    uint* row = (uint*)((byte*)mapped.Data + y * mapped.RowPitch);
                    for (int x = 0; x < eyeWidth; x += 4)
                    {
                        uint left = row[x] & 0xffffff;
                        uint right = row[x + eyeWidth] & 0xffffff;
                        if (left != right) different++;
                        if (left != first) textured++;
                    }
                }
                Console.WriteLine($"GPU texture readback: {different} unequal stereo samples; {textured} nonuniform left-eye samples.");
                return different > 100 && textured > 100;
            }
            finally { unmap(context, staging, 0); }
        }
        finally { Marshal.Release(staging); }
    }

    public void Dispose()
    {
        session.Dispose();
        pool.Dispose();
    }
}



