using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

internal sealed unsafe class SceneSharpening : IDisposable
{
    private readonly nint context;
    private readonly uint width, height;
    private nint inputView, outputView, filteredTexture, shader, lensParameters;

    private const string Hlsl = @"
Texture2D<float4> Scene : register(t0);
RWTexture2D<float4> Filtered : register(u0);
#ifdef SCOPE_LENS
cbuffer LensParameters : register(b0)
{
    float4 Crop;
};

float3 ReadCrop(float2 pixel)
{
    int2 p = (int2)floor(pixel);
    float2 f = frac(pixel);
    float3 a = lerp(Scene.Load(int3(p, 0)).rgb, Scene.Load(int3(p + int2(1, 0), 0)).rgb, f.x);
    float3 b = lerp(Scene.Load(int3(p + int2(0, 1), 0)).rgb, Scene.Load(int3(p + int2(1, 1), 0)).rgb, f.x);
    return lerp(a, b, f.y);
}
#endif

float3 DisplayColor(float3 color)
{
#ifdef LINEAR_CAPTURE
    return pow(saturate(color), 1.0 / 2.2);
#else
    return color;
#endif
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
#ifdef SCOPE_LENS
    uint lensWidth, lensHeight, sourceWidth, sourceHeight;
    Filtered.GetDimensions(lensWidth, lensHeight);
    if (id.x >= lensWidth || id.y >= lensHeight) return;
    Scene.GetDimensions(sourceWidth, sourceHeight);
    float2 uv = (float2(id.xy) + 0.5) / float2(lensWidth, lensHeight);
    float2 center = uv - 0.5;
    float alpha = 1.0 - smoothstep(0.46, 0.49, length(center));
    float side = min(sourceWidth / 2, sourceHeight);
    float2 origin = float2(sourceWidth / 4, sourceHeight / 2);
    float3 color = Crop.z > 0
        ? ReadCrop(Crop.xy + center * (2 * Crop.zw) - 0.5)
        : Scene.Load(int3(int2(origin + center * side), 0)).rgb;
    float2 mark = abs(center);
    float lineWidth = max(0.0018, 0.55 / lensWidth);
    if (min(mark.x, mark.y) < lineWidth && max(mark.x, mark.y) < 0.14)
        color = float3(0.95, 0.10, 0.075);
#ifdef BLACK_SCOPE_BORDER
    Filtered[id.xy] = float4(color * alpha, 1.0);
#else
    Filtered[id.xy] = float4(color, alpha);
#endif
#else
    uint width, height;
    Scene.GetDimensions(width, height);
    if (id.x >= width || id.y >= height) return;

    int2 p = int2(id.xy);
    int eyeWidth = int(width) / 2;
    int start = p.x < eyeWidth ? 0 : eyeWidth;
    int end = start + eyeWidth - 1;
    float4 center = Scene.Load(int3(p, 0));
    center.rgb = DisplayColor(center.rgb);
    float3 left   = DisplayColor(Scene.Load(int3(max(start, p.x - 1), p.y, 0)).rgb);
    float3 right  = DisplayColor(Scene.Load(int3(min(end, p.x + 1), p.y, 0)).rgb);
    float3 top    = DisplayColor(Scene.Load(int3(p.x, max(0, p.y - 1), 0)).rgb);
    float3 bottom = DisplayColor(Scene.Load(int3(p.x, min(int(height) - 1, p.y + 1), 0)).rgb);

    float3 low = min(center.rgb, min(min(left, right), min(top, bottom)));
    float3 high = max(center.rgb, max(max(left, right), max(top, bottom)));
    float3 span = high - low;
    float contrast = max(span.r, max(span.g, span.b));
    float strength = 0.42 * smoothstep(0.016, 0.050, contrast) *
                     (1.0 - 0.82 * smoothstep(0.15, 0.65, contrast));
    float3 detail = center.rgb - 0.25 * (left + right + top + bottom);
    float3 correction = clamp(detail * strength, -0.0314, 0.0314);
    Filtered[id.xy] = float4(saturate(clamp(center.rgb + correction, low - 0.012, high + 0.012)), center.a);
#endif
}";

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality,
            Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferDescription
    {
        public uint ByteWidth, Usage, BindFlags, CpuAccessFlags, MiscFlags, StructureByteStride;
    }

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int D3DCompile(byte* data, nuint size, nint sourceName, nint defines, nint include,
        string entry, string target, uint flags, uint effectFlags, out nint code, out nint errors);

