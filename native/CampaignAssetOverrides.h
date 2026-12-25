// Create loose overrides from the player's own assets before the campaign loads.
struct CampaignAssetReader
{
    typedef FILE* (*Open)(void*, const char*, const char*, unsigned);
    typedef size_t (*Read)(void*, void*, size_t, size_t, FILE*);
    typedef int (*Close)(void*, FILE*);

    void* pak;
    const ULONG_PTR* table;

    bool Attach(const unsigned char* game)
    {
        const unsigned char* system = (const unsigned char*)GetModuleHandleA("CrySystem.dll");
        if (!game || !system) return false;
        void* env = *(void**)(game + GENV_RVA_IN_GAMEREAL);
        pak = env ? *(void**)((unsigned char*)env + PCRYPAK_OFF) : NULL;
        if (!pak) return false;
        table = *(const ULONG_PTR**)pak;
        const ULONG_PTR low = (ULONG_PTR)system, high = low + 0x41A000;
        return table[31] >= low && table[31] < high && table[33] >= low && table[33] < high &&
            table[49] >= low && table[49] < high;
    }

    size_t ReadText(const char* path, char* data, size_t capacity) const
    {
        FILE* file = ((Open)table[31])(pak, path, "rb", 0);
        if (!file) return 0;
        const size_t size = ((Read)table[33])(pak, data, 1, capacity, file);
        ((Close)table[49])(pak, file);
        if (size >= capacity) return 0;
        data[size] = 0;
        return size;
    }
};

static bool WriteNewCampaignAsset(const char* path, const void* bytes, size_t size, bool* created)
{
    if (created) *created = false;
    if (GetFileAttributesA(path) != INVALID_FILE_ATTRIBUTES) return true;
    char folder[MAX_PATH];
    _snprintf(folder, sizeof(folder) - 1, "%s", path);
    for (char* separator = strchr(folder, '/'); separator; separator = strchr(separator + 1, '/'))
    {
        *separator = 0;
        if (!CreateDirectoryA(folder, NULL) && GetLastError() != ERROR_ALREADY_EXISTS) return false;
        *separator = '/';
    }

    char pending[MAX_PATH];
    const int length = _snprintf(pending, sizeof(pending), "%s.c2vr-pending", path);
    if (length < 0 || length >= sizeof(pending)) return false;
    FILE* output = fopen(pending, "wb");
    if (!output) return false;
    const bool written = fwrite(bytes, 1, size, output) == size;
    const bool closed = fclose(output) == 0;
    const bool moved = written && closed && MoveFileA(pending, path);
    if (!moved) DeleteFileA(pending);
    if (created) *created = moved;
    return moved;
}

static bool WriteNewCampaignAsset(const char* path, const void* bytes, size_t size)
{
    return WriteNewCampaignAsset(path, bytes, size, NULL);
}

#include "NovaMagazineAsset.h"

// A loose visual override lives only in the VR test folder. Never replace
// another mod's file, and remove only our own unmodified output on exit.
static const char kPanelPath[] = "gamecrysis2/objects/weapons/us/scarab/scarab_fp.chr";
static bool g_createdPanelSkin = false;

static void PrepareCampaignSidePanel(unsigned char* data, size_t size)
{
    const char* status = "Side panel: unrecognized artwork, using original skin.\n";
    if (GetFileAttributesA(kPanelPath) != INVALID_FILE_ATTRIBUTES)
        status = PanelSkinFingerprint(data, size) == kAnimatedPanelSkin ?
            "Side panel: existing animated skin loaded.\n" : "Side panel: preserving existing loose file.\n";
    else if (AnimateCampaignSidePanel(data, size))
    {
        bool created = false;
        if (WriteNewCampaignAsset(kPanelPath, data, size, &created) && created)
        {
            g_createdPanelSkin = true;
            status = "Side panel: linked visual strip to the animated skin.\n";
        }
        else status = "Side panel: override unavailable, using original skin.\n";
    }
    AppendTextFile("vr_assets.txt", status, (int)strlen(status));
}

// Reuse the local JAW outer shell only. The FP skeleton owns the rocket, sights and hands.

