// Inventory render slots are visual only. A character slot can represent
// either a compact item or a tracked item with embedded inventory art.
struct CampaignBeltSlot
{
    DWORD actorId;
    void* actor;
    void* mesh;
    const char* character; // Stable profile path. Distinguishes aliases in the same slot.
    unsigned embeddedIndex;
};
static CampaignBeltSlot g_campaignBeltSlots[4];
// An independent, render-only slot. It has no entry in the bridge's four
// controller transforms. A foreign occupant is never overwritten.
static CampaignBeltSlot g_campaignDockedSlot;
static const int g_campaignDockedIndex = ARRAYSIZE(g_campaignBeltSlots);
static const int g_campaignFirstBeltSlot = 26;
#include "ScarabDiscard.h"

typedef void* (*BeltGetStatObj)(void*, int);
typedef int (*BeltSetStatObj)(void*, void*, int, bool, float);
typedef void (*BeltSetSlotLocal)(void*, int, const float*, int);
typedef void (*BeltFreeSlot)(void*, int);
typedef int (*BeltLoadGeometry)(void*, int, const char*, const char*, int);

static void* CampaignBeltCharacter(void* actor, int slot)
{
    const ULONG_PTR* methods = *(const ULONG_PTR**)actor;
    ULONG_PTR info[16] = {};
    return ((ArmSlotInfo)methods[0x240 / 8])(actor, slot, info) ? (void*)info[6] : NULL;
}

static const char* GrenadeArt(DWORD id){
    const char* name=CampaignItemClass(CampaignItemById(id));
    if(!name)return NULL;
    if(!_stricmp(name,"FragGrenades"))return "objects/weapons/us/frag_grenade/frag_grenade.cgf";
    if(!_stricmp(name,"FlashBangGrenades"))return "objects/weapons/us/flashbang/flashbang.cgf";
    return NULL;
}
static void* CampaignBeltGrenadeMesh(DWORD id)
{
    void* entity = CampaignRenderEntity(id);
    if (!entity) return NULL;
    const ULONG_PTR* methods = *(const ULONG_PTR**)entity;
    if (methods[0x298 / 8] != (ULONG_PTR)(g_rifleEntities + 0x8430)) return NULL;
    const BeltGetStatObj read = (BeltGetStatObj)methods[0x298 / 8];
    void* mesh = read(entity, 0x40000000);
    return mesh ? mesh : read(entity, 0x40000001);
}

static void ClearCampaignBeltSlot(int index)
{
    CampaignBeltSlot& slot = index == g_campaignDockedIndex ? g_campaignDockedSlot : g_campaignBeltSlots[index];
    if (!slot.mesh) return;
    void* entity = CampaignRenderEntity(slot.actorId);
    if (entity && entity == slot.actor)
    {
        const int at = g_campaignFirstBeltSlot + index;
        const ULONG_PTR* methods = *(const ULONG_PTR**)entity;
        void* current = slot.character ? CampaignBeltCharacter(entity, at) :
            ((BeltGetStatObj)methods[0x298 / 8])(entity, at | 0x40000000);
        if (current == slot.mesh)
            ((BeltFreeSlot)methods[0x230 / 8])(entity, at);
    }
    slot.mesh = NULL;
    slot.actor = NULL;
    slot.actorId = 0;
    slot.character = NULL;
    slot.embeddedIndex = 0;
}

static void ClearCampaignBeltProps(bool all = true)
{
    if (all) ClearCampaignBeltSlot(g_campaignDockedIndex);
    g_scarabDiscard.start = 0;
    for (int i = 0; i < ARRAYSIZE(g_campaignBeltSlots); ++i) ClearCampaignBeltSlot(i);
}

// Keep the inventory visual at the stable menu mount while a stock clip
// attempts to swap its attachments. Hide stock art only after the replacement
// has a verified slot. Release our slot on every early exit and item change.
struct CampaignDockedFrame
{
    bool visible;
    CampaignDockedFrame() : visible(false) {}
    ~CampaignDockedFrame() { if (!visible) ClearCampaignBeltSlot(g_campaignDockedIndex); }

