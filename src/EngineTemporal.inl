static unsigned number(const char* key,unsigned fallback){
    const char* s=getenv(key);return s?unsigned(atoi(s)):fallback;
}
static unsigned mode=0,preset=0,iw=number("C2AA_WIDTH",1280),ih=number("C2AA_HEIGHT",960);
static unsigned ow=iw,oh=ih;
static const unsigned baseW=number("C2AA_OUT_WIDTH",iw),baseH=number("C2AA_OUT_HEIGHT",ih),baseScale=number("C2AA_SCALE",100);
static bool draining,ready,submittedPair;
static std::unique_ptr<aa::Runtime> ngx;
static const NVSDK_NGX_PerfQuality_Value modes[]={NVSDK_NGX_PerfQuality_Value_DLAA,NVSDK_NGX_PerfQuality_Value_MaxQuality,NVSDK_NGX_PerfQuality_Value_Balanced,NVSDK_NGX_PerfQuality_Value_MaxPerf,NVSDK_NGX_PerfQuality_Value_UltraPerformance,NVSDK_NGX_PerfQuality_Value_UltraQuality};
static float jitter[2];
static float skyPosition[2][3];
static int samples,matched,completed;
static unsigned long long evalL,evalR,shown;
static bool failed;
static bool enabled(){
    return !failed && !draining && ready && mode>=2 && mode<=7&&iw>=320&&ih>=240&&ow>=iw&&oh>=ih&&ow<=8192&&oh<=16384;
}
static void require(HRESULT hr){if(FAILED(hr)){fprintf(logFile,"HRESULT=%08x\n",unsigned(hr));throw std::runtime_error("D3D11");}}
static float halton(unsigned i,unsigned b){
    float x=0,f=1;while(i){f/=b;x+=f*(i%b);i/=b;}return x-.5f;
}
struct Surface{
    ComPtr<Texture> tex;ComPtr<SRV> srv;ComPtr<ID3D11UnorderedAccessView> uav;
    ComPtr<ID3D11RenderTargetView> rtv;
    void create(ID3D11Device* d,UINT w,UINT h,DXGI_FORMAT fmt,UINT bind=D3D11_BIND_UNORDERED_ACCESS){
        D3D11_TEXTURE2D_DESC s{};s.Width=w;s.Height=h;s.Format=fmt;s.MipLevels=s.ArraySize=s.SampleDesc.Count=1;
        s.BindFlags=D3D11_BIND_SHADER_RESOURCE|bind;
        require(d->CreateTexture2D(&s,nullptr,&tex));require(d->CreateShaderResourceView(tex.Get(),nullptr,&srv));
        if(bind&D3D11_BIND_UNORDERED_ACCESS)require(d->CreateUnorderedAccessView(tex.Get(),nullptr,&uav));
        if(bind&D3D11_BIND_RENDER_TARGET)require(d->CreateRenderTargetView(tex.Get(),nullptr,&rtv));
    }
};
struct Saved{
    ID3D11DeviceContext1* c;ComPtr<ID3DDeviceContextState> old;
    Saved(ID3D11DeviceContext1* c,ID3DDeviceContextState* clean):c(c){c->SwapDeviceContextState(clean,&old); if(!old)throw std::runtime_error("No context snapshot");}
    ~Saved(){c->ClearState();c->SwapDeviceContextState(old.Get(),nullptr);}
};
#include "MaterialLod.inl"
struct Temporal{
    MaterialLod lod;
    ComPtr<ID3D11Device1> d;
    ComPtr<ID3D11DeviceContext1> c;
    ComPtr<ID3DDeviceContextState> state;
    // Diagnostic builds only. Re-evaluate the original mask from the same
    // inputs without processing or submitting the scene a second time.
#ifdef C2VR_MASK_CHECK
    ComPtr<ID3D11ComputeShader> reference;
    ComPtr<Texture> readback;
    std::vector<BYTE> previousBias;
    bool readBias(std::vector<BYTE>& data) {
        if(!readback) {
            D3D11_TEXTURE2D_DESC desc{};
            bias.tex->GetDesc(&desc);
            desc.BindFlags=desc.MiscFlags=0;
            desc.Usage=D3D11_USAGE_STAGING; desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
            if(FAILED(d->CreateTexture2D(&desc,nullptr,&readback)))return false;
        }
        c->CopyResource(readback.Get(),bias.tex.Get());
        data.resize(size_t(iw)*ih);
        D3D11_MAPPED_SUBRESOURCE m{};
        if(FAILED(c->Map(readback.Get(),0,D3D11_MAP_READ,0,&m)))return false;
        for(unsigned y=0;y<ih;y++)
            memcpy(data.data()+iw*y,(BYTE*)m.pData+y*m.RowPitch,iw);
        c->Unmap(readback.Get(),0);
        return true;
    }
#endif
    ComPtr<ID3D11ComputeShader> prepare,trackNear;
    Surface nearHistory[2],nearNext;
    ComPtr<ID3D11ComputeShader> horizon;
    Surface horizonPrevious[2],horizonNext;
    unsigned horizonFrames[2]{};
    bool horizonValid[2]{};
    Surface sceneMeter;
    Surface focused,focusMask[2],focusNext;
    ComPtr<ID3D11ComputeShader> focus,weight;
    unsigned focusFrames[2]{};
    void startFocus(){
        if((mode!=2 && mode!=3) || !number("C2AA_FOCUS",1))return;
        try{
            require(d->CreateComputeShader(codeFocus,sizeof(codeFocus),nullptr,&focus));
            require(d->CreateComputeShader(codeWeight,sizeof(codeWeight),nullptr,&weight));
            for(auto* s:{&focusMask[0],&focusMask[1],&focusNext})
                s->create(d.Get(),(ow+3)/4,(oh+3)/4,DXGI_FORMAT_R16_FLOAT);
            focused.create(d.Get(),ow,oh,DXGI_FORMAT_R16G16B16A16_FLOAT);
        }catch(const std::exception&){
            focused={};focus.Reset();weight.Reset();focusMask[0]={};focusMask[1]={};focusNext={};
            fprintf(logFile,"Distance detail unavailable, preserving original output\n");
        }
    }
    void resolveFocus(unsigned k,Inputs& a,SRV* object,Buffer* view,bool reset){
        if(!focus)return;
        c->ClearState();
        SRV* in[]={result.srv.Get(),a.views[5],object,
            reset||!focusFrames[k]?nullptr:focusMask[k].srv.Get(),velocity.srv.Get()};
        c->CSSetShaderResources(0,5,in);
        c->CSSetUnorderedAccessViews(1,1,focusNext.uav.GetAddressOf(),nullptr);
        c->CSSetShader(weight.Get(),nullptr,0);
        c->CSSetSamplers(0,1,sampler.GetAddressOf());
        c->Dispatch((ow+31)/32,(oh+31)/32,1);
        c->ClearState();
        std::swap(focusMask[k],focusNext);
        in[3]=focusMask[k].srv.Get();
        c->CSSetConstantBuffers(0,1,&view);
        c->CSSetShaderResources(0,4,in);
        c->CSSetUnorderedAccessViews(0,1,focused.uav.GetAddressOf(),nullptr);
        c->CSSetShader(focus.Get(),nullptr,0);
        c->CSSetSamplers(0,1,sampler.GetAddressOf());
        c->Dispatch((ow+7)/8,(oh+7)/8,1);
        c->ClearState();
        if(++focusFrames[k]==1)fprintf(logFile,"Distance detail eye=%u mode=%u %ux%u\n",k,mode,ow,oh);
    }
    void startHorizon() {
        if(mode!=2 || iw!=ow || ih!=oh)return;
        D3D11_FEATURE_DATA_FORMAT_SUPPORT2 f{DXGI_FORMAT_R16G16B16A16_FLOAT,0};
        if(FAILED(d->CheckFeatureSupport(D3D11_FEATURE_FORMAT_SUPPORT2,&f,sizeof(f))) ||
           !(f.OutFormatSupport2&D3D11_FORMAT_SUPPORT2_UAV_TYPED_LOAD)) {
            fprintf(logFile,"AA137 HDR typed load unavailable, using AA136\n");return;
        }
        try {
            require(d->CreateComputeShader(codeHorizon137,sizeof(codeHorizon137),nullptr,&horizon));
            for(auto* s:{&horizonPrevious[0],&horizonPrevious[1],&horizonNext})
                s->create(d.Get(),iw,ih,DXGI_FORMAT_R16_FLOAT);
            fprintf(logFile,"AA137 horizon available %ux%u\n",iw,ih);
        } catch(const std::exception&) {
            horizon.Reset();horizonPrevious[0]={};horizonPrevious[1]={};horizonNext={};
            fprintf(logFile,"AA137 allocation failed, using AA136\n");
        }
    }
    void resolveHorizon(unsigned k,Inputs& a,Buffer* view,bool reset) {
        if(!horizon)return;
        c->ClearState();
        SRV* source[]={a.views[5],velocity.srv.Get(),
            !reset && horizonValid[k] ? horizonPrevious[k].srv.Get() : nullptr};
        ID3D11UnorderedAccessView* dest[]={result.uav.Get(),horizonNext.uav.Get()};
        c->CSSetConstantBuffers(0,1,&view);
        c->CSSetShaderResources(0,3,source);
        c->CSSetUnorderedAccessViews(0,2,dest,nullptr);
        c->CSSetShader(horizon.Get(),nullptr,0);
        c->Dispatch((iw+7)/8,(ih+7)/8,1);
        c->ClearState();
        std::swap(horizonPrevious[k],horizonNext);
        horizonValid[k]=true;
        if(++horizonFrames[k]==1)fprintf(logFile,"AA137 horizon eye=%u mode=%u\n",k,mode);
    }
    ComPtr<Buffer> matrices[2];
    ComPtr<Buffer> skyWorld[2];
    unsigned skyCount[2]{};
    Surface velocity,depth,exposure,bias,result,high[2],low[2],late;
    // One completed depth surface per eye, plus the existing write target.
    Surface priorDepth[2];
    ComPtr<ID3D11SamplerState> sampler;
    ComPtr<ID3D11PixelShader> composite;
    ComPtr<ID3D11VertexShader> vertex;
    ComPtr<ID3D11RenderTargetView> packed;
    Texture* lastTarget=nullptr;
    #ifdef C2_DETAIL_QA
    MaterialLod finer;
    bool finerActive=false,detailActive=false;
    HANDLE testDetail=nullptr,testMip=nullptr;
    ComPtr<ID3D11PixelShader> detailShader;
    ~Temporal(){if(testDetail)CloseHandle(testDetail);if(testMip)CloseHandle(testMip);}
    void selectTest(){
        if(mode!=3 || !testDetail || !testMip)return;
        bool f=WaitForSingleObject(testMip,0)==WAIT_OBJECT_0;
        bool t=WaitForSingleObject(testDetail,0)==WAIT_OBJECT_0;
        if(finerActive!=f){std::swap(lod,finer);finerActive=f;}
        if(detailActive!=t){composite.Swap(detailShader);detailActive=t;}
        if(frame%30==0)fprintf(logFile,"QA detail=%d finer=%d frame=%d materials=%u\n",int(t),int(f),frame,lod.count);
    }
    #endif
    void publish(Texture* dst,Texture* left,Texture* right){
#ifdef C2_DETAIL_QA
        selectTest();
#endif
        Saved save(c.Get(),state.Get());
        if(dst!=lastTarget){
            packed.Reset();require(d->CreateRenderTargetView(dst,nullptr,&packed));lastTarget=dst;
        }
        c->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        c->VSSetShader(vertex.Get(),nullptr,0);c->PSSetShader(composite.Get(),nullptr,0);
        c->PSSetSamplers(0,1,sampler.GetAddressOf());c->OMSetRenderTargets(1,packed.GetAddressOf(),nullptr);
        for(unsigned k=0;k<2;k++){
            D3D11_VIEWPORT vp{float((1-k)*ow),0,float(ow),float(oh),0,1};c->RSSetViewports(1,&vp);
            c->CopyResource(late.tex.Get(),k?right:left);
            SRV* s[]={high[k].srv.Get(),low[k].srv.Get(),late.srv.Get()};
            c->PSSetShaderResources(0,3,s);c->Draw(3,0);
            SRV* blank=nullptr;c->PSSetShaderResources(2,1,&blank);
        }
        if(frame<8||frame%90==0)fprintf(logFile,"publish pair=%d packed=%ux%u\n",frame,2*ow,oh);
    }
    #include "OutputSize.inl"
    void tonemap(UINT n,UINT start,Inputs& a){
        auto ctx=c.Get();auto originalDraw=DrawFn(original[13]);
        // Both the native reference and high-resolution tone draws use
        // the same meter. Restore the engine resources for late effects.
        SRV* inputs[]={focus?focused.srv.Get():result.srv.Get(),sceneMeter.srv?sceneMeter.srv.Get():a.views[1]};
        ctx->PSSetShaderResources(0,2,inputs);
        if(mode!=2){
            ComPtr<ID3D11RenderTargetView> r;ComPtr<ID3D11DepthStencilView> z;
            ctx->OMGetRenderTargets(1,&r,&z);
            D3D11_VIEWPORT old{},vp{0,0,float(ow),float(oh),0,1};UINT count=1;
            ctx->RSGetViewports(&count,&old);
            D3D11_RECT sc{},scNew{0,0,LONG(ow),LONG(oh)};UINT countSc=1;
            ctx->RSGetScissorRects(&countSc,&sc);
            ctx->OMSetRenderTargets(1,high[eye-1].rtv.GetAddressOf(),nullptr);
            ctx->RSSetViewports(1,&vp);ctx->RSSetScissorRects(1,&scNew);
            drawOutputTone(n,start,originalDraw);
            ctx->RSSetViewports(count,&old);ctx->RSSetScissorRects(countSc,&sc);
            ctx->OMSetRenderTargets(1,r.GetAddressOf(),z.Get());
        }
        originalDraw(ctx,n,start);
        ctx->PSSetShaderResources(0,2,a.views);
        if(mode!=2)ctx->CopyResource(low[eye-1].tex.Get(),a.dst.Get());
    }

