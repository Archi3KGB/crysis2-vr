static void* ReadScarabWeaponSkeleton(void* entity, void*& instance)
{
    if (!entity || *(const void**)entity != g_rifleEntities + 0xC9680) return NULL;
    ULONG_PTR info[16] = {};
    const ULONG_PTR* methods = *(const ULONG_PTR**)entity;
    if (!((ArmSlotInfo)methods[0x240 / 8])(entity, 0, info) || !info[6]) return NULL;
    const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
    const ULONG_PTR* character = *(const ULONG_PTR**)info[6];
    if (!animation || (ULONG_PTR)character != animation + 0x1871A0) return NULL;
    void* skeleton = ((RifleGetObject)character[5])((void*)info[6]);
    instance = (void*)info[6];
    return skeleton && *(const ULONG_PTR*)skeleton == animation + 0x187ED0 ? skeleton : NULL;
}

struct ManualReloadDrawPart
{
    short joint, parent;
    ArmJoint relative;
};

struct ManualReloadDrawPose
{
    void* instance;
    void* skeleton;
    ManualReloadDrawPart slide, magazine;
    ULONGLONG tick;
    DWORD thread;
    bool nova;
};
static ManualReloadDrawPose g_manualReloadDraw;

// Keep the visual pose valid until scene preparation and skinning have
// consumed it, even if the draw callback itself has already returned.
// As with the avatar, do not retain a pointer into the engine's bone arrays.
struct CampaignVisibleJoint
{
    DWORD owner;
    ArmJoint original;
    bool applied;

    void Apply(const ManualReloadDrawPose& pose, const ULONG_PTR* table, const ManualReloadDrawPart& part)
    {
        if (part.joint < 0 || part.parent < 0) return;
        const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
        if (!animation || table[15] != animation + 0x330A0 || table[11] != animation + 0x33160) return;
        const ArmJoint* current = ((ArmGetJoint)table[9])(pose.skeleton, part.joint);
        if (!current) return;
        // A fresh animation sample supersedes the pose we saved earlier.
        if (!applied || !Matches(*current, part.relative)) original = *current;
        ((ArmSetJoint)table[15])(pose.skeleton, part.joint, &part.relative);
        applied = true;
    }

    static bool Matches(const ArmJoint& a, const ArmJoint& b)
    {
        const ArmVector d = a.point - b.point;
        return d.Dot(d) < 0.00000001f &&
            fabs(a.rotation.axis.Dot(b.rotation.axis) + a.rotation.w*b.rotation.w) > 0.99999f;
    }

    void Release(const ManualReloadDrawPose& pose, const ManualReloadDrawPart& part)
    {
        if (!applied) return;
        applied = false;
        if (GetCurrentThreadId() != pose.thread || !owner || part.joint < 0) return;
        // Resolve the live instance before touching anything from the previous frame.
        void* instance = NULL;
        void* skeleton = ReadScarabWeaponSkeleton(CampaignRenderEntity(owner), instance);
        if (!skeleton || skeleton != pose.skeleton || instance != pose.instance) return;
        const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
        const ArmJoint* current = ((ArmGetJoint)table[9])(skeleton, part.joint);
        if (current && Matches(*current, part.relative))
            ((ArmSetJoint)table[15])(skeleton, part.joint, &original);
    }
};
static CampaignVisibleJoint g_visibleJoint, g_inventorySkinJoint;

static void ApplyTrackedVisualPose(const ManualReloadDrawPose& pose, const ULONG_PTR* table)
{
    g_visibleJoint.Apply(pose, table, pose.slide);
    g_inventorySkinJoint.Apply(pose, table, pose.magazine);
}

static void EndCampaignVisualPose()
{
    g_inventorySkinJoint.Release(g_manualReloadDraw, g_manualReloadDraw.magazine);
    g_visibleJoint.Release(g_manualReloadDraw, g_manualReloadDraw.slide);
    g_manualReloadDraw.tick = 0;
}

