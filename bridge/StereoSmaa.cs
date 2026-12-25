// Private review port of Martysl1's AA137 per-eye SMAA 1x High pass.
// All shaders are compiled locally. This fallback has no native AA dependency.
// The original SMAA authors and license are listed in SMAA-LICENSE.txt.
using System.Runtime.InteropServices;

internal static unsafe partial class Program
{
    private sealed class ManagedStereoSmaa : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SampleDesc
        {
            public uint Filter, U, V, W;
            public float Bias;
            public uint Anisotropy, Comparison;
            public float R, G, B, A, MinLod, MaxLod;
        }
        private readonly record struct Surface(nint Texture, nint Read, nint Write);
        private readonly Stack<nint> owned = new();
        private readonly nint device, immediate, deferred, vs, edgesPs, weightsPs, resolvePs, sharpenPs, point, linear, constants;
        private readonly Surface color, edges, weights, resolved, area, search;
        private readonly uint w,h;
        private nint Own(int hr, nint handle)
        {
            if (handle != 0) owned.Push(handle);
            Marshal.ThrowExceptionForHR(hr);
            if (handle == 0) throw new InvalidOperationException("Missing D3D11 resource.");
            return handle;
        }
        private static byte[] ReadResource(string name)
        {
            using var stream = typeof(Program).Assembly.GetManifestResourceStream("StereoAA." + name)
                ?? throw new InvalidDataException($"Missing SMAA resource {name}");
            byte[] bytes = new byte[checked((int)stream.Length)];
            using var reader = new BinaryReader(stream);
            if (reader.Read(bytes,0,bytes.Length) != bytes.Length) throw new EndOfStreamException();
            return bytes;
        }
        private nint Shader(string name, bool vertex = false)
        {
            byte[] code = ReadResource(name + ".cso");
            var create = (delegate* unmanaged<nint,byte*,nuint,nint,out nint,int>)(*(nint**)device)[vertex?12:15];
            fixed(byte* p=code) return Own(create(device,p,(nuint)code.Length,0,out var shader),shader);
        }
        private nint Sampler(uint filter)
        {
            SampleDesc s=new(){ Filter=filter, U=3,V=3,W=3, Anisotropy=1, Comparison=1, MaxLod=0 };
            var create=(delegate* unmanaged<nint,SampleDesc*,out nint,int>)(*(nint**)device)[23];
            return Own(create(device,&s,out var sampler),sampler);
        }
        private Surface MakeSurface(uint width, uint height, uint format, string table=null, uint pitch=0)
        {
            var desc=new SharedTextureDesc { Width=width,Height=height,Mips=1,ArraySize=1,Format=format,Samples=1,
                Usage=table==null?0u:1u,BindFlags=table==null?40u:8u };
            var methods=*(nint**)device;
            var create=(delegate* unmanaged<nint,SharedTextureDesc*,SharpeningUpload*,out nint,int>)methods[5];
            var read=(delegate* unmanaged<nint,nint,nint,out nint,int>)methods[7];
            var write=(delegate* unmanaged<nint,nint,nint,out nint,int>)methods[9];
            var data=table==null ? null : ReadResource(table+".lut");
            if(data!=null && data.Length!=checked(pitch*height))throw new InvalidDataException("Unexpected lookup size.");
            nint texture;
            fixed(byte* p=data)
            {
                var init=new SharpeningUpload{Data=p,RowPitch=pitch};
                Own(create(device,&desc,p==null?null:&init,out texture),texture);
            }
            Own(read(device,texture,0,out var srv),srv);
            nint rtv=0;
            if(table==null)Own(write(device,texture,0,out rtv),rtv);
            return new(texture,srv,rtv);
        }
        public ManagedStereoSmaa(nint d,nint ctx,int width,int height,int format)
        {
            if (d==0 || ctx==0 || width<=0 || (width&1)!=0 || height<=0 || width>16384 || height>16384)
                throw new ArgumentException("Invalid packed stereo source.");
            uint fmt=format switch {28 or 29=>28u,87 or 91=>87u,_=>throw new ArgumentException("Unsupported color format.")};
            w=(uint)width/2; h=(uint)height; device=d; immediate=ctx;
            try
            {
                // Record into a private context. ExecuteCommandList restores all incoming engine state.
                var create=(delegate* unmanaged<nint,uint,out nint,int>)(*(nint**)d)[27];
                Own(create(d,0,out deferred),deferred);
                vs=Shader("Triangle",true); edgesPs=Shader("Edges"); weightsPs=Shader("Weights");
                resolvePs=Shader("Resolve"); sharpenPs=Shader("Sharpen");
                point=Sampler(0);linear=Sampler(0x14);
                uint* desc=stackalloc uint[6]{32,0,4,0,0,0};
                var buffer=(delegate* unmanaged<nint,uint*,nint,out nint,int>)(*(nint**)d)[3];
                Own(buffer(d,desc,0,out constants),constants);
                area=MakeSurface(160,560,49,"AreaTex",320);
                search=MakeSurface(64,16,61,"SearchTex",64);
                color=MakeSurface(w,h,fmt);edges=MakeSurface(w,h,49);
                weights=MakeSurface(w,h,28);resolved=MakeSurface(w,h,fmt);
            }
            catch { Dispose();throw; }
        }
        private void Pass(nint shader, Surface target, Surface a, Surface b=default, Surface c=default)
        {
            var m=*(nint**)deferred;
            var targets=(delegate* unmanaged<nint,uint,nint*,nint,void>)m[33];
            var resources=(delegate* unmanaged<nint,uint,uint,nint*,void>)m[8];
            nint dst=target.Write;
            nint* src=stackalloc nint[3]{a.Read,b.Read,c.Read};
            targets(deferred,1,&dst,0);
            resources(deferred,0,3,src);
            ((delegate* unmanaged<nint,nint,nint,uint,void>)m[9])(deferred,shader,0,0);
            ((delegate* unmanaged<nint,uint,uint,void>)m[13])(deferred,3,0);
            src[0]=src[1]=src[2]=0;
            resources(deferred,0,3,src);
            targets(deferred,0,null,0);
        }
        public void Render(nint source,nint destination,int sharpness)
        {
            if(owned.Count==0 || source==0 || destination==0 || source==destination || sharpness<0 || sharpness>100)
                throw new ArgumentException("Invalid SMAA render request.");
            var m=*(nint**)deferred;
            float* values=stackalloc float[8]{1f/w,1f/h,w,h,sharpness/100f,0,0,0};
            ((delegate* unmanaged<nint,nint,uint,nint,float*,uint,uint,void>)m[48])(deferred,constants,0,0,values,0,0);
            float* viewport=stackalloc float[6]{0,0,w,h,0,1};
            ((delegate* unmanaged<nint,uint,float*,void>)m[44])(deferred,1,viewport);
            ((delegate* unmanaged<nint,uint,void>)m[24])(deferred,4);
            ((delegate* unmanaged<nint,nint,nint,uint,void>)m[11])(deferred,vs,0,0);
            nint cb=constants;
            ((delegate* unmanaged<nint,uint,uint,nint*,void>)m[16])(deferred,0,1,&cb);
            var copy=(delegate* unmanaged<nint,nint,uint,uint,uint,uint,nint,uint,uint*,void>)m[46];
            var samplers=(delegate* unmanaged<nint,uint,uint,nint*,void>)m[10];
            float* zero=stackalloc float[4]{0,0,0,0};
            uint* box=stackalloc uint[6]{0,0,0,w,h,1};
            // Each pass sees only a single eye, including long diagonal searches at the seam.
            for(uint x=0;x<2*w;x+=w)
            {
                box[0]=x; box[3]=x+w;
                copy(deferred,color.Texture,0,0,0,0,source,0,box);
                ((delegate* unmanaged<nint,nint,float*,void>)m[50])(deferred,edges.Write,zero);
                nint s=point;samplers(deferred,0,1,&s);
                Pass(edgesPs,edges,color);
                s=linear;samplers(deferred,0,1,&s);
                Pass(weightsPs,weights,edges,area,search);
                Pass(resolvePs,resolved,color,weights);
                if(sharpness>0)Pass(sharpenPs,color,resolved);
                copy(deferred,destination,0,x,0,0,sharpness>0?color.Texture:resolved.Texture,0,null);
            }
            var finish=(delegate* unmanaged<nint,int,out nint,int>)m[114];
            var hr=finish(deferred,0,out var list);
            try
            {
                Marshal.ThrowExceptionForHR(hr);
                if(list==0)throw new InvalidOperationException("Empty D3D11 command list.");
                ((delegate* unmanaged<nint,nint,int,void>)(*(nint**)immediate)[58])(immediate,list,1);
            }
            finally { if(list!=0)Marshal.Release(list); }
        }
        public void Dispose(){while(owned.Count!=0)Marshal.Release(owned.Pop());}
    }
}