    public SceneSharpening(nint device, nint context, nint sourceTexture, uint width, uint height,
        bool linearCapture = false, bool scopeLens = false, bool blackScopeBorder = false)
    {
        this.context = context;
        this.width = width;
        this.height = height;
        var methods = *(nint**)device;
        nint code = 0, errors = 0;
        try
        {
            var prefix = scopeLens ? "#define SCOPE_LENS 1\n" : linearCapture ? "#define LINEAR_CAPTURE 1\n" : "";
            if (blackScopeBorder) prefix += "#define BLACK_SCOPE_BORDER 1\n";
            byte[] text = Encoding.ASCII.GetBytes(prefix + Hlsl);
            fixed (byte* bytes = text)
            {
                int status = D3DCompile(bytes, (nuint)text.Length, 0, 0, 0, "main", "cs_5_0", 0x8000, 0,
                    out code, out errors);
                if (status < 0)
                {
                    string detail = errors == 0 ? "" : Marshal.PtrToStringAnsi((nint)BlobData(errors));
                    throw new COMException($"Scene sharpening shader compilation failed. {detail}", status);
                }
            }
            var size = (delegate* unmanaged<nint, nuint>)(*(nint**)code)[4];
            var createShader = (delegate* unmanaged<nint, void*, nuint, nint, out nint, int>)methods[18];
            Marshal.ThrowExceptionForHR(createShader(device, BlobData(code), size(code), 0, out shader));

            var createReadView = (delegate* unmanaged<nint, nint, nint, out nint, int>)methods[7];
            Marshal.ThrowExceptionForHR(createReadView(device, sourceTexture, 0, out inputView));

            TextureDescription desc = new()
            {
                Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = 28,
                SampleCount = 1, BindFlags = 0x80
            };
            var createTexture = (delegate* unmanaged<nint, TextureDescription*, nint, out nint, int>)methods[5];
            Marshal.ThrowExceptionForHR(createTexture(device, &desc, 0, out filteredTexture));
            var createWriteView = (delegate* unmanaged<nint, nint, nint, out nint, int>)methods[8];
            Marshal.ThrowExceptionForHR(createWriteView(device, filteredTexture, 0, out outputView));
            if (scopeLens)
            {
                var buffer = new BufferDescription { ByteWidth = 16, BindFlags = 0x4 };
                var createBuffer = (delegate* unmanaged<nint, BufferDescription*, nint, out nint, int>)methods[3];
                Marshal.ThrowExceptionForHR(createBuffer(device, &buffer, 0, out lensParameters));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            if (errors != 0) Marshal.Release(errors);
            if (code != 0) Marshal.Release(code);
        }
    }

    private static void* BlobData(nint blob) => ((delegate* unmanaged<nint, void*>)(*(nint**)blob)[3])(blob);

    public nint FilteredResource => filteredTexture;

    public void CopySharpened(nint destination, Vector4 crop = default)
    {
        var methods = *(nint**)context;
        var setRead = (delegate* unmanaged<nint, uint, uint, nint*, void>)methods[67];
        var setWrite = (delegate* unmanaged<nint, uint, uint, nint*, uint*, void>)methods[68];
        var setShader = (delegate* unmanaged<nint, nint, nint, uint, void>)methods[69];
        var dispatch = (delegate* unmanaged<nint, uint, uint, uint, void>)methods[41];
        var copy = (delegate* unmanaged<nint, nint, nint, void>)methods[47];
        nint read = inputView, write = outputView, empty = 0;
        var setConstants = (delegate* unmanaged<nint, uint, uint, nint*, void>)methods[71];
        if (lensParameters != 0)
        {
            var update = (delegate* unmanaged<nint, nint, uint, nint, void*, uint, uint, void>)methods[48];
            update(context, lensParameters, 0, 0, &crop, 0, 0);
            nint parameters = lensParameters;
            setConstants(context, 0, 1, &parameters);
        }
        setRead(context, 0, 1, &read);
        setWrite(context, 0, 1, &write, null);
        setShader(context, shader, 0, 0);
        dispatch(context, (width + 7) / 8, (height + 7) / 8, 1);
        setShader(context, 0, 0, 0);
        if (lensParameters != 0) setConstants(context, 0, 1, &empty);
        setRead(context, 0, 1, &empty);
        setWrite(context, 0, 1, &empty, null);
        copy(context, destination, filteredTexture);
    }

    public void Dispose()
    {
        Release(ref lensParameters);
        Release(ref outputView);
        Release(ref filteredTexture);
        Release(ref inputView);
        Release(ref shader);
    }

    private static void Release(ref nint resource)
    {
        if (resource != 0) Marshal.Release(resource);
        resource = 0;
    }
}

