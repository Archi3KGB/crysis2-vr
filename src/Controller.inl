// Owned by the render thread. A setting becomes active only after both views
// have reached the same keyed-mutex publication. Keep the prior feature pair
// live until then, and retire it behind a D3D11 event, never a busy wait.
extern "C" void AAResize(UINT width,UINT height);
namespace {
struct Choice { unsigned mode,preset,scale; };
struct Layout {Choice choice; unsigned w,h,outW,outH;};
struct Bus {
    unsigned seq; Choice request;       // 0..15 owned by bridge
    unsigned ack,state; Choice active;  // 16..35
    unsigned w,h,outW,outH,modeMask,hintMask; //36..59
    unsigned fps10,gpu100,usedMiB,budgetMiB,serial,version[4],error; //60..99
    wchar_t path[460];
};
static_assert(sizeof(Bus)==1020);
Bus info{};
Bus* shared;
HANDLE mapping,lock;
unsigned accepted,flight,framesWaiting,delivered;
int lastPair=-1;
bool trying,restoring,started;
Layout stable{},candidate{};
std::unique_ptr<Temporal> backupAA,retired;
ComPtr<ID3D11Device> device;
ComPtr<IDXGIAdapter3> adapter;
ComPtr<ID3D11Query> fence;
struct Pulse{ComPtr<ID3D11Query> start,end,clock;bool pending=false;} pulses[5];
unsigned probeIndex;
bool measuring;
ULONGLONG periodStart,statsAt;
unsigned pairs;
void setConfig(Layout v){
    mode=v.choice.mode;preset=v.choice.preset;iw=v.w;ih=v.h;ow=v.outW;oh=v.outH;
    samples=matched=completed=0;lastPair=-1;failed=false;ready=true;submittedPair=false;
    if(pipeAA)pipeAA->submitted[0]=pipeAA->submitted[1]=0;
}
void copyStatus(){
    if(!shared)return;
    auto held=WaitForSingleObject(lock,0);
    if(held!=WAIT_OBJECT_0 && held!=WAIT_ABANDONED)return;
    info.seq=shared->seq;info.request=shared->request;
    memcpy(&shared->ack,&info.ack,sizeof(Bus)-16);
    ReleaseMutex(lock);
}
void openBus(){
    wchar_t name[96];
    swprintf_s(name,L"Local\\C2VR-AA11-%lu",GetCurrentProcessId());
    mapping=CreateFileMappingW(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,1024,name);
    wcscat_s(name,L"-lock");lock=CreateMutexW(nullptr,FALSE,name);
    if(mapping&&lock)shared=(Bus*)MapViewOfFile(mapping,FILE_MAP_ALL_ACCESS,0,0,1024);
    if(!shared)throw std::runtime_error("control channel");
}
void loadedModule(){
    auto lib=GetModuleHandleW(L"nvngx_dlss.dll");
    if(!lib||!GetModuleFileNameW(lib,info.path,_countof(info.path)))throw std::runtime_error("no active DLSS module");
    DWORD tmp=0;auto bytes=GetFileVersionInfoSizeW(info.path,&tmp);
    std::unique_ptr<BYTE[]> data(new BYTE[bytes]);
    VS_FIXEDFILEINFO* ver=nullptr;UINT len=0;
    if(!bytes||!GetFileVersionInfoW(info.path,0,bytes,data.get())||!VerQueryValueW(data.get(),L"\\",(void**)&ver,&len)||!ver)throw std::runtime_error("DLL version");
    info.version[0]=HIWORD(ver->dwFileVersionMS);info.version[1]=LOWORD(ver->dwFileVersionMS);
    info.version[2]=HIWORD(ver->dwFileVersionLS);info.version[3]=LOWORD(ver->dwFileVersionLS);
    wchar_t exe[MAX_PATH];GetModuleFileNameW(nullptr,exe,MAX_PATH);
    auto tail=wcsrchr(exe,L'\\'); if(!tail)throw std::runtime_error("exe path");
    tail[1]=0;
    char utf[1700]{};WideCharToMultiByte(CP_UTF8,0,info.path,-1,utf,sizeof(utf),nullptr,nullptr);
    fprintf(logFile,"DLSS loaded=%s fileVersion=%u.%u.%u.%u\n",utf,info.version[0],info.version[1],info.version[2],info.version[3]);
    if(_wcsicmp((std::wstring(exe)+L"nvngx_dlss.dll").c_str(),info.path))throw std::runtime_error("runtime override, local DLL not selected");
    // NGX does not report the final model behind a hint. Only expose known SDK generations.
    info.hintMask=1;
    if(info.version[0]>=310){
        info.hintMask|=1u<<11;
        if(info.version[1]>=2||info.version[0]>310)info.hintMask|=1u<<10;
        if(info.version[1]>=5||info.version[0]>310)info.hintMask|=(1u<<12)|(1u<<13);
    }
}
Layout layout(Choice v){
    if(v.scale<70||v.scale>130||v.mode>7||v.preset>13||!baseScale)throw std::runtime_error("invalid setting");
    auto scale=[&](unsigned n){return 2u*((n*v.scale+baseScale-1)/(2*baseScale));};
    unsigned w=scale(baseW),h=scale(baseH);
    if(w>8192||h>16384||w<320||h<240)throw std::runtime_error("device size limit");
    if(v.mode<2){
        if(!(info.hintMask&(1u<<v.preset)))v.preset=0;
        return {v,w,h,w,h};
    }
    if(!ngx||!(info.hintMask&(1u<<v.preset)))throw std::runtime_error("unsupported preset");
    auto c=aa::optimal(*ngx,w,h,modes[v.mode-2],NVSDK_NGX_DLSS_Hint_Render_Preset(v.preset));
    if(c.width<512||c.height<384)throw std::runtime_error("engine input below reliable size");
    if(v.mode==7&&(c.width>=w||c.height>=h||c.width<=w*2/3||c.height<=h*2/3))
        throw std::runtime_error("no distinct Ultra Quality recommendation");
    if(v.mode!=2&&(c.width>=w||c.height>=h))throw std::runtime_error("no recommended upscaling");
    return {v,(c.width+1)&~1u,(c.height+1)&~1u,w,h};
}
void init(Context* c){
    started=true;openBus();
    info.modeMask=3;info.hintMask=1;
    c->GetDevice(&device);
    ComPtr<IDXGIDevice> dx;ComPtr<IDXGIAdapter> a;
    if(SUCCEEDED(device.As(&dx))&&SUCCEEDED(dx->GetAdapter(&a)))a.As(&adapter);
    D3D11_QUERY_DESC q{D3D11_QUERY_EVENT,0};require(device->CreateQuery(&q,&fence));
    for(auto& slot:pulses){
        q.Query=D3D11_QUERY_TIMESTAMP_DISJOINT;device->CreateQuery(&q,&slot.clock);
        q.Query=D3D11_QUERY_TIMESTAMP;device->CreateQuery(&q,&slot.start);device->CreateQuery(&q,&slot.end);
    }
    stable={{0,0,baseScale},baseW,baseH,baseW,baseH};
    info.active=stable.choice;
    try{
        ComPtr<ID3D11Device1> d;ComPtr<ID3D11DeviceContext1> ctx;ComPtr<ID3DDeviceContextState> state;
        require(device.As(&d));require(c->QueryInterface(IID_PPV_ARGS(&ctx)));
        auto level=device->GetFeatureLevel();
        require(d->CreateDeviceContextState(device->GetCreationFlags()&1,&level,1,D3D11_SDK_VERSION,__uuidof(ID3D11Device),nullptr,&state));
        Saved save(ctx.Get(),state.Get());
        wchar_t work[MAX_PATH];GetCurrentDirectoryW(MAX_PATH,work);
        wchar_t path[MAX_PATH]{};
        DWORD count=GetModuleFileNameW(nullptr,path,MAX_PATH);
        if(!count || count>=MAX_PATH || !wcsrchr(path,L'\\')) throw std::runtime_error("local path");
        wcsrchr(path,L'\\')[1]=0;
        if(GetFileAttributesW((std::wstring(path)+L"nvngx_dlss.dll").c_str())==INVALID_FILE_ATTRIBUTES)
            throw std::runtime_error("optional local DLSS library absent");
        ngx=std::make_unique<aa::Runtime>(device.Get(),work);
        loadedModule();
        for(unsigned m=2;m<=7;m++){
            try{auto x=layout({m,0,baseScale});info.modeMask|=1u<<m;
                fprintf(logFile,"optimal mode=%u %ux%u -> %ux%u\n",m,x.w,x.h,x.outW,x.outH);
            }catch(...){fprintf(logFile,"mode %u unavailable\n",m);}
        }
    }catch(const std::exception& e){fprintf(logFile,"NGX unavailable %s\n",e.what());ngx.reset();info.modeMask=3;info.hintMask=1;}
    periodStart=GetTickCount64();
}
void updateStats(){
    auto now=GetTickCount64();
    if(now-statsAt<500)return;
    statsAt=now;
    if(now>periodStart){info.fps10=unsigned(10000ull*pairs/(now-periodStart));pairs=0;periodStart=now;}
    DXGI_QUERY_VIDEO_MEMORY_INFO mem{};
    if(adapter&&SUCCEEDED(adapter->QueryVideoMemoryInfo(0,DXGI_MEMORY_SEGMENT_GROUP_LOCAL,&mem))){
        info.usedMiB=unsigned(mem.CurrentUsage>>20);info.budgetMiB=unsigned(mem.Budget>>20);
    }
}
void status(unsigned error){
    info.ack=flight;info.state=error?3:1;info.error=error;
    info.active=stable.choice;info.w=stable.w;info.h=stable.h;info.outW=stable.outW;info.outH=stable.outH;
    fprintf(logFile,"ack=%u error=%u mode=%u hint=%u scale=%u size=%ux%u->%ux%u pair=%u fps10=%u gpu100=%u localMiB=%u\n",
        flight,error,info.active.mode,info.active.preset,info.active.scale,info.w,info.h,info.outW,info.outH,info.serial,info.fps10,info.gpu100,info.usedMiB);
}
bool waitingRetire;
void retire(Context* c,std::unique_ptr<Temporal>& old){
    retired=std::move(old);waitingRetire=bool(retired);
    if(waitingRetire)c->End(fence.Get());
}
void restore(Context* c,unsigned error){
    fprintf(logFile,"rollback seq=%u reason=%u\n",flight,error);
    draining=false;trying=false;restoring=true;framesWaiting=0;
    retire(c,pipeAA);pipeAA=std::move(backupAA);
    setConfig(stable);AAResize(iw,ih);info.error=error;
}
void request(Context* c,Choice v,unsigned seq){
    flight=seq;
    try{
        if(v.mode>7||!(info.modeMask&(1u<<v.mode)))throw std::runtime_error("unsupported mode");
        candidate=layout(v);
        if(ready&&v.mode==stable.choice.mode&&v.preset==stable.choice.preset&&v.scale==stable.choice.scale){status(0);return;}
        info.state=2;info.error=0;framesWaiting=0;draining=true;
        c->End(fence.Get());c->Flush();
        fprintf(logFile,"begin seq=%u mode=%u hint=%u scale=%u\n",seq,v.mode,v.preset,v.scale);
    }catch(const std::exception& ex){
        fprintf(logFile,"rejected %s\n",ex.what());
        if(!ready){setConfig(stable);AAResize(iw,ih);}
        status(1);
    }
}
void tick(Context* c,bool world,bool fresh){
    bool first=!started;
    if(first)init(c);if(world)++pairs;
    copyStatus();updateStats();
    if(waitingRetire&&c->GetData(fence.Get(),nullptr,0,D3D11_ASYNC_GETDATA_DONOTFLUSH)==S_OK){
        retired.reset();waitingRetire=false;
    }
    if(first){
        auto hint=number("C2AA_PRESET",0);
        if(hint>13||!(info.hintMask&(1u<<hint)))hint=0;
        unsigned initial=number("C2AA_MODE",0);
        if(initial>7 || !(info.modeMask&(1u<<initial))){
            fprintf(logFile,"startup mode=%u unavailable, using SMAA\n",initial);
            initial=1;hint=0;
        }
        request(c,{initial,hint,baseScale},0);
    }else if(draining){
        HRESULT ok=c->GetData(fence.Get(),nullptr,0,D3D11_ASYNC_GETDATA_DONOTFLUSH);
        if(ok==S_FALSE&&++framesWaiting<180)return;
        draining=false;framesWaiting=0;
        if(ok!=S_OK){if(!ready){setConfig(stable);AAResize(iw,ih);}status(2);return;}
        backupAA=std::move(pipeAA);setConfig(candidate);trying=true;
        try{
            if(mode>=2)pipeAA=std::make_unique<Temporal>(c);
            AAResize(iw,ih);
        }catch(const std::exception& e){fprintf(logFile,"create failed %s\n",e.what());restore(c,3);}
    }else if(trying||restoring){
        if(submittedPair){
            if(trying){stable=candidate;retire(c,backupAA);status(0);}
            else status(info.error);
            restoring=trying=false;
        }else if(failed||(world&&fresh&&++framesWaiting>120)){
            if(trying)restore(c,4);
            else {stable={{0,0,baseScale},baseW,baseH,baseW,baseH};restore(c,5);}
        }
    }else if(failed || (mode>=2 && world && fresh && !submittedPair && ++framesWaiting>=120)){
        stable={{0,0,baseScale},baseW,baseH,baseW,baseH};restore(c,failed?6:7);
    }else if(!waitingRetire&&world&&info.seq&&info.seq!=info.ack){
        request(c,info.request,info.seq);
    }
    if(submittedPair || !world)framesWaiting=0;
    submittedPair=false;
    copyStatus();
}
void stopController(){
    retired.reset();backupAA.reset();ngx.reset();
    if(shared)UnmapViewOfFile(shared);if(mapping)CloseHandle(mapping);if(lock)CloseHandle(lock);
}
}
extern "C" void AAGpu(Context* c,bool begin){
    if(!started||!c)return;
    auto& p=pulses[probeIndex];
    if(!p.clock||!p.start||!p.end)return;
    if(begin){
        if(measuring)return;
        if(p.pending){
            D3D11_QUERY_DATA_TIMESTAMP_DISJOINT data{};UINT64 a,b;
            if(c->GetData(p.clock.Get(),&data,sizeof(data),1)!=S_OK||c->GetData(p.start.Get(),&a,8,1)!=S_OK||c->GetData(p.end.Get(),&b,8,1)!=S_OK)return;
            if(!data.Disjoint&&data.Frequency&&b>=a)info.gpu100=unsigned(100000.*(b-a)/data.Frequency);
        }
        c->Begin(p.clock.Get());c->End(p.start.Get());measuring=true;
    }else if(measuring){
        c->End(p.end.Get());c->End(p.clock.Get());p.pending=true;measuring=false;probeIndex=(probeIndex+1)%5;
    }
}
extern "C" void AAControl(void* ctx,bool world,bool fresh){
    if(!ctx)return;
    if(!logFile){const wchar_t* name=_wgetenv(L"C2AA_LOG");logFile=_wfopen(name?name:L"engine-aa.log",L"w");if(!logFile)return;setvbuf(logFile,nullptr,_IONBF,0);}
    try{tick(static_cast<Context*>(ctx),world,fresh);}
    catch(const std::exception& e){fprintf(logFile,"controller failure %s\n",e.what());failed=true;}
}
extern "C" bool AAReady(UINT w,UINT h){
    if(!ready||failed||draining||w!=iw||h!=ih)return false;
    return mode<2||(completed==frame&&completed!=lastPair&&completed>0);
}
extern "C" void AADelivered(){lastPair=completed;submittedPair=true;++info.serial;++delivered;}
