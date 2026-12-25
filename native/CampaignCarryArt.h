#pragma once

// Costume art only. The engine remains the sole owner of the selected item.
// Keep an appearance name and a wrist-relative transform. Never retain an
// inventory entity, forward actions, or publish an active attachment.
static bool FindCampaignCostume(const char* name, char* path, size_t capacity);
static const int kRightCostumeSlot = g_campaignFirstBeltSlot + g_campaignDockedIndex + 1;

static ArmJoint CampaignVisibleWrist()
{
    const auto& frame = g_campaignDrawPose;
    const ArmJoint& wrist = frame.solvedRightWrist;
    return ArmJoint(NormalizeArmRotation(ArmMatrixRotation(frame.world) * wrist.rotation),
        ArmWorldPoint(frame.world, wrist.point));
}

struct CampaignCostumeArt
{
    void* actor;
    DWORD actorId, heldId;
    void* ownCharacter;
    char name[64];
    ULONGLONG visibleAt;
    ArmJoint local, glove;
    // The open-hand rig uses a different wrist basis. Keep the visible glove
    // relative to its tracked controller across the animation change.
    static ArmJoint Controller(const float* base)
    {
        const float* p = g_riflePose.hands;
        const ArmRotation q(ArmVector(p[0],p[1],p[2]),p[3]);
        return ArmJoint(ArmMatrixRotation(base) * q, ArmWorldPoint(base,ArmVector(p[4],p[5],p[6])));
    }
    ArmJoint Glove(const float* base) const { return Controller(base) * glove; }

    float scale, drawWorld[12];
    ULONGLONG drawTick;

    void Clear()
    {
        // The player can change across checkpoint loads. Don't dereference a
        // saved actor unless the engine still resolves it to this instance.
        if (ownCharacter && actor && CampaignRenderEntity(actorId) == actor &&
            CampaignBeltCharacter(actor, kRightCostumeSlot) == ownCharacter)
        {
            const ULONG_PTR* table = *(const ULONG_PTR**)actor;
            ((BeltFreeSlot)table[0x230 / 8])(actor, kRightCostumeSlot);
        }
        drawTick = 0;
        ownCharacter = NULL;
        heldId = 0;
        visibleAt = 0;
        name[0] = 0;
        actor = NULL;
        actorId = 0;
    }

    void Remember(void* owner, DWORD id, const char* label, const float* base, const float* world, float size, ULONGLONG now)
    {
        if (ownCharacter || heldId) Clear();
        if (!owner || !id || !label || !*label || strlen(label) >= sizeof(name) ||
            g_campaignDrawPose.tick != now || !g_campaignDrawPose.fingers.armed || g_campaignDrawPose.fingers.marine ||
            !(size > 0 && size < 3)) { visibleAt = 0; return; }
        actor = owner;
        actorId = id;
        strcpy(name, label);
        const ArmJoint wrist = CampaignVisibleWrist();
        glove = Controller(base).Inverse() * ArmJoint(wrist.rotation, g_campaignDrawPose.palmTarget[0]);
        local = wrist.Inverse() *
            ArmJoint(ArmMatrixRotation(world), ArmVector(world[3], world[7], world[11]));
        scale = size;
        visibleAt = now;
    }

    bool Prepare(void* owner, DWORD playerId, DWORD target, ULONGLONG now)
    {
        if (!target || !owner || actor != owner || playerId != actorId || !visibleAt ||
            (!heldId && (now < visibleAt || now - visibleAt > 1500)) || (heldId && target != heldId) ||
            CampaignRenderEntity(playerId) != owner) return false;
        if (ownCharacter) return CampaignBeltCharacter(actor, kRightCostumeSlot) == ownCharacter;
        if (heldId) return false;
        heldId = target;
        const ULONG_PTR* table = *(const ULONG_PTR**)actor;
        ULONG_PTR info[16] = {};
        if (table[0x2C0 / 8] != (ULONG_PTR)(g_rifleEntities + 0xBDF0) ||
            ((ArmSlotInfo)table[0x240 / 8])(actor, kRightCostumeSlot, info)) return false;
        char path[240] = {};
        if (!FindCampaignCostume(name, path, sizeof(path))) return false;
        const int slot = ((ArmLoadCharacter)table[0x2C0 / 8])(actor, kRightCostumeSlot, path, 0);
        if (slot != kRightCostumeSlot) return false;
        ownCharacter = CampaignBeltCharacter(actor, slot);
        if (!ownCharacter)
        {
            ((BeltFreeSlot)table[0x230 / 8])(actor, slot);
            return false;
        }
        ((RifleSetSlotFlags)table[0x270 / 8])(actor, slot, 0);
        return true;
    }

    bool Display(ULONGLONG now)
    {
        if (!ownCharacter || g_campaignDrawPose.tick != now || g_campaignDrawPose.fingers.marine ||
            CampaignBeltCharacter(actor,kRightCostumeSlot) != ownCharacter) return false;
        const float* root = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(actor);
        if (!root) return false;
        const ArmJoint model = CampaignVisibleWrist() * local;
        const ArmVector x = model.rotation.Rotate(ArmVector(scale,0,0));
        const ArmVector y = model.rotation.Rotate(ArmVector(0,scale,0));
        const ArmVector z = model.rotation.Rotate(ArmVector(0,0,scale));
        const float world[] = {x.x,y.x,z.x,model.point.x, x.y,y.y,z.y,model.point.y, x.z,y.z,z.z,model.point.z};
        float object[12];
        WorldToRifleLocal(root, world, object);
        for (int i = 0; i < 12; ++i) if (!(fabs(object[i]) < 6.0f)) return false;
        const ULONG_PTR* table = *(const ULONG_PTR**)actor;
        memcpy(drawWorld,world,sizeof(drawWorld));
        drawTick = now;
        ((BeltSetSlotLocal)table[0x258 / 8])(actor, kRightCostumeSlot, object, 0);
        ((RifleSetSlotFlags)table[0x270 / 8])(actor, kRightCostumeSlot, 1u);
        return true;
    }
};
static CampaignCostumeArt g_rightCostume;

// CryEngine passes the player transform and a local translation separately.
// For this extra actor slot use the solved world pose once for each eye.
static bool DrawRightCostumeArt(void* character, const float* const* params, void* drawn)
{
    if (!character || !params || !*params ||
        GetCurrentThreadId() != (DWORD)InterlockedCompareExchange(&g_armPoseThread, 0, 0)) return false;
    const CampaignCostumeArt& art = g_rightCostume;
    if (character != art.ownCharacter) return false;
    if (art.actor != g_campaignArms.entity || !art.drawTick || art.drawTick != g_campaignDrawPose.tick ||
        GetTickCount64() - art.drawTick > 100) return true;
    const float* original = *params;
    const float** destination = const_cast<const float**>(params);
    const float identity[8] = {0,0,0,1,0,0,0,1};
    *destination = art.drawWorld;
    g_armRenderOriginal(character, params, identity, drawn);
    *destination = original;
    return true;
}

// Any exit without an explicit decision hides our art, including tracking
// loss, menus, cinematic transitions and switching to ordinary props.
struct CampaignCostumeFrame
{
    bool keep;
    CampaignCostumeFrame() : keep(false) {}
    ~CampaignCostumeFrame() { if (!keep) g_rightCostume.Clear(); }
};
