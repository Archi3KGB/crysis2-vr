// Nova's magazine is rigidly skinned to one joint in the player's own CHR.
// Mask the other faces in a local inventory copy while retaining the stock
// skeleton, materials and buffers. The campaign still loads its original CDF.
struct NovaMagazineChunk
{
    unsigned char* data;
    DWORD size;
};

static DWORD NovaAssetWord(const unsigned char* data)
{
    DWORD value;
    memcpy(&value, data, sizeof(value));
    return value;
}

static WORD NovaAssetIndex(const unsigned char* data)
{
    WORD value;
    memcpy(&value, data, sizeof(value));
    return value;
}

static bool ReadCampaignSkinStreams(unsigned char* data, size_t size,
    NovaMagazineChunk& bones, NovaMagazineChunk& skin, NovaMagazineChunk& remap,
    NovaMagazineChunk& faces, NovaMagazineChunk& indices, NovaMagazineChunk& vertices)
{
    if (size < 24 || memcmp(data, "CryTek", 6) || NovaAssetWord(data + 12) != 0x745) return false;
    const DWORD table = NovaAssetWord(data + 16);
    if (table < 20 || table > size - 4) return false;
    const DWORD count = NovaAssetWord(data + table);
    if (count > (size - table - 4) / 20) return false;
    for (DWORD i = 0; i < count; ++i)
    {
        const unsigned char* entry = data + table + 4 + 20 * i;
        const DWORD type = NovaAssetWord(entry), version = NovaAssetWord(entry + 4);
        const DWORD offset = NovaAssetWord(entry + 8), length = NovaAssetWord(entry + 16);
        if (version != 0x800 || length < 16 || offset > size || length > size - offset) continue;
        NovaMagazineChunk chunk = {data + offset, length};
        switch (type)
        {
            case 0xACDC0000: bones = chunk; break;
            case 0xACDC0004: faces = chunk; break;
            case 0xACDC0005: skin = chunk; break;
            case 0xACDC0006: remap = chunk; break;
            case 0xCCCC0016:
                if (length < 40) break;
                if (NovaAssetWord(chunk.data + 20) == 0) vertices = chunk;
                if (NovaAssetWord(chunk.data + 20) == 5) indices = chunk;
                break;
        }
    }
    if (bones.size < 48 || skin.size < 48 || faces.size < 16 || remap.size < 16 ||
        !vertices.data || !indices.data || (bones.size - 48) % 584 ||
        (skin.size - 48) % 64 || (faces.size - 16) % 6 || (remap.size - 16) % 2) return false;
    const DWORD points = NovaAssetWord(vertices.data + 24), indexCount = NovaAssetWord(indices.data + 24);
    if (NovaAssetWord(vertices.data + 28) != 12 || NovaAssetWord(indices.data + 28) != 2 ||
        points != (remap.size - 16) / 2 || points > (vertices.size - 40) / 12 || !indexCount ||
        indexCount % 3 || indexCount > (indices.size - 40) / 2 || indexCount / 3 != (faces.size - 16) / 6)
        return false;
    return true;
}

// Cosmetic only. Rebind the isolated, previously static side panel to
// the existing animation. No changes to positions, UVs, or game state.
// This vertex selection is valid only for the verified first-person skin.
static const size_t kPanelSkinBytes = 837768;
static const DWORD kOriginalPanelSkin = 0x0E65B2FFu;
static const DWORD kAnimatedPanelSkin = 0x23F87B7Bu;

static DWORD PanelSkinFingerprint(const unsigned char* data, size_t size)
{
    if (!data || size != kPanelSkinBytes) return 0;
    DWORD hash = 2166136261u;
    for (size_t i = 0; i < size; ++i) hash = (hash ^ data[i]) * 16777619u;
    return hash;
}