struct JawLocalAsset {
    const char* path;
    DWORD stamp;
    size_t length;
    static DWORD Hash(const char* p,size_t n){
        DWORD h=2166136261u;
        for(size_t i=0;i<n;++i) h=(h^(unsigned char)p[i])*16777619u;
        return h;
    }
    bool Matches() const {
        FILE* f=fopen(path,"rb");
        if(!f)return false;
        char* p=(char*)malloc(length+1);
        const bool ok=p && fread(p,1,length+1,f)==length && !ferror(f) && Hash(p,length)==stamp;
        free(p);fclose(f);return ok;
    }
    bool Create(const char* p,size_t n){
        length=n;stamp=Hash(p,n);
        bool created=false;
        const bool ok=WriteNewCampaignAsset(path,p,n,&created) && Matches();
        if(!created)length=0; // Never remove anything that predated this session.
        return ok;
    }
    void Release(){if(length && Matches())DeleteFileA(path);length=0;}
};
static JawLocalAsset jawBody={"gamecrysis2/objects/weapons/us/jaw/c2vr_jaw_shell_v1.cgf"};
static JawLocalAsset jawView={"gamecrysis2/objects/weapons/us/jaw/jaw_fp.cdf"};

static void PrepareJawShell(const CampaignAssetReader& reader){
    // The layout below is specific to the original 1.9 meshes. Preserve unknown editions and mods.
    char* data=(char*)malloc(710000);
    if(!data)return;
    char cdf[2048]={};
    static const char extra[]="  <Attachment AName=\"c2vr_shell\" Type=\"CA_BONE\" BoneName=\"MASTER\" Rotation=\"1,0,0,0\" Position=\"-0.001,0,0\" Binding=\"objects/weapons/us/jaw/c2vr_jaw_shell_v1.cgf\" Flags=\"0\"/>\n";
    do {
        if(reader.ReadText("objects/weapons/us/jaw/jaw_fp.chr",data,710000)!=709332 || JawLocalAsset::Hash(data,709332)!=0x3cadbb82u)break;
        size_t len=reader.ReadText("objects/weapons/us/jaw/jaw_fp.cdf",cdf,sizeof(cdf));
        if(len==1396 && JawLocalAsset::Hash(cdf,len)==0x3ae33d81u){
            char* at=strstr(cdf,"</AttachmentList>");
            if(!at)break;
            memmove(at+sizeof(extra)-1,at,len-(at-cdf)+1);
            memcpy(at,extra,sizeof(extra)-1);
            len+=sizeof(extra)-1;
        }else{
            // Accept only an exact prior output after an interrupted session.
            char* at=strstr(cdf,extra);
            if(!at || len!=1396+sizeof(extra)-1)break;
            memcpy(data,cdf,at-cdf);
            memcpy(data+(at-cdf),at+sizeof(extra)-1,len-(at-cdf)-(sizeof(extra)-1));
            if(JawLocalAsset::Hash(data,1396)!=0x3ae33d81u)break;
        }
        if(reader.ReadText("objects/weapons/us/jaw/jaw_tp.cgf",data,710000)!=205512 || JawLocalAsset::Hash(data,205512)!=0x20663f49u)break;
        // Preserve material subsets and UVs. Collapse unused triangles within their original index ranges.
        const WORD* points=(const WORD*)(data+3988);
        WORD* indices=(WORD*)(data+119860);
        for(unsigned i=0;i<12606;i+=3){
            bool rocket=false,outer=false;
            for(int k=0;k<3;++k){
                const unsigned v=indices[i+k];
                if(v>=3616){free(data);return;}
                rocket|=(v>=226 && v<=333)||(v>=479 && v<=486);
                WORD x=points[v*4]; // positive half float, > 10 mm
                outer|=x>0x211e && x<0x8000;
            }
            if(rocket || !outer)indices[i+1]=indices[i+2]=indices[i];
        }
        if(jawBody.Create(data,205512) && jawView.Create(cdf,len)){
            const char msg[]="JAW right shell prepared.\n";
            AppendTextFile("campaign_rifle.txt",msg,sizeof(msg)-1);
        }
    }while(false);
    free(data);
}