static void AuditCampaignVisualPose(const ManualReloadDrawPose& pose, const ULONG_PTR* table)
{
    static ULONGLONG next;
    if (pose.tick < next || !g_visibleJoint.applied || !CampaignWeaponAuditEnabled()) return;
    next = pose.tick + 80;
    const ArmGetJoint absolute = (ArmGetJoint)table[7];
    const ArmJoint* parent = absolute(pose.skeleton, pose.slide.parent);
    const ArmJoint* live = absolute(pose.skeleton, pose.slide.joint);
    const ArmJoint* bind = ((ArmGetJoint)table[10])(pose.skeleton, pose.slide.joint);
    if (!parent || !live || !bind) return;
    const ArmJoint local = parent->Inverse() * *live;
    char line[180];
    const int size = sprintf(line, "Visual joint after draw tick=%I64u target=%.5f observed=%.5f residual=%.5f\n",
        pose.tick, (pose.slide.relative.point - bind->point).Length(), (local.point - bind->point).Length(),
        (local.point - pose.slide.relative.point).Length());
    AppendTextFile("weapon-audit.log", line, size);
}

struct ManualReloadDrawOverride
{
    ArmJoint *live, *local;
    ArmJoint stock, stockLocal;
    ManualReloadDrawOverride() : live(NULL), local(NULL) {}
    ~ManualReloadDrawOverride()
    {
        if (live) { *live = stock; *local = stockLocal; }
    }

    void Apply(void* skeleton, const ULONG_PTR* table, const ManualReloadDrawPart& part)
    {
        if (part.joint < 0) return;
        const ArmGetJoint absolute = (ArmGetJoint)table[7], relative = (ArmGetJoint)table[9];
        ArmJoint* model = const_cast<ArmJoint*>(absolute(skeleton, part.joint));
        ArmJoint* joint = const_cast<ArmJoint*>(relative(skeleton, part.joint));
        const ArmJoint* parent = absolute(skeleton, part.parent);
        if (!model || !joint || !parent || model == joint || model == parent || joint == parent ||
            model == ((ArmGetJoint)table[11])(skeleton, part.joint) ||
            joint == ((ArmGetJoint)table[10])(skeleton, part.joint)) return;
        live = model;
        local = joint;
        stock = *live;
        stockLocal = *local;
        // Apply to the live skinning pose for this draw only.
        *local = part.relative;
        *live = *parent * part.relative;
    }
};

static bool DrawManualReloadCharacter(void* character, const float* const* params, const float* offset, void* drawn)
{
    const ManualReloadDrawPose& pose = g_manualReloadDraw;
    if (pose.thread != GetCurrentThreadId() || character != pose.instance ||
        !pose.tick || GetTickCount64() - pose.tick > 100) return false;
    const ULONG_PTR* table = *(const ULONG_PTR**)pose.skeleton;
    // Reapply after any late animation sample, as we do for visible fingers.
    if (!pose.nova)
    {
        ApplyTrackedVisualPose(pose, table);
        g_armRenderOriginal(character, params, offset, drawn);
        AuditCampaignVisualPose(pose, table);
        return true;
    }
    ManualReloadDrawOverride slide, magazine;
    slide.Apply(pose.skeleton, table, pose.slide);
    magazine.Apply(pose.skeleton, table, pose.magazine);
    if (CampaignWeaponAuditEnabled())
    {
        static ULONGLONG next;
        if (pose.tick >= next)
        {
            next = pose.tick + 300;
            char line[160];
            if (slide.live)
                AppendTextFile("weapon-audit.log", line, sprintf(line, "%s %s drawn offset=%.4f appliedError=%.4f\n",
                    kInventoryProfiles[g_inventoryIndex].name, pose.nova ? "slide" : "lever",
                    (slide.live->point - slide.stock.point).Length(), (slide.local->point - pose.slide.relative.point).Length()));
            if (magazine.live)
                AppendTextFile("weapon-audit.log", line, sprintf(line, "Nova magazine hidden for draw offset=%.2f\n",
                    (magazine.live->point - magazine.stock.point).Length()));
        }
    }
    g_armRenderOriginal(character, params, offset, drawn);
    return true;
}

