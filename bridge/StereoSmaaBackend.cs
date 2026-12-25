using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static unsafe partial class Program
{
    // Private A/B build. The existing in-game SMAA toggle controls both paths.
    private sealed class StereoSmaa : IDisposable
    {
        private const string LocalBuild = "E056529CA97439788AB28935D68C69F5A920732DBA9DC1801CD05D4A6E0A8692";
        private readonly nint device, context;
        private readonly int w, h, fmt;
        private readonly bool requireDll;
        private ManagedStereoSmaa managed;
        private nint library, pipeline;
        private delegate* unmanaged[Cdecl]<nint,nint,nint,int,int> render;
        private delegate* unmanaged[Cdecl]<nint,void> destroy;

        public StereoSmaa(nint d,nint ctx,int width,int height,int format,string backend=null)
        {
            if(d==0 || ctx==0 || width<=0 || (width&1)!=0 || height<=0 || width>16384 || height>16384 ||
               format is not (28 or 29 or 87 or 91))
                throw new ArgumentException("Invalid stereo dimensions or format.");
            device=d; context=ctx; w=width; h=height; fmt=format;
            backend ??= Environment.GetEnvironmentVariable("C2VR_SMAA_BACKEND") ?? "auto";
            requireDll=backend=="native";
            if (backend!="managed")
            {
                try
                {
                    LoadLocalBuild();
                    Console.WriteLine($"SMAA backend: native C2StereoAA {LocalBuild}, {w}x{h} packed.");
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException
                    or EntryPointNotFoundException or BadImageFormatException or InvalidOperationException)
                {
                    Unload();
                    if(requireDll) throw new InvalidOperationException("Required native SMAA failed.",ex);
                    Console.Error.WriteLine($"Native SMAA unavailable, keeping built-in SMAA. {ex.Message}");
                }
                catch { Unload(); throw; }
            }
            UseManaged();
        }
        private void UseManaged()
        {
            managed=new ManagedStereoSmaa(device,context,w,h,fmt);
            Console.WriteLine($"SMAA backend: managed, {w}x{h} packed.");
        }
        private void LoadLocalBuild()
        {
            string path=Path.Combine(AppContext.BaseDirectory,"C2StereoAA.dll");
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            using var sha=SHA256.Create();
            if(file.Length!=317440 || Convert.ToHexString(sha.ComputeHash(file))!=LocalBuild)
                throw new InvalidOperationException("Local AA build hash mismatch.");
            library=NativeLibrary.Load(path,typeof(Program).Assembly,DllImportSearchPath.System32);
            var create=(delegate* unmanaged[Cdecl]<nint,nint,uint,uint,int,out nint,int>)NativeLibrary.GetExport(library,"AA_Create");
            render=(delegate* unmanaged[Cdecl]<nint,nint,nint,int,int>)NativeLibrary.GetExport(library,"AA_Render");
            destroy=(delegate* unmanaged[Cdecl]<nint,void>)NativeLibrary.GetExport(library,"AA_Destroy");
            int hr=create(device,context,(uint)w,(uint)h,fmt,out pipeline);
            if(hr<0 || pipeline==0)throw new InvalidOperationException($"AA_Create 0x{hr:X8}");
        }
        public void Render(nint source,nint destination,int sharpness)
        {
            if(source==0 || destination==0 || source==destination || sharpness<0 || sharpness>100)
                throw new ArgumentException("Invalid SMAA render request.");
            if(pipeline!=0)
            {
                int hr=render(pipeline,source,destination,sharpness);
                if(hr>=0)return;
                if(requireDll)throw new InvalidOperationException($"AA_Render 0x{hr:X8}");
                Unload();
                Console.Error.WriteLine($"AA_Render 0x{hr:X8}, switching to built-in SMAA.");
                UseManaged();
            }
            if(managed==null)throw new ObjectDisposedException(nameof(StereoSmaa));
            managed.Render(source,destination,sharpness);
        }
        private void Unload()
        {
            if(pipeline!=0){ destroy(pipeline);pipeline=0; }
            if(library!=0){ NativeLibrary.Free(library);library=0; }
        }
        public void Dispose()
        {
            Unload();
            managed?.Dispose();
            managed=null;
        }
    }
}
