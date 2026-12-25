#define NOMINMAX
#include <d3d11_1.h>
#include <wrl/client.h>
#include <memory>
#include <algorithm>
#include "AreaTex.h"
#include "SearchTex.h"
#include "Triangle.h"
#include "Edges.h"
#include "Weights.h"
#include "Resolve.h"
#include "Sharpen.h"
using Microsoft::WRL::ComPtr;

namespace {
void require(HRESULT hr) { if (FAILED(hr)) throw hr; }
struct Surface {
    ComPtr<ID3D11Texture2D> texture;
    ComPtr<ID3D11ShaderResourceView> srv;
    ComPtr<ID3D11RenderTargetView> rtv;
    void create(ID3D11Device* d,UINT w,UINT h,DXGI_FORMAT format,const BYTE* data=nullptr,UINT pitch=0) {
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width=w; desc.Height=h; desc.ArraySize=desc.MipLevels=desc.SampleDesc.Count=1;
        desc.Format=format;
        desc.Usage=data ? D3D11_USAGE_IMMUTABLE : D3D11_USAGE_DEFAULT;
        desc.BindFlags=D3D11_BIND_SHADER_RESOURCE | (data ? 0 : D3D11_BIND_RENDER_TARGET);
        D3D11_SUBRESOURCE_DATA init{data,pitch,0};
        require(d->CreateTexture2D(&desc,data ? &init : nullptr,&texture));
        require(d->CreateShaderResourceView(texture.Get(),nullptr,&srv));
        if(!data) require(d->CreateRenderTargetView(texture.Get(),nullptr,&rtv));
    }
};
DXGI_FORMAT family(DXGI_FORMAT f) {
    if(f>=DXGI_FORMAT_R8G8B8A8_TYPELESS && f<=DXGI_FORMAT_R8G8B8A8_UNORM_SRGB) return DXGI_FORMAT_R8G8B8A8_UNORM;
    if(f==DXGI_FORMAT_B8G8R8A8_TYPELESS || f==DXGI_FORMAT_B8G8R8A8_UNORM_SRGB || f==DXGI_FORMAT_B8G8R8A8_UNORM)
        return DXGI_FORMAT_B8G8R8A8_UNORM;
    return DXGI_FORMAT_UNKNOWN;
}
struct Pipeline {
    ComPtr<ID3D11DeviceContext1> ctx;
    ComPtr<ID3DDeviceContextState> state;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> edgePS,weightPS,resolvePS,sharpPS;
    ComPtr<ID3D11SamplerState> point,linear;
    ComPtr<ID3D11Buffer> constants;
    Surface color,edges,weights,resolved,area,search;
    UINT w,h;
    DXGI_FORMAT fmt;
    int previous=-1;
    Pipeline(ID3D11Device* device, ID3D11DeviceContext* context, UINT width, UINT height, DXGI_FORMAT format)
        : w(width/2), h(height), fmt(family(format)) {
        if(width%2 || !w || !h || fmt==DXGI_FORMAT_UNKNOWN) throw E_INVALIDARG;
        ComPtr<ID3D11Device1> d;
        require(device->QueryInterface(IID_PPV_ARGS(&d)));
        require(context->QueryInterface(IID_PPV_ARGS(&ctx)));
        D3D_FEATURE_LEVEL level=d->GetFeatureLevel();
        require(d->CreateDeviceContextState(0,&level,1,D3D11_SDK_VERSION,__uuidof(ID3D11Device),nullptr,&state));
        require(d->CreateVertexShader(codeTriangle,sizeof(codeTriangle),nullptr,&vs));
        require(d->CreatePixelShader(codeEdges,sizeof(codeEdges),nullptr,&edgePS));
        require(d->CreatePixelShader(codeWeights,sizeof(codeWeights),nullptr,&weightPS));
        require(d->CreatePixelShader(codeResolve,sizeof(codeResolve),nullptr,&resolvePS));
        require(d->CreatePixelShader(codeSharpen,sizeof(codeSharpen),nullptr,&sharpPS));
        D3D11_SAMPLER_DESC s{};
        s.AddressU=s.AddressV=s.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;
        s.MaxAnisotropy=1; s.ComparisonFunc=D3D11_COMPARISON_NEVER;
        s.Filter=D3D11_FILTER_MIN_MAG_MIP_POINT;
        require(d->CreateSamplerState(&s,&point));
        s.Filter=D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT;
        require(d->CreateSamplerState(&s,&linear));
        D3D11_BUFFER_DESC cb{}; cb.ByteWidth=32; cb.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        require(d->CreateBuffer(&cb,nullptr,&constants));
        area.create(d.Get(),AREATEX_WIDTH,AREATEX_HEIGHT,DXGI_FORMAT_R8G8_UNORM,areaTexBytes,AREATEX_PITCH);
        search.create(d.Get(),SEARCHTEX_WIDTH,SEARCHTEX_HEIGHT,DXGI_FORMAT_R8_UNORM,searchTexBytes,SEARCHTEX_PITCH);
        color.create(d.Get(),w,h,fmt);
        edges.create(d.Get(),w,h,DXGI_FORMAT_R8G8_UNORM);
        weights.create(d.Get(),w,h,DXGI_FORMAT_R8G8B8A8_UNORM);
        resolved.create(d.Get(),w,h,fmt);
    }
    void pass(ID3D11PixelShader* ps,Surface& out,Surface& a,Surface* b=nullptr,Surface* c=nullptr) {
        ID3D11ShaderResourceView* inputs[]={a.srv.Get(),b?b->srv.Get():nullptr,c?c->srv.Get():nullptr};
        ctx->OMSetRenderTargets(1,out.rtv.GetAddressOf(),nullptr);
        ctx->PSSetShaderResources(0,3,inputs);
        ctx->PSSetShader(ps,nullptr,0);
        ctx->Draw(3,0);
        ID3D11ShaderResourceView* empty[3]={};
        ctx->PSSetShaderResources(0,3,empty);
        ctx->OMSetRenderTargets(0,nullptr,nullptr);
    }
    HRESULT render(ID3D11Texture2D* source,ID3D11Texture2D* dest,int sharp) {
        if (!source || !dest || source==dest || sharp<0 || sharp>100) return E_INVALIDARG;
        for(auto* tex : {source,dest}) {
            D3D11_TEXTURE2D_DESC desc; tex->GetDesc(&desc);
            if(desc.Width!=2*w || desc.Height!=h || family(desc.Format)!=fmt || desc.SampleDesc.Count!=1 ||
                desc.ArraySize!=1 || desc.MipLevels!=1) return E_INVALIDARG;
        }
        ComPtr<ID3DDeviceContextState> saved;
        ctx->SwapDeviceContextState(state.Get(),&saved);
        if(previous!=sharp) {
            float values[8]={1.f/w,1.f/h,float(w),float(h),float(sharp)/100};
            ctx->UpdateSubresource(constants.Get(),0,nullptr,values,0,0);
            previous=sharp;
        }
        D3D11_VIEWPORT viewport{0,0,float(w),float(h),0,1};
        ctx->RSSetViewports(1,&viewport);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs.Get(),nullptr,0);
        ctx->PSSetConstantBuffers(0,1,constants.GetAddressOf());
        // The packed eye order is unchanged. Physical texture edges clamp every SMAA search.
        for(UINT x=0;x<2*w;x+=w) {
            D3D11_BOX region{x,0,0,x+w,h,1};
            ctx->CopySubresourceRegion(color.texture.Get(),0,0,0,0,source,0,&region);
            const float blank[4]={};
            ctx->ClearRenderTargetView(edges.rtv.Get(),blank);
            ctx->PSSetSamplers(0,1,point.GetAddressOf());
            pass(edgePS.Get(),edges,color);
            ctx->PSSetSamplers(0,1,linear.GetAddressOf());
            pass(weightPS.Get(),weights,edges,&area,&search);
            pass(resolvePS.Get(),resolved,color,&weights);
            if(sharp) pass(sharpPS.Get(),color,resolved);
            ctx->CopySubresourceRegion(dest,0,x,0,0,(sharp?color:resolved).texture.Get(),0,nullptr);
        }
        ctx->SwapDeviceContextState(saved.Get(),nullptr);
        return S_OK;
    }
};
}
extern "C" __declspec(dllexport) HRESULT AA_Create(ID3D11Device* d,ID3D11DeviceContext* c,UINT width,UINT height,DXGI_FORMAT format,Pipeline** out) {
    if(!d || !c || !out) return E_POINTER;
    *out=nullptr;
    try { *out=new Pipeline(d,c,width,height,format); return S_OK; }
    catch(HRESULT hr) {return hr;} catch(...) {return E_OUTOFMEMORY;}
}
extern "C" __declspec(dllexport) HRESULT AA_Render(Pipeline* p,ID3D11Texture2D* input,ID3D11Texture2D* output,int sharp) {
    return p?p->render(input,output,sharp):E_POINTER;
}
extern "C" __declspec(dllexport) void AA_Destroy(Pipeline* p) { delete p; }
