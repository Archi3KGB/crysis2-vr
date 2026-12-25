static void* GameAudio(){
    ULONG_PTR audio=(ULONG_PTR)GetModuleHandleA("CrySoundSystem.dll"),env=0;
    if(!audio||!SafePeek(g_rifleGame+GENV_RVA_IN_GAMEREAL,&env)||!env)return NULL;
    for(int i=0;i<0x200;i+=8){
        ULONG_PTR obj=0,vt=0,driver=0,sys=0;
        if(SafePeek((void*)(env+i),&obj)&&obj&&SafePeek((void*)obj,&vt)&&vt==audio+0xa4b20 &&
           SafePeek((void*)(obj+0x208),&driver)&&driver&&SafePeek((void*)driver,&vt)&&vt==audio+0x9f390 &&
           SafePeek((void*)(driver+0x60),&sys)&&sys){
            char msg[100];AppendTextFile("campaign_rifle.txt",msg,sprintf(msg,"Audio env slot %x\n",i));
            return (void*)sys;
        }
    }
    return NULL;
}
static void InspectGameSounds(){
 static bool done;if(done||!UpgradeGameFocused())return;done=true;
 HMODULE lib=GetModuleHandleA("fmod_event64.dll");void* sys=GameAudio();
 char msg[256];AppendTextFile("campaign_rifle.txt",msg,sprintf(msg,"Audio driver=%d\n",sys!=NULL));
 if(!lib||!sys)return;
 #define FXGET(name,...) auto name=(int(*)(void*,__VA_ARGS__))GetProcAddress(lib,"FMOD_" #name);if(!name)return
 FXGET(EventSystem_GetNumProjects,int*);
 FXGET(EventSystem_GetProjectByIndex,int,void**);
 FXGET(EventProject_GetNumGroups,int*);
 FXGET(EventProject_GetGroupByIndex,int,bool,void**);
 FXGET(EventGroup_GetInfo,int*,char**);
 FXGET(EventGroup_GetNumEvents,int*);
 FXGET(EventGroup_GetEventByIndex,int,unsigned,void**);
 FXGET(Event_GetInfo,int*,char**,void*);
 #undef FXGET
 int np=0;if(EventSystem_GetNumProjects(sys,&np))return;
 AppendTextFile("campaign_rifle.txt",msg,sprintf(msg,"Audio projects=%d\n",np));
 for(int i=0;i<np&&i<512;i++){
   void* p=NULL;int ng=0;
   if(EventSystem_GetProjectByIndex(sys,i,&p)||!p||EventProject_GetNumGroups(p,&ng))continue;
   for(int j=0;j<ng&&j<256;j++){
    void* group=NULL;char* nm=NULL;int idx=0,ne=0;
    if(EventProject_GetGroupByIndex(p,j,false,&group)||!group||EventGroup_GetInfo(group,&idx,&nm)||!nm||EventGroup_GetNumEvents(group,&ne))continue;
    if(!strstr(nm,"scar")&&!strstr(nm,"handling")&&!strstr(nm,"reload")&&!strstr(nm,"weapon"))continue;
    AppendTextFile("campaign_rifle.txt",msg,sprintf(msg,"Audio group %d %d %.80s %d\n",i,j,nm,ne));
    for(int k=0;k<ne&&k<256;k++){
     void* event=NULL;char* name=NULL;
     if(!EventGroup_GetEventByIndex(group,k,4,&event)&&event&&!Event_GetInfo(event,&idx,&name,NULL)&&name)
      AppendTextFile("campaign_rifle.txt",msg,sprintf(msg,"Audio name %.64s %.128s\n",nm,name));
    }
   }
 }
}
