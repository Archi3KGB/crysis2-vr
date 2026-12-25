// One cosmetic token for the VR inventory. No world entity, physics or pickup.
// Use the same rigid CGF layout and guarded slot loader as the earlier VR belt.
static bool WriteNewCampaignAsset(const char* path, const void* bytes, size_t size);
static bool g_scarabDiscardReady;

static void PrepareScarabDiscardAsset()
{
    static const char material[] =
        "<Material Name=\"vr_discard\" Shader=\"Illum\" GenMask=\"0\" SurfaceType=\"mat_default\" "
        "Diffuse=\"0.86,0.51,0.14\" Specular=\"0.92,0.67,0.32\" Emittance=\"0.05,0.025,0.003\" "
        "Shininess=\"28\" Opacity=\"1\"><Textures /></Material>\n";
    const char* path = "gamecrysis2/objects/c2vr/vr_discard.cgf";
    if (!WriteNewCampaignAsset("gamecrysis2/objects/c2vr/vr_discard.mtl", material, sizeof(material)-1)) return;
    if (GetFileAttributesA(path) != INVALID_FILE_ATTRIBUTES) { g_scarabDiscardReady = true; return; }

    // A faceted gold counter with capped ends. Chunk and stream sizes in bytes.
    enum { sides = 10, vertices = sides * 10, indices = sides * 12 };
    const DWORD types[] = {0xCCCC0014,0xCCCC000B,0xCCCC0017,0xCCCC0016,0xCCCC0016,
        0xCCCC0016,0xCCCC0016,0xCCCC0016,0xCCCC0000};
    const DWORD lengths[] = {424,220,68,40+vertices*12,40+vertices*12,40+vertices*8,
        40+indices*2,40+vertices*16,276};
    DWORD data[2048] = {}, *chunks[9];
    memcpy(data, "CryTek", 6);
    data[2]=0xFFFF0000; data[3]=0x745; data[4]=20; data[5]=ARRAYSIZE(types);
    DWORD size = 24 + 20 * ARRAYSIZE(types);
    for (int i=0; i<ARRAYSIZE(types); ++i)
    {
        if (size + lengths[i] > sizeof(data)) return;
        DWORD* entry = data + 6 + 5*i;
        entry[0]=types[i]; entry[1]=i==1 ? 0x823 : 0x800; entry[2]=size; entry[3]=i+1; entry[4]=lengths[i];
        chunks[i] = data + size/4;
        memcpy(chunks[i], entry, 16);
        size += lengths[i];
    }
    const char name[] = "objects/c2vr/vr_discard";
    memcpy(chunks[0]+6, name, sizeof(name));
    DWORD* node=chunks[1], *subset=chunks[2], *mesh=chunks[8];
    memcpy(node+4, "vr_discard", sizeof("vr_discard"));
    node[20]=9; node[21]=0xFFFFFFFF; node[23]=1;
    node[25]=node[30]=node[35]=node[47]=node[48]=node[49]=node[50]=0x3F800000;
    node[51]=node[52]=node[53]=0xFFFFFFFF;
    subset[5]=1; subset[9]=indices; subset[11]=vertices;
    const float radius=0.03f;
    memcpy(subset+13,&radius,sizeof(radius));
    mesh[5]=12; mesh[6]=vertices; mesh[7]=indices; mesh[8]=1; mesh[9]=3;
    const float bounds[] = {-0.007f,-0.007f,-0.023f,0.007f,0.007f,0.023f};
    memcpy(mesh+31,bounds,sizeof(bounds));
    const DWORD streams[]={0,1,2,5,6}, stride[]={12,12,8,2,16};
    for (int i=0; i<5; ++i)
    {
        mesh[11+streams[i]]=4+i;
        DWORD* stream=chunks[3+i];
        stream[5]=streams[i]; stream[6]=i==3 ? indices : vertices; stream[7]=stride[i];
    }
    for (int i=0; i<sides; ++i)
    {
        const float angle=6.283185307f/sides;
        const ArmVector a((float)cos(i*angle),(float)sin(i*angle),0);
        const ArmVector b((float)cos((i+1)*angle),(float)sin((i+1)*angle),0);
        const ArmVector normal=(a+b)*(1.0f/(a+b).Length()), z(0,0,1);
        const ArmVector lo=z * -bounds[5], hi=z * bounds[5], p=a*bounds[3], q=b*bounds[3];
        const ArmVector points[]={p+lo,q+lo,q+hi,p+hi,lo,q+lo,p+lo,hi,p+hi,q+hi};
        const WORD triangles[]={0,1,2,0,2,3,4,5,6,7,8,9};
        for (int j=0; j<12; ++j) ((WORD*)(chunks[6]+10))[12*i+j]=(WORD)(10*i+triangles[j]);
        for (int j=0; j<10; ++j)
        {
            const int v=10*i+j;
            const ArmVector n=j<4 ? normal : j<7 ? z * -1.0f : z;
            const ArmVector t=j<4 ? z.Cross(n) : ArmVector(1,0,0), u=n.Cross(t);
            memcpy(chunks[3]+10+3*v, &points[j], 12);
            memcpy(chunks[4]+10+3*v, &n, 12);
            const float uv[]={points[j].Dot(t)*20+0.5f,points[j].Dot(u)*20+0.5f};
            memcpy(chunks[5]+10+2*v,uv,sizeof(uv));
            const short basis[]={(short)(t.x*32767),(short)(t.y*32767),(short)(t.z*32767),32767,
                (short)(u.x*32767),(short)(u.y*32767),(short)(u.z*32767),32767};
            memcpy(chunks[7]+10+4*v,basis,sizeof(basis));
        }
    }
    g_scarabDiscardReady = WriteNewCampaignAsset(path,data,size);
}