static bool AnimateCampaignSidePanel(unsigned char* data, size_t size)
{
    if (PanelSkinFingerprint(data, size) != kOriginalPanelSkin) return false;
    NovaMagazineChunk bones = {}, skin = {}, remap = {}, faces = {}, indices = {}, vertices = {};
    if (!ReadCampaignSkinStreams(data, size, bones, skin, remap, faces, indices, vertices)) return false;
    const DWORD table = NovaAssetWord(data + 16);
    unsigned char* palette = NULL;
    unsigned char* gpu = NULL;
    for (DWORD i = 0; i < NovaAssetWord(data + table); ++i)
    {
        const unsigned char* entry = data + table + 4 + 20*i;
        const DWORD offset = NovaAssetWord(entry + 8), length = NovaAssetWord(entry + 16);
        if (offset > size || length > size - offset) return false;
        unsigned char* chunk = data + offset;
        // Three material subsets, followed by their local bone palettes.
        if (NovaAssetWord(entry) == 0xCCCC0017 && length == 920 && NovaAssetWord(chunk + 20) == 3)
            palette = chunk + 32 + 3*36;
        if (NovaAssetWord(entry) == 0xCCCC0016 && length == 40 + 4972*8 &&
            NovaAssetWord(chunk + 20) == 9 && NovaAssetWord(chunk + 28) == 8)
            gpu = chunk + 40;
    }
    if (!palette || !gpu || NovaAssetWord(palette) != 2 || NovaAssetIndex(palette+4) != 1 ||
        NovaAssetIndex(palette+6) != 5 || bones.size < 48 + 3*584 ||
        memcmp(bones.data+48+2*584+312, "lever", sizeof("lever")) ||
        NovaAssetWord(vertices.data + 24) != 4972 || skin.size < 48 + 682*64) return false;

    // The twelve corners share no skin entries with the frame. Keep the
    // existing two palette slots intact, including the other animated group.
    unsigned int seen = 0;
    for (DWORD i = 1692; i < 1704; ++i)
    {
        const WORD mapped = NovaAssetIndex(remap.data + 16 + 2*i);
        if (mapped < 670 || mapped >= 682) return false;
        seen |= 1u << (mapped - 670);
        const unsigned char* weight = skin.data + 48 + 64*mapped;
        if (NovaAssetIndex(weight+36) != 1 || NovaAssetWord(weight+44) != 0x3F800000 ||
            NovaAssetWord(gpu+8*i) != 0 || NovaAssetWord(gpu+8*i+4) != 255) return false;
    }
    if (seen != 0xFFF) return false;
    const DWORD slots = 3;
    const WORD animation = 2;
    memcpy(palette, &slots, sizeof(slots));
    memcpy(palette + 8, &animation, sizeof(animation));
    for (DWORD i = 1692; i < 1704; ++i)
    {
        const WORD mapped = NovaAssetIndex(remap.data + 16 + 2*i);
        memcpy(skin.data + 48 + 64*mapped + 36, &animation, sizeof(animation));
        gpu[8*i] = 2; // local palette slot
    }
    return PanelSkinFingerprint(data, size) == kAnimatedPanelSkin;
}

// The outer pad is a pair of coplanar triangles on the rigidly skinned
// control. The midpoint of their shared edge lies on both triangles.
// All positions below are in unscaled character model space.
static bool ReadCampaignPinchSurface(unsigned char* data, size_t size, CampaignPinchSurface& surface,
    const CampaignInventorySkin* embedded = NULL)
{
    surface.valid = false;
    NovaMagazineChunk bones = {}, skin = {}, remap = {}, faces = {}, indices = {}, vertices = {};
    if (!ReadCampaignSkinStreams(data, size, bones, skin, remap, faces, indices, vertices)) return false;
    const DWORD boneCount = (bones.size - 48) / 584;
    DWORD joint = boneCount;
    for (DWORD i = 0; i < boneCount; ++i)
        if (!strncmp((const char*)bones.data + 48 + 584*i + 312,
            embedded ? embedded->gestureJoint : "lever", 272)) joint = i;
    if (joint == boneCount) return false;
    const DWORD count = NovaAssetWord(indices.data + 24), points = NovaAssetWord(vertices.data + 24);
    const DWORD skinCount = (skin.size - 48) / 64;
    float outer = 2.0f;
    WORD edge[2][3];
    unsigned int found = 0;
    for (DWORD i = 0; i < count; i += 3)
    {
        WORD index[3];
        memcpy(index, indices.data + 40 + 2*i, sizeof(index));
        ArmVector tri[3];
        bool rigid = true;
        for (int j = 0; j < 3; ++j)
        {
            if (index[j] >= points) return false;
            const WORD mapped = NovaAssetIndex(remap.data + 16 + 2*index[j]);
            if (mapped >= skinCount) return false;
            const unsigned char* weight = skin.data + 48 + 64*mapped;
            if (NovaAssetIndex(weight + 36) != joint || NovaAssetWord(weight + 44) != 0x3F800000) rigid = false;
            memcpy(&tri[j].x, vertices.data + 40 + 12*index[j], 3*sizeof(float));
            if (!(tri[j].Dot(tri[j]) < 4.0f)) return false;
        }
        if (!rigid) continue;
        if (embedded)
        {
            // A bevel has no planar quad. Use the centroid of a real outward
            // triangle and its extents, never a point extrapolated from the rig.
            const ArmVector normal = (tri[1]-tri[0]).Cross(tri[2]-tri[0]);
            if (normal.x >= -1.e-8f) continue;
            const ArmVector center = (tri[0] + tri[1] + tri[2]) * (1.f/3.f);
             // Prefer a rear slide serration over the widest part at the muzzle.
            float score = center.x;
            if (embedded->rearSlide) {
                if (center.x > -0.005f) continue;
                score += 0.65f * (float)fabs(center.y + 0.053f);
            }
            if (score >= outer) continue;
            outer = score;
            surface.point = center;
            surface.half = ArmVector();
            for (int k=0; k<3; ++k)
            {
                const ArmVector d = tri[k] - center;
                surface.half.x = max(surface.half.x, (float)fabs(d.x));
                surface.half.y = max(surface.half.y, (float)fabs(d.y));
                surface.half.z = max(surface.half.z, (float)fabs(d.z));
            }
            ++found;
            continue;
        }
        const float x = min(tri[0].x, min(tri[1].x, tri[2].x));
        if (x < outer) { outer = x; found = 0; }
        if (tri[0].x != outer || tri[1].x != outer || tri[2].x != outer ||
            (tri[1] - tri[0]).Cross(tri[2] - tri[0]).x >= 0.0f) continue;
        if (found < 2) memcpy(edge[found], index, sizeof(index));
        ++found;
    }
    if (embedded)
    {
        surface.valid = found > 0 && surface.half.Length() > 0;
        return surface.valid;
    }
    if (found != 2) return false;
    ArmVector ends[2];
    unsigned int shared = 0;
    for (int a = 0; a < 3; ++a)
        for (int b = 0; b < 3; ++b)
            if (edge[0][a] == edge[1][b])
            {
                if (shared == 2) return false;
                memcpy(&ends[shared++].x, vertices.data + 40 + 12*edge[0][a], 3*sizeof(float));
            }
    if (shared != 2 || ends[0].y == ends[1].y || ends[0].z == ends[1].z) return false;
    surface.point = (ends[0] + ends[1]) * 0.5f;
    surface.half = ArmVector(0, (float)fabs(ends[1].y - ends[0].y), (float)fabs(ends[1].z - ends[0].z)) * 0.5f;
    surface.valid = true;
    return true;
}