    bool Draw(void* actor, DWORD actorId, void* item, const float* world, const ArmVector& mount, float scale)
    {
        if (!actor || *(const void**)actor != g_rifleEntities + 0xC9680 || !actorId) return false;
        const ULONG_PTR* methods = *(const ULONG_PTR**)actor;
        if (methods[0x2B0 / 8] != (ULONG_PTR)(g_rifleEntities + 0x8460) ||
            methods[0x298 / 8] != (ULONG_PTR)(g_rifleEntities + 0x8430)) return false;
        const float* root = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(actor);
        void* mesh = ReadCampaignMagazineMesh(item);
        if (!root || !mesh) return false;
        CampaignBeltSlot& slot = g_campaignDockedSlot;
        const int at = g_campaignFirstBeltSlot + g_campaignDockedIndex;
        const int actual = at | 0x40000000;
        const BeltGetStatObj get = (BeltGetStatObj)methods[0x298 / 8];
        if (slot.mesh && (slot.actorId != actorId || slot.actor != actor || slot.mesh != mesh ||
            get(actor, actual) != mesh)) ClearCampaignBeltSlot(g_campaignDockedIndex);
        if (!slot.mesh)
        {
            ULONG_PTR info[16] = {};
            if (((ArmSlotInfo)methods[0x240 / 8])(actor, at, info)) return false;
            ((BeltSetStatObj)methods[0x2B0 / 8])(actor, mesh, actual, false, -1.0f);
            if (get(actor, actual) != mesh) return false;
            slot.actor = actor;
            slot.actorId = actorId;
            slot.mesh = mesh;
            char line[125];
            AppendTextFile("campaign_rifle.txt", line, sprintf(line,
                "VR docked visual held tick=%I64u slot=%d item=%u\n", GetTickCount64(), at, g_rifleSlot.id));
        }
        float attached[12], local[12];
        const ArmVector pivot = ArmWorldPoint(world, mount * scale);
        for (int i = 0; i < 12; ++i) attached[i] = world[i] * scale;
        attached[3] = pivot.x; attached[7] = pivot.y; attached[11] = pivot.z;
        WorldToRifleLocal(root, attached, local);
        ((BeltSetSlotLocal)methods[0x258 / 8])(actor, at, local, 0);
        ((RifleSetSlotFlags)methods[0x270 / 8])(actor, at, 1u);
        visible = true;
        return true;
    }
};

static unsigned EmbeddedInventoryVisual(void* item)
{
    if (!item) return 0;
    const unsigned index = CampaignInventoryIndex(CampaignItemClass(item));
    return kInventoryProfiles[index].embedded && InventoryShapeAvailable(index) ? index : 0;
}

static const char* InventoryCharacterPath(void* item, unsigned embedded)
{
    if (!item) return NULL;
    if (embedded)
    {
        const unsigned variant = CampaignInventoryVariant(kInventoryProfiles[embedded], CampaignItemClass(item));
        return g_campaignInventoryShapes[embedded].character[variant];
    }
    return NovaReloadModelAvailable() && IsNovaReloadItem(item) ? g_campaignNovaMagazineModel : NULL;
}

// The contact solver already uses centered coordinates. Transform the original
// bind-space origin only for rendering, including the independently dropped slot.
static void PlaceInventoryVisual(float* world, const CampaignBeltSlot& slot)
{
    if (slot.character && !slot.embeddedIndex)
    {
        CenterNovaMagazine(world);
        return;
    }
    const ArmVector offset = g_campaignInventoryShapes[slot.embeddedIndex].skinCenter;
    for (int row=0; row<12; row+=4)
    {
        for (int i=0; i<3; ++i) world[row+i] *= g_rifleModelScale;
        if (slot.embeddedIndex)
            world[row+3] -= world[row]*offset.x + world[row+1]*offset.y + world[row+2]*offset.z;
    }
}

// A skinned player slot is submitted as the actor matrix plus a separate
// local pose. This path can leave the art on the actor's axes as the wrist
// turns. Give this one held skin the glove's solved world transform instead.
// All other slots, including the independent falling copy, use their own pose.
static float g_heldSkinWorld[12];
static ULONGLONG g_heldSkinTick;

