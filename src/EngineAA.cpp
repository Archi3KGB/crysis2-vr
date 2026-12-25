#define NOMINMAX
#include <d3d11_4.h>
#include <dxgi1_4.h>
#include <string>
#include <wrl/client.h>
#include <cstdio>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <algorithm>
#include <memory>
#include "NgxStereo.h"
#include "Prepare.h"
#include "QualityMotion.h"
#include "EyeFlow.h"
#include "QualityFlow.h"
#include "MatchedAA.h"
#include "MatchedQuality.h"
#ifdef C2VR_MASK_CHECK
#include <vector>
#endif
#include "Horizon137.h"
#include "TrackNear.h"
#include "Fullscreen.h"
#include "Composite.h"
#include "Detail.h"
#include "Focus.h"
#include "Weight.h"
using Microsoft::WRL::ComPtr;
using Context=ID3D11DeviceContext;
using Texture=ID3D11Texture2D;
using SRV=ID3D11ShaderResourceView;
using Buffer=ID3D11Buffer;
using DrawFn=void(STDMETHODCALLTYPE*)(Context*,UINT,UINT);
using IndexedFn=void(STDMETHODCALLTYPE*)(Context*,UINT,UINT,INT);
namespace {
FILE* logFile;
int eye, frame;
bool probe, inside;
Context *active;
void** original;
void* dispatch[149];
template<class T> ComPtr<Texture> texture(T* view){
    ComPtr<ID3D11Resource> res; ComPtr<Texture> result;
    if(view){view->GetResource(&res);if(res)res.As(&result);}
    return result;
}
D3D11_TEXTURE2D_DESC desc(Texture* t){D3D11_TEXTURE2D_DESC d{};if(t)t->GetDesc(&d);return d;}
struct Inputs{
    SRV* views[6]{};
    ComPtr<Texture> t[6],dst;
    D3D11_TEXTURE2D_DESC d[6]{},out{};
    Inputs(Context* c){
        c->PSGetShaderResources(0,6,views);
        for(int i:{0,1,2,3,5}){t[i]=texture(views[i]);d[i]=desc(t[i].Get());}
        ComPtr<ID3D11RenderTargetView> r;c->OMGetRenderTargets(1,&r,nullptr);dst=texture(r.Get());out=desc(dst.Get());
    }
    ~Inputs(){for(auto v:views)if(v)v->Release();}
    bool full(int i)const{return d[i].Width==out.Width&&d[i].Height==out.Height;}
    bool tone()const{return full(0)&&d[0].Format==10&&d[1].Width==1&&d[1].Height==1&&d[1].Format==34&&full(5)&&d[5].Format==41;}
    bool velocity()const{return full(0)&&d[0].Format==28&&out.Format==10;}
    bool resolve()const{return full(0)&&full(1)&&full(2)&&full(3)&&d[0].Format==28&&d[1].Format==28&&d[2].Format==41&&d[3].Format==28;}
};
#include "EngineTemporal.inl"
using SetSamplers=void(STDMETHODCALLTYPE*)(Context*,UINT,UINT,ID3D11SamplerState* const*);
void STDMETHODCALLTYPE bindMaterial(Context* c,UINT base,UINT n,ID3D11SamplerState* const* states){
    if(c==active&&pipeAA&&pipeAA->lod.adjustment<0&&states&&base<16&&n<=16-base&&!inside)
        return pipeAA->lod.apply(c,pipeAA->d.Get(),base,n,states);
    reinterpret_cast<SetSamplers>(original[10])(c,base,n,states);
}
bool inspect(Context* c,bool indexed,UINT n,UINT start,INT base){
    Inputs a(c);
    return !indexed && process(c,a,n,start);
}
bool before(Context* c,bool indexed,UINT n,UINT start,INT base){
    if(indexed||n!=4||inside||!eye||c!=active)return false;
    inside=true;bool handled=false;auto slot=reinterpret_cast<void***>(c);*slot=original;
    try{handled=inspect(c,indexed,n,start,base);}catch(const std::exception& e){failed=true;fprintf(logFile,"disabled: %s\n",e.what());}
    *slot=dispatch;inside=false;return handled;
}
void STDMETHODCALLTYPE draw(Context* c,UINT n,UINT start){
    if(!before(c,false,n,start,0))(DrawFn(original[13]))(c,n,start);
}
#include "Sky136.inl"
void STDMETHODCALLTYPE indexedDraw(Context* c,UINT n,UINT start,INT base){
    if(n!=2400 || !drawSky136(c,n,start,base))
        (IndexedFn(original[12]))(c,n,start,base);
}
}
extern "C" void AAGpu(Context*,bool);
extern "C" bool AAConfigurePost(bool,float*);
static void configurePost(){
    if(!ready || draining)return;
    const bool temporal=enabled();
    float seen[4]={-1,-1,-1,-1};
    const bool ok=AAConfigurePost(temporal,seen);
    static int previous=-1;
    const int current=ok?int(mode):-2;
    if(previous!=current || seen[0]!=seen[1]){
        fprintf(logFile,"post frame=%d mode=%u q_ShaderPostProcess=%g->%g r_MotionBlur=%g shutter=%g ok=%d\n",
            frame,mode,seen[0],seen[1],seen[2],seen[3],int(ok));
        previous=current;
    }
    if(temporal && !ok)failed=true;
}
extern "C" void AABegin(void* context,int view){
    if(!context||view<1||view>2||active)return;
    if(view==1)frame++;nextView();
    if(!logFile){
        const wchar_t* path=_wgetenv(L"C2AA_LOG");
        logFile=_wfopen(path?path:L"engine-aa.log",L"w");
        if(!logFile){failed=true;return;}
        setvbuf(logFile,nullptr,_IONBF,0);
    }
    if(view==1)configurePost();
    probe=getenv("C2AA_TEST")!=nullptr;
    auto c=static_cast<Context*>(context);
    // Native OFF/SMAA never rewrite any draw, including native post passes.
    if(!enabled()){
        if(view==1)AAGpu(c,true);
        active=c;eye=view;return;
    }
    ComPtr<ID3D11DeviceContext4> current;
    if(FAILED(c->QueryInterface(IID_PPV_ARGS(&current)))||current.Get()!=c){failed=true;fprintf(logFile,"disabled: unsupported context\n");return;}
    auto slot=reinterpret_cast<void***>(c);
    original=*slot;if(frame<=2)fprintf(logFile,"view=%d frame=%d\n",view,frame);
    memcpy(dispatch,original,sizeof(dispatch));
    dispatch[13]=(void*)draw;
    dispatch[12]=(void*)indexedDraw;
    if(pipeAA&&pipeAA->lod.adjustment<0)dispatch[10]=(void*)bindMaterial;
    if(view==1)AAGpu(c,true); active=c;eye=view;*slot=dispatch;
}
extern "C" void AAEnd(){
    if(!active)return;
    auto slot=reinterpret_cast<void***>(active);
    if(*slot==dispatch)*slot=original;
    if(pipeAA&&pipeAA->lod.touched)pipeAA->lod.finish(active);
    if(eye==2){
        AAGpu(active,false);
        if(matched==3 && completed!=frame && (frame<=5||frame%90==0))
            fprintf(logFile,"skipped pair=%d motion=%d tone=%d\n",frame,int(haveMotion),pipeAA?pipeAA->submitted[1]:0);
        matched=0;
    }
    active=nullptr;eye=0;
}