static ArmVector PlaceManualReloadPart(ManualReloadDrawPart& part, void* skeleton, const ULONG_PTR* table,
    const char* name, const ArmVector& motion)
{
    part.joint = ((ArmJointId)table[3])(skeleton, name);
    if (part.joint < 0) return ArmVector();
    part.parent = ((ArmParentId)table[4])(skeleton, part.joint);
    if (part.parent < 0)
    {
        part.joint = -1;
        return ArmVector();
    }
    const ArmGetJoint bind = (ArmGetJoint)table[11];
    const ArmJoint rest = *bind(skeleton, part.joint);
    part.relative = bind(skeleton, part.parent)->Inverse() * ArmJoint(rest.rotation, rest.point + motion);
    return rest.point;
}

// Intersect the rendered glove segments with the VR slider's local grab box.
// These landmarks are from the rendered skeleton after reach and wall limits.
static bool ScarabGloveOverlap(const ArmVector& a, const ArmVector& b, const ArmVector& size)
{
    const ArmVector mid = (a + b) * 0.5f, d = (a - b) * 0.5f;
    const ArmVector reach((float)fabs(d.x), (float)fabs(d.y), (float)fabs(d.z));
    if (fabs(mid.x) > size.x + reach.x || fabs(mid.y) > size.y + reach.y || fabs(mid.z) > size.z + reach.z)
        return false;
    const ArmVector area = mid.Cross(d);
    return fabs(area.x) <= size.y*reach.z + size.z*reach.y &&
        fabs(area.y) <= size.x*reach.z + size.z*reach.x && fabs(area.z) <= size.x*reach.y + size.y*reach.x;
}

static const ArmVector g_gloveSliderPath(0, -0.040f, 0);

// Apply the same bind-to-current transform as the rigid skin. World is an
// unscaled basis. Only the translation and the animated path need model scale.
static ArmJoint GloveSurfaceFromBind(const ArmJoint& bind, const ArmJoint& live,
    const float* world, float scale, const ArmVector& surface)
{
    const ArmJoint delta = live * bind.Inverse();
    return ArmJoint(NormalizeArmRotation(ArmMatrixRotation(world) * delta.rotation),
        ArmWorldPoint(world, (delta.point + delta.rotation.Rotate(surface)) * scale));
}

static bool CampaignGloveMeshFrame(void* skeleton, const ULONG_PTR* table, int parent,
    const float* world, float scale, ArmJoint& anchor, ArmVector& path)
{
    if (!ActiveInventoryShape().surface.valid || parent < 0 || !(scale > 0)) return false;
    const ArmJoint* bind = ((ArmGetJoint)table[11])(skeleton, parent);
    const ArmJoint* live = ((ArmGetJoint)table[7])(skeleton, parent);
    if (!bind || !live) return false;
    anchor = GloveSurfaceFromBind(*bind, *live, world, scale, ActiveInventoryShape().surface.point);
    path = anchor.rotation.Rotate(g_gloveSliderPath * scale);
    return true;
}

// Sample a small VR control in its own animated coordinates. Keep a small
// acquisition volume distinct from the exact point used after capture.
struct GlovePinchSweep
{
    DWORD owner;
    ULONGLONG tick;
    ArmVector thumb, index;

    bool Crossed(const ArmVector& from, const ArmVector& to, const ArmVector& box, float scale) const
    {
        // Do not reinterpret a teleport or a retreat from the pad as a new touch.
        const ArmVector step = to - from;
        const float limit = .085f * scale;
        return step.Dot(step) <= limit*limit && from.Dot(to) < 0 &&
            !ScarabGloveOverlap(from, from, box) && ScarabGloveOverlap(from, to, box);
    }