static void ReleaseCampaignSidePanel()
{
    jawView.Release();jawBody.Release();
    if (!g_createdPanelSkin) return;
    g_createdPanelSkin = false;
    unsigned char* bytes = (unsigned char*)malloc(kPanelSkinBytes+1);
    if (!bytes) return;
    FILE* file = fopen(kPanelPath, "rb");
    if (file)
    {
        const size_t size = fread(bytes, 1, kPanelSkinBytes+1, file);
        const bool ours = !ferror(file) && PanelSkinFingerprint(bytes, size) == kAnimatedPanelSkin;
        fclose(file);
        if (ours) DeleteFileA(kPanelPath);
    }
    free(bytes);
}

static bool PrepareCampaignPalmProfile(const unsigned char* data, size_t size, const CampaignGripBounds& box,
    CampaignPalmProfile& palm)
{
    palm.Begin();
    if (!box.Valid() || size < 24 || memcmp(data,"CryTek",6) || NovaAssetWord(data+12)!=0x745) return false;
    const DWORD table = NovaAssetWord(data+16);
    if (table < 20 || table > size-4) return false;
    const DWORD count = NovaAssetWord(data+table);
    if (count > (size-table-4)/20 || count>4096) return false;
    DWORD points=0, faces=0, vid=0, iid=0;
    for(DWORD i=0;i<count;++i)
    {
        const unsigned char* entry=data+table+4+i*20;
        DWORD off=NovaAssetWord(entry+8), bytes=NovaAssetWord(entry+16);
        if(NovaAssetWord(entry)!=0xCCCC0000 || NovaAssetWord(entry+4)!=0x800 ||
            off>size || bytes<148 || bytes>size-off) continue;
        const unsigned char* mesh=data+off;
        if(NovaAssetWord(mesh+24)<=points || !NovaAssetWord(mesh+28)) continue;
        points=NovaAssetWord(mesh+24); faces=NovaAssetWord(mesh+28);
        vid=NovaAssetWord(mesh+44); iid=NovaAssetWord(mesh+64);
    }
    if(!points || !faces || faces%3 || !vid || !iid) return false;
    const unsigned char *vertices=NULL, *indices=NULL;
    DWORD width=0, step=0;
    for(DWORD i=0;i<count;++i)
    {
        const unsigned char* entry=data+table+4+i*20;
        const DWORD off=NovaAssetWord(entry+8), bytes=NovaAssetWord(entry+16), id=NovaAssetWord(entry+12);
        if(NovaAssetWord(entry)!=0xCCCC0016 || NovaAssetWord(entry+4)!=0x800 ||
            off>size || bytes<40 || bytes>size-off) continue;
        const unsigned char* stream=data+off;
        const DWORD elements=NovaAssetWord(stream+24), stride=NovaAssetWord(stream+28);
        if(!stride || elements>(bytes-40)/stride) continue;
        if(id==vid && NovaAssetWord(stream+20)==0 && elements==points && (stride==12 || stride==8))
        { vertices=stream+40; width=stride; }
        if(id==iid && NovaAssetWord(stream+20)==5 && elements==faces && (stride==2 || stride==4))
        { indices=stream+40; step=stride; }
    }
    char info[150];
    AppendTextFile("vr_assets.txt",info,sprintf(info,"Glove geometry points=%u indices=%u streams=%u/%u strides=%u/%u\n",
        points,faces,vid,iid,width,step));
    if(!vertices || !indices || faces>400000) return false;
    for(DWORD i=0;i<faces;i+=3)
    {
        ArmVector v[3];
        for(int j=0;j<3;++j)
        {
            const unsigned char* at=indices+(i+j)*step;
            const DWORD id=step==2 ? NovaAssetIndex(at) : NovaAssetWord(at);
            if(id>=points) return false;
            const unsigned char* src=vertices+id*width;
            if(width==12) memcpy(&v[j],src,12);
            else
            {
                float p[3];
                for(int d=0;d<3;++d)
                {
                    const WORD h=NovaAssetIndex(src+2*d);
                    const int e=(h>>10)&31;
                    if(e==31) return false;
                    p[d]=(float)ldexp((double)((h&1023)+(e?1024:0)), (e?e:1)-25)*(h&32768?-1:1);
                }
                v[j]=ArmVector(p[0],p[1],p[2]);
            }
            const ArmVector& p=v[j];
            if(!(p.x>=box.low.x-.002f && p.x<=box.high.x+.002f &&
                 p.y>=box.low.y-.002f && p.y<=box.high.y+.002f && p.z>=box.low.z-.002f && p.z<=box.high.z+.002f)) return false;
        }
        for(int j=0;j<3;++j) palm.Edge(v[j],v[(j+1)%3],box);
    }
    return palm.Finish();
}