static struct ScarabDiscardEffect
{
    ULONGLONG start;
    DWORD item;
    ArmVector anchor;
    ArmRotation rotation;
} g_scarabDiscard;

static void StartScarabDiscardEffect(DWORD itemId)
{
    const ULONGLONG now = GetTickCount64();
    if (!g_scarabDiscardReady || !itemId || g_rifleSlot.id != itemId || !g_rifleSlot.item || !g_rifleSlot.grip ||
        !g_rifleSlot.viewTick || now - g_rifleSlot.viewTick > 150 ||
        CampaignItemById(itemId) != g_rifleSlot.item) return;
    float point[3] = {};
    ((RifleHelperPos)(g_rifleGame + 0x2415A0))(g_rifleSlot.item,point,0,"shells",false,false);
    ArmVector local(point[0],point[1],point[2]);
    if (!(local.Dot(local) > 0.0001f && local.Dot(local) < 1.0f))
        local = g_rifleSlot.grip->right.point + ArmVector(0.03f,0.06f,0.07f);
    g_scarabDiscard.anchor = ArmWorldPoint(g_rifleSlot.world, local * g_rifleModelScale);
    g_scarabDiscard.rotation = ArmMatrixRotation(g_rifleSlot.world);
    g_scarabDiscard.item = itemId;
    g_scarabDiscard.start = now;
}

static bool ScarabDiscardVisible(ULONGLONG now)
{
    return g_scarabDiscard.start && (now <= g_scarabDiscard.start || now - g_scarabDiscard.start < 420);
}

static void ScarabDiscardTransform(float* world)
{
    const ULONGLONG now=GetTickCount64();
    const float seconds = (float)min((ULONGLONG)420, now - g_scarabDiscard.start) * 0.001f;
    const ArmVector origin = g_scarabDiscard.anchor +
        g_scarabDiscard.rotation.Rotate(ArmVector(0.95f,-0.10f,0.12f)) * seconds +
        ArmVector(0,0,seconds*(0.62f-4.9f*seconds));
    const ArmRotation spin = g_scarabDiscard.rotation * ArmAxisRotation(ArmVector(1,0,0), 1.57f + seconds*15.0f);
    const float scale = min(1.0f,max(0.05f,(0.42f-seconds)*12.5f));
    for (int i=0; i<3; ++i)
    {
        const ArmVector axis = spin.Rotate(ArmVector(i==0?scale:0,i==1?scale:0,i==2?scale:0));
        world[i]=axis.x; world[4+i]=axis.y; world[8+i]=axis.z;
    }
    world[3]=origin.x; world[7]=origin.y; world[11]=origin.z;
}
