using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

internal static unsafe partial class Program
{
    private sealed class WeaponMenuSceneDepth : IDisposable
    {
        private readonly nint device, context;
        private nint texture;
        private bool unavailable;
        public nint View { get; private set; }
        public MenuDepthPair? Eyes { get; private set; }

        public WeaponMenuSceneDepth(nint device, nint context)
        {
            this.device = device;
            this.context = context;
        }

        // Queue the copy under the same mutex as the color image.
        public void Copy(SharedStereoFrame source)
        {
            Clear();
            if (unavailable || source.MenuDepth is not MenuDepthPair eyes) return;
            if (texture == 0)
            {
                try
                {
                    texture = CreateMenuTexture(device, source.Width, source.Height, 41, 8);
                    View = CreateMenuView(device, texture, 7);
                }
                catch (COMException error)
                {
                    Dispose();
                    unavailable = true;
                    Console.WriteLine($"Weapon Setup could not copy scene depth. {error.Message}");
                    return;
                }
            }
            var copy = (delegate* unmanaged<nint, nint, nint, void>)(*(nint**)context)[47];
            copy(context, texture, source.MenuDepthResource);
            Eyes = eyes;
        }

        public void Clear() => Eyes = null;

        public void Dispose()
        {
            if (View != 0) Marshal.Release(View);
            if (texture != 0) Marshal.Release(texture);
            View = texture = 0;
            Clear();
        }
    }

    private sealed partial class UpgradesOverlay
    {
        private WeaponMenuDepthPainter menuDepthPainter;
        private bool menuDepthUnavailable;
        private bool menuDepthLogged;

        private bool PrepareSceneDepth(nint space, Quad* layers, WeaponMenuSceneDepth scene, ProjectionView* eyes)
        {
            if (scene?.Eyes is not MenuDepthPair depth || menuDepthUnavailable || !menuTexture.UsesRgba) return false;
            try
            {
                menuDepthPainter ??= new WeaponMenuDepthPainter(device, context);
                menuDepthPainter.UploadArt(weaponArt);
                for (int eye = 0; eye < 2; eye++)
                {
                    var gpu = menuDepthPainter.Draw(scene.View, eyes[eye].Pose,
                        eye == 0 ? depth.Left : depth.Right, eye, Sections, pointer);
                    VrQuadTexture texture = null;
                    if(!nativePimax){
                        texture = maskedMenu[eye] ??= new VrQuadTexture(instance, session, context, Width, Height);
                        texture.CopyFromGpu(gpu);
                    }
                    for (int section = 0; section < sectionCount; section++)
                    {
                        int layer = eye * sectionCount + section;
                        layers[layer] = nativePimax ? PlaceTile(space,section,eye,null,gpu) : PlaceSection(space, sections[section], texture);
                        layers[layer].Eye = eye + 1;
                    }
                }
                if (!menuDepthLogged)
                {
                    Console.WriteLine("Menu cards are depth-tested against the rendered stereo scene.");
                    menuDepthLogged = true;
                }
                return true;
            }
            catch (Exception error) when (error is COMException or DllNotFoundException)
            {
                menuDepthUnavailable = true;
                Console.WriteLine($"Weapon Setup is using hand-pose depth. {error.Message}");
                return false;
            }
        }

        private sealed class WeaponMenuDepthPainter : IDisposable
        {
            private readonly nint context;
            private nint shader, constants, art, artView, output, outputView;
            private bool artReady;