// A failed previous run or an unrelated override can leave a file at the
// cache path. Only load an exact match. Never modify foreign content.
static bool VerifyInventoryCache(const char* path, const void* bytes, size_t size)
{
    if (!WriteNewCampaignAsset(path, bytes, size)) return false;
    FILE* file = fopen(path, "rb");
    if (!file) return false;
    const unsigned char* source = (const unsigned char*)bytes;
    unsigned char buffer[4096];
    size_t pos = 0;
    while (pos < size)
    {
        const size_t n = min(sizeof(buffer), size-pos);
        if (fread(buffer, 1, n, file) != n || memcmp(buffer, source+pos, n)) break;
        pos += n;
    }
    const bool ok = pos == size && fgetc(file) == EOF && !ferror(file);
    fclose(file);
    return ok;
}

// Build the inventory view from the player's installed skin at startup.
// Keep it private to this install, keyed by skin revision and material.
// None of the campaign's source files or existing overrides are replaced.
static bool PrepareTrackedInventorySkin(unsigned char* bytes, size_t size,
    const CampaignInventoryProfile& profile, CampaignInventoryShape& shape)
{
    if (!ReadCampaignPinchSurface(bytes, size, shape.surface, profile.embedded) ||
        !PrepareInventorySkin(bytes, size, shape.bounds, shape.skinCenter, &shape.palm, InventoryMagazineJoint(profile.embedded))) return false;

    DWORD hash = 2166136261u;
    for (size_t i = 0; i < size; ++i) hash = (hash ^ bytes[i]) * 16777619u;
    char model[96], file[128];
    // CryAnimation resolves the internal default material relative to the CHR
    // before applying the per-variant CDF. Keep that lookup beside the source.
    const char* slash = strrchr(profile.skin, '/');
    if (!slash || slash-profile.skin > 58) return false;
    sprintf(model, "%.*s/c2vr_inventory_v1_%08X.chr", (int)(slash-profile.skin), profile.skin, hash);
    sprintf(file, "gamecrysis2/%s", model);
    if (!VerifyInventoryCache(file, bytes, size)) return false;
    for (int variant=0; variant < (profile.variant ? 2 : 1); ++variant)
    {
        const char* material = profile.embedded->material[variant];
        char definition[512];
        const int length = _snprintf(definition, sizeof(definition),
            "<CharacterDefinition>\n <Model File=\"%s\" Material=\"%s\"/>\n"
            " <AttachmentList/>\n"
            " <ShapeDeformation COL0=\"0\" COL1=\"0\" COL2=\"0\" COL3=\"0\" COL4=\"0\" COL5=\"0\" COL6=\"0\" COL7=\"0\"/>\n"
            "</CharacterDefinition>\n", model, material);
        if (length <= 0 || length >= (int)sizeof(definition)) return false;
        DWORD key = 2166136261u;
        for (int k=0; k<length; ++k) key = (key ^ (unsigned char)definition[k]) * 16777619u;
        char name[96];
        sprintf(name, "objects/c2vr/inventory_v1_%08X_%08X.cdf", hash, key);
        sprintf(file, "gamecrysis2/%s", name);
        if (!VerifyInventoryCache(file, definition, length)) return false;
        strcpy(shape.character[variant], name);
    }
    return true;
}

