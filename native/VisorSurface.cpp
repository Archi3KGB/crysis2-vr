#include <d3d11.h>
#include <d3dcompiler.h>
#include <stdio.h>
using View=ID3D11ShaderResourceView;
using Context=ID3D11DeviceContext;
using Bind=void(STDMETHODCALLTYPE*)(Context*,UINT,UINT,View*const*);
static Bind orig;
static Context* ctx;
static bool enabled,pending,wide,boot,firstCatalyst;
static ULONGLONG cradleStart;
static View *glow;
static unsigned hits;
static ID3D11ComputeShader* shader;
static ID3D11Buffer* params;
static ID3D11Texture2D *scene,*output;
static ID3D11UnorderedAccessView* uav;
static View *world,*hud;
static UINT width,height;
template<class T> static void drop(T*& x){if(x)x->Release();x=nullptr;}
static void clearImages(){drop(uav);drop(world);drop(scene);drop(output);width=height=0;}
static const char source[]=R"(
Texture2D<float4> scene:register(t0);
Texture2D<float4> hud:register(t1);
RWTexture2D<float4> result:register(u0);
cbuffer Placement:register(b0){float side;float span;float2 pad;};
[numthreads(8,8,1)]void main(uint3 p:SV_DispatchThreadID){
 uint w,h;result.GetDimensions(w,h);if(p.x>=w||p.y>=h)return;
 bool packed=side==0;
 if(packed)w/=2;
 float2 size=float2(w,h);
 float2 d=(float2(p.x%w,p.y)+.5)*2/size-1;
 float2 v=d; v.x+=packed?(p.x<w?.026:-.026):side;
 float2 uv=.5+.5*float2(atan(.45*v.x)/.45,v.y*rsqrt(1+.19*v.x*v.x))*size/(span*min(w,h));
 bool cradle=pad.y>0;
 uint a,b;hud.GetDimensions(a,b);
 // Spore1 only. Its 800x512 movie sits at the origin of the larger HUD.
 // Preserve the original full-field mapping on small lab render targets.
 bool dna=pad.x<0 && a>=800 && b>=512;
 if(dna)uv=.5+.5*float2(atan(.45*v.x)/.45,v.y*rsqrt(1+.19*v.x*v.x))*size/(float2(1.08,.6912)*min(w,h));
 if(cradle)uv=.5+.5*float2(atan(.45*v.x)/.45,v.y*rsqrt(1+.19*v.x*v.x))*size/(float2(.78,.50)*min(w,h));
 float2 margin=min(uv,1-uv);
 float fade=smoothstep(0,span>1?.12:.045,min(margin.x,margin.y))*(1-smoothstep(.80,1.,max(abs(d.x),abs(d.y))));
 // Both boot overlays occupy the upper-left 800x512 of a full-size HUD.
 // Keep smaller preview targets bounded and leave full-field effects alone.
 if(pad.x>0 || dna)uv*=min(float2(1,1),float2(800,512)/float2(a,b));
 float2 q=clamp(uv*float2(a,b)-.5,0,float2(a,b)-1.01);
 int2 i=int2(q);float2 f=frac(q);
 float3 ink=lerp(lerp(hud[i],hud[i+int2(1,0)],f.x),lerp(hud[i+int2(0,1)],hud[i+1],f.x),f.y).rgb;
 float4 c=scene[p.xy];
 if(cradle){
  float dim=smoothstep(0,.32,pad.y)*(1-smoothstep(7.50,8.,pad.y));
  c.rgb*=1-.54*dim;
  c.rgb+=fade*(1-c.rgb)*saturate((ink-.008)*1.65);
 }else c.rgb+=fade*(1-c.rgb)*saturate((ink-.008)*(pad.x>0 || dna?1.55:.95));
 result[p.xy]=c;
})";
static bool setup(UINT w,UINT h){
 if(width==w&&height==h&&uav)return true;
 clearImages();
 ID3D11Device* d=nullptr;ctx->GetDevice(&d);
 if(!shader){
  ID3DBlob* blob=nullptr;
  if(SUCCEEDED(D3DCompile(source,sizeof(source)-1,nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&blob,nullptr)))
   d->CreateComputeShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&shader);
  drop(blob);
 }
 if(!params){D3D11_BUFFER_DESC b={};b.ByteWidth=16;b.BindFlags=D3D11_BIND_CONSTANT_BUFFER;d->CreateBuffer(&b,nullptr,&params);}
 D3D11_TEXTURE2D_DESC t={};t.Width=w;t.Height=h;t.ArraySize=t.MipLevels=t.SampleDesc.Count=1;
 t.Format=DXGI_FORMAT_R8G8B8A8_UNORM;t.BindFlags=D3D11_BIND_SHADER_RESOURCE;
 if(SUCCEEDED(d->CreateTexture2D(&t,nullptr,&scene)))d->CreateShaderResourceView(scene,nullptr,&world);
 t.BindFlags=D3D11_BIND_UNORDERED_ACCESS;
 if(SUCCEEDED(d->CreateTexture2D(&t,nullptr,&output)))d->CreateUnorderedAccessView(output,nullptr,&uav);
 d->Release();
 if(!shader||!params||!world||!uav){clearImages();return false;}
 width=w;height=h;return true;
}
// CryEngine binds its HUD, three quarter-resolution glow passes, then the
// same HUD with the second glow texture. Track identities only, never read
// a saved view unless it has its own reference or is currently being bound.
struct Pass{View* v;UINT w,h;};
static Pass prev[4];
static void STDMETHODCALLTYPE intercept(Context* c,UINT slot,UINT count,View*const* views){
 if(enabled && c==ctx && slot<2 && count && views){
  if(glow && slot==1 && views[0]==glow && count==1){
   glow=nullptr;View* empty=nullptr;orig(c,slot,1,&empty);return;
  }
  if(slot==0 && views[0]){
   View* v=views[0];D3D11_SHADER_RESOURCE_VIEW_DESC vd;v->GetDesc(&vd);
   if(vd.ViewDimension==D3D11_SRV_DIMENSION_TEXTURE2D && vd.Format==DXGI_FORMAT_R8G8B8A8_UNORM){
    ID3D11Resource* res=nullptr;v->GetResource(&res);D3D11_TEXTURE2D_DESC t;
    ((ID3D11Texture2D*)res)->GetDesc(&t);res->Release();
    if(t.BindFlags&D3D11_BIND_RENDER_TARGET){
     bool match=prev[0].v==v && count==1 && t.Width>=256 && t.Height>=256 && prev[1].v!=prev[2].v && prev[2].v!=prev[3].v;
     for(int k=1;k<=3&&match;k++)match=prev[k].w==t.Width/4 && prev[k].h==t.Height/4;
     if(match && uav){
      glow=prev[2].v;drop(hud);hud=v;hud->AddRef();pending=true;memset(prev,0,sizeof(prev));
      View* empty=nullptr;orig(c,slot,1,&empty);return;
     }
     for(int k=0;k<3;k++)prev[k]=prev[k+1];prev[3]={v,t.Width,t.Height};
    }
   }
  }
 }
 orig(c,slot,count,views);
}
extern "C" void* VisorIntercept(void* context){
 ctx=(Context*)context;orig=(Bind)(*(void***)context)[8];return (void*)intercept;
}
extern "C" void VisorFrame(bool show,bool large,bool opening,bool firstSpore){
 firstCatalyst=show && firstSpore;
 if(show && opening && large && !(enabled && boot && wide))cradleStart=GetTickCount64();
 boot=opening;
 wide=large;
 if(enabled!=show){
  enabled=show;memset(prev,0,sizeof(prev));hits=0;
  if(!show){pending=false;glow=nullptr;drop(hud);clearImages();}
 }
}
static void* compose(void* input,float side,UINT w,UINT h,UINT fmt){
 if(!enabled&&!pending)return input;
 memset(prev,0,sizeof(prev));glow=nullptr;
 bool ready=fmt==28 && setup(w,h);
 if(!pending)return input;
 pending=false;
 if(!ready){drop(hud);return input;}
 auto c=ctx;
 ID3D11ComputeShader* cs=nullptr;ID3D11Buffer* cb=nullptr;View* old[2]={};ID3D11UnorderedAccessView* saved=nullptr;
 c->CSGetShader(&cs,nullptr,nullptr);c->CSGetConstantBuffers(0,1,&cb);c->CSGetShaderResources(0,2,old);c->CSGetUnorderedAccessViews(0,1,&saved);
 c->CopyResource(scene,(ID3D11Texture2D*)input);
 float cradleTime=boot&&wide?float(GetTickCount64()-cradleStart+1)*.001f:0.f;
 float data[4]={side,boot?.64f:(wide?1.18f:.82f),boot?1.f:(firstCatalyst?-1.f:0.f),cradleTime};c->UpdateSubresource(params,0,nullptr,data,0,0);
 View* pair[]={world,hud};
 c->CSSetShader(shader,nullptr,0);c->CSSetConstantBuffers(0,1,&params);
 c->CSSetShaderResources(0,2,pair);c->CSSetUnorderedAccessViews(0,1,&uav,nullptr);
 c->Dispatch((w+7)/8,(h+7)/8,1);
 c->CSSetUnorderedAccessViews(0,1,&saved,nullptr);c->CSSetShaderResources(0,2,old);
 c->CSSetConstantBuffers(0,1,&cb);c->CSSetShader(cs,nullptr,0);
 drop(cs);drop(cb);drop(old[0]);drop(old[1]);drop(saved);drop(hud);hits++;
 return output;
}
extern "C" void VisorPair(void* input,UINT w,UINT h,UINT fmt){
 void* image=compose(input,0,2*w,h,fmt);
 if(image!=input){ctx->CopyResource((ID3D11Resource*)input,output);hits++;}
}
extern "C" void* VisorCopy(void* input,bool left,UINT w,UINT h,UINT fmt){
 return compose(input,left?-.026f:.026f,w,h,fmt);
}
extern "C" unsigned VisorCount(){return hits;}
extern "C" void VisorDone(){enabled=false;drop(hud);clearImages();drop(shader);drop(params);}