    std::unique_ptr<aa::Stereo> stereo;
    LARGE_INTEGER last{},freq{};
    float elapsed=16;
    int submitted[2]{};
    Temporal(Context* ctx){
        lod.configure();
        require(ctx->QueryInterface(IID_PPV_ARGS(&c)));
        ComPtr<ID3D11Device> base;ctx->GetDevice(&base);require(base.As(&d));
        auto level=d->GetFeatureLevel();
        fprintf(logFile,"device flags=%u\n",d->GetCreationFlags());require(d->CreateDeviceContextState(d->GetCreationFlags()&1,&level,1,D3D11_SDK_VERSION,__uuidof(ID3D11Device),nullptr,&state));
        Saved save(c.Get(),state.Get());
        auto cfg=aa::optimal(*ngx,ow,oh,modes[mode-2],NVSDK_NGX_DLSS_Hint_Render_Preset(preset));
        fprintf(logFile,"NGX mode=%u hint=%c recommended=%ux%u actual=%ux%u output=%ux%u\n",mode,preset?'K'+preset-11:'-',cfg.width,cfg.height,iw,ih,ow,oh);
        if(std::abs(int(cfg.width)-int(iw))>4||std::abs(int(cfg.height)-int(ih))>4)throw std::runtime_error("Unexpected size");
        cfg.width=iw;cfg.height=ih;
        stereo=std::make_unique<aa::Stereo>(ctx,cfg);
        const bool qualityMotion=mode==3 && number("C2AA_QUALITY_MOTION",1)!=0;
        const bool eyeFlow=(mode==2 || mode==3) && number("C2AA_EYE_FLOW",1)!=0;
        fprintf(logFile,"Eye flow=%d mode=%u\n",int(eyeFlow),mode);
        const BYTE* code=eyeFlow ? (qualityMotion?codeQualityFlow:codeEyeFlow) : (qualityMotion?codeQualityMotion:codePrepare);
        const size_t bytes=eyeFlow ? (qualityMotion?sizeof(codeQualityFlow):sizeof(codeEyeFlow)) : (qualityMotion?sizeof(codeQualityMotion):sizeof(codePrepare));
        if(eyeFlow && number("C2AA_MATCH_METER",1) && (mode==2 || qualityMotion)){
            try{
                sceneMeter.create(d.Get(),1,1,DXGI_FORMAT_R16G16_FLOAT);
                require(d->CreateComputeShader(qualityMotion?codeMatchedQuality:codeMatchedAA,
                    qualityMotion?sizeof(codeMatchedQuality):sizeof(codeMatchedAA),nullptr,&prepare));
            }catch(const std::exception&){
                sceneMeter={};prepare.Reset();
                fprintf(logFile,"Matched meter unavailable, using native exposure\n");
            }
        }
        if(!prepare)require(d->CreateComputeShader(code,bytes,nullptr,&prepare));
        fprintf(logFile,"Matched meter=%d mode=%u\n",sceneMeter.srv?1:0,mode);
        fprintf(logFile,"DLSS quality motion mask=%u mode=%u\n",unsigned(qualityMotion),mode);
#ifdef C2VR_MASK_CHECK
        if(qualityMotion)require(d->CreateComputeShader(codePrepare,sizeof(codePrepare),nullptr,&reference));
#endif
        require(d->CreateComputeShader(codeTrackNear,sizeof(codeTrackNear),nullptr,&trackNear));
        for(auto* t : {&nearHistory[0],&nearHistory[1],&nearNext})
            t->create(d.Get(),(iw+3)/4,(ih+3)/4,DXGI_FORMAT_R16G16B16A16_FLOAT);
        velocity.create(d.Get(),iw,ih,DXGI_FORMAT_R16G16_FLOAT);
        depth.create(d.Get(),iw,ih,DXGI_FORMAT_R32_FLOAT);
        if(qualityMotion)
            for(auto& p:priorDepth) p.create(d.Get(),iw,ih,DXGI_FORMAT_R32_FLOAT);
        exposure.create(d.Get(),1,1,DXGI_FORMAT_R32_FLOAT);
        bias.create(d.Get(),iw,ih,DXGI_FORMAT_R8_UNORM);
        result.create(d.Get(),ow,oh,DXGI_FORMAT_R16G16B16A16_FLOAT);
        startHorizon();
        startFocus();
        if(mode!=2){
            for(int i=0;i<2;++i){
                high[i].create(d.Get(),ow,oh,DXGI_FORMAT_R8G8B8A8_UNORM,D3D11_BIND_RENDER_TARGET);
                low[i].create(d.Get(),iw,ih,DXGI_FORMAT_R8G8B8A8_UNORM,0);
            }
            late.create(d.Get(),iw,ih,DXGI_FORMAT_R8G8B8A8_UNORM,0);
            require(d->CreateVertexShader(codeFullscreen,sizeof(codeFullscreen),nullptr,&vertex));
#ifdef C2_DETAIL_QA
            if(mode==3){
                finer.adjustment=std::max(-1.f,lod.adjustment-.4f);
                require(d->CreatePixelShader(codeDetail,sizeof(codeDetail),nullptr,&detailShader));
                if(getenv("C2_DETAIL_EVENT"))testDetail=OpenEventA(SYNCHRONIZE,FALSE,getenv("C2_DETAIL_EVENT"));
                if(getenv("C2_MIP_EVENT"))testMip=OpenEventA(SYNCHRONIZE,FALSE,getenv("C2_MIP_EVENT"));
            }
            require(d->CreatePixelShader(codeComposite,sizeof(codeComposite),nullptr,&composite));
#else
            const bool detail=mode==3 && number("C2AA_QUALITY_DETAIL",1)!=0;
            require(d->CreatePixelShader(detail?codeDetail:codeComposite,detail?sizeof(codeDetail):sizeof(codeComposite),nullptr,&composite));
            fprintf(logFile,"Quality detail=%d\n",int(detail));
#endif
        }
        D3D11_SAMPLER_DESC sd{};sd.Filter=D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT;
        sd.AddressU=sd.AddressV=sd.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;
        sd.ComparisonFunc=D3D11_COMPARISON_NEVER;sd.MaxLOD=D3D11_FLOAT32_MAX;sd.MaxAnisotropy=1;
        require(d->CreateSamplerState(&sd,&sampler));
        QueryPerformanceFrequency(&freq);
    }
#ifdef FOCUS_DIAG
    struct MotionVideo {
        static constexpr unsigned N=5;
        struct Slot { ComPtr<Texture> tex[7]; unsigned id=0; float j[2]; };
        Slot slots[2][N];
        unsigned cursor[2]{};
        HANDLE evt=nullptr;
        FILE* file=nullptr;
        MotionVideo(){
            auto name=getenv("C2_QA_EVENT"); auto path=getenv("C2_QA_FILE");
            if(name&&path) {
                evt=OpenEventA(SYNCHRONIZE,FALSE,name);
                if(evt)file=fopen(path,"wb");
            }
        }
        ~MotionVideo(){if(file)fclose(file);if(evt)CloseHandle(evt);}
        void queue(Context* c,ID3D11Device* dev, unsigned k, SRV* raw,Texture* flow,Texture* mask,Texture* pre,Texture* post,Texture* z,Texture* detail){
            if(!file||!raw||!flow||!mask||k>1)return;
            const bool active=WaitForSingleObject(evt,0)==WAIT_OBJECT_0;
            const unsigned bytes[]={4,4,1,8,8,4,8};
            const UINT x=924*iw/ow,y=870*ih/oh,w=240*iw/ow,h=220*ih/oh;
            auto &s=slots[k][cursor[k]++%N];
            if(s.id){
                unsigned header[]={s.id,k,iw,ih,x,y,w,h};
                fwrite(header,sizeof(header),1,file); fwrite(s.j,8,1,file);
                for(int i=0;i<7;i++){
                    D3D11_MAPPED_SUBRESOURCE m{};
                    if(FAILED(c->Map(s.tex[i].Get(),0,D3D11_MAP_READ,0,&m))){fclose(file);file=nullptr;return;}
                    for(unsigned r=0;r<((i==4||i==6)?220:h);r++)fwrite((BYTE*)m.pData+r*m.RowPitch,((i==4||i==6)?240:w)*bytes[i],1,file);
                    c->Unmap(s.tex[i].Get(),0);
                }
                s.id=0;
            }
            if(!active)return;
            ComPtr<ID3D11Resource> src;raw->GetResource(&src);
            ComPtr<Texture> native;if(FAILED(src.As(&native)))return;
            Texture* inputs[]={native.Get(),flow,mask,pre,post,z,detail};
            D3D11_BOX rect{x,y,0,x+w,y+h,1};
            for(int i=0;i<7;i++){
                UINT tw=(i==4||i==6)?240:w,th=(i==4||i==6)?220:h;
                if((i==4||i==6)) rect={924,870,0,1164,1090,1};else rect={x,y,0,x+w,y+h,1};
                if(!s.tex[i]){
                    D3D11_TEXTURE2D_DESC desc{};inputs[i]->GetDesc(&desc);
                    if(desc.Width!=((i==4||i==6)?ow:iw)||desc.Height!=((i==4||i==6)?oh:ih)||desc.SampleDesc.Count!=1)return;
                    if(&s==&slots[k][0])fprintf(logFile,"diag %u %d format=%u\n",k,i,unsigned(desc.Format));
                    desc.Width=tw;desc.Height=th;desc.MipLevels=desc.ArraySize=1;desc.MiscFlags=desc.BindFlags=0;
                    desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
                    if(FAILED(dev->CreateTexture2D(&desc,nullptr,&s.tex[i])))return;
                }
                c->CopySubresourceRegion(s.tex[i].Get(),0,0,0,0,inputs[i],0,&rect);
            }
            s.id=frame;s.j[0]=jitter[0];s.j[1]=jitter[1];
        }
    } video;

#endif
    void evaluate(Inputs& a,SRV* object){
        const unsigned k=eye-1;
        ComPtr<Buffer> current,tone;
        c->VSGetConstantBuffers(3,1,&current);c->PSGetConstantBuffers(0,1,&tone);
        if(!current||!tone)fprintf(logFile,"constants %p %p\n",current.Get(),tone.Get()); if(!current||!tone)throw std::runtime_error("Missing constants");
        D3D11_BUFFER_DESC b{},tb{};current->GetDesc(&b);tone->GetDesc(&tb);
        if(b.ByteWidth<160||tb.ByteWidth<128)throw std::runtime_error("Constant layout");
        Saved save(c.Get(),state.Get());
        if(!matrices[k]){
            b.Usage=D3D11_USAGE_DEFAULT;b.CPUAccessFlags=b.MiscFlags=0;
            require(d->CreateBuffer(&b,nullptr,&matrices[k]));
        }
        if(!k){
            LARGE_INTEGER now;QueryPerformanceCounter(&now);
            elapsed=last.QuadPart?std::max(.01f,float(1000.*(now.QuadPart-last.QuadPart)/freq.QuadPart)):16;
            last=now;
        }
        bool reset=submitted[k]!=frame-1||!submitted[k]||elapsed>150;
        Buffer* cb[]={current.Get(),reset?current.Get():matrices[k].Get(),tone.Get()};
        Buffer* baseEye=k?current.Get():cb[1];
        const bool sync=!reset && matrices[1-k] && submitted[1-k]==frame-(k?0:1);
        Buffer* stereoViews[]={sync?matrices[1-k].Get():baseEye,baseEye};
        c->CSSetConstantBuffers(3,2,stereoViews);
        SRV* src[]={a.views[5],object,a.views[1],a.views[0],reset?nullptr:nearHistory[k].srv.Get()};
        c->CSSetConstantBuffers(0,3,cb);c->CSSetShaderResources(0,5,src);
        c->CSSetSamplers(0,1,sampler.GetAddressOf());
        c->CSSetUnorderedAccessViews(4,1,nearNext.uav.GetAddressOf(),nullptr);
        c->CSSetShader(trackNear.Get(),nullptr,0);c->Dispatch((iw+31)/32,(ih+31)/32,1);
        ID3D11UnorderedAccessView* nullUav=nullptr;
        c->CSSetUnorderedAccessViews(4,1,&nullUav,nullptr);
        c->CSSetShaderResources(5,1,&src[4]);
        c->CSSetShaderResources(4,1,nearNext.srv.GetAddressOf());
        std::swap(nearNext,nearHistory[k]);
        ID3D11UnorderedAccessView* dst[]={velocity.uav.Get(),depth.uav.Get(),exposure.uav.Get(),bias.uav.Get()};
        c->CSSetUnorderedAccessViews(0,4,dst,nullptr);
        if(!reset && priorDepth[k].srv)
            c->CSSetShaderResources(6,1,priorDepth[k].srv.GetAddressOf());
#ifdef C2VR_MASK_CHECK
        const bool sample=reference && frame%48==0;
        if(sample) {
            c->CSSetShader(reference.Get(),nullptr,0); c->Dispatch((iw+7)/8,(ih+7)/8,1);
            c->CSSetUnorderedAccessViews(3,1,&nullUav,nullptr);
            if(!k && frame%96==0) {
                ComPtr<ID3D11Resource> srcObject;
                object->GetResource(&srcObject);
                ComPtr<Texture> raw,copy;
                if(SUCCEEDED(srcObject.As(&raw))){
                    D3D11_TEXTURE2D_DESC desc{};
                    raw->GetDesc(&desc);
                    desc.BindFlags=desc.MiscFlags=0;
                    desc.Usage=D3D11_USAGE_STAGING; desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
                    if(SUCCEEDED(d->CreateTexture2D(&desc,nullptr,&copy))){
                        c->CopyResource(copy.Get(),raw.Get());
                        D3D11_MAPPED_SUBRESOURCE m{};
                        if(SUCCEEDED(c->Map(copy.Get(),0,D3D11_MAP_READ,0,&m))){
                            unsigned alpha=0,moved=0,both=0,blue=0, high=0;
                            for(unsigned y=0;y<ih;y++)for(unsigned x=0;x<iw;x++){
                                BYTE* pixel=(BYTE*)m.pData+y*m.RowPitch+x*4;
                                bool mv=std::abs(int(pixel[0])-127)>2||std::abs(int(pixel[1])-127)>2;
                                alpha+=pixel[3]>12; high+=pixel[3]>=64;blue+=pixel[2]>12;
                                moved+=mv; both+=mv&&pixel[3]>12;
                            }
                            c->Unmap(copy.Get(),0);
                            fprintf(logFile,"rawQA frame=%u alpha=%u high=%u blue=%u moved=%u both=%u\n",unsigned(frame),alpha,high,blue,moved,both);
                        }
                    }
                }
            }
            if(!readBias(previousBias))previousBias.clear();
            c->CSSetUnorderedAccessViews(3,1,dst+3,nullptr);
        }
#endif
        if(sceneMeter.uav)c->CSSetUnorderedAccessViews(5,1,sceneMeter.uav.GetAddressOf(),nullptr);
        c->CSSetShader(prepare.Get(),nullptr,0);c->Dispatch((iw+7)/8,(ih+7)/8,1);
        if(sceneMeter.uav)c->CSSetUnorderedAccessViews(5,1,&nullUav,nullptr);
#ifdef C2VR_MASK_CHECK
        if(sample && !previousBias.empty()) {
            c->CSSetUnorderedAccessViews(3,1,&nullUav,nullptr);
            std::vector<BYTE> after;
            if(readBias(after)) {
                unsigned up=0,down=0,overlap=0,peak=0;
                for(size_t i=0;i<after.size();++i){
                    if(after[i]>previousBias[i]) { ++up; if(previousBias[i])++overlap;
                        peak=std::max(peak,unsigned(after[i]-previousBias[i])); }
                    if(after[i]<previousBias[i])++down;
                }
                fprintf(logFile,"maskQA frame=%u eye=%u pixels=%u raised=%u lowered=%u near=%u peak=%u\n",
                    unsigned(frame),k,iw*ih,up,down,overlap,peak);
            }
        }
#endif
        c->ClearState();c->CopyResource(matrices[k].Get(),current.Get());
        aa::View v{a.t[0].Get(),depth.tex.Get(),velocity.tex.Get(),exposure.tex.Get(),result.tex.Get(),
            jitter[0],jitter[1],1.f,uint64_t(frame),k,object!=nullptr,(matched&(1<<k))!=0,true};
        v.bias=bias.tex.Get();
        if(!stereo->evaluateEye(v,elapsed,reset))throw std::runtime_error("Pair rejected");
        resolveHorizon(k,a,current.Get(),reset);
        resolveFocus(k,a,object,current.Get(),reset);
#ifdef FOCUS_DIAG
        video.queue(c.Get(),d.Get(),k,object,velocity.tex.Get(),bias.tex.Get(),a.t[0].Get(),result.tex.Get(),a.t[5].Get(),focus?focused.tex.Get():result.tex.Get());
#endif
        if(priorDepth[k].tex)std::swap(depth,priorDepth[k]);
        submitted[k]=frame;
        if(!k)++evalL;else ++evalR;
        if(evalR<2 || (k && evalR%1000==0))fprintf(logFile,"Evaluate OK eye=%u frame=%d L/R=%llu/%llu mode=%u %ux%u->%ux%u jitter=%.4f,%.4f dtMs=%.2f reset=%d\n",k,frame,evalL,evalR,mode,iw,ih,ow,oh,jitter[0],jitter[1],elapsed,reset);
        if(k){
            completed=frame;
        }
    }
};
std::unique_ptr<Temporal> pipeAA;
ComPtr<Texture> downsampled,scene;
ComPtr<SRV> rawMotion;
bool haveMotion;
void nextView(){
    downsampled.Reset();scene.Reset();rawMotion.Reset();haveMotion=false;
}
bool process(Context* c,Inputs& a,UINT n,UINT start){
    if(n!=4)return false;
    if(a.d[0].Width==iw&&a.d[0].Height==ih&&a.d[0].Format==28&&a.out.Format==28&&
       std::abs(int(a.out.Width*2)-int(iw))<=1&&std::abs(int(a.out.Height*2)-int(ih))<=1){
        downsampled=a.t[0];return false;
    }
    if(a.out.Width!=iw||a.out.Height!=ih)return false;
    if(a.velocity()&&downsampled&&a.t[0]==downsampled){
        rawMotion=a.views[0];scene=a.dst;return false;
    }
    if(scene&&a.out.Format==10&&a.t[0]==scene&&a.d[1].Format==28&&a.d[1].Width==iw/2&&a.d[2].Format==41&&a.full(2)){
        // Keep the object velocity pass but omit the cinematic blur.
        c->CopyResource(a.dst.Get(),scene.Get());scene.Reset();haveMotion=true;return true;
    }
    if(!enabled()||!matched||!a.tone()||!haveMotion||!rawMotion||!a.dst||a.out.Format!=28)return false;
    if(!(matched&(1<<(eye-1)))||(eye==2&&(!pipeAA||pipeAA->submitted[0]!=frame)))return false;
    if(pipeAA&&pipeAA->submitted[eye-1]==frame)return false;
    if(!pipeAA)return false;
    pipeAA->evaluate(a,rawMotion.Get());
    pipeAA->tonemap(n,start,a);
    return true;
}

