// Read only properties of the game's own radar movie.
typedef bool (*RadarGetVariable)(void*,const char*,PauseFlashValue*);
static RadarGetVariable g_radarRead;
static double RadarValue(void* movie,const char* path){
    PauseFlashValue v={};
    if(!g_radarRead(movie,path,&v))return -9999;
    if(v.type==2)return v.number&255;
    if(v.type==3)return v.number;
    if(v.type==5){double n;memcpy(&n,&v.number,8);return n;}
    if(v.type==6)return v.scalar;
    return -9999;
}
// Only use visible enemy symbols from the single-player HUD. The stock map
// applies its own rotation, visibility rules and icon lifetimes before this read.
static void ReadWristRadar(void* movie){
    if(!g_interfaceEnabled || !g_radarRead)return;
    static LONG64 last;
    static LONG64 lastShot[32];
    static unsigned int previousSlots;
    LONG64 now=GetTickCount64();
    if(now-last<66 || !InterfaceSignalFresh(ReadInterfaceSignal(&g_interfaceState->equipmentShown)>>2,now,450)
       || !CampaignHudMovie(movie,"allinone_hud_3d.gfx"))return;
    if(now-last>250)previousSlots=0;
    last=now;
    unsigned int slots=0;
    WristRadarFrame frame={};
    auto get=[&](const char* name){return (float)RadarValue(movie,name);};
    if(get("Root_Radar._visible")==1){
        const float x=get("Root_Radar.Player._x"), y=get("Root_Radar.Player._y");
        const float scale=get("Root_Radar.MapExternal._xscale");
        if(scale>0 && scale<=2000 && x>-1024 && x<1024 && y>-1024 && y<1024){
            // These are the suit detection gauge and the game's area-clear
            // animation. Never infer a clear from an empty or hidden map.
            const float danger=get("Root_Radar.StealthBar._currentframe");
            const float sweep=get("Root_Radar.ClearStage._currentframe");
            frame.threat=danger>=1 && danger<=100 ? (int)danger-1 : 0;
            frame.clear=sweep>1 && sweep<=26 ? (int)sweep-1 : 0;
            for(int k=0;k<32;k++){
                char key[100];
                auto prop=[&](const char* suffix){
                    sprintf(key,"Root_Radar.M%d.%s",k,suffix);
                    return get(key);
                };
                // Slot numbers change with mission and spawn order. 11 is the player,
                // 9/10 are mission icons. Only accept the alertness marker (frame 1).
                if(prop("_visible")!=1 || prop("Icons._currentframe")!=1 ||
                   prop("_alpha")<=0 || prop("Icons._visible")!=1 || prop("Icons._alpha")<=0)continue;
                float dx=prop("_x")-x, dy=prop("_y")-y;
                if(!(dx*dx+dy*dy<=256*256))continue;
                // The Icons clip already includes the map yaw. Its child timeline
                // picks neutral / aware / combat; firing has its own short sequence.
                const float heading=prop("Icons._rotation");
                const float alert=prop("Icons.Alertness._currentframe");
                if(!(heading>=-180 && heading<=180 && alert>=1 && alert<=4))continue;
                int flags=(int)alert;
                // Scaleform briefly resets the shot animation between rounds.
                // Hold the flash only for a continuously visible slot.
                const unsigned int bit=1u<<k;
                if(!(previousSlots&bit))lastShot[k]=0;
                if(prop("Icons.Firing._currentframe")>1 && prop("Icons.Firing._visible")==1)lastShot[k]=now;
                if(InterfaceSignalFresh(lastShot[k],now,850))flags|=8;
                slots|=bit;
                if(flags==1)continue;
                if(prop("Icons.Alertness.Up._visible")==1)flags|=16;
                else if(prop("Icons.Alertness.Down._visible")==1)flags|=32;
                frame.scale=scale;
                frame.points[frame.count++]={dx,dy,heading,flags};
            }
        }
    }
    previousSlots=slots;
    // One producer (HUD advance). Repeated identical samples refresh the
    // heartbeat without forcing a new texture upload.
    if(memcmp(&frame,&g_interfaceState->radar,sizeof(frame))){
        InterlockedIncrement64(&g_interfaceState->radarRevision);
        g_interfaceState->radar=frame;
        InterlockedExchange64(&g_interfaceState->radarTick,now);
        InterlockedIncrement64(&g_interfaceState->radarRevision);
    }else InterlockedExchange64(&g_interfaceState->radarTick,now);
}
typedef void (*RadarAdvance)(void*,float);
static RadarAdvance g_radarAdvance;
static PVOID volatile* g_radarAdvanceSlot;
static void WatchAdvance(void* movie,float dt){
    g_radarAdvance(movie,dt);
    ReadWristRadar(movie);
}
static void StartRadar(unsigned char* module){
    if(!g_radarRead)return;
    PVOID volatile* ptr=(PVOID volatile*)(module+0x461850);
    if(*ptr!=module+0x130c80)return;
    g_radarAdvance=(RadarAdvance)*ptr;
    if(SetCameraProbeSlot(ptr,(PVOID)g_radarAdvance,(PVOID)WatchAdvance))g_radarAdvanceSlot=ptr;
}
static void StopRadar(){
    if(g_radarAdvanceSlot)SetCameraProbeSlot(g_radarAdvanceSlot,(PVOID)WatchAdvance,(PVOID)g_radarAdvance);
    g_radarAdvanceSlot=NULL;
}