static bool PrepareInventorySkin(unsigned char* data, size_t size, CampaignGripBounds& bounds,
    ArmVector& socket, CampaignPalmProfile* palm = NULL, const char* magazineName = "magazine")
{
    NovaMagazineChunk bones = {}, skin = {}, remap = {}, faces = {}, indices = {}, vertices = {};
    if (!ReadCampaignSkinStreams(data, size, bones, skin, remap, faces, indices, vertices)) return false;
    const DWORD points = NovaAssetWord(vertices.data + 24), indexCount = NovaAssetWord(indices.data + 24);
    const DWORD boneCount = (bones.size - 48) / 584;
    DWORD magazine = boneCount;
    for (DWORD i = 0; i < boneCount; ++i)
        if (!strncmp((const char*)bones.data + 48 + i * 584 + 312, magazineName, 272)) magazine = i;
    if (magazine == boneCount) return false;

    const DWORD skinCount = (skin.size - 48) / 64;
    bool first = true;
    DWORD retained = 0;
    for (int stream = 0; stream < 2; ++stream)
    {
        unsigned char* triangles = stream == 0 ? indices.data + 40 : faces.data + 16;
        DWORD kept = 0;
        for (DWORD i = 0; i < indexCount; i += 3)
        {
            WORD index[3];
            memcpy(index, triangles + 2 * i, sizeof(index));
            unsigned int magCorners = 0;
            for (int corner = 0; corner < 3; ++corner)
            {
                WORD point = index[corner];
                if (stream == 0)
                {
                    if (point >= points) return false;
                    point = NovaAssetIndex(remap.data + 16 + 2 * point);
                }
                if (point >= skinCount) return false;
                const unsigned char* vertex = skin.data + 48 + 64 * point;
                if (NovaAssetIndex(vertex + 36) == magazine && NovaAssetWord(vertex + 44) == 0x3F800000)
                    ++magCorners;
            }
            if (magCorners == 3)
            {
                ++kept;
                if (stream != 0) continue;
                for (int corner = 0; corner < 3; ++corner)
                {
                    ArmVector point;
                    memcpy(&point.x, vertices.data + 40 + 12 * index[corner], 3 * sizeof(float));
                    if (!(point.Dot(point) < 0.5f)) return false;
                    if (first) bounds.low = bounds.high = point;
                    first = false;
                    bounds.low = ArmVector(min(bounds.low.x, point.x), min(bounds.low.y, point.y), min(bounds.low.z, point.z));
                    bounds.high = ArmVector(max(bounds.high.x, point.x), max(bounds.high.y, point.y), max(bounds.high.z, point.z));
                }
            }
            else
            {
                if (magCorners) return false; // No shared magazine/body faces are supported.
                index[1] = index[2] = index[0];
                memcpy(triangles + 2 * i, index, sizeof(index));
            }
        }
        if (stream == 0) retained = kept;
        else if (kept != retained) return false;
    }
    if (retained < 8 || !bounds.Valid()) return false;
    socket = (bounds.low + bounds.high) * 0.5f;
    if (!palm)
    {
        // Preserve the compact profile's original origin.
        socket.z = bounds.low.z;
        return true;
    }
    bounds.low = bounds.low - socket;
    bounds.high = bounds.high - socket;
    palm->Begin();
    for (DWORD i = 0; i < indexCount; i += 3)
    {
        WORD index[3];
        memcpy(index, indices.data + 40 + 2*i, sizeof(index));
        if (index[0] == index[1]) continue;
        ArmVector tri[3];
        for (int k = 0; k < 3; ++k)
        {
            memcpy(&tri[k].x, vertices.data + 40 + 12*index[k], 3*sizeof(float));
            tri[k] = tri[k] - socket;
        }
        for (int k = 0; k < 3; ++k) palm->Edge(tri[k], tri[(k+1)%3], bounds);
    }
    if (!palm->Finish()) return false;
    return true;
}
