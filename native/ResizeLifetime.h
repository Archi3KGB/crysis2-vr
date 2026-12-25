// Retail 64-bit DX11. This file is compiled into our launcher only.
// Use the post effect's own mesh ownership convention. No D3D resource is
// released directly, and a different renderer layout stays on the stock path.
namespace resize12 {
static unsigned char* image;
static unsigned char* stub;
static unsigned kept, rebuilt, dropped, refused, querySets, events;
struct QuerySlot {int frame;unsigned samples,flags,pad;void* query;};
static_assert(sizeof(QuerySlot)==24,"DX11 query pool ABI");
static QuerySlot* previous;
static void* priorQueries[4096];
static unsigned keptQueries,relocated;
static QuerySlot* reusing;
static void* resizeDevice;
static bool sameDevice(void* object,void* expected){
    if(!object||!expected)return false;
    void* current=nullptr;
    auto vt=*(void***)object;
    ((void(STDMETHODCALLTYPE*)(void*,void**))vt[3])(object,&current);
    bool same=current==expected;
    if(current)((IUnknown*)current)->Release(); // balance GetDevice
    return same;
}
struct QueryDesc {unsigned kind,flags;};
static bool matchingQuery(void* query,unsigned kind){
    if(!sameDevice(query,resizeDevice))return false;
    QueryDesc desc={~0u,~0u};
    ((void(STDMETHODCALLTYPE*)(void*,QueryDesc*))(*(void***)query)[8])(query,&desc);
    return desc.kind==kind && !desc.flags;
}
// The retail initialiser clears the entire array before the slot reset
// can see the old query. Keep validated same-device occlusion queries,
// invalidating the frame and visibility data just as in an empty slot.
static void* resetPool(void* dest,int fill,size_t bytes){
    reusing=nullptr;
    if(previous && dest && !fill && bytes==4096*sizeof(QuerySlot) &&
       renderThread==GetCurrentThreadId() && image && *(void**)(image+0x362bf0)==resizeDevice){
        auto slots=(QuerySlot*)dest;
        bool intact=true;
        for(unsigned j=0;j<4096;++j)if(slots[j].query!=priorQueries[j]){intact=false;break;}
        if(intact){
            reusing=slots;
            if(previous!=dest)++relocated;
            ++querySets;
        }
    }
#ifdef AA_STRESS_DIAGNOSTICS
    if(kept<5){
        char txt[210];int n=sprintf(txt,"QA queries keep=%u old=%p new=%p fill=%d bytes=%zu reuse=%d prevKept=%u\n",kept,previous,dest,fill,bytes,(int)(reusing!=nullptr),keptQueries);
        AppendTextFile("prepared-scene.txt",txt,n);
    }
#endif
    previous=nullptr;
    return reusing?dest:memset(dest,fill,bytes);
}
static void resetSlot(QuerySlot* slot){
    if(reusing && (ULONG_PTR)slot>=(ULONG_PTR)reusing && (ULONG_PTR)slot<(ULONG_PTR)(reusing+4096) &&
       renderThread==GetCurrentThreadId() && matchingQuery(slot->query,1)){
        ++keptQueries;slot->frame=-1;slot->samples=slot->flags=slot->pad=0;
    }else{
        ((void(*)(QuerySlot*))(image+0x9c0f0))(slot);
    }
    if(reusing && slot==reusing+4095){reusing=nullptr;resizeDevice=nullptr;}
}
static HRESULT STDMETHODCALLTYPE createEvent(void* device,const QueryDesc* desc,void** out){
    if(resizeDevice==device && renderThread==GetCurrentThreadId() &&
       (out==(void**)(image+0x362b50)||out==(void**)(image+0x362b58)) &&
       desc && !desc->kind && !desc->flags && matchingQuery(*out,0)){
        ++events;return S_OK;
    }
    using Fn=HRESULT(STDMETHODCALLTYPE*)(void*,const QueryDesc*,void**);
    return ((Fn)(*(void***)device)[24])(device,desc,out);
}
// Render thread recorded in AAResize.
static const unsigned char initCall[]={0xe8,0x65,0xce,0x19,0};
static bool readPtr(ULONG_PTR base,ULONG_PTR offset,ULONG_PTR& result){
    return base>=65536 && SafePeek((void*)(base+offset),&result) && result>=65536;
}
static void retireGrid(){
    ULONG_PTR renderer,post,list,owner,vt,mesh,meshTable,release,dimensions;
    if(!readPtr((ULONG_PTR)image,0x3b7080,renderer)||renderer!=(ULONG_PTR)g_stereoPresentRenderer||
       !readPtr(renderer,0xfa08,post)||!readPtr(post,0xb8,list)||!readPtr(list,0x30,owner)||
       !readPtr(owner,0,vt)||vt!=(ULONG_PTR)(image+0x2f5bc0)||
       *(void**)(vt+0x30)!=image+0x141670||*(void**)(vt+0x18)!=image+0x26f150){++refused;return;}
    if(!readPtr(owner,0x1e8,mesh))return;
    if(!readPtr(mesh,0,meshTable)||!readPtr(meshTable,0x10,release)||
       meshTable<(ULONG_PTR)image+0x2bf000||meshTable>=(ULONG_PTR)image+0x320000||
       release<(ULONG_PTR)image+0x1000||release>=(ULONG_PTR)image+0x2bf000||
       !SafePeek((void*)(owner+0x1f0),&dimensions)){++refused;return;}
    UINT w=(UINT)dimensions,h=(UINT)(dimensions>>32);
    if(!w||!h||w>16384||h>16384||*(UINT*)(mesh+0x1e8)!=w*h){
        ++refused;
        if(refused<=4){
            char msg[180];int n=sprintf(msg,"Grid layout mismatch %ux%u mesh=%u vtable=%x slot=%x\n",w,h,*(UINT*)(mesh+0x1e8),(unsigned)(meshTable-(ULONG_PTR)image),(unsigned)(release-(ULONG_PTR)image));
            AppendTextFile("prepared-scene.txt",msg,n);
        }
        return;
    }
    // Same owner field and virtual Release as CDof's reset and teardown.
    // Invalidate before invoking the engine to prevent double retirement.
    *(void**)(owner+0x1e8)=nullptr;
    ((void(*)(void*))release)((void*)mesh);
    ++dropped;
}
static bool compatible(unsigned char* pool){
    const int count=*(int*)(image+0x3517b0);
    if(pool!=image+0x3524a0 || count<1||count>512||*(int*)(pool+0xc8)!=count)return false;
    void* device=*(void**)(image+0x362bf0);
    if(!device)return false;
    for(int col=0;col<2;++col){
        const UINT size=*(UINT*)(image+(col?0x3517d4:0x3517dc));
        if(!size)return false;
        for(int i=0;i<count;++i){
            ULONG_PTR wrapper,resource,methods;
            if(!readPtr((ULONG_PTR)pool,(col?0x10d8:0xd8)+i*8,wrapper)||
               !readPtr(wrapper,0,resource)||!readPtr(resource,0,methods)||
               *(UINT*)(wrapper+8)!=size || !*(unsigned char*)(wrapper+(col?0x19:0x21)))return false;
            if(!sameDevice((void*)resource,device))return false;
        }
    }
    return true;
}
static void prepare(unsigned char* pool){
    // Only the resolution change initiated by the controller after its GPU
    // fence may keep this device's two resolution-independent staging arrays.
    resizeDevice=nullptr;
    previous=reusing=nullptr;
    if(g_aaResizeFrames && renderThread==GetCurrentThreadId()){
        retireGrid();
        if(compatible(pool)){
            *(ULONG_PTR*)(pool+0x90)=*(ULONG_PTR*)(pool+0x98)=0;
            ++kept;
            resizeDevice=*(void**)(image+0x362bf0);
            if(*(int*)(image+0x362be0)==4096 && *(int*)(image+0x362be4)==4096)
                previous=*(QuerySlot**)(image+0x362bd8);
            if(previous)for(int j=0;j<4096;++j)priorQueries[j]=previous[j].query;
            return;
        }
        ++rebuilt;
    }
    ((void(*)(void*))(image+0x28f830))(pool);
}
struct Site { unsigned offset,n; unsigned char expected[7]; ULONG_PTR target; unsigned char replacement[7]; };
static Site sites[]={
    {0xf29c6,5,{0xe8,0x65,0xce,0x19,0},(ULONG_PTR)prepare},
    {0xf29ef,6,{0xff,0x90,0xc0,0,0,0},(ULONG_PTR)createEvent},
    {0xf2a22,7,{0x41,0xff,0x93,0xc0,0,0,0},(ULONG_PTR)createEvent},
    {0xf2b05,5,{0xe8,0x22,0x05,0x1a,0},(ULONG_PTR)resetPool},
    {0xf2b21,5,{0xe8,0xca,0x95,0xfa,0xff},(ULONG_PTR)resetSlot}
};
static void revert(){
    for(auto& site:sites)if(!memcmp(image+site.offset,site.replacement,site.n))
        WriteBytes(image+site.offset,site.expected,site.n);
}
static void start(unsigned char* m,unsigned char* relay){
    static const unsigned char save[]={0x48,0x89,0x86,0xe8,1,0,0};
    static const unsigned char release[]={0x48,0x8b,0x8e,0xe8,1,0,0,0x48,0x85,0xc9,0x74,0x0d,0x48,0x8b,1,0xff,0x50,0x10,0x48,0x89,0xae,0xe8,1,0,0};
    static const unsigned char poolStart[]={0x48,0x89,0x6c,0x24,0x18,0x48,0x89,0x74,0x24,0x20};
    static const unsigned char mgr[]={0x48,0x8d,0x0d,0xda,0xfa,0x25,0};
    const auto pe=(const IMAGE_NT_HEADERS64*)(m+((const IMAGE_DOS_HEADER*)m)->e_lfanew);
    if(image||pe->FileHeader.TimeDateStamp!=0x4dfb2bf2||pe->OptionalHeader.SizeOfImage!=0x420000||
       memcmp(m+0xf29bf,mgr,sizeof mgr)||memcmp(m+0xf29c6,initCall,sizeof initCall)||
       memcmp(m+0x28f830,poolStart,sizeof poolStart)||memcmp(m+0x141fe4,save,sizeof save)||
       memcmp(m+0x26f1f3,release,sizeof release)||memcmp(m+0x2d11c8,"BokehMesh",10))return;
    static const unsigned char oldSlot[]={0x48,0x8b,0x01,0xff,0x50,0x10,0x33,0xc0,0xc7,3,0xff,0xff,0xff,0xff};
    if(memcmp(m+0x9c102,oldSlot,sizeof oldSlot))return;
    auto next=relay;
    for(auto& site:sites){
        LONG_PTR delta=(LONG_PTR)next-(LONG_PTR)(m+site.offset+5);
        if((LONG)delta!=delta || memcmp(m+site.offset,site.expected,site.n))return;
        memset(site.replacement,0x90,site.n);site.replacement[0]=0xe8;
        LONG rel=(LONG)delta;memcpy(site.replacement+1,&rel,4);
        WriteDecalRelay(next,site.target);next+=16;
    }
    FlushInstructionCache(GetCurrentProcess(),relay,next-relay);
    image=m;stub=relay;
    for(auto& site:sites)if(!WriteBytes(m+site.offset,site.replacement,site.n)){revert();return;}
}
static void stop(){
    if(!image)return;
    revert();
    char msg[196];int n=sprintf(msg,"AA12 staging reused=%u rebuilt=%u grid retired=%u refused=%u query pools=%u events=%u queries=%u relocated=%u\n",kept,rebuilt,dropped,refused,querySets,events,keptQueries,relocated);
    AppendTextFile("prepared-scene.txt",msg,n);
}
}