    DWORD Sample(DWORD id, ULONGLONG now, float scale, const ArmVector& half,
        const ArmVector& thumbBase, const ArmVector& thumbTip,
        const ArmVector& indexBase, const ArmVector& indexTip)
    {
        const float pad = .008f * scale, assist = .026f * scale, nearPad = .050f * scale;
        const ArmVector touch = half + ArmVector(pad, pad, pad);
        const ArmVector capture = half + ArmVector(assist, assist, assist);
        const ArmVector nearby = half + ArmVector(nearPad, nearPad, nearPad);
        DWORD flags = 0;
        if (ScarabGloveOverlap(indexBase, indexTip, touch)) flags |= 1u;
        if (ScarabGloveOverlap(thumbBase, thumbTip, touch)) flags |= 4u;
        // A straddle counts only when both tips are near this control.
        const float span = .070f * scale;
        const bool straddle = thumbTip.Dot(thumbTip) <= span*span && indexTip.Dot(indexTip) <= span*span;
        if (straddle && ScarabGloveOverlap(thumbTip, indexTip, touch)) flags |= 16u;
        if (!flags && (ScarabGloveOverlap(indexBase, indexTip, capture) ||
            ScarabGloveOverlap(thumbBase, thumbTip, capture) ||
            (straddle && ScarabGloveOverlap(thumbTip, indexTip, capture)))) flags |= 32u;
        if (!flags && (ScarabGloveOverlap(indexBase, indexTip, nearby) ||
            ScarabGloveOverlap(thumbBase, thumbTip, nearby)))
        {
            flags |= 64u; // eligible to wait for contact, never sufficient on its own
            if (tick && owner == id && now > tick && now - tick <= 65 &&
                (Crossed(index, indexTip, touch, scale) || Crossed(thumb, thumbTip, touch, scale)))
                flags |= 128u;
        }
        owner = id;
        tick = now;
        thumb = thumbTip;
        index = indexTip;
        return flags;
    }
};

static GlovePinchSweep g_glovePinchSweep = {};

static DWORD ScarabDrawnContact(const ArmJoint& surface, float scale, ULONGLONG now)
{
    const DWORD unavailable = 256u; // missing sample, distinct from a clear hand
    if (!TryAcquireSRWLockShared(&g_forearmLock)) { g_glovePinchSweep.tick = 0; return unavailable; }
    const CampaignForearmWorld hand = g_forearmWorld;
    ReleaseSRWLockShared(&g_forearmLock);
    if (!(hand.menuHandScale > 0) || hand.tick != now) { g_glovePinchSweep.tick = 0; return unavailable; }
    const ArmVector& center = surface.point;
    const ArmRotation inverse = surface.rotation.Inverse();
    const ArmVector half = ActiveInventoryShape().surface.half * scale;
    DWORD hit = g_glovePinchSweep.Sample(g_rifleSlot.id, now, hand.menuHandScale, half,
        inverse.Rotate(hand.menuHand[3] - center), inverse.Rotate(hand.menuHand[4] - center),
        inverse.Rotate(hand.menuHand[7] - center), inverse.Rotate(hand.menuHand[8] - center));
    const float pad = .008f * hand.menuHandScale;
    if (ScarabGloveOverlap(inverse.Rotate(hand.menuHand[17] - center),
        inverse.Rotate(hand.menuHand[18] - center), half + ArmVector(pad, pad, pad))) hit |= 2u;
    // Palm surface for the optional virtual tap. Exclude fingers and wrist.
    const ArmVector palm = (hand.menuHand[5] + hand.menuHand[17]) * 0.5f;
    const ArmVector heel = hand.menuHand[0] * 0.55f + palm * 0.45f;
    if (ScarabGloveOverlap(inverse.Rotate(heel - center), inverse.Rotate(palm - center), ScarabControlBox(hand.menuHandScale)))
        hit |= 8u;
    return hit;
}

static bool AttachGloveToSlider(const float* world, float scale, ULONGLONG now, const ArmVector& raw)
{
    if (!g_armRenderSlot || !g_rifleSlot.id || g_rifleSlot.item != g_scarabReloadItem ||
        (g_scarabReloadAmmo & g_manualReloadNova) || !g_scarabReloadAmmo) return false;
    void* instance = NULL;
    void* skeleton = ReadScarabWeaponSkeleton(g_rifleSlot.entity, instance);
    if (!skeleton) return false;
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    const int joint = ((ArmJointId)table[3])(skeleton, InventoryGestureJoint(g_inventoryIndex));
    if (joint < 0) return false;
    ArmJoint anchor;
    ArmVector path;
    if (!CampaignGloveMeshFrame(skeleton, table, ((ArmParentId)table[4])(skeleton, joint),
        world, scale, anchor, path)) return false;
    return g_gloveRail.Update(g_rifleSlot.id, now, raw, anchor.point, path, (g_scarabReloadAmmo & g_scarabBoltOpen) ? 1.0f : 0.0f);
}

