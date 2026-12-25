#include <wincrypt.h>
#pragma comment(lib,"advapi32.lib")
static bool MotionGameMatches(){
 static const BYTE expected[]={0x4e,0x51,0xae,0xa1,0x5e,0x67,0x90,0x66,0xbc,0x8c,0xb3,0xbe,0x2d,0x29,0xbc,0x61,0x15,0x6d,0xff,0x99,0xac,0x78,0x97,0x70,0x36,0xf3,0x13,0xbd,0x56,0x8f,0x73,0x31};
 WCHAR path[MAX_PATH];
 DWORD len=GetModuleFileNameW((HMODULE)g_rifleGame,path,MAX_PATH);
 if(!len||len>=MAX_PATH)return false;
 HANDLE file=CreateFileW(path,GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_DELETE,NULL,OPEN_EXISTING,FILE_FLAG_SEQUENTIAL_SCAN,NULL);
 if(file==INVALID_HANDLE_VALUE)return false;
 HCRYPTPROV provider=0;
 HCRYPTHASH hash=0;
 bool ok=false;
 if(CryptAcquireContextW(&provider,NULL,NULL,PROV_RSA_AES,CRYPT_VERIFYCONTEXT) &&
    CryptCreateHash(provider,CALG_SHA_256,0,0,&hash)){
  BYTE buf[16384];DWORD got;
  while(ReadFile(file,buf,sizeof(buf),&got,NULL)){
   if(!got){
    DWORD n=sizeof(expected);
    ok=CryptGetHashParam(hash,HP_HASHVAL,buf,&n,0)&&n==sizeof(expected)&&!memcmp(buf,expected,n);
    break;
   }
   if(!CryptHashData(hash,buf,got,0))break;
  }
 }
 if(hash)CryptDestroyHash(hash);
 if(provider)CryptReleaseContext(provider,0);
 CloseHandle(file);
 return ok;
}
extern "C" void LaunchAdapter(), PreviewAdapter();
static unsigned char *motionRelay[2];
static const unsigned char motionSite[2][7]={{0x41,0xff,0x93,0xe0,0,0,0},{0x41,0xff,0x92,0x80,1,0,0}};
static const DWORD motionOffset[]={0x2a9065,0x2aa135};
static void MotionSites(bool install){
  char setting[4]={};
 const bool enabled=GetEnvironmentVariableA("C2VR_MOTION_GRENADES",setting,4)==1 && setting[0]=='1';
 const bool trace=GetEnvironmentVariableA("C2VR_MOTION_TRACE",setting,4)==1 && setting[0]=='1';
 motionEnabled=false;
 if(install && !enabled && !trace)return;
 motionTrace=false;
 if(install && !MotionGameMatches())return;
 motionTrace=install && trace;
 const unsigned char path[]={0xf3,0x41,0x0f,0x10,0x45,0x68,0xf3,0x0f,0x11,0x44,0x24,0x20,0x4c,0x8b,0x1e,0x4c,0x8b,0x8c,0x24,0x10,0x01,0,0,0x4c,0x8b,0xc5,0x49,0x8b,0xd4,0x48,0x8b,0xce};
 if(install && memcmp(g_rifleGame+0x2a9045,path,sizeof(path)))return;
 for(int i=0;i<(install&&!trace?1:2);i++){
  unsigned char* p=g_rifleGame+motionOffset[i];
  if(!install){
   if(motionRelay[i] && WriteBytes(p,motionSite[i],7)){ VirtualFree(motionRelay[i],0,MEM_RELEASE);motionRelay[i]=0; }
   continue;
  }
  if(motionRelay[i]||memcmp(p,motionSite[i],7))continue;
  unsigned char* stub=AllocCaveNear(p);if(!stub)continue;
  unsigned char buf[14]={0xff,0x25};
  ULONG_PTR fn=(ULONG_PTR)(i?PreviewAdapter:LaunchAdapter);
  memcpy(buf+6,&fn,8);memcpy(stub,buf,14);FlushInstructionCache(GetCurrentProcess(),stub,14);
  unsigned char call[7]={0xe8,0,0,0,0,0x90,0x90};
  LONG delta=(LONG)(stub-(p+5));memcpy(call+1,&delta,4);
  if(WriteBytes(p,call,7))motionRelay[i]=stub;else VirtualFree(stub,0,MEM_RELEASE);
  if(i==0 && motionRelay[0] && enabled)motionEnabled=true;
 }
}
static void MotionLog(const char* msg){if(motionTrace)AppendTextFile("quest_movement.txt",msg,(int)strlen(msg));}
extern "C" void MotionLaunch(void* projectile,float* pos,float* dir,float* extra,float stock,void* mode){
 typedef void (*Launch)(void*,float*,float*,float*,float);
 Launch launch=(Launch)(*(ULONG_PTR**)projectile)[28];
 bool valid=IsLocalBeltThrow(mode);
 float applied=stock;
  CampaignGrenadeThrow& rel=g_campaignGrenade;
 if(valid && motionEnabled && rel.motionMatched && !rel.motionApplied &&
    rel.motionRelease && GetTickCount64()-rel.motionRelease<=2900 &&
    rel.motionMode==mode && *(void**)((BYTE*)mode+8)==CampaignItemById(rel.item) &&
    *(void**)((BYTE*)CampaignItemById(rel.item)+0x4e0)==mode &&
    (BYTE*)launch==g_rifleGame+0x2b2ae0){
  // 20% is the private VR lower endpoint. Preserve the live multiplier and inherited motion.
  if(C2VRGrenadeMotion::ApplyGamePower(rel.motionFraction,0.2f*stock,stock,applied))
   rel.motionApplied=true;
 }
 launch(projectile,pos,dir,extra,applied);
 if(valid && motionTrace){
  char line[550];
  sprintf(line,"Motion A type=%s mode=%u stock=%.5f applied=%.5f method=%llX belt=%d pos=%.3f,%.3f,%.3f dir=%.3f,%.3f,%.3f inherited=%.3f,%.3f,%.3f\n",
   CampaignItemClass(CampaignItemById(g_campaignGrenade.item)),g_interfaceState?(unsigned)((g_interfaceState->modes>>3)&3):0,stock,applied,
   (ULONGLONG)((unsigned char*)launch-g_rifleGame),g_campaignGrenade.ammoBefore,pos[0],pos[1],pos[2],dir[0],dir[1],dir[2],extra[0],extra[1],extra[2]);
  MotionLog(line);
    void* ent=*(void**)((BYTE*)projectile+0x18);
  void* phys=((void*(*)(void*))(*(ULONG_PTR**)ent)[0x1f0/8])(ent);
  BYTE* params=*(BYTE**)((BYTE*)projectile+0x38);
  if(phys && params){
   struct Dynamics{int type,part,id; float velocity[3]; BYTE tail[232];} state={8,INT_MIN,INT_MIN};
   int ok=((int(*)(void*,void*))(*(ULONG_PTR**)phys)[6])(phys,&state);
   float* v=state.velocity;
   flightId=((DWORD(*)(void*))(*(ULONG_PTR**)ent)[1])(ent);
   flightTick=GetTickCount64();
   sprintf(line,"Physics id=%u base=%.4f valid=%d v=%.4f,%.4f,%.4f speed=%.4f\n",flightId,*(float*)(params+0x50),ok,v[0],v[1],v[2],sqrt(v[0]*v[0]+v[1]*v[1]+v[2]*v[2]));
   MotionLog(line);
  }

 }
}
extern "C" bool MotionPreview(void* ctx,void* a,void* b,void* c,void* d,float stock,void* e,void* f,void* g,void* h,float j,void* mode){
 typedef bool (*Preview)(void*,void*,void*,void*,void*,float,void*,void*,void*,void*,float);
 Preview preview=(Preview)(*(ULONG_PTR**)ctx)[48];
 float applied=stock;
 if(IsLocalBeltThrow(mode)){
  // PREVIEW_SCALE
  char line[180];sprintf(line,"Motion B stock=%.5f applied=%.5f method=%llX\n",stock,applied,(ULONGLONG)((unsigned char*)preview-g_rifleGame));MotionLog(line);
 }
 return preview(ctx,a,b,c,d,applied,e,f,g,h,j);
}