static bool DrawHeldInventorySkin(void* character, const float* const* params, void* drawn)
{
    if (!character || !params || !*params ||
        GetCurrentThreadId() != (DWORD)InterlockedCompareExchange(&g_armPoseThread, 0, 0)) return false;
    const CampaignBeltSlot& slot = g_campaignBeltSlots[2];
    if (slot.mesh != character || !slot.character || !slot.embeddedIndex ||
        slot.actor != g_campaignArms.entity ||
        !g_heldSkinTick || g_heldSkinTick != g_campaignDrawPose.tick ||
        GetTickCount64() - g_heldSkinTick > 100) return false;

    const float* original = *params;
    const float** renderMatrix = const_cast<const float**>(params);
    const float identity[8] = {0, 0, 0, 1, 0, 0, 0, 1};
    *renderMatrix = g_heldSkinWorld;
    g_armRenderOriginal(character, params, identity, drawn);
    *renderMatrix = original;
    return true;
}

struct CampaignBeltPropFrame
{
    bool active;
    CampaignBeltPropFrame() : active(false) { g_heldSkinTick = 0; }
    ~CampaignBeltPropFrame() { if (!active) ClearCampaignBeltProps(false); }

    bool HasHeldMagazine(void* actor) const
    {
        const CampaignBeltSlot& slot = g_campaignBeltSlots[2];
        return active && slot.mesh && slot.actor == actor;
    }

    void AlignHeldMagazine(void* actor, const float* base, const ArmVector& solvedPalm) const
    {
        const float* root = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(actor);
        if (!root) return;
        float world[12], local[12];
        CampaignHeldMagazineMatrix(base, solvedPalm, world, false);
        PlaceInventoryVisual(world, g_campaignBeltSlots[2]);
        if (g_campaignBeltSlots[2].embeddedIndex)
        {
            memcpy(g_heldSkinWorld, world, sizeof(world));
            g_heldSkinTick = g_campaignDrawPose.tick;
        }
        WorldToRifleLocal(root, world, local);
        const ULONG_PTR* methods = *(const ULONG_PTR**)actor;
        ((BeltSetSlotLocal)methods[0x258 / 8])(actor, g_campaignFirstBeltSlot + 2, local, 0);
    }

