// The game selects PickAndThrow while holding an actor. Keep its trigger
// reserved for Left Grip release. Feed only a new right index press to the
// previous inventory item's fire mode, using the visible right hand's pose.
struct CarryFire {
    DWORD id, target;
    void *item, *mode;
    TrackedRifleSlot aim;
    bool armed, down;
    ULONGLONG last;
    void* Resolve(){
        if(!id || !item || CampaignItemById(id)!=item)return NULL;
        const ULONG_PTR* it=*(const ULONG_PTR**)item;
        void* w=((RifleGetObject)it[0x270/8])(item);
        if(!w)return NULL;
        const ULONG_PTR* vt=*(const ULONG_PTR**)w;
        int index=((int(*)(void*))vt[0x100/8])(w);
        if(index<0 || index>31)return NULL;
        void* fm=((void*(*)(void*,int))vt[0xf0/8])(w,index);
        if(!fm || *(void**)((BYTE*)fm+8)!=item)return NULL;
        switch(*(BYTE**)fm-g_rifleGame){
            case 0x812CF8: case 0x80F258: case 0x80F9E8: case 0x811FA8:
            case 0x80E128: case 0x80F608:return fm;
        }
        return NULL;
    }
    void Stop(){
        if(down && mode && Resolve()==mode)
            ((void(*)(void*))(*(ULONG_PTR**)mode)[35])(mode);
        down=false;
    }
    void Reset(){
        Stop();mode=NULL;armed=false;target=0;last=0;
    }
    void Remember(DWORD current,void* selected){
        if(target)Reset();
        id=current;item=selected;
        aim=g_rifleSlot;
    }
    void Poll(DWORD held, ULONGLONG now){
        DWORD input=g_riflePose.fingerInputs[0];
        if(!(input&256) || !held || !g_rightCostume.drawTick ||
           now!=g_rightCostume.drawTick || !(g_riflePose.handFlags&1)){
            Reset();return;
        }
        if(target!=held || now-last>160){Reset();target=held;}
        last=now;
        if(down && mode!=Resolve()){Reset();return;}
        // Automatic shots arrive on later game updates. Keep a separate
        // transform so the grab and the selected inventory slot stay intact.
        for(int k=0;k<12;k++)aim.world[k]=g_rightCostume.drawWorld[k]/
            (k%4==3?1.f:g_rightCostume.scale);
        if((input&255)<100){Stop();armed=true;return;}
        if(!armed || (input&255)<155)return;
        armed=false;
        mode=Resolve();
        if(!mode || aim.item!=item || aim.id!=id || _stricmp(CampaignItemClass(item),g_rightCostume.name))return;
        const ULONG_PTR* methods=*(const ULONG_PTR**)mode;
        auto ammo=(int(*)(void*))methods[12];
        int before=ammo(mode);
        bool ready=before>0 && ((bool(*)(void*,bool))methods[33])(mode,true);
        if(ready){
            down=true;
            ((void(*)(void*))methods[34])(mode);
        }
        char line[180];
        AppendTextFile("campaign_rifle.txt",line,sprintf(line,
          "Carry fire tick=%I64u target=%u item=%u ready=%d ammo=%d -> %d\n",now,held,id,ready,before,ammo(mode)));
    }
};
static CarryFire g_carryFire;
static const TrackedRifleSlot& CampaignAimSlot(void* fm){
    const CarryFire& c=g_carryFire;
    // StopFire ends input immediately. A queued shot can still query its
    // direction on the next update, while the same grab remains active.
    return fm && fm==c.mode && c.target && c.target==g_rightCostume.heldId &&
        GetTickCount64()-c.last<=150 ? c.aim : g_rifleSlot;
}
struct CarryFireFrame {
    bool active=false;
    void Poll(DWORD held,ULONGLONG now){active=true;g_carryFire.Poll(held,now);}
    ~CarryFireFrame(){if(!active && g_carryFire.target)g_carryFire.Reset();}
};