extern "C" void AAProject(float* cam,int e){
    if(!enabled()||e<0||e>1)return;
    if(!e){
        matched=0;
        unsigned length=unsigned(std::round(8.*ow*oh/iw/ih));
        unsigned seq=(samples++%length)+1;
        jitter[0]=halton(seq,2);jitter[1]=halton(seq,3);
    }
    skyPosition[e][0]=cam[3];skyPosition[e][1]=cam[7];skyPosition[e][2]=cam[11];
    const float dx=2*jitter[0]*(-cam[17])/iw,dy=-2*jitter[1]*cam[19]/ih;
    cam[26]+=dx;cam[27]+=dx;cam[28]+=dy;cam[29]+=dy;
    matched|=1<<e;
}
#include "Controller.inl"
extern "C" void AAStop(){
    if(logFile && pipeAA)fprintf(logFile,"AA136 sky L/R %u/%u\n",pipeAA->skyCount[0],pipeAA->skyCount[1]);
    AAEnd();nextView();pipeAA.reset();stopController();
    if(logFile){fprintf(logFile,"frames=%d lastComplete=%d samples=%d\n",frame,completed,samples);fclose(logFile);logFile=nullptr;}
}

bool AAOutputReady(UINT w,UINT h,bool upscaled){
    return w==ow && h==oh && (mode<2 || (enabled() && pipeAA && completed==frame &&
           pipeAA->submitted[0]==frame && pipeAA->submitted[1]==frame && upscaled==(mode!=2)));
}
extern "C" void AAFrameSent(long long key,unsigned long long serial,unsigned w,unsigned h){
    static const bool proof=getenv("C2AA_PROOF")!=nullptr;
    if(proof)fprintf(logFile,"present key=%lld serial=%llu frame=%d mode=%u %ux%u->%ux%u gpu100=%u\n",key,serial,frame,mode,iw,ih,w,h,info.gpu100);
    if(mode<2||!enabled()||completed!=frame||!pipeAA||pipeAA->submitted[0]!=frame||pipeAA->submitted[1]!=frame)return;
    ++shown;
    if(shown<=3 || serial<=3 || serial%120==0 || proof)
        fprintf(logFile,"NGX sent key=%lld serial=%llu frame=%d L/R=%llu/%llu mode=%u %ux%u->%ux%u path=%s\n",
          key,serial,frame,evalL,evalR,mode,iw,ih,w,h,mode==2?"nativeTone":"highTone+composite");
}
extern "C" bool AAUpscaled(UINT* w,UINT* h){
    if(!enabled()||mode==2||!pipeAA||completed!=frame||!*w||*w!=iw||*h!=ih)return false;
    *w=ow;*h=oh;return true;
}
extern "C" bool AAPublish(void* dest,void* left,void* right){
    try{
        pipeAA->publish(static_cast<Texture*>(dest),static_cast<Texture*>(left),static_cast<Texture*>(right));
        return true;
    } catch(const std::exception& e){failed=true;fprintf(logFile,"publish disabled %s\n",e.what());return false;}
}
