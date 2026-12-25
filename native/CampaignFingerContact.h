// Finger contact uses the held render model's coordinates. It has no rigid bodies
// and never feeds corrections back into the tracked wrist or game physics.
struct CampaignGripBounds
{
    ArmVector low, high;

    bool Valid() const
    {
        const ArmVector size = high - low;
        return size.x > 0.006f && size.y > 0.006f && size.z > 0.006f &&
            size.x < 0.6f && size.y < 0.6f && size.z < 0.6f &&
            low.Length() < 0.6f && high.Length() < 0.6f;
    }
};

static CampaignGripBounds g_campaignFragGripBounds;
static CampaignGripBounds g_campaignNovaGripBounds;
struct CampaignPinchSurface
{
    ArmVector point, half;
    bool valid;
};
static ArmVector g_campaignNovaMagazineSocket;
static const char g_campaignNovaMagazineModel[] = "objects/c2vr/nova_magazine_v2.cdf";

// Convex slices through the original render triangles. Sample once at startup.
// A lip at one end should not keep the fingertips off the middle of the prop.
struct CampaignPalmProfile
{
    enum { Layers=18, Directions=12 };
    ArmVector axis[Directions];
    float support[Layers][Directions];
    bool ready;

    void Begin()
    {
        ready = false;
        for (int d=0; d<Directions; ++d)
        {
            const float a = d * (6.283185307f / Directions);
            axis[d] = ArmVector((float)cos(a), (float)sin(a), 0);
            for(int k=0; k<Layers; ++k) support[k][d] = -1;
        }
    }
    void Edge(ArmVector a, ArmVector b, const CampaignGripBounds& box)
    {
        if (a.z > b.z) { const ArmVector tmp=a; a=b; b=tmp; }
        if (b.z-a.z < 1e-6f) return;
        for (int k=0; k<Layers; ++k)
        {
            const float z = box.low.z + (box.high.z-box.low.z)*((k+.5f)/Layers);
            if (z < a.z || z > b.z) continue;
            const ArmVector p = a+(b-a)*((z-a.z)/(b.z-a.z));
            for (int d=0; d<Directions; ++d)
                support[k][d] = max(support[k][d],axis[d].Dot(p));
        }
    }
    bool Finish()
    {
        int valid=0;
        for(int k=0; k<Layers; ++k)
            if (support[k][0]+support[k][6] > .006f && support[k][3]+support[k][9] > .006f) ++valid;
        if (valid < Layers-3) return false;
        for(int k=0; k<Layers; ++k)
        {
            if(support[k][0]+support[k][6]>.006f && support[k][3]+support[k][9]>.006f) continue;
            int nearest=-1;
            for(int j=0; j<Layers; ++j)
                if(support[j][0]+support[j][6]>.006f && support[j][3]+support[j][9]>.006f &&
                    (nearest<0 || abs(j-k)<abs(nearest-k))) nearest=j;
            if(nearest<0) return false;
            memcpy(support[k], support[nearest], sizeof(support[k]));
        }
        return ready=true;
    }
    float Distance(const ArmVector& p, const CampaignGripBounds& box) const
    {
        const float layer = max(0.0f,min((float)Layers-1,
            (p.z-box.low.z)*Layers/(box.high.z-box.low.z)-.5f));
        const int a = min((int)layer,Layers-2);
        const float t=layer-a;
        float dist = max(box.low.z-p.z,p.z-box.high.z);
        for (int d=0; d<Directions; ++d)
        {
            const float plane = support[a][d]+(support[a+1][d]-support[a][d])*t;
            dist = max(dist, axis[d].Dot(p) - plane*g_rifleModelScale);
        }
        return dist;
    }
};
// Index zero is intentionally empty. Never borrow another model's contact data.
struct CampaignInventoryShape
{
    CampaignGripBounds bounds;
    CampaignPalmProfile palm;
    CampaignPinchSurface surface;
    ArmVector skinCenter;          // Bind-space origin for a centered held visual.
    char character[2][96];         // Populated only after the local visuals are ready.
};
static CampaignInventoryShape g_campaignInventoryShapes[InventoryProfileCount];

static bool InventoryShapeAvailable(unsigned index)
{
    const CampaignInventoryShape& shape = g_campaignInventoryShapes[index];
    return shape.bounds.Valid() && shape.surface.valid &&
        (!kInventoryProfiles[index].embedded || (shape.palm.ready && shape.character[0][0] &&
        (!kInventoryProfiles[index].variant || shape.character[1][0])));
}

static const CampaignInventoryShape& ActiveInventoryShape()
{
    return g_campaignInventoryShapes[g_inventoryIndex];
}

struct CampaignGripContact
{
    CampaignGripBounds bounds;
    ArmJoint modelFromWorld;
    bool rounded;
    const CampaignPalmProfile* palm;

    float Distance(const ArmVector& point) const
    {
        if (palm) return palm->Distance(point, bounds);
        const ArmVector half = (bounds.high - bounds.low) * 0.5f;
        const ArmVector center = (bounds.low + bounds.high) * 0.5f;
        const ArmVector local = point - center;
        const float smallest = min(half.x, min(half.y, half.z));
        if (rounded)
        {
            const ArmVector unit(local.x / half.x, local.y / half.y, local.z / half.z);
            return (unit.Length() - 1) * smallest;
        }
        const float bevel = min(0.005f, smallest * 0.35f);
        const ArmVector d((float)fabs(local.x) - half.x + bevel,
            (float)fabs(local.y) - half.y + bevel, (float)fabs(local.z) - half.z + bevel);
        const ArmVector outside(max(d.x, 0.0f), max(d.y, 0.0f), max(d.z, 0.0f));
        return outside.Length() + min(max(d.x, max(d.y, d.z)), 0.0f) - bevel;
    }
};

static bool ReadCampaignGripBounds(const unsigned char* data, size_t size, CampaignGripBounds& bounds)
{
    if (size < 24 || memcmp(data, "CryTek", 6) != 0) return false;
    DWORD version, table;
    memcpy(&version, data + 12, sizeof(version));
    memcpy(&table, data + 16, sizeof(table));
    if (version != 0x745 || table < 20 || table > size - 4) return false;
    DWORD count;
    memcpy(&count, data + table, sizeof(count));
    if (count > (size - table - 4) / 20) return false;
    bool found = false;
    for (DWORD i = 0; i < count; ++i)
    {
        DWORD entry[5];
        memcpy(entry, data + table + 4 + i * 20, sizeof(entry));
        if (entry[0] != 0xCCCC0000 || entry[1] != 0x800 || entry[4] < 148 ||
            entry[4] > size || entry[2] > size - entry[4]) continue;
        const unsigned char* mesh = data + entry[2];
        DWORD vertices, indices;
        memcpy(&vertices, mesh + 24, sizeof(vertices));
        memcpy(&indices, mesh + 28, sizeof(indices));
        if (!vertices || !indices) continue;
        CampaignGripBounds chunk;
        memcpy(&chunk.low.x, mesh + 124, 3 * sizeof(float));
        memcpy(&chunk.high.x, mesh + 136, 3 * sizeof(float));
        if (!chunk.Valid()) continue;
        if (!found) bounds = chunk;
        else
        {
            bounds.low = ArmVector(min(bounds.low.x, chunk.low.x), min(bounds.low.y, chunk.low.y), min(bounds.low.z, chunk.low.z));
            bounds.high = ArmVector(max(bounds.high.x, chunk.high.x), max(bounds.high.y, chunk.high.y), max(bounds.high.z, chunk.high.z));
        }
        found = true;
    }
    return found && bounds.Valid();
}
