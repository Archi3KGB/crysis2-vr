#include <d3d11_1.h>
#include <wrl/client.h>
#include "Sight124.h"
#include "GatherSight.h"
#include "SightVS.h"
#include "SightPS.h"
using Microsoft::WRL::ComPtr;
namespace {
struct Args {SightEye124 eye;float w,h,x,pad;};
struct Save {
    ID3D11DeviceContext1* c;
    ComPtr<ID3DDeviceContextState> old;
    Save(ID3D11DeviceContext1* c,ID3DDeviceContextState* clean):c(c){c->SwapDeviceContextState(clean,&old);}
    ~Save(){if(old){c->ClearState();c->SwapDeviceContextState(old.Get(),nullptr);}}
};
struct Pipeline {
    ComPtr<ID3D11Device1> d;
    ComPtr<ID3D11DeviceContext1> c;
    ComPtr<ID3DDeviceContextState> state;
    ComPtr<ID3D11Buffer> args;
    ComPtr<ID3D11ComputeShader> cs;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11RasterizerState> raster;
    ComPtr<ID3D11BlendState> blend;
    ComPtr<ID3D11UnorderedAccessView> out[2];
    ComPtr<ID3D11ShaderResourceView> in[2];
    bool init(ID3D11DeviceContext* ctx){
        ComPtr<ID3D11Device> device;ctx->GetDevice(&device);
        if(FAILED(device.As(&d))||FAILED(ctx->QueryInterface(IID_PPV_ARGS(&c))))return false;
        D3D_FEATURE_LEVEL level=d->GetFeatureLevel();
        if(FAILED(d->CreateDeviceContextState(d->GetCreationFlags()&1,&level,1,D3D11_SDK_VERSION,
            __uuidof(ID3D11Device),nullptr,&state)))return false;
        D3D11_BUFFER_DESC b={};b.ByteWidth=sizeof(Args);b.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        if(FAILED(d->CreateBuffer(&b,nullptr,&args)) ||
           FAILED(d->CreateComputeShader(codeGatherSight,sizeof(codeGatherSight),nullptr,&cs)) ||
           FAILED(d->CreateVertexShader(codeSightVS,sizeof(codeSightVS),nullptr,&vs)) ||
           FAILED(d->CreatePixelShader(codeSightPS,sizeof(codeSightPS),nullptr,&ps)))return false;
        D3D11_RASTERIZER_DESC rs={};rs.FillMode=D3D11_FILL_SOLID;rs.CullMode=D3D11_CULL_NONE;rs.DepthClipEnable=TRUE;
        D3D11_BLEND_DESC bs={};auto& t=bs.RenderTarget[0];t.BlendEnable=TRUE;
        t.SrcBlend=D3D11_BLEND_SRC_ALPHA;t.DestBlend=D3D11_BLEND_INV_SRC_ALPHA;t.BlendOp=D3D11_BLEND_OP_ADD;
        t.SrcBlendAlpha=D3D11_BLEND_ZERO;t.DestBlendAlpha=D3D11_BLEND_ONE;t.BlendOpAlpha=D3D11_BLEND_OP_ADD;
        t.RenderTargetWriteMask=7;
        if(FAILED(d->CreateRasterizerState(&rs,&raster)) || FAILED(d->CreateBlendState(&bs,&blend)))return false;
        const UINT n=16384+2048;
        b.ByteWidth=n*4;b.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS;
        D3D11_SHADER_RESOURCE_VIEW_DESC s={};s.Format=DXGI_FORMAT_R32_FLOAT;
        s.ViewDimension=D3D11_SRV_DIMENSION_BUFFER;s.Buffer.NumElements=n;
        D3D11_UNORDERED_ACCESS_VIEW_DESC u={};u.Format=s.Format;u.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;u.Buffer.NumElements=n;
        for(int i=0;i<2;++i){
            ComPtr<ID3D11Buffer> tmp;
            if(FAILED(d->CreateBuffer(&b,nullptr,&tmp)) || FAILED(d->CreateShaderResourceView(tmp.Get(),&s,&in[i])) ||
               FAILED(d->CreateUnorderedAccessView(tmp.Get(),&u,&out[i])))return false;
        }
        return true;
    }
};
Pipeline gpu;
}
extern "C" void SightStop124(){gpu=Pipeline{};}
extern "C" bool SightDepth124(void* context,void* depth,int i,const SightEye124* p){
    auto ctx=static_cast<ID3D11DeviceContext*>(context);
    if(!ctx||!depth||!p||i<0||i>1)return false;
    if(gpu.c.Get()!=ctx){
        SightStop124();
        if(!gpu.init(ctx)){SightStop124();return false;}
    }
    ComPtr<ID3D11Texture2D> tex;
    if(FAILED(static_cast<IUnknown*>(depth)->QueryInterface(IID_PPV_ARGS(&tex))))return false;
    D3D11_TEXTURE2D_DESC t;tex->GetDesc(&t);
    if((t.Format!=DXGI_FORMAT_R32_FLOAT && t.Format!=DXGI_FORMAT_R32_TYPELESS)||
        !(t.BindFlags&D3D11_BIND_SHADER_RESOURCE)||t.ArraySize!=1||t.SampleDesc.Count!=1)return false;
    D3D11_SHADER_RESOURCE_VIEW_DESC d={};d.Format=DXGI_FORMAT_R32_FLOAT;
    d.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D;d.Texture2D.MipLevels=1;
    ComPtr<ID3D11ShaderResourceView> srv;
    if(FAILED(gpu.d->CreateShaderResourceView(tex.Get(),&d,&srv)))return false;
    auto c=gpu.c.Get();Save save(c,gpu.state.Get());if(!save.old)return false;
    Args a={*p};c->UpdateSubresource(gpu.args.Get(),0,nullptr,&a,0,0);
    c->CSSetShader(gpu.cs.Get(),nullptr,0);
    c->CSSetConstantBuffers(0,1,gpu.args.GetAddressOf());
    c->CSSetShaderResources(0,1,srv.GetAddressOf());
    c->CSSetUnorderedAccessViews(0,1,gpu.out[i].GetAddressOf(),nullptr);
    c->Dispatch(p->style[0]==2 ? 288:256,1,1);
    return true;
}
extern "C" bool SightDraw124(void* context,void* target,const SightEye124* pair){
    auto c=gpu.c.Get();
    if(!c||static_cast<ID3D11DeviceContext*>(context)!=c||!target||!pair)return false;
    auto tex=static_cast<ID3D11Texture2D*>(target);
    D3D11_TEXTURE2D_DESC d;tex->GetDesc(&d);
    ComPtr<ID3D11RenderTargetView> view;
    if(FAILED(gpu.d->CreateRenderTargetView(tex,nullptr,&view)))return false;
    Save save(c,gpu.state.Get());if(!save.old)return false;
    c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    c->VSSetShader(gpu.vs.Get(),nullptr,0);c->PSSetShader(gpu.ps.Get(),nullptr,0);
    c->VSSetConstantBuffers(0,1,gpu.args.GetAddressOf());c->PSSetConstantBuffers(0,1,gpu.args.GetAddressOf());
    c->RSSetState(gpu.raster.Get());c->OMSetBlendState(gpu.blend.Get(),nullptr,~0u);
    c->OMSetRenderTargets(1,view.GetAddressOf(),nullptr);
    for(int i=0;i<2;i++){
        Args a={pair[i],d.Width*.5f,float(d.Height),(1-i)*d.Width*.5f,0};
        D3D11_VIEWPORT vp={a.x,0,a.w,a.h,0,1};
        c->RSSetViewports(1,&vp);c->UpdateSubresource(gpu.args.Get(),0,nullptr,&a,0,0);
        c->PSSetShaderResources(1,1,gpu.in[i].GetAddressOf());
        c->Draw(a.eye.style[0]==2?12:6,0);
    }
    return true;
}