static bool PlaceManualReloadParts(const float* base, const float* world, float scale, ULONGLONG now, DWORD state, float (&offset)[3], ArmJoint& drawnSurface)
{
    const bool nova = (state & g_manualReloadNova) != 0;
    const bool open = (state & g_scarabBoltOpen) != 0;
    const bool embedded = state && kInventoryProfiles[g_inventoryIndex].embedded;
    const bool hideMagazine = (nova || embedded) && (state & g_scarabMagazineOut);
    const bool interactive = state && !nova;
    if (!open && !hideMagazine && !interactive) return false;

    void* instance = NULL;
    void* skeleton = ReadScarabWeaponSkeleton(g_rifleSlot.entity, instance);
    if (!skeleton) return false;
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    const bool dragging = g_riflePose.scarabBoltGripItem == g_rifleSlot.id &&
        !(open && g_scarabSlideAck && g_riflePose.scarabReloadCommand == g_scarabSlideAck);
    const float progress = dragging ? max(0.0f, min(1.0f, g_riflePose.scarabBoltProgress)) : 0.0f;
    const ArmVector travel = nova ? ArmVector(0,-0.034f,0) : g_gloveSliderPath;
    const bool pinned = !nova && g_gloveRail.tick && g_gloveRail.tick == now && g_gloveRail.owner == g_rifleSlot.id;
    const bool emptyPose = !nova && open && ((state >> 10) & 1023u) == 0;
    const float visual = emptyPose ? 1.0f : (pinned ? g_gloveRail.fraction : (open ? 1 - progress : progress));
    ManualReloadDrawPose& pose = g_manualReloadDraw;
    pose.slide.joint = pose.magazine.joint = -1;
    ArmVector rest;
    if (open || interactive)
        rest = PlaceManualReloadPart(pose.slide, skeleton, table, nova ? "slider_chamber" : InventoryGestureJoint(g_inventoryIndex),
            travel * visual);
    if (hideMagazine)
        PlaceManualReloadPart(pose.magazine, skeleton, table, InventoryMagazineJoint(kInventoryProfiles[g_inventoryIndex].embedded), ArmVector(0, 0, -100.0f));
    else if (embedded)
        // The default animation can keep the hidden pose until its next sample.
        // Publish the attached skin on every visible frame, including idle.
        PlaceManualReloadPart(pose.magazine, skeleton, table, InventoryMagazineJoint(kInventoryProfiles[g_inventoryIndex].embedded), ArmVector());

    // Keep the contact sample available without overriding unrelated idle animation.
    const bool sampledSlide = pose.slide.joint >= 0;
    if (!open && !dragging && !pinned && !hideMagazine) pose.slide.joint = -1;
    if (g_armRenderSlot && (pose.slide.joint >= 0 || pose.magazine.joint >= 0))
    {
        pose.instance = instance;
        pose.skeleton = skeleton;
        pose.thread = GetCurrentThreadId();
        pose.nova = nova;
        pose.tick = now;
        if (!nova)
        {
            g_visibleJoint.owner = g_inventorySkinJoint.owner = g_rifleSlot.id;
            ApplyTrackedVisualPose(pose, table);
        }
    }
    if (!sampledSlide) return false;

    // The Nova's grip surface is on the left rear of the skinned slide.
    ArmVector reference;
    if (nova)
    {
        rest = ArmVector(-0.016f, -0.028f, 0.012f);
        reference = ArmWorldPoint(world, (open ? rest + travel : rest) * scale);
    }
    else
    {
        ArmVector path;
        if (!CampaignGloveMeshFrame(skeleton, table, pose.slide.parent, world, scale, drawnSurface, path)) return false;
        // Keep the tracking reference independent of the glove's draw override.
        reference = drawnSurface.point + path * (open ? 1.0f : 0.0f);
        drawnSurface.point = drawnSurface.point + path * visual;
    }
    const float* raw = g_riflePose.matrix;
    const ArmVector point = reference -
        (nova ? ArmWorldPoint(world, g_rifleSlot.grip->right.point * scale)
              : ArmWorldPoint(base, ArmVector(raw[3], raw[7], raw[11])));
    offset[0] = point.Dot(ArmVector(world[0], world[4], world[8]));
    offset[1] = point.Dot(ArmVector(world[2], world[6], world[10]));
    offset[2] = -point.Dot(ArmVector(world[1], world[5], world[9]));
    return true;
}
