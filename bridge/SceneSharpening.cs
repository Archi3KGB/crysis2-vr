using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

internal sealed unsafe class SceneSharpening : IDisposable
{
    // At most six immutable shader variants, shared across resolution changes.
    // The bytecode has no references to a device, resource or swapchain.
    private static readonly Dictionary<string, byte[]> variants = new();
    private readonly nint context;
    private readonly uint width, height;
    private nint inputView, outputView, filteredTexture, shader, lensParameters;

    private const string Hlsl = @"
Texture2D<float4> Scene : register(t0);
RWTexture2D<float4> Filtered : register(u0);
#ifndef SCOPE_LENS
cbuffer FilterSettings : register(b0) { float4 Settings; };
#endif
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

float3 VisorRead(float2 q,float2 lo,float2 hi) {
    q=clamp(q,lo,hi);
    int2 a=int2(q),b=min(a+1,int2(hi)); float2 f=frac(q);
    return lerp(lerp(Scene.Load(int3(a,0)).rgb,Scene.Load(int3(b.x,a.y,0)).rgb,f.x),
                lerp(Scene.Load(int3(a.x,b.y,0)).rgb,Scene.Load(int3(b,0)).rgb,f.x),f.y);
}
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
    // Stereo pair has two independent horizontal tiles. Never read the seam.
    if (Settings.z > 0.0) {
        float t=Settings.w;
        float2 dims=float2(eyeWidth,height);
        float2 uv=(float2(p.x-start,p.y)+0.5)/dims;
        float2 d=uv*2-1;
        float r=length(d);
        float edge=smoothstep(.18,1.24,r);
        float wave=sin(12*r-5*t);
        float ping=pow(saturate(.5+.5*cos(3.2*t)),3);
        float2 q=float2(p)+Settings.z*edge*dims*(.006*d*wave+.0025*float2(sin(21*uv.y+5*t),cos(14*uv.x-4*t)))*(.5+ping);
        float2 shift=d*edge*(.0018+.003*ping)*dims*Settings.z;
        float2 lo=float2(start,0),hi=float2(end,height-1);
        float3 tint=DisplayColor(float3(VisorRead(q+shift,lo,hi).r,VisorRead(q,lo,hi).g,VisorRead(q-shift,lo,hi).b));
        float l=dot(tint,float3(.2126,.7152,.0722));
        float3 cool=lerp(tint,l.xxx,.66)*float3(.74,.86,1.13)+float3(.025,.046,.104);
        cool*=1-edge*(.20+.07*ping);
        Filtered[id.xy]=float4(saturate(lerp(tint,cool,Settings.z)),center.a);
        return;
    }

    center.rgb = DisplayColor(center.rgb);
    float3 left   = DisplayColor(Scene.Load(int3(max(start, p.x - 1), p.y, 0)).rgb);
    float3 right  = DisplayColor(Scene.Load(int3(min(end, p.x + 1), p.y, 0)).rgb);
    float3 top    = DisplayColor(Scene.Load(int3(p.x, max(0, p.y - 1), 0)).rgb);
    float3 bottom = DisplayColor(Scene.Load(int3(p.x, min(int(height) - 1, p.y + 1), 0)).rgb);

    float3 low = min(center.rgb, min(min(left, right), min(top, bottom)));
    float3 high = max(center.rgb, max(max(left, right), max(top, bottom)));
    float3 span = high - low;
    float contrast = max(span.r, max(span.g, span.b));
    // Restore low-contrast detail in reconstructed HDR scenes without lifting
    // black levels or sharpening the menu, scope and native paths.
    float strength = Settings.x * lerp(.42,.82,Settings.y) *
                     smoothstep(lerp(.016,.006,Settings.y),lerp(.050,.032,Settings.y),contrast) *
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
            byte[] bytecode;
            lock (variants)
            {
                if (!variants.TryGetValue(prefix, out bytecode))
                {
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
                    bytecode = new ReadOnlySpan<byte>(BlobData(code), checked((int)size(code))).ToArray();
                    variants.Add(prefix,bytecode);
                }
            }
            var createShader = (delegate* unmanaged<nint, void*, nuint, nint, out nint, int>)methods[18];
            fixed (byte* bytes = bytecode)
                Marshal.ThrowExceptionForHR(createShader(device, bytes, (nuint)bytecode.Length, 0, out shader));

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
            isScope = scopeLens;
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

    private readonly bool isScope;
    private int previousStrength = -1;
    private bool previousTemporal,wasVisor;
    public nint VisorOutput => filteredTexture;
    public void CopyOutput(nint image){
        var copy = (delegate* unmanaged<nint,nint,nint,void>)(*(nint**)context)[47];
        copy(context,image,filteredTexture);
    }
    public void CopySharpened(nint destination, Vector4 crop = default, int strength = 100, bool temporal = false,float visor=-1f)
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
            if (isScope || visor>=0 || wasVisor || previousStrength != strength || previousTemporal != temporal)
            {
                wasVisor=visor>=0;
                float blend=wasVisor?Math.Clamp(Math.Min(visor/.48f,(11.9f-visor)/1.6f),0f,1f):0f;
                if (!isScope) crop = new Vector4(strength / 100f,temporal?1:0,blend,Math.Max(0,visor));
                previousTemporal=temporal;
                update(context, lensParameters, 0, 0, &crop, 0, 0);
                previousStrength = strength;
            }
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
        if(destination!=0)copy(context, destination, filteredTexture);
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

