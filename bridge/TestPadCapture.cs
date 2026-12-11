using System.Diagnostics;
using System.Runtime.InteropServices;

internal sealed unsafe class TestPadCapture : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPels, YPels;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);

    private readonly nint window, dc, bitmap, previous;
    public readonly nint Pixels;
    public readonly int Width, Height;

    public static nint GetGameWindow()
    {
        var processes = Process.GetProcessesByName("launcher64-pose");
        try
        {
            if (processes.Length == 1 && processes[0].MainWindowHandle != IntPtr.Zero)
                return processes[0].MainWindowHandle;
            throw new InvalidOperationException("Open one windowed TestPad launcher first.");
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public TestPadCapture()
    {
        window = GetGameWindow();
        if (!GetClientRect(window, out Rect rect) || rect.Right < 2 || rect.Bottom < 2 || (rect.Right & 1) != 0)
            throw new InvalidOperationException("TestPad needs a visible client area with an even width.");
        Width = rect.Right;
        Height = rect.Bottom;
        dc = CreateCompatibleDC(0);
        if (dc == 0) throw new InvalidOperationException("Could not allocate capture context.");
        BitmapInfo info = new() { Size = 40, Width = Width, Height = -Height, Planes = 1, Bits = 32 };
        bitmap = CreateDIBSection(dc, ref info, 0, out Pixels, 0, 0);
        if (bitmap == 0) { DeleteDC(dc); throw new InvalidOperationException("Could not allocate capture bitmap."); }
        previous = SelectObject(dc, bitmap);
        if (previous == 0 || previous == -1) { DeleteObject(bitmap); DeleteDC(dc); throw new InvalidOperationException("Could not select capture bitmap."); }
    }

    public bool Capture(bool rgba)
    {
        if (!GetClientRect(window, out Rect rect) || rect.Right != Width || rect.Bottom != Height ||
            !PrintWindow(window, dc, 3)) return false;

        var pixels = new Span<uint>((void*)Pixels, Width * Height);
        uint reference = pixels[0] & 0xffffff;
        bool varied = false;
        for (int i = 0; i < pixels.Length; i++)
        {
            uint pixel = pixels[i] & 0xffffff;
            varied |= pixel != reference;
            pixels[i] = 0xff000000 | (rgba ? ((pixel & 0xff) << 16) | (pixel & 0xff00) | (pixel >> 16) : pixel);
        }
        return varied;
    }

    public void Dispose()
    {
        SelectObject(dc, previous);
        DeleteObject(bitmap);
        DeleteDC(dc);
    }
}



