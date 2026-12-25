// The bridge writes one aligned word. Consume it only between complete stereo pairs.
// Bits 0,1,2 select tessellation, POM and SSDO. Upper bits identify the request.
struct Graphics129 {
    HANDLE mapping;
    volatile LONG* words;
    LONG previous;
    Graphics129():mapping(NULL),words(NULL),previous(0) {
        wchar_t name[80];
        swprintf_s(name,L"Local\\C2VR.Graphics129.%lu",GetCurrentProcessId());
        mapping=CreateFileMappingW(INVALID_HANDLE_VALUE,NULL,PAGE_READWRITE,0,8,name);
        if(mapping && GetLastError()!=ERROR_ALREADY_EXISTS)
            words=(volatile LONG*)MapViewOfFile(mapping,FILE_MAP_READ|FILE_MAP_WRITE,0,0,8);
    }
    ~Graphics129(){
        if(words) UnmapViewOfFile((const void*)words);
        if(mapping) CloseHandle(mapping);
    }
    void poll(){
        if(!words)return;
        const LONG request=words[0];
        if(request<=0 || request==previous)return;
        const char* names[]={"r_Tesselation","r_UsePOM","r_ssdo"};
        typedef float (*Read)(void*);
        typedef void (*Write)(void*,float);
        void* vars[3]; Read get[3]; Write set[3]; float old[3];
        for(int i=0;i<3;i++){
            vars[i]=CampaignRenderVariable(names[i]);
            if(!vars[i])return;
            void** table=*(void***)vars[i];
            get[i]=(Read)table[3];set[i]=(Write)table[6];
            old[i]=get[i](vars[i]);
        }
        bool ok=true;
        for(int i=0;i<3;i++){
            float v=(float)((request>>i)&1);
            if(old[i]!=v)set[i](vars[i],v);
        }
        for(int i=0;i<3;i++)if(get[i](vars[i])!=(float)((request>>i)&1))ok=false;
        if(!ok)for(int i=2;i>=0;i--)if(get[i](vars[i])!=old[i])set[i](vars[i],old[i]);
        previous=request;
        InterlockedExchange(words+1,ok?request:-request);
    }
};
static void PollGraphics129(){
    static Graphics129 control;
    control.poll();
}