            // The menu is an atlas split at the fold. Reconstruct the point on
            // the corresponding card plane for each texel, then test the depth
            // of the actual scene pixel along that eye ray.
            private const string Hlsl = @"
Texture2D<float4> Art : register(t0);
Texture2D<float> Depth : register(t1);
RWTexture2D<float4> Masked : register(u0);
struct CardPlane
{
    float4 Bounds;
    float4 Origin;
    float4 Column;
    float4 Row;
};
cbuffer MenuPlanes : register(b0)
{
    float4 Lens;
    float4 Cursor;
    CardPlane Cards[5];
};

[numthreads(8,8,1)]
void main(uint3 pixel : SV_DispatchThreadID)
{
    uint width, height;
    Masked.GetDimensions(width, height);
    if (pixel.x >= width || pixel.y >= height) return;
    float4 color = Art.Load(int3(pixel.xy, 0));
    float2 p = pixel.xy + 0.5;
    int card = -1;
    [unroll]
    for (int i = 0; i < 5; ++i)
        if (all(p >= Cards[i].Bounds.xy) && all(p < Cards[i].Bounds.zw))
            card = i;
    if (card < 0) { Masked[pixel.xy] = 0; return; }
    if (Cursor.z > 0 && Cursor.w == card + 1)
    {
        float r = length(p - Cursor.xy) / Cursor.z;
        float ring = 1 - smoothstep(0.050, 0.080, abs(r - 0.59));
        float core = 1 - smoothstep(0.072, 0.102, r);
        float edge = 1 - smoothstep(0.115, 0.16, abs(r - 0.59));
        if (edge > 0 || core > 0)
            color = float4(lerp(float3(0.02, 0.05, 0.06), float3(0.88, 1, 0.95), max(ring, core)),
                max(color.a, max(edge * 0.92, core)));
    }
    if (color.a > 0)
    {
        float3 position = Cards[card].Origin.xyz + p.x * Cards[card].Column.xyz + p.y * Cards[card].Row.xyz;
        float distance = -position.z;
        if (distance > 0)
        {
            float2 uv = 0.5 + position.xy / (2 * distance * Lens.xy) * float2(1, -1);
            if (all(uv >= 0) && all(uv < 1))
            {
                uint packedWidth, eyeHeight;
                Depth.GetDimensions(packedWidth, eyeHeight);
                uint eyeWidth = packedWidth / 2;
                uint2 texel = min(uint2(uv * float2(eyeWidth, eyeHeight)), uint2(eyeWidth - 1, eyeHeight - 1));
                texel.x += (uint)Lens.w * eyeWidth;
                float scene = Depth.Load(int3(texel, 0)) * Lens.z;
                if (scene > 0 && scene + 0.002 < distance)
                    color = 0;
            }
        }
    }
    Masked[pixel.xy] = color;
}";

            private const int PlaneVectorCount = 2 + 5 * 4;

            [StructLayout(LayoutKind.Sequential)]
            private struct ConstantBufferDescription
            {
                public uint ByteWidth, Usage, BindFlags, CpuAccess, Misc, Stride;
            }

