// EA campaign. Read-only consumer of the same probable-hit query used by the game.
// No input, fire mode, RNG, recoil, laser attachment or AA state is changed here.
#include "../Sight124.h"
extern "C" bool SightDepth124(void*,void*,int,const SightEye124*);
extern "C" bool SightDraw124(void*,void*,const SightEye124*);
extern "C" void SightStop124();
static bool PredictCampaignSurface(ArmVector& startPoint, ArmVector& endPoint, bool& found){
    const ULONGLONG now=GetTickCount64();
    if(!g_rifleSlot.item || g_rifleSlot.visualOnly || now-g_rifleSlot.viewTick>100 ||
       now-g_riflePose.tick>150 || (g_riflePose.handFlags&(8|g_rifleHandsOnly)))return false;
    ULONG_PTR mode=0,table=0;
    if(!SafePeek((unsigned char*)g_rifleSlot.item+0x4E0,&mode)||!mode||
       !SafePeek((const void*)mode,&table)||!table)return false;
    bool valid=false;
    for(unsigned i=0;i<sizeof(g_rifleFireTables)/sizeof(*g_rifleFireTables);++i)
        if((ULONG_PTR)g_rifleFireTables[i]==table && g_rifleHitSlots[i])valid=true;
    if(!valid || !HasFreshRifleAim((void*)mode))return false;
    ArmVector muzzle;
    if(!CampaignTrackedMuzzle((void*)mode,muzzle))return false;
    found=false;
    float hit[3]={};
    UseTrackedProbableHit((void*)mode,hit,3000.f,&found,NULL);
    endPoint=ArmVector(hit[0],hit[1],hit[2]);
    startPoint=muzzle;
    return true;
}
namespace sight124 {
static HANDLE mapping;
static volatile LONG64* data;
static LONG64 key;
static DWORD config;
static unsigned ready, eyes;
static float hit[3], origin[3], pulse;
static SightEye124 pair[2];
static bool audit;
static void start(){
    char name[96];
    sprintf(name,"Local\\C2VR-EA-Sight124-%u",GetCurrentProcessId());
    mapping=CreateFileMappingA(INVALID_HANDLE_VALUE,NULL,PAGE_READWRITE,0,8,name);
    if(mapping)data=(volatile LONG64*)MapViewOfFile(mapping,FILE_MAP_WRITE|FILE_MAP_READ,0,0,8);
    audit=strstr(GetCommandLineA(),"-vr-sight-audit")!=NULL;
}
static void stop(){
    SightStop124();
    if(data)UnmapViewOfFile((const void*)data);
    if(mapping)CloseHandle(mapping);
    data=NULL;mapping=NULL;
}
static DWORD read(){
    if(!data)return 0;
    const ULONGLONG v=InterlockedCompareExchange64(data,0,0);
    const DWORD m=(DWORD)v;
    return GetTickCount()-(DWORD)(v>>32)<400 && (m&7)>0 && (m&7)<=4 && ((m>>3)&7)<6 ? m:0;
}
static bool query(){
    ArmVector from,to;
    bool found=false;
    if(!PredictCampaignSurface(from,to,found) || !found)return false;
    memcpy(hit,&to,sizeof(hit));
    memcpy(origin,&from,sizeof(origin));
    const ULONGLONG age=GetTickCount64()-g_lastCampaignShot;
    pulse=g_campaignShotWeapon==g_rifleSlot.item && age<210 ? (210-age)/210.f:0;
    return true;
}
}
static void SightCamera124(const float* camera,int eye,LONG64 frame,bool allowed,bool zoom){
    using namespace sight124;
    if(!eye){
        key=0;ready=eyes=0;config=allowed?read():0;
        if(!config || !frame || (zoom && (config&(1<<29))) || !query())return;
        key=frame;
    }
    if(!allowed || !key || frame!=key || (zoom && (config&(1<<29))))return;
    if(SightProject124(pair[eye],camera,origin,hit,config,pulse))eyes|=1<<eye;
}
