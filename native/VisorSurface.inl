extern "C" void* VisorIntercept(void*);
extern "C" void VisorFrame(bool,bool,bool,bool);
extern "C" void* VisorCopy(void*,bool,UINT,UINT,UINT);
extern "C" void VisorDone();
extern "C" unsigned VisorCount();
static void* visorCtx;
static void *visorOriginal,*visorHook;
static void StartSurface(bool enabled){
 static bool last;
 if(last && !enabled){char l[128]; int m=sprintf(l,"Visor live wrapped eye frames=%u\n",VisorCount());AppendTextFile("campaign_presentation.txt",l,m);}
 last=enabled;
 if(enabled && !visorCtx && g_stereoPresentChain && !g_visibilityEnabled){
    void* device=NULL;
    if(FAILED(((ChainGetDevice)(*(void***)g_stereoPresentChain)[7])(g_stereoPresentChain,kStereoDevice,&device))||!device)return;
    ((DeviceGetContext)(*(void***)device)[40])(device,&visorCtx);
    ReleaseStereoObject(device);
    if(!visorCtx)return;
    void** slot=(*(void***)visorCtx)+8;
    visorOriginal=*slot;
    visorHook=VisorIntercept(visorCtx);
    if(!SetCameraProbeSlot((PVOID volatile*)slot,visorOriginal,visorHook)){ReleaseStereoObject(visorCtx);return;}
 }
 const LONG64 bits=g_campaignMovieState?*g_campaignMovieState:0;
 if(visorCtx)VisorFrame(enabled,(bits&(1LL<<61))!=0,(bits&(1LL<<60))!=0,(bits&(1LL<<58))!=0);
}
static void EndSurface(){
 if(visorCtx){
    SetCameraProbeSlot((PVOID volatile*)((*(void***)visorCtx)+8),visorHook,visorOriginal);
    VisorDone();
    ReleaseStereoObject(visorCtx);
 }
}
