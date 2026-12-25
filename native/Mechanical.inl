// Borrow the running game's event system. No second audio device or sample files.
enum MechanicalEvent {MagOff,MagOn,RailBack};
// Keep the stock event in its original mixer group. Only the playback cursor
// of this instance is controlled. Unrecognized audio mods play uninterrupted.
struct RailClip {
    void *channel,*sample,*instance;
    unsigned gap,heldAt;
    bool paused,lost;
    ULONGLONG started;
    int (*current)(void*,void**);
    int (*position)(void*,unsigned*,unsigned);
    int (*seek)(void*,unsigned,unsigned);
    int (*pause)(void*,int);
    int (*stop)(void*,int);
    void Begin(void* event){
        HMODULE ex=GetModuleHandleA("fmodex64.dll");
        HMODULE lib=GetModuleHandleA("fmod_event64.dll");
        if(!ex||!lib)return;
        auto group=(int(*)(void*,void**))GetProcAddress(lib,"FMOD_Event_GetChannelGroup");
        auto get=(int(*)(void*,int,void**))GetProcAddress(ex,"FMOD_ChannelGroup_GetChannel");
        auto length=(int(*)(void*,unsigned*,unsigned))GetProcAddress(ex,"FMOD_Sound_GetLength");
        auto name=(int(*)(void*,char*,int))GetProcAddress(ex,"FMOD_Sound_GetName");
        current=(decltype(current))GetProcAddress(ex,"FMOD_Channel_GetCurrentSound");
        position=(decltype(position))GetProcAddress(ex,"FMOD_Channel_GetPosition");
        seek=(decltype(seek))GetProcAddress(ex,"FMOD_Channel_SetPosition");
        // Pause the event clock too, so its lifetime cannot run out mid-hold.
        pause=(decltype(pause))GetProcAddress(lib,"FMOD_Event_SetPaused");
        stop=(decltype(stop))GetProcAddress(lib,"FMOD_Event_Stop");
        void *g=NULL,*c=NULL,*s=NULL;char nm[96]={};unsigned len=0;
        if(!group||!get||!name||!length||!current||!position||!seek||!pause||!stop||
            group(event,&g)||!g||get(g,0,&c)||!c||current(c,&s)||!s||
            length(s,&len,1)||name(s,nm,sizeof(nm)))return;
        if(len==1551&&!strcmp(nm,"scar_tac_cock_reloadempty"))gap=360;
        else if(len==1333&&!strcmp(nm,"tac_cock_reloadempty"))gap=250;
        else return;
        channel=c;sample=s;instance=event;started=GetTickCount64();paused=false;lost=false;heldAt=gap;
        if(gap==360)seek(c,105,1); // trim the quiet lead-in
    }
    void Step(bool release,bool cancel){
        if(!channel||(paused&&!release&&!cancel))return;
        void* live=NULL;unsigned ms=0;
        if(current(channel,&live)||live!=sample){
            const char* expired="Rail audio voice expired\n";
            AppendTextFile("campaign_rifle.txt",expired,(unsigned)strlen(expired));
            lost=!cancel;channel=NULL;return;
        }
        if(cancel||position(channel,&ms,1)){stop(instance,1);channel=NULL;return;}
        if(!release&&(paused||ms<gap))return;
        int result=0;
        if(!release){
            result=pause(instance,1);
            paused=!result;
            if(paused)heldAt=ms;
        }else{
            if(ms<gap)result=seek(channel,gap,1);
            if(paused&&pause(instance,0)){stop(instance,1);result=-1;}
        }
        char line[160];
        AppendTextFile("campaign_rifle.txt",line,sprintf(line,"Rail audio %s pos=%u split=%u elapsed=%llu result=%d\n",
            release?"return":"hold",ms,gap,GetTickCount64()-started,result));
        if(release||result)channel=NULL;
    }
};
static RailClip railClip;
// FMOD limits simultaneous instances. Retire only the previous matching
// voice started here, never the mixer group or another gameplay event.
struct MechanicalVoice {
    void *event,*channel,*sample,*bank;
    ULONGLONG tick;
    char path[96];
    bool Identify(void* ev,void*& c,void*& s){
        auto ex=GetModuleHandleA("fmodex64.dll");
        auto lib=GetModuleHandleA("fmod_event64.dll");
        if(!ex||!lib)return false;
        auto group=(int(*)(void*,void**))GetProcAddress(lib,"FMOD_Event_GetChannelGroup");
        auto get=(int(*)(void*,int,void**))GetProcAddress(ex,"FMOD_ChannelGroup_GetChannel");
        auto current=(int(*)(void*,void**))GetProcAddress(ex,"FMOD_Channel_GetCurrentSound");
        void* g=NULL;
        return group&&get&&current&&!group(ev,&g)&&g&&!get(g,0,&c)&&c&&!current(c,&s)&&s;
    }
    bool Retire(void* owner,const char* name){
        void *c=NULL,*s=NULL;
        if(!event||bank!=owner||strcmp(path,name)||GetTickCount64()-tick>2000||
            !Identify(event,c,s)||c!=channel||s!=sample)return false;
        auto stop=(int(*)(void*,int))GetProcAddress(GetModuleHandleA("fmod_event64.dll"),"FMOD_Event_Stop");
        if(!stop||stop(event,1))return false;
        event=NULL;
        return true;
    }
    void Record(void* ev,void* owner,const char* name){
        event=NULL;
        if(Identify(ev,channel,sample)){
            event=ev;bank=owner;strcpy(path,name);tick=GetTickCount64();
        }
    }
};
static MechanicalVoice voices[3][2];
static void* CampaignEventSystem(){
    ULONG_PTR audio=(ULONG_PTR)GetModuleHandleA("CrySoundSystem.dll"),env=0;
    ULONG_PTR obj=0,vt=0,driver=0,sys=0;
    if(audio && SafePeek(g_rifleGame+GENV_RVA_IN_GAMEREAL,&env) && env &&
       SafePeek((void*)(env+0xa8),&obj)&&obj&&SafePeek((void*)obj,&vt)&&vt==audio+0xa4b20 &&
       SafePeek((void*)(obj+0x208),&driver)&&driver&&SafePeek((void*)driver,&vt)&&vt==audio+0x9f390 &&
       SafePeek((void*)(driver+0x60),&sys))return (void*)sys;
    return NULL;
}
static void MechanicalCue(const char* name,MechanicalEvent cue,bool empty=false,bool tail=false){
    unsigned profile=CampaignInventoryIndex(name);
    if(!profile||kInventoryProfiles[profile].layout!=InventoryTracked||!UpgradeGameFocused())return;
    void* sys=CampaignEventSystem();
    HMODULE lib=GetModuleHandleA("fmod_event64.dll");
    if(!lib||!sys)return;
    #define CUE_FN(fn,...) static auto fn=(int(*)(void*,__VA_ARGS__))GetProcAddress(lib,"FMOD_" #fn);if(!fn)return
    CUE_FN(EventSystem_GetNumProjects,int*);
    CUE_FN(EventSystem_GetProjectByIndex,int,void**);
    CUE_FN(EventProject_GetNumGroups,int*);
    CUE_FN(EventProject_GetGroupByIndex,int,bool,void**);
    CUE_FN(EventGroup_GetInfo,int*,char**);
    CUE_FN(EventGroup_GetEvent,const char*,unsigned,void**);
    CUE_FN(Event_GetState,unsigned*);
    #undef CUE_FN
    static auto start=(int(*)(void*))GetProcAddress(lib,"FMOD_Event_Start");
    if(!start)return;
    char wanted[80],sound[96],msg[320];
    const char* model=kInventoryProfiles[profile].name;
    sprintf(wanted,"%s_handling",!_stricmp(model,"SCARAB")?"scar":model);
    sprintf(sound,"tac_%s_reload%s_fp",cue==MagOff?"magout":cue==MagOn?"magin":"cock",
            empty||cue==RailBack?"empty":"full");
    void* group=NULL;void* fallback=NULL;int np=0;
    if(EventSystem_GetNumProjects(sys,&np))return;
    for(int i=0;i<np&&i<512&&!group;i++){
        void* p=NULL;int ng=0;
        if(EventSystem_GetProjectByIndex(sys,i,&p)||!p||EventProject_GetNumGroups(p,&ng))continue;
        for(int j=0;j<ng&&j<256;j++){
            void* q=NULL;char* nm=NULL;int idx=0;
            if(EventProject_GetGroupByIndex(p,j,false,&q)||!q||EventGroup_GetInfo(q,&idx,&nm)||!nm)continue;
            if(!_stricmp(nm,wanted)){group=q;break;}
            if(!_stricmp(nm,"scar_handling"))fallback=q;
        }
    }
    void* ev=NULL;int result=-1;
    MechanicalVoice* voice=&voices[cue][empty||cue==RailBack];
    bool replaced=group&&voice->Retire(group,sound);
    if(group)result=EventGroup_GetEvent(group,sound,0,&ev);
    if(result!=85&&(result||!ev)&&fallback&&fallback!=group){
        group=fallback;replaced=voice->Retire(group,sound);
        ev=NULL;result=EventGroup_GetEvent(group,sound,0,&ev);
        strcpy(wanted,"scar_handling");
    }
    unsigned state=0;
    if(!result&&ev)result=start(ev);
    // The stock empty reload can already own this event. Never stop a
    // voice we didn't start. Use the matching alternate in the same bank.
    if(result==85&&group&&cue!=RailBack){
        sprintf(sound,"tac_%s_reload%s_fp",cue==MagOff?"magout":"magin",empty?"full":"empty");
        voice=&voices[cue][!empty];
        replaced=voice->Retire(group,sound)||replaced;
        ev=NULL;
        result=EventGroup_GetEvent(group,sound,0,&ev);
        if(!result&&ev)result=start(ev);
    }
    if(!result&&ev){voice->Record(ev,group,sound);Event_GetState(ev,&state);if(cue==RailBack)railClip.Begin(ev);}
    if(replaced)AppendTextFile("campaign_rifle.txt","Replaced prior cue\n",19);
    if(tail){
        AppendTextFile("campaign_rifle.txt",msg,sprintf(msg,"Rail audio recovery result=%d tracked=%d\n",result,railClip.channel!=NULL));
        return;
    }
    const char* action=cue==MagOff?"mag-out":cue==MagOn?"mag-in":"rail-cycle";
    AppendTextFile("campaign_rifle.txt",msg,sprintf(msg,"%.32s cue %s accepted=%d tick=%llu event=%s/%s result=%d state=%x\n",name,action,!result&&ev,GetTickCount64(),wanted,sound,result,state));
}
static void MechanicalRail(void* item,DWORD id,bool dragging,float progress){
    static DWORD owner;
    static bool back;
    if(!item||!id||!(g_riflePose.handFlags & g_rifleScarabReload)||(back&&!UpgradeGameFocused())){
        railClip.Step(false,true);owner=0;back=false;return;
    }
    if(owner!=id){railClip.Step(false,true);owner=id;back=false;}
    if(dragging && !back && progress>.18f){
        railClip.lost=false;
        MechanicalCue(CampaignItemClass(item),RailBack);
        back=true;
    }
    bool release=!dragging || progress<.07f;
    railClip.Step(release,false);
    if(release && back && railClip.lost){
        // A virtualized voice may have been reclaimed while held. Seek
        // the replacement to the original split before the next mix.
        const ULONGLONG since=railClip.started;
        const unsigned split=railClip.gap;
        const unsigned resumeAt=railClip.heldAt;
        railClip.lost=false;
        MechanicalCue(CampaignItemClass(item),RailBack,true,true);
        if(railClip.channel){
            railClip.started=since;
            if(railClip.gap==split && !railClip.seek(railClip.channel,resumeAt,1))
                railClip.Step(true,false);
            else railClip.Step(false,true);
        }
    }
    if(release)back=false;
}