static void PrepareCampaignGripShapes(const unsigned char* game)
{
    CampaignAssetReader reader;
    if (!reader.Attach(game)) return;
    const size_t capacity = 4 * 1024 * 1024;
    char* data = (char*)malloc(capacity);
    if (!data) return;
    unsigned char* bytes = (unsigned char*)data;
    for (unsigned i = 1; i < InventoryProfileCount; ++i)
    {
        const CampaignInventoryProfile& profile = kInventoryProfiles[i];
        if (profile.layout != InventoryTracked) continue;
        CampaignInventoryShape& shape = g_campaignInventoryShapes[i];
        size_t size;
        if (profile.embedded)
        {
            size = reader.ReadText(profile.skin, data, capacity);
            if (!PrepareTrackedInventorySkin(bytes, size, profile, shape)) shape.surface.valid = false;
        }
        else
        {
            size = reader.ReadText(profile.handProp, data, capacity);
            CampaignGripBounds bounds;
            if (ReadCampaignGripBounds(bytes, size, bounds))
            {
                shape.bounds = bounds;
                PrepareCampaignPalmProfile(bytes, size, bounds, shape.palm);
            }
            size = reader.ReadText(profile.skin, data, capacity);
            if (ReadCampaignPinchSurface(bytes, size, shape.surface) && profile.panelOverride)
                PrepareCampaignSidePanel(bytes, size);
        }
        char line[192];
        AppendTextFile("vr_assets.txt", line, sprintf(line,
            "VR inventory profile %s bounds=%d palm=%d surface=%d skinBytes=%u\n",
            profile.name, shape.bounds.Valid(), shape.palm.ready, shape.surface.valid, (unsigned)size));
    }
    const char* frag = "objects/weapons/us/frag_grenade/frag_grenade.cgf";
    size_t size = reader.ReadText(frag, data, capacity);
    CampaignGripBounds bounds;
    if (ReadCampaignGripBounds(bytes, size, bounds))
        g_campaignFragGripBounds = bounds;
    else
    {
        const char warning[] = "Finger contact could not read the waist prop.\n";
        AppendTextFile("vr_assets.txt", warning, sizeof(warning)-1);
    }
    free(data);
}

static void PrepareNovaMagazine(const unsigned char* game)
{
    CampaignAssetReader reader;
    if (!reader.Attach(game)) return;
    const size_t capacity = 512 * 1024;
    char* data = (char*)malloc(capacity);
    if (!data) return;
    const size_t size = reader.ReadText("objects/weapons/us/nova/nova_fp.chr", data, capacity);
    CampaignGripBounds bounds;
    ArmVector socket;
    static const char model[] = "gamecrysis2/objects/c2vr/nova_magazine_v2.chr";
    static const char definition[] = "<CharacterDefinition>\n"
        " <Model File=\"objects/c2vr/nova_magazine_v2.chr\" Material=\"objects/weapons/us/nova/nova_rework\"/>\n"
        " <AttachmentList/>\n"
        " <ShapeDeformation COL0=\"0\" COL1=\"0\" COL2=\"0\" COL3=\"0\" COL4=\"0\" COL5=\"0\" COL6=\"0\"/>\n"
        "</CharacterDefinition>\n";
    if (PrepareInventorySkin((unsigned char*)data, size, bounds, socket) && WriteNewCampaignAsset(model, data, size) &&
        WriteNewCampaignAsset("gamecrysis2/objects/c2vr/nova_magazine_v2.cdf", definition, sizeof(definition) - 1))
    {
        g_campaignNovaGripBounds = bounds;
        g_campaignNovaMagazineSocket = socket;
        const char line[] = "Nova inventory magazine prepared from the installed model.\n";
        AppendTextFile("vr_assets.txt", line, sizeof(line) - 1);
    }
    free(data);
}

static bool ReplaceCampaignMaterialAttribute(char* data, size_t capacity, const char* attribute,
    const char* value)
{
    char* crosshair = strstr(data, "<Material Name=\"crosshair\"");
    if (!crosshair) return false;
    char* end = strstr(crosshair, "</Material>");
    char* start = strstr(crosshair, attribute);
    if (!end || !start || start >= end) return false;
    start += strlen(attribute);
    char* tail = strchr(start, '"');
    if (!tail || tail >= end) return false;
    const size_t replacement = strlen(value), remaining = strlen(tail) + 1;
    if ((size_t)(start - data) + replacement + remaining > capacity) return false;
    memmove(start + replacement, tail, remaining);
    memcpy(start, value, replacement);
    return true;
}