    void Draw(void* actor, DWORD actorId, const float* base, void* magazineItem, DWORD grenadeId)
    {
        if (!actor || *(const void**)actor != g_rifleEntities + 0xC9680 || !actorId) return;
        const ULONG_PTR* methods = *(const ULONG_PTR**)actor;
        if (methods[0x2B0 / 8] != (ULONG_PTR)(g_rifleEntities + 0x8460)) return;
        const float* root = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(actor);
        if (!root) return;
        const BeltGetStatObj get = (BeltGetStatObj)methods[0x298 / 8];
        const BeltSetStatObj bind = (BeltSetStatObj)methods[0x2B0 / 8];
        const BeltSetSlotLocal place = (BeltSetSlotLocal)methods[0x258 / 8];
        const RifleSetSlotFlags flags = (RifleSetSlotFlags)methods[0x270 / 8];
        const ULONGLONG now = GetTickCount64();
        const DWORD mask = g_riflePose.tick && now >= g_riflePose.tick && now - g_riflePose.tick <= 150 ?
            g_riflePose.inventoryPropMask & 14u : 0;
        const bool discard = ScarabDiscardVisible(now) && magazineItem &&
            CampaignItemById(g_scarabDiscard.item) == magazineItem;
        if (!discard) g_scarabDiscard.start = 0;
        void* ejected = (mask & 8) ? CampaignItemById(g_riflePose.ejectedPropItem) : NULL;
        void* held = (mask & 4) ? magazineItem : NULL;
        const unsigned embedded[] = {0, 0, EmbeddedInventoryVisual(held), EmbeddedInventoryVisual(ejected)};
        const char* characters[] = {NULL, NULL, InventoryCharacterPath(held, embedded[2]),
            InventoryCharacterPath(ejected, embedded[3])};
        void* magazine = held && !characters[2] ? ReadCampaignMagazineMesh(held) : NULL;
        const bool spareGrenade = g_rifleData &&
            g_rifleData->beltGrenadeCount > (g_campaignGrenade.wasHeld ? 1u : 0u);
        const char* waistArt=(mask & 2) && spareGrenade ? GrenadeArt(grenadeId) : NULL;
        CampaignBeltSlot& waist=g_campaignBeltSlots[1];
        if(waist.mesh && (waist.embeddedIndex!=grenadeId || waist.actor!=actor || waist.actorId!=actorId))ClearCampaignBeltSlot(1);
        void* meshes[4] = {
            NULL,
            (mask & 2) && spareGrenade ? (waistArt && waist.mesh ? waist.mesh : CampaignBeltGrenadeMesh(grenadeId)) : NULL,
            magazine,
            characters[3] ? NULL : ReadCampaignMagazineMesh(ejected)
        };
        const char* types[4] = {"discard effect", "waist grenade", "held magazine", "dropped magazine"};
        for (int i = 0; i < ARRAYSIZE(g_campaignBeltSlots); ++i)
        {
            void* mesh = (mask & (1u << i)) ? meshes[i] : NULL;
            const char* character = (mask & (1u << i)) ? characters[i] : NULL;
            const bool token = i == 0 && discard;
            CampaignBeltSlot& slot = g_campaignBeltSlots[i];
            const int at = g_campaignFirstBeltSlot + i;
            if ((!mesh && !character && !token) || (slot.mesh && (slot.actor != actor ||
                slot.actorId != actorId || slot.character != character ||
                (character && CampaignBeltCharacter(actor, at) != slot.mesh) ||
                (!character && !token && slot.mesh != mesh)))) ClearCampaignBeltSlot(i);
            if (!mesh && !character && !token) continue;
            const int actual = at | 0x40000000;
            if (!slot.mesh)
            {
                ULONG_PTR info[16] = {};
                if (((ArmSlotInfo)methods[0x240 / 8])(actor, at, info)) continue;
                if (token)
                {
                    if (methods[0x2B8 / 8] != (ULONG_PTR)(g_rifleEntities + 0xBB50) ||
                        ((BeltLoadGeometry)methods[0x2B8 / 8])(actor, at, "objects/c2vr/vr_discard.cgf", NULL, 0) != at)
                    {
                        g_scarabDiscard.start = 0;
                        continue;
                    }
                    mesh = get(actor, actual);
                    if (!mesh)
                    {
                        ((BeltFreeSlot)methods[0x230 / 8])(actor, at);
                        g_scarabDiscard.start = 0;
                        continue;
                    }
                }
                else if (character)
                {
                    if (((ArmLoadCharacter)methods[0x2C0 / 8])(actor, at, character, 0) != at)
                        continue;
                    mesh = CampaignBeltCharacter(actor, at);
                    if (!mesh)
                    {
                        ((BeltFreeSlot)methods[0x230 / 8])(actor, at);
                        continue;
                    }
                }
                else
                {
                    if(i==1 && waistArt && methods[0x2B8/8]==(ULONG_PTR)(g_rifleEntities+0xBB50) &&
                        ((BeltLoadGeometry)methods[0x2B8/8])(actor,at,waistArt,NULL,0)==at){
                        mesh=get(actor,actual);
                        if(!mesh)continue;
                        char beltLog[192];
                        AppendTextFile("campaign_rifle.txt",beltLog,sprintf(beltLog,"Waist geometry %s id=%u\n",waistArt,grenadeId));
                    }else bind(actor, mesh, actual, false, -1.0f);
                    if (get(actor, actual) != mesh) continue;
                }
                slot.actor = actor;
                slot.actorId = actorId;
                slot.mesh = mesh;
                slot.character = character;
                slot.embeddedIndex = i==1 ? grenadeId : embedded[i];
                char line[200];
                AppendTextFile("campaign_rifle.txt", line, sprintf(line,
                    "Inventory %s mesh bound to player slot %d%s%s.\n", types[i], at, character ? " " : "", character ? character : ""));
            }
            float world[12], local[12];
            if (token) ScarabDiscardTransform(world);
            else
            {
                memcpy(world, base, sizeof(world));
                ApplyRendererEye(world, g_riflePose.inventoryPropTransforms[i]);
            }
            if (character) PlaceInventoryVisual(world, slot);
            if (i == 1)
            {
                // Center the mesh bounds on the existing pickup anchor without altering reach.
                for(int row=0;row<12;row+=4)
                    world[row+3]+=base[row]*.085f+base[row+2]*.09f;
                if(waistArt){
                    const ArmVector center=(!_stricmp(CampaignItemClass(CampaignItemById(grenadeId)),"FragGrenades")) ?
                        ArmVector(.00345f,.01015f,.06855f) : ArmVector(.0094f,.01895f,.0683f);
                    for(int row=0;row<12;row+=4)
                        world[row+3]-=world[row]*center.x+world[row+1]*center.y+world[row+2]*center.z;
                }
            }
            WorldToRifleLocal(root, world, local);
            place(actor, at, local, 0);
            flags(actor, at, 1u);
        }
        active = true;
    }
};

