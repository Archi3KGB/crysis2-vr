#include "ProjectId.h"
#pragma once
#include <d3d11.h>
#include <wrl/client.h>
#include <cmath>
#include <cstdio>
#include <cstdint>
#include <stdexcept>
#include <nvsdk_ngx.h>
#include <nvsdk_ngx_helpers.h>
#include <nvsdk_ngx_helpers_d3d.h>

namespace aa {
using Microsoft::WRL::ComPtr;
inline void check(NVSDK_NGX_Result r,const char* where) {
    if(NVSDK_NGX_FAILED(r)) { std::fprintf(stderr,"%s NGX 0x%08x\n",where,unsigned(r)); throw std::runtime_error(where); }
}
struct Runtime {
    ID3D11Device* device;
    NVSDK_NGX_Parameter* caps=nullptr;
    Runtime(ID3D11Device* d,const wchar_t* storage):device(d) {
        check(NVSDK_NGX_D3D11_Init_with_ProjectID(C2_PROJECT_ID,
            NVSDK_NGX_ENGINE_TYPE_CUSTOM,"C2VR-DX11-1",storage,d),"Init");
        try {
            check(NVSDK_NGX_D3D11_GetCapabilityParameters(&caps),"Capabilities");
            int available=0;
            check(caps->Get(NVSDK_NGX_Parameter_SuperSampling_Available,&available),"DLSS availability");
            if(!available) throw std::runtime_error("DLSS unavailable");
        } catch(...) {stop();throw;}
    }
    Runtime(const Runtime&)=delete;
    void stop(){ if(caps) NVSDK_NGX_D3D11_DestroyParameters(caps); NVSDK_NGX_D3D11_Shutdown1(device); }
    ~Runtime(){stop();}
};
struct Config {
    unsigned width,height,outWidth,outHeight;
    NVSDK_NGX_PerfQuality_Value mode;
    NVSDK_NGX_DLSS_Hint_Render_Preset preset;
    bool reverseZ;
};
inline Config optimal(Runtime& runtime, unsigned w,unsigned h,NVSDK_NGX_PerfQuality_Value mode,
        NVSDK_NGX_DLSS_Hint_Render_Preset preset,bool reverseZ=false) {
    Config cfg{w,h,w,h,mode,preset,reverseZ};
    if(mode!=NVSDK_NGX_PerfQuality_Value_DLAA) {
        unsigned maxW=0,maxH=0,minW=0,minH=0; float sharp=0;
        check(NGX_DLSS_GET_OPTIMAL_SETTINGS(runtime.caps,w,h,mode,&cfg.width,&cfg.height,
            &maxW,&maxH,&minW,&minH,&sharp),"OptimalSettings");
    }
    if(!cfg.width || !cfg.height || cfg.width>w || cfg.height>h || w>16384 || h>16384)
        throw std::runtime_error("Invalid render dimensions");
    return cfg;
}
// One completed pre-tonemap view. Velocity is current to previous in input pixels,
// without jitter. The producer must supply deformation and rigid motion as well as camera motion.
struct View {
    ID3D11Texture2D *hdr,*depth,*velocity,*exposure,*output;
    float jitterX,jitterY,preExposure;
    uint64_t frame;
    unsigned eye;
    bool hasObjectMotion, projectionJitterApplied, preUiHdr;
    ID3D11Texture2D* bias=nullptr;
};
struct Feature {
    NVSDK_NGX_Handle* handle=nullptr;
    NVSDK_NGX_Parameter* params=nullptr;
    uint64_t last=0;
    void create(ID3D11DeviceContext* ctx,const Config& cfg) {
        check(NVSDK_NGX_D3D11_AllocateParameters(&params),"Eye parameters");
        const char* hint=cfg.mode==NVSDK_NGX_PerfQuality_Value_DLAA ? NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_DLAA :
          cfg.mode==NVSDK_NGX_PerfQuality_Value_MaxQuality ? NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Quality :
          cfg.mode==NVSDK_NGX_PerfQuality_Value_Balanced ? NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Balanced :
          cfg.mode==NVSDK_NGX_PerfQuality_Value_UltraPerformance ? NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_UltraPerformance :
          cfg.mode==NVSDK_NGX_PerfQuality_Value_UltraQuality ? NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_UltraQuality :
          NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Performance;
        if(cfg.preset!=NVSDK_NGX_DLSS_Hint_Render_Preset_Default) params->Set(hint, unsigned(cfg.preset));
        NVSDK_NGX_DLSS_Create_Params p{};
        p.Feature={cfg.width,cfg.height,cfg.outWidth,cfg.outHeight,cfg.mode};
        p.InFeatureCreateFlags=NVSDK_NGX_DLSS_Feature_Flags_IsHDR|NVSDK_NGX_DLSS_Feature_Flags_MVLowRes|
            (cfg.reverseZ ? NVSDK_NGX_DLSS_Feature_Flags_DepthInverted:0);
        check(NGX_D3D11_CREATE_DLSS_EXT(ctx,&handle,params,&p),"Create eye");
    }
    ~Feature(){ if(handle)NVSDK_NGX_D3D11_ReleaseFeature(handle); if(params)NVSDK_NGX_D3D11_DestroyParameters(params); }
};
class Stereo {
    ID3D11DeviceContext* ctx;
    Config cfg;
    Feature eye[2];
    bool dirty=true;
    static bool valid(ID3D11Texture2D* tex,UINT w,UINT h,DXGI_FORMAT format,UINT binding) {
        if(!tex) return false;
        D3D11_TEXTURE2D_DESC d{}; tex->GetDesc(&d);
        return d.Width==w && d.Height==h && d.ArraySize==1 && d.SampleDesc.Count==1 &&
            d.Format==format && (d.BindFlags&binding)==binding;
    }
    bool ready(const View& v)const {
        return v.frame && v.hasObjectMotion && v.projectionJitterApplied && v.preUiHdr &&
            std::abs(v.jitterX)<=0.5f && std::abs(v.jitterY)<=0.5f && v.preExposure>0 && std::isfinite(v.preExposure) &&
            valid(v.hdr,cfg.width,cfg.height,DXGI_FORMAT_R16G16B16A16_FLOAT,D3D11_BIND_SHADER_RESOURCE) &&
            valid(v.depth,cfg.width,cfg.height,DXGI_FORMAT_R32_FLOAT,D3D11_BIND_SHADER_RESOURCE) &&
            valid(v.velocity,cfg.width,cfg.height,DXGI_FORMAT_R16G16_FLOAT,D3D11_BIND_SHADER_RESOURCE) &&
            valid(v.exposure,1,1,DXGI_FORMAT_R32_FLOAT,D3D11_BIND_SHADER_RESOURCE) &&
            valid(v.output,cfg.outWidth,cfg.outHeight,DXGI_FORMAT_R16G16B16A16_FLOAT,D3D11_BIND_UNORDERED_ACCESS);
    }
public:
    Stereo(ID3D11DeviceContext* c, Config config):ctx(c),cfg(config){
        for(auto& e:eye)e.create(c,cfg);
        if(!eye[0].handle || !eye[1].handle || eye[0].handle==eye[1].handle)throw std::runtime_error("Shared NGX history");
    }
    Stereo(const Stereo&)=delete;
    // Synchronous eye passes can reuse scratch resources on one immediate context.
    // The publisher consumes only completed pairs and drops both views on a gap.
    bool evaluateEye(const View& v,float frameMs,bool cut) {
        if(v.eye>1||!ready(v)||v.hdr==v.output||!(frameMs>0)||!std::isfinite(frameMs)) {dirty=true;return false;}
        if(!v.eye){
            if(eye[0].last==v.frame)return false;
            resetPair=dirty||cut||frameMs>150||v.frame!=eye[0].last+1||v.frame!=eye[1].last+1;
            dirty=true;pending=0;
            submit(eye[0],v,frameMs,resetPair);
            pending=v.frame;
            return true;
        }
        if(!pending||v.frame!=pending){dirty=true;return false;}
        pending=0;
        submit(eye[1],v,frameMs,resetPair);
        dirty=false;
        return true;
    }
private:
    uint64_t pending=0;
    bool resetPair=true;
    void submit(Feature& e,const View& v,float frameMs,bool reset) {
            NVSDK_NGX_D3D11_DLSS_Eval_Params p{};
            p.Feature.pInColor=v.hdr; p.Feature.pInOutput=v.output;
            p.pInDepth=v.depth; p.pInMotionVectors=v.velocity; p.pInExposureTexture=v.exposure;
        p.pInBiasCurrentColorMask=v.bias;
            p.InRenderSubrectDimensions={cfg.width,cfg.height};
            // AAProject moves the frustum. The measured HDR image shift in input pixels has the opposite sign.
            p.InJitterOffsetX=-v.jitterX;p.InJitterOffsetY=-v.jitterY;
            p.InMVScaleX=p.InMVScaleY=1.f; p.InReset=reset;
            p.InPreExposure=v.preExposure;p.InExposureScale=1;p.InFrameTimeDeltaInMsec=frameMs;
            check(NGX_D3D11_EVALUATE_DLSS_EXT(ctx,e.handle,e.params,&p),"Evaluate eye");
            e.last=v.frame;
    }
public:
    bool evaluate(const View (&views)[2],float frameMs,bool cut) {
        const auto& l=views[0]; const auto& r=views[1];
        if(!ready(l)||!ready(r)||l.eye!=0||r.eye!=1||l.frame!=r.frame||l.hdr==r.hdr||l.depth==r.depth||
            l.velocity==r.velocity || l.output==r.output || l.output==l.hdr || r.output==r.hdr ||
            l.output==r.hdr || r.output==l.hdr || l.jitterX!=r.jitterX||l.jitterY!=r.jitterY||
            !(frameMs>0) || !std::isfinite(frameMs)) {dirty=true;return false;}
        if(!dirty && !cut && eye[0].last==l.frame && eye[1].last==r.frame) return false;
        bool reset=dirty||cut||frameMs>150||l.frame!=eye[0].last+1||r.frame!=eye[1].last+1;
        dirty=true;
        for(int i=0;i<2;++i) {
            auto& e=eye[i]; const auto& v=views[i];
            submit(e,v,frameMs,reset);
        }
        dirty=false;
        return true;
    }
};
}