static void PrepareLocalCampaignAssets(const unsigned char* game)
{
    CampaignAssetReader reader;
    if (!reader.Attach(game)) return;

    PrepareJawShell(reader);
    static const char blank[] = "textures/c2vr/blank_optic_reticle.dds";
    unsigned long texture[48] = {
        0x20534444, 124, 0x100f, 4, 4, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        32, 0x41, 0, 32, 0x00ff0000, 0x0000ff00, 0x000000ff, 0xff000000, 0x1000
    };
    if (!WriteNewCampaignAsset("gamecrysis2/textures/c2vr/blank_optic_reticle.dds", texture, sizeof(texture)))
        return;

    static const char* const materials[] = {
        "objects/weapons/attachments/eotech/eotech.mtl",
        "objects/weapons/attachments/scope_sniper/scope_sniper_zoom.mtl",
        "objects/weapons/attachments/scope_assault/assault_scope.mtl"
    };
    const size_t capacity = 65536;
    char* data = (char*)malloc(capacity);
    if (!data) return;
    for (int i = 0; i < _countof(materials); ++i)
    {
        char destination[MAX_PATH];
        sprintf(destination, "gamecrysis2/%s", materials[i]);
        if (GetFileAttributesA(destination) != INVALID_FILE_ATTRIBUTES) continue;
        const bool created = reader.ReadText(materials[i], data, capacity) &&
            ReplaceCampaignMaterialAttribute(data, capacity, "<Texture Map=\"Diffuse\" File=\"", blank) &&
            ReplaceCampaignMaterialAttribute(data, capacity, "ScopeColorMultiplier=\"", "0") &&
            WriteNewCampaignAsset(destination, data, strlen(data));
        char line[256];
        AppendTextFile("vr_assets.txt", line, sprintf(line, "%s %s\n", created ? "Created" : "Could not create", destination));
    }
    free(data);
}

// Look up cosmetic metadata in the player's game through the existing read-only
// asset provider. The retail XML string table and loose XML carry the same path.
static bool FindCampaignCostume(const char* name, char* path, size_t capacity)
{
    if (!name || !*name || strlen(name) >= 64 || !path || !capacity) return false;
    for (const char* c = name; *c; ++c)
        if (!( (*c >= 'A' && *c <= 'Z') || (*c >= 'a' && *c <= 'z') ||
               (*c >= '0' && *c <= '9') || *c == '_' || (*c == '-' && c != name && c[1]) )) return false;
    CampaignAssetReader reader;
    if (!reader.Attach(g_rifleGame)) return false;
    char filename[160];
    sprintf(filename, "Scripts/Entities/Items/Crysis2/Weapons/Humans/%s.xml", name);
    const size_t bytes = 384 * 1024;
    char* text = (char*)malloc(bytes);
    if (!text) return false;
    const size_t size = reader.ReadText(filename, text, bytes);
    bool found = false;
    for (size_t i = 0; i+8 < size; ++i)
    {
        if ((text[i] != 'O' && text[i] != 'o') || _strnicmp(text+i, "objects/", 8)) continue;
        size_t end = i+8;
        while (end < size && end-i < capacity)
        {
            const char c = text[end];
            if (!( (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                   (c >= '0' && c <= '9') || c == '_' || c == '/' || c == '-' || c == '.' )) break;
            ++end;
        }
        const size_t length = end-i;
        if (length < 16 || length >= capacity) continue;
        static const char revolverFP[] = "objects/weapons/us/revolver/revolver.cdf";
        const bool majestic = !_stricmp(name, "Revolver") && length == sizeof(revolverFP)-1 &&
            !_strnicmp(text+i, revolverFP, length);
        if (!majestic && _strnicmp(text+end-7,"_fp.cdf",7)) continue;
        memcpy(path,text+i,length);
        path[length] = '\0';
        if (strstr(path,"..") || strstr(path,"//")) continue;
        found = true;
        break;
    }
    free(text);
    return found;
}

