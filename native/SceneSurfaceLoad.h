// The scenery CGFs may include debris, LODs and separate physics meshes.
// Use the intact render mesh with the largest valid span, not their union.
static bool SlicePropMesh(const unsigned char* data, size_t size, SceneSurface& s)
{
    if(size<24 || memcmp(data,"CryTek",6) || NovaAssetWord(data+12)!=0x745)return false;
    const DWORD table=NovaAssetWord(data+16);
    if(table<20 || table>size-4)return false;
    const DWORD count=NovaAssetWord(data+table);
    if(count>4096 || count>(size-table-4)/20)return false;
    float best=0;
    for(DWORD m=0;m<count;++m){
        const unsigned char* chunk=data+table+4+m*20;
        const DWORD start=NovaAssetWord(chunk+8), len=NovaAssetWord(chunk+16);
        if(NovaAssetWord(chunk)!=0xCCCC0000 || NovaAssetWord(chunk+4)!=0x800 ||
           start>size || len<148 || len>size-start)continue;
        const unsigned char* mesh=data+start;
        const DWORD nv=NovaAssetWord(mesh+24),ni=NovaAssetWord(mesh+28);
        if(!nv || nv>100000 || !ni || ni>300000 || ni%3)continue;
        const DWORD vertexId=NovaAssetWord(mesh+44),indexId=NovaAssetWord(mesh+64);
        if(!vertexId || !indexId)continue;
        CampaignGripBounds box;
        memcpy(&box.low.x,mesh+124,12);
        memcpy(&box.high.x,mesh+136,12);
        if(!box.Valid())continue;
        const ArmVector extent=box.high-box.low;
        // The large tray includes broken-state sections with a slightly
        // wider footprint. Favor the bounds reported by the live intact entity.
        float span=extent.Dot(extent);
        if(!strcmp(s.prefix,"medical.deeptray_large") &&
            (box.low-ArmVector(-.128734f,-.249627f,-.000243f)).Length()<.002f &&
            (box.high-ArmVector(.129514f,.248072f,.104641f)).Length()<.002f)span+=2.f;
        if(span<=best)continue;
        const unsigned char* vertices=NULL;
        const unsigned char* indices=NULL;
        DWORD stride=0,step=0;
        for(DWORD k=0;k<count;++k){
            const unsigned char* e=data+table+4+k*20;
            const DWORD pos=NovaAssetWord(e+8), id=NovaAssetWord(e+12), bytes=NovaAssetWord(e+16);
            if(NovaAssetWord(e)!=0xCCCC0016 || NovaAssetWord(e+4)!=0x800 ||
                pos>size || bytes<40 || bytes>size-pos)continue;
            const unsigned char* stream=data+pos;
            const DWORD type=NovaAssetWord(stream+20),items=NovaAssetWord(stream+24),width=NovaAssetWord(stream+28);
            if(!width || items>(bytes-40)/width)continue;
            if(id==vertexId && !type && items==nv && (width==8 || width==12)){
                vertices=stream+40;stride=width;
            }
            if(id==indexId && type==5 && items==ni && (width==2 || width==4)){
                indices=stream+40;step=width;
            }
        }
        if(!vertices || !indices)continue;
        CampaignPalmProfile slices;
        slices.Begin();
        bool ok=true;
        for(DWORD i=0;i<ni && ok;i+=3){
            ArmVector tri[3];
            for(int j=0;j<3;++j){
                const unsigned char* off=indices+(i+j)*step;
                const DWORD id=step==2 ? NovaAssetIndex(off) : NovaAssetWord(off);
                if(id>=nv){ok=false;break;}
                const unsigned char* q=vertices+stride*id;
                float v[3];
                if(stride==12) memcpy(v,q,12);
                else for(int c=0;c<3;++c){
                    const WORD h=NovaAssetIndex(q+2*c);
                    const int exponent=(h>>10)&31;
                    v[c]=(float)ldexp(double((h&1023)+(exponent?1024:0)),(exponent?exponent:1)-25)*(h&32768?-1:1);
                    if(exponent==31)ok=false;
                }
                const ArmVector p(v[0],v[1],v[2]);
                if(!(p.x>=box.low.x-.002f && p.x<=box.high.x+.002f &&
                     p.y>=box.low.y-.002f && p.y<=box.high.y+.002f &&
                     p.z>=box.low.z-.002f && p.z<=box.high.z+.002f)){ok=false;break;}
                tri[j]=p;
            }
            if(ok)for(int j=0;j<3;++j)slices.Edge(tri[j],tri[(j+1)%3],box);
        }
        if(ok && slices.Finish()){s.profile=slices;s.box=box;best=span;}
    }
    return best>0;
}
// Same safe packed-asset reader used by the campaign's other local artwork.
static void LoadScenerySurfaces(const unsigned char* game) {
    CampaignAssetReader reader;
    if(!reader.Attach(game)) return;
    const size_t capacity=2*1024*1024;
    char* data=(char*)malloc(capacity);
    if(!data)return;
    for(int i=0;i<int(sizeof(g_propSurfaces)/sizeof(*g_propSurfaces));++i){
        SceneSurface& s=g_propSurfaces[i];
        size_t size=reader.ReadText(s.path,data,capacity);
        const unsigned char* bytes=(const unsigned char*)data;
        s.loaded=size && SlicePropMesh(bytes,size,s);
        char line[256];
        sprintf(line,"SceneSurface %s loaded=%d size=%u bounds=%.4f,%.4f,%.4f %.4f,%.4f,%.4f\n",
             s.prefix,s.loaded,(unsigned)size,s.box.low.x,s.box.low.y,s.box.low.z,s.box.high.x,s.box.high.y,s.box.high.z);
        TraceScene(line);
    }
    free(data);
}