            public WeaponMenuDepthPainter(nint device, nint context)
            {
                this.context = context;
                nint code = 0, errors = 0;
                try
                {
                    byte[] bytes = Encoding.ASCII.GetBytes(Hlsl);
                    fixed (byte* text = bytes)
                    {
                        int result = CompileWeaponMenuShader(text, (nuint)bytes.Length, 0, 0, 0, "main", "cs_5_0",
                            0x8000, 0, out code, out errors);
                        if (result < 0)
                            throw new COMException(errors == 0 ? "Weapon menu shader compilation failed."
                                : Marshal.PtrToStringAnsi((nint)MenuShaderBuffer(errors)), result);
                    }
                    var methods = *(nint**)device;
                    var size = (delegate* unmanaged<nint, nuint>)(*(nint**)code)[4];
                    var create = (delegate* unmanaged<nint, void*, nuint, nint, out nint, int>)methods[18];
                    Marshal.ThrowExceptionForHR(create(device, MenuShaderBuffer(code), size(code), 0, out shader));
                    var buffer = new ConstantBufferDescription { ByteWidth = PlaneVectorCount * 16, BindFlags = 4 };
                    var createBuffer = (delegate* unmanaged<nint, ConstantBufferDescription*, nint, out nint, int>)methods[3];
                    Marshal.ThrowExceptionForHR(createBuffer(device, &buffer, 0, out constants));
                    art = CreateMenuTexture(device, Width, Height, 28, 8);
                    artView = CreateMenuView(device, art, 7);
                    output = CreateMenuTexture(device, Width, Height, 28, 0x80);
                    outputView = CreateMenuView(device, output, 8);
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

            public void InvalidateArt() => artReady = false;

            public void UploadArt(Bitmap bitmap)
            {
                if (artReady) return;
                BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, Width, Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var update = (delegate* unmanaged<nint, nint, uint, nint, void*, uint, uint, void>)(*(nint**)context)[48];
                    update(context, art, 0, 0, (void*)bits.Scan0, (uint)bits.Stride, 0);
                    artReady = true;
                }
                finally { bitmap.UnlockBits(bits); }
            }

            public nint Draw(nint depth, Pose eye, Vector3 lens, int eyeIndex,
                ReadOnlySpan<MenuSection> sections, MenuHit? pointer)
            {
                Vector4* planes = stackalloc Vector4[PlaneVectorCount];
                new Span<Vector4>(planes, PlaneVectorCount).Clear();
                planes[0] = new(lens, 1 - eyeIndex);
                for (int i = 0; i < sections.Length; i++)
                    Plane(sections[i], eye, planes + 2 + i * 4);
                if (pointer is MenuHit hit)
                {
                    Vector2 p = hit.MenuPoint * new Vector2(Width, Height);
                    int section = sections.IndexOf(hit.Section);
                    planes[1] = new Vector4(p, 0.012f * hit.Section.Pixels / hit.Section.Width, section + 1);
                }
                nint* methods = *(nint**)context;
                var update = (delegate* unmanaged<nint, nint, uint, nint, void*, uint, uint, void>)methods[48];
                var setRead = (delegate* unmanaged<nint, uint, uint, nint*, void>)methods[67];
                var setWrite = (delegate* unmanaged<nint, uint, uint, nint*, uint*, void>)methods[68];
                var setShader = (delegate* unmanaged<nint, nint, nint, uint, void>)methods[69];
                var setConstants = (delegate* unmanaged<nint, uint, uint, nint*, void>)methods[71];
                var dispatch = (delegate* unmanaged<nint, uint, uint, uint, void>)methods[41];
                nint cb = constants, uav = outputView;
                nint* views = stackalloc nint[2] { artView, depth };
                update(context, constants, 0, 0, planes, 0, 0);
                setConstants(context, 0, 1, &cb);
                setRead(context, 0, 2, views);
                setWrite(context, 0, 1, &uav, null);
                setShader(context, shader, 0, 0);
                dispatch(context, (Width + 7) / 8, (Height + 7) / 8, 1);
                views[0] = views[1] = cb = uav = 0;
                setShader(context, 0, 0, 0);
                setRead(context, 0, 2, views);
                setWrite(context, 0, 1, &uav, null);
                setConstants(context, 0, 1, &cb);
                return output;
            }

            private static void Plane(MenuSection section, Pose eye, Vector4* plane)
            {
                Pose pose = section.Pose;
                var toEye = Quaternion.Conjugate(new Quaternion(eye.Qx, eye.Qy, eye.Qz, eye.Qw));
                Quaternion rotation = toEye * new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
                Vector3 center = Vector3.Transform(new Vector3(pose.X - eye.X, pose.Y - eye.Y, pose.Z - eye.Z), toEye);
                Vector3 dx = Vector3.Transform(new Vector3(section.Width / section.Pixels, 0, 0), rotation);
                Vector3 dy = Vector3.Transform(new Vector3(0, -section.Height / section.Rows, 0), rotation);
                plane[0] = new(section.Start, section.Top, section.Start + section.Pixels, section.Top + section.Rows);
                plane[1] = new(center - dx * (section.Start + 0.5f * section.Pixels) -
                    dy * (section.Top + 0.5f * section.Rows), 0);
                plane[2] = new(dx, 0);
                plane[3] = new(dy, 0);
            }

            public void Dispose()
            {
                if (outputView != 0) Marshal.Release(outputView);
                if (output != 0) Marshal.Release(output);
                if (artView != 0) Marshal.Release(artView);
                if (art != 0) Marshal.Release(art);
                if (constants != 0) Marshal.Release(constants);
                if (shader != 0) Marshal.Release(shader);
            }
        }
    }

    private static nint CreateMenuTexture(nint device, int width, int height, uint format, uint bind)
    {
        SharedTextureDesc description = new()
        {
            Width = (uint)width, Height = (uint)height, Mips = 1, ArraySize = 1,
            Format = format, Samples = 1, BindFlags = bind
        };
        var create = (delegate* unmanaged<nint, SharedTextureDesc*, nint, out nint, int>)(*(nint**)device)[5];
        Marshal.ThrowExceptionForHR(create(device, &description, 0, out nint texture));
        return texture;
    }

    private static nint CreateMenuView(nint device, nint texture, int slot)
    {
        var create = (delegate* unmanaged<nint, nint, nint, out nint, int>)(*(nint**)device)[slot];
        Marshal.ThrowExceptionForHR(create(device, texture, 0, out nint view));
        return view;
    }

    private static void* MenuShaderBuffer(nint blob) => ((delegate* unmanaged<nint, void*>)(*(nint**)blob)[3])(blob);

    [DllImport("d3dcompiler_47.dll", EntryPoint = "D3DCompile", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int CompileWeaponMenuShader(byte* data, nuint size, nint sourceName, nint defines, nint include,
        string entry, string target, uint flags, uint effectFlags, out nint code, out nint errors);
}
