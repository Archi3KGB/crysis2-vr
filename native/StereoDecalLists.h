// Prepared scenes share visibility, but the renderer consumes deferred items
// and appends/sorts forward items during each draw. Rewind just these two
// lists for the second draw. No texture, transform, depth or D3D state reuse.
struct SceneDecals {
    unsigned char* data;
    int count,capacity;
    bool valid() const {return count>=0 && capacity>=count && (!count || data);}
};
static_assert(sizeof(SceneDecals)==16,"unexpected x64 list");
struct StereoDecalPair {
    int slot,initialF,initialD,endF,endD;
    void* owner;
    unsigned char* deferredData;
    unsigned char* endedForward;
    DWORD thread;
    bool armed,ended,enabled,audit;
    unsigned samples,restoredF,restoredD;
    // Uninitialised static storage. No allocator, reserve or capacity change
    // inside either draw. Only the occupied prefix is copied.
    enum {MaxItems=65536};
    unsigned overLimit;
    unsigned char f[MaxItems*48],d[MaxItems*72];
    void init(unsigned char* m){
        // Retail renderer. Validate list offsets and the destructive clear.
        const unsigned char clear[]={0xc7,0x47,0x08,0,0,0,0};
        const unsigned char stride[]={0x48,0xc1,0xe7,0x04};
        const unsigned char forward[]={0xe8,0x9c,0xa5,0xff,0xff};
        const IMAGE_NT_HEADERS64* pe=(const IMAGE_NT_HEADERS64*)(m+((const IMAGE_DOS_HEADER*)m)->e_lfanew);
        if(pe->FileHeader.TimeDateStamp!=0x4dfb2bf2 || pe->OptionalHeader.SizeOfImage!=0x420000 ||
           memcmp(m+0x33862,clear,sizeof(clear)) || memcmp(m+0x335cc,stride,sizeof(stride)) ||
           memcmp(m+0xd485f,forward,sizeof(forward)))return;
        enabled=!strstr(GetCommandLineA(),"-vr-legacy-decals");
        audit=strstr(GetCommandLineA(),"-vr-decal-audit")!=NULL;
        const char* text=enabled?"Paired scene decal lists enabled.\n":"Legacy decal lists requested.\n";
        AppendTextFile("forward_stereo_decals.txt",text,(DWORD)strlen(text));
    }
    void visit(unsigned char* m,void* renderer,int eye,bool after){
        if(!enabled&&!audit)return;
        if(!eye || (eye==1&&!after))armed=ended=false;
        if(!eye)return;
        int s=*(int*)(m+0x354898);
        if(s<0||s>1||*(int*)(m+0x3b6f00)!=3){armed=false;return;}
        int depth=*(int*)(m+0x3cb830+s*4);
        SceneDecals& fw=*(SceneDecals*)(m+0x3cb850+((1+s*2)*18+5)*16);
        SceneDecals& de=*(SceneDecals*)(m+0x356270+s*32);
        if(!fw.valid()||!de.valid()){armed=false;return;}
        if(audit&&samples<80){
            char msg[196];int n=sprintf(msg,"eye=%d after=%d slot=%d depth=%d fw=%d/%d de=%d/%d owner=%p\n",
                eye,(int)after,s,depth,fw.count,fw.capacity,de.count,de.capacity,renderer);
            AppendTextFile("decal-scope.txt",msg,n);++samples;
        }
        if(!enabled)return;
        if(eye==1&&!after){
            if(depth!=1)return;
            if(fw.count>MaxItems||de.count>MaxItems){++overLimit;return;}
            slot=s;owner=renderer;thread=GetCurrentThreadId();
            initialF=fw.count;initialD=de.count;deferredData=de.data;
            if(initialF)memcpy(f,fw.data,initialF*48);
            if(initialD)memcpy(d,de.data,initialD*72);
            armed=true;
        }else if(armed && slot==s && owner==renderer && depth==1 && thread==GetCurrentThreadId()){
            if(eye==1&&after){endF=fw.count;endD=de.count;endedForward=fw.data;ended=true;}
            else if(eye==2&&!after&&ended){
                armed=false;
                if(initialD && endD==0 && de.count==0 && de.data==deferredData && de.capacity>=initialD){
                    memcpy(de.data,d,initialD*72);de.count=initialD;++restoredD;
                }
                // An in-place per-eye sort can change order even without appends.
                if(endF>=initialF && fw.count==endF && fw.data==endedForward &&
                   (endF>initialF || (initialF && memcmp(fw.data,f,initialF*48)))){
                    if(initialF)memcpy(fw.data,f,initialF*48);
                    fw.count=initialF;++restoredF;
                }
            }
        }else armed=false;
    }
    void finish(){
        if(!enabled)return;
        char msg[164];int n=sprintf(msg,"Replayed deferred lists=%u. Rewound forward lists=%u. Over limit=%u.\n",restoredD,restoredF,overLimit);
        AppendTextFile("forward_stereo_decals.txt",msg,n);enabled=armed=false;
    }
};
static StereoDecalPair g_stereoDecalPair;
