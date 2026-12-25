using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

internal static unsafe partial class Program
{
    private static LayerMixer mixer;
    private static int SubmitLimited(nint session,EndInfo* end,nint local,nint head)
    {
        if(!nativePimax || end->LayerCount<=maxLayers) return xrEndFrame(session,end);
        if(mixer==null) return -24;
        return mixer.Submit(session,end,local,head);
    }

    // Keep private GPU copies only for runtimes where a frame can exceed the layer limit.
    // Never sample a swapchain after releasing it to OpenXR.
    private sealed class LayerMixer : IDisposable
    {
        private readonly nint instance,device,ctx;
        private sealed class Snapshot
        {
            public nint Texture,View;
            public uint W,H,Format;
            public void Close(){Free(ref View);Free(ref Texture);}
        }
        private readonly Dictionary<nint,Snapshot> sources=new();
        private nint result,vertex,pixel,constant,sampler,blend;
        private SwapImage[] images;
        private uint width,height,format;
        private int last;
        public LayerMixer(nint instance,nint device,nint context)
        {this.instance=instance;this.device=device;ctx=context;mixer=this;}
        private static void Free(ref nint p){if(p!=0)Marshal.Release(p);p=0;}
        public void Forget(nint key){if(sources.Remove(key,out var src))src.Close();}
        public void Keep(nint key,nint image,uint negotiated)
        {
            if(!sources.TryGetValue(key,out var src))
            {
                uint* desc=stackalloc uint[11];
                ((delegate* unmanaged<nint,uint*,void>)(*(nint**)image)[10])(image,desc);
                desc[4]=negotiated;
                src=new Snapshot{W=desc[0],H=desc[1],Format=desc[4]};
                desc[7]=0;desc[8]=8;desc[9]=desc[10]=0;
                nint tex=0;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint,uint*,nint,nint*,int>)(*(nint**)device)[5])(device,desc,0,&tex));
                src.Texture=tex;sources.Add(key,src);
            }
            ((delegate* unmanaged<nint,nint,nint,void>)(*(nint**)ctx)[47])(ctx,src.Texture,image);
        }
        private nint View(nint tex,int method)
        {
            nint dest=0;
            uint* rtv=stackalloc uint[5]{format,4,0,0,0};
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint,nint,nint,nint*,int>)(*(nint**)device)[method])(device,tex,method==9?(nint)rtv:0,&dest));
            return dest;
        }
        private void Output(nint session,uint w,uint h,uint f)
        {
            if(result!=0 && width==w && height==h && format==f)return;
            if(result!=0){xrDestroySwapchain(result);result=0;}
            var info=new SwapchainInfo{Type=9,Usage=ImageUsage,Format=f,Samples=1,Width=w,Height=h,Faces=1,ArraySize=1,Mips=1};
            Check(xrCreateSwapchain(session,&info,out result),"Pimax combined image",instance);
            Check(xrEnumerateSwapchainImages(result,0,out uint count,null),"Count combined images",instance);
            if(count==0 || count>64)throw new InvalidOperationException("Invalid combined swapchain.");
            images=new SwapImage[count];
            for(int i=0;i<count;i++)images[i].Type=1000027001;
            fixed(SwapImage* p=images)Check(xrEnumerateSwapchainImages(result,count,out count,p),"Combined images",instance);
            width=w;height=h;format=f;
        }
        [DllImport("d3dcompiler_47.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
        static extern int D3DCompile(byte[] data,nuint length,nint file,nint defs,nint include,string entry,string target,uint flags,uint flags2,out nint code,out nint errors);
        private nint Shader(bool vs)
        {
            const string code=@"
cbuffer C : register(b0){ float4 pos[4];float4 rect;float4 alphaMode; };
struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD;};
V vert(uint i:SV_VertexID){
    V o;o.p=pos[i];o.uv=rect.xy+rect.zw*float2(i&1,i>>1);return o;
}
Texture2D panel;SamplerState linearClamp;
float4 frag(V v):SV_Target{
    float4 c=panel.Sample(linearClamp,v.uv);
    if(alphaMode.x<0.5)c.a=1;
    if(alphaMode.y>0.5)c.rgb*=c.a;
    return c;
}";
            byte[] bytes=Encoding.ASCII.GetBytes(code);
            int hr=D3DCompile(bytes,(nuint)bytes.Length,0,0,0,vs?"vert":"frag",vs?"vs_5_0":"ps_5_0",0,0,out var bin,out var err);
            try{
                if(hr<0)throw new COMException("Pimax overlay shader failed",hr);
                var data=((delegate* unmanaged<nint,nint>)(*(nint**)bin)[3])(bin);
                var size=((delegate* unmanaged<nint,nuint>)(*(nint**)bin)[4])(bin);
                nint shader=0;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint,nint,nuint,nint,nint*,int>)(*(nint**)device)[vs?12:15])(device,data,size,0,&shader));
                return shader;
            }finally{Free(ref bin);Free(ref err);}
        }
        private nint State(uint* desc,int method)
        {
            nint x=0;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint,uint*,nint*,int>)(*(nint**)device)[method])(device,desc,&x));return x;
        }
        private void Init()
        {
            if(constant!=0)return;
            vertex=Shader(true);pixel=Shader(false);
            uint* s=stackalloc uint[13]{0x15,3,3,3,0,1,1,0,0,0,0,0,0};
            sampler=State(s,23);
            uint* b=stackalloc uint[66];new Span<uint>(b,66).Clear();
            b[2]=1;b[3]=b[6]=2;b[4]=b[7]=6;b[5]=b[8]=1;b[9]=15;
            blend=State(b,20);
            uint* cb=stackalloc uint[6]{96,0,4,0,0,0};nint buf=0;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint,uint*,nint,nint*,int>)(*(nint**)device)[3])(device,cb,0,&buf));
            constant=buf;
        }
        private void Slot(int method,nint value)=>((delegate* unmanaged<nint,uint,uint,nint*,void>)(*(nint**)ctx)[method])(ctx,0,1,&value);
        private void Bind(int method,nint value)=>((delegate* unmanaged<nint,nint,nint,uint,void>)(*(nint**)ctx)[method])(ctx,value,0,0);
        private void Target(nint view)=>((delegate* unmanaged<nint,uint,nint*,nint,void>)(*(nint**)ctx)[33])(ctx,1,&view,0);
        private void Blend(nint state)=>((delegate* unmanaged<nint,nint,nint,uint,void>)(*(nint**)ctx)[35])(ctx,state,0,uint.MaxValue);
        private static Quaternion Rot(Pose p)=>new(p.Qx,p.Qy,p.Qz,p.Qw);
        private static Vector3 Pos(Pose p)=>new(p.X,p.Y,p.Z);
        private void Draw(Quad q,ProjectionView eye,Pose origin)
        {
            var sub=q.Image;
            if(!sources.TryGetValue(sub.Swapchain,out var src))throw new InvalidOperationException("Overlay image missing");
            if(src.View==0)src.View=View(src.Texture,7);
            var inv=Quaternion.Inverse(Rot(eye.Pose));
            var center=Vector3.Transform(Pos(origin)+Vector3.Transform(Pos(q.Pose),Rot(origin))-Pos(eye.Pose),inv);
            var rot=inv*Rot(origin)*Rot(q.Pose);
            float l=MathF.Tan(eye.Left),r=MathF.Tan(eye.Right),u=MathF.Tan(eye.Up),d=MathF.Tan(eye.Down);
            Vector4* args=stackalloc Vector4[6];
            for(int i=0;i<4;i++){
                var corner=center+Vector3.Transform(new Vector3(((i&1)-.5f)*q.Width,(.5f-(i>>1))*q.Height,0),rot);
                float w=-corner.Z;
                args[i]=new((2*corner.X-(l+r)*w)/(r-l),(2*corner.Y-(d+u)*w)/(u-d),w*.5f,w);
            }
            args[4]=new((float)sub.X/src.W,(float)sub.Y/src.H,(float)sub.Width/src.W,(float)sub.Height/src.H);
            args[5]=new((q.Flags&2)!=0?1:0,(q.Flags&4)!=0?1:0,0,0);
            float* port=stackalloc float[6]{eye.Image.X,eye.Image.Y,eye.Image.Width,eye.Image.Height,0,1};
            var c=*(nint**)ctx;
            ((delegate* unmanaged<nint,uint,float*,void>)c[44])(ctx,1,port);
            ((delegate* unmanaged<nint,nint,uint,nint,Vector4*,uint,uint,void>)c[48])(ctx,constant,0,0,args,0,0);
            Slot(8,src.View);
            ((delegate* unmanaged<nint,uint,uint,void>)c[13])(ctx,4,0);
        }
        public int Submit(nint session, EndInfo* end,nint local,nint head)
        {
            nint* list=(nint*)end->Layers;
            var first=(ProjectionLayer*)list[0];
            ProjectionView* eyes=stackalloc ProjectionView[2];
            ProjectionLayer layer=new(){Type=35,Space=local,Count=2,Views=eyes};
            Snapshot scene=null;
            int start=0;
            if(first->Type==35)
            {
                if(first->Count!=2 || first->Space!=local)return -23;
                layer=*first;layer.Views=eyes;
                for(int i=0;i<2;i++)eyes[i]=first->Views[i];
                if(eyes[0].Image.Swapchain!=eyes[1].Image.Swapchain || !sources.TryGetValue(eyes[0].Image.Swapchain,out scene))return -23;
                Output(session,scene.W,scene.H,scene.Format);
                start=1;
            }
            else
            {
                // Cinema and scopes are built from quads, with no underlying projection.
                EyeView* e=stackalloc EyeView[2];e[0]=e[1]=new EyeView{Type=7};
                ViewLocateInfo info=new(){Type=6,Configuration=2,DisplayTime=end->DisplayTime,Space=local};
                ViewState st=new(){Type=11};
                if(xrLocateViews(session,&info,&st,2,out uint count,e)!=0 || count!=2 || (st.Flags&3)!=3)return -23;
                Output(session,3072,1536,sources[((Quad*)list[0])->Image.Swapchain].Format);
                for(int i=0;i<2;i++)eyes[i]=new(){Type=48,Pose=e[i].Pose,Left=e[i].Left,Right=e[i].Right,Up=e[i].Up,Down=e[i].Down,
                    Image=new(){X=1536*i,Width=1536,Height=1536}};
            }
            Location location=new(){Type=42};
            bool headValid=xrLocateSpace(head,local,end->DisplayTime,&location)==0 && (location.Flags&3)==3;
            Init();
            FrameInfo acquire=new(){Type=55};
            Check(xrAcquireSwapchainImage(result,&acquire,out uint index),"Acquire combined",instance);
            WaitImage wait=new(){Type=56,Timeout=long.MaxValue};
            Check(xrWaitSwapchainImage(result,&wait),"Wait combined",instance);
            nint rtv=0;
            try{
                nint image=images[index].Texture;
                var c=*(nint**)ctx;
                rtv=View(image,9);
                if(scene!=null)((delegate* unmanaged<nint,nint,nint,void>)c[47])(ctx,image,scene.Texture);
                else{
                    float* black=stackalloc float[4]{0,0,0,1};
                    ((delegate* unmanaged<nint,nint,float*,void>)c[50])(ctx,rtv,black);
                }
                Target(rtv); Blend(blend);
                Bind(11,vertex); Bind(9,pixel); Slot(7,constant); Slot(16,constant); Slot(10,sampler);
                ((delegate* unmanaged<nint,uint,void>)c[24])(ctx,5);
                for(int eye=0;eye<2;eye++){
                    eyes[eye].Image.Swapchain=result;
                    for(int j=start;j<end->LayerCount;j++){
                        Quad q=*(Quad*)list[j];
                        if(q.Type!=36 || (q.Space!=head && q.Space!=local))return -23;
                        if(q.Eye!=0 && q.Eye!=eye+1)continue;
                        if(q.Space==head && !headValid)continue;
                        Draw(q,eyes[eye],q.Space==head?location.Pose:new Pose{Qw=1});
                    }
                }
            }finally{
                Target(0); Blend(0); Slot(8,0);Slot(10,0); Slot(7,0);Slot(16,0);Bind(11,0);Bind(9,0);
                Free(ref rtv);
                FrameInfo release=new(){Type=57};
                Check(xrReleaseSwapchainImage(result,&release),"Release combined",instance);
            }
            nint combined=(nint)(&layer);
            EndInfo actual=*end; actual.LayerCount=1; actual.Layers=(nint)(&combined);
            int code=xrEndFrame(session,&actual);
            if(last!=end->LayerCount || code<0){
                Console.WriteLine($"Pimax combined {end->LayerCount} layers to stereo, budget={maxLayers} size={width}x{height} result={code}");
                last=(int)end->LayerCount;
            }
            return code;
        }
        public void Dispose()
        {
            mixer=null;
            if(result!=0)xrDestroySwapchain(result);
            foreach(var src in sources.Values)src.Close();
            Free(ref vertex);Free(ref pixel);Free(ref constant);Free(ref sampler);Free(ref blend);
        }
    }
}
