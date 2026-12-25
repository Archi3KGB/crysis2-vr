struct ArmVector
{
    float x, y, z;
    ArmVector() : x(0), y(0), z(0) {}
    ArmVector(float x, float y, float z) : x(x), y(y), z(z) {}
    ArmVector operator+(const ArmVector& v) const { return ArmVector(x + v.x, y + v.y, z + v.z); }
    ArmVector operator-(const ArmVector& v) const { return ArmVector(x - v.x, y - v.y, z - v.z); }
    ArmVector operator*(float scale) const { return ArmVector(x * scale, y * scale, z * scale); }
    float Dot(const ArmVector& v) const { return x*v.x + y*v.y + z*v.z; }
    ArmVector Cross(const ArmVector& v) const { return ArmVector(y*v.z - z*v.y, z*v.x - x*v.z, x*v.y - y*v.x); }
    float Length() const { return (float)sqrt(Dot(*this)); }
};
#include "CampaignContact.h"

static ArmVector LimitCampaignHandReach(int side, const ArmVector& origin, const ArmVector& target, ULONGLONG now);
static void ResetCampaignHandContact(int side);

struct ArmRotation
{
    ArmVector axis;
    float w;
    ArmRotation() : w(1) {}
    ArmRotation(const ArmVector& axis, float w) : axis(axis), w(w) {}
    ArmRotation Inverse() const { return ArmRotation(axis * -1, w); }
    ArmRotation operator*(const ArmRotation& q) const
    {
        return ArmRotation(q.axis*w + axis*q.w + axis.Cross(q.axis), w*q.w - axis.Dot(q.axis));
    }
    ArmVector Rotate(const ArmVector& v) const
    {
        const ArmVector cross = axis.Cross(v) * 2;
        return v + cross*w + axis.Cross(cross);
    }
};

struct ArmJoint
{
    ArmRotation rotation;
    ArmVector point;
    ArmJoint() {}
    ArmJoint(const ArmRotation& rotation, const ArmVector& point) : rotation(rotation), point(point) {}
    ArmJoint operator*(const ArmJoint& following) const
    {
        return ArmJoint(rotation * following.rotation, point + rotation.Rotate(following.point));
    }
    ArmJoint Inverse() const
    {
        const ArmRotation inverted = rotation.Inverse();
        return ArmJoint(inverted, inverted.Rotate(point * -1));
    }
};
C_ASSERT(sizeof(ArmJoint) == 28);

static const float g_rifleModelScale = 0.90f;
#include "CampaignWeaponGrips.h"

static const ArmVector g_wristToPalm[] =
{
    ArmVector(0.04919f, 0.00598f, -0.00866f), ArmVector(0.05044f, -0.00915f, 0.00673f)
};

// A 10-degree lift around the controller's local +X (palm normal) fits a relaxed Quest grip.
static const ArmRotation g_freeWristPitch(ArmVector(0.0871557f,0,0), 0.9961947f);

static ArmRotation NormalizeArmRotation(const ArmRotation& q)
{
    float inverse = 1.0f / (float)sqrt(q.axis.Dot(q.axis) + q.w*q.w);
    return ArmRotation(q.axis * inverse, q.w * inverse);
}

static ArmRotation ArmMatrixRotation(const float* matrix)
{
    const float inverse = 1.0f / ArmVector(matrix[0], matrix[4], matrix[8]).Length();
    const float m00 = matrix[0]*inverse, m11 = matrix[5]*inverse, m22 = matrix[10]*inverse;
    const float trace = m00 + m11 + m22;
    if (trace > 0)
        return NormalizeArmRotation(ArmRotation(ArmVector(matrix[9]-matrix[6],matrix[2]-matrix[8],matrix[4]-matrix[1])*inverse, 1+trace));
    if (m00 > m11 && m00 > m22)
        return NormalizeArmRotation(ArmRotation(ArmVector(1+m00-m11-m22,(matrix[1]+matrix[4])*inverse,(matrix[2]+matrix[8])*inverse),
            (matrix[9]-matrix[6])*inverse));
    if (m11 > m22)
        return NormalizeArmRotation(ArmRotation(ArmVector((matrix[1]+matrix[4])*inverse,1+m11-m00-m22,(matrix[6]+matrix[9])*inverse),
            (matrix[2]-matrix[8])*inverse));
    return NormalizeArmRotation(ArmRotation(ArmVector((matrix[2]+matrix[8])*inverse,(matrix[6]+matrix[9])*inverse,1+m22-m00-m11),
        (matrix[4]-matrix[1])*inverse));
}

static ArmRotation ArmDirectionChange(const ArmVector& original, const ArmVector& changed)
{
    const ArmVector from = original * (1.0f / original.Length());
    const ArmVector to = changed * (1.0f / changed.Length());
    const float dot = from.Dot(to);
    if (dot < -0.999f)
    {
        const ArmVector perpendicular = from.Cross(fabs(from.z) < 0.8f ? ArmVector(0,0,1) : ArmVector(1,0,0));
        return ArmRotation(perpendicular * (1.0f / perpendicular.Length()), 0);
    }
    const ArmVector cross = from.Cross(to);
    const float w = 1 + dot;
    const float inverse = 1.0f / (float)sqrt(cross.Dot(cross) + w*w);
    return ArmRotation(cross * inverse, w * inverse);
}

static ArmRotation ArmAxisRotation(const ArmVector& unitAxis, float radians)
{
    const float half = radians * 0.5f;
    return ArmRotation(unitAxis * (float)sin(half), (float)cos(half));
}

static float RelativeWristRoll(const ArmRotation& neutral, const ArmRotation& target, const ArmVector& unitAxis)
{
    const ArmRotation change = target * neutral.Inverse();
    const float axial = change.axis.Dot(unitAxis);
    // Use the sine of the signed twist so crossing a half turn cannot flip the elbow.
    return 2.0f * axial * change.w / max(0.02f, axial*axial + change.w*change.w);
}

static ArmVector ArmWorldPoint(const float* matrix, const ArmVector& local)
{
    return ArmVector(matrix[0]*local.x + matrix[1]*local.y + matrix[2]*local.z + matrix[3],
        matrix[4]*local.x + matrix[5]*local.y + matrix[6]*local.z + matrix[7],
        matrix[8]*local.x + matrix[9]*local.y + matrix[10]*local.z + matrix[11]);
}

static ArmVector ArmLocalPoint(const float* matrix, const ArmVector& world)
{
    const ArmVector delta = world - ArmVector(matrix[3],matrix[7],matrix[11]);
    const ArmVector x(matrix[0],matrix[4],matrix[8]), y(matrix[1],matrix[5],matrix[9]), z(matrix[2],matrix[6],matrix[10]);
    return ArmVector(delta.Dot(x)/x.Dot(x), delta.Dot(y)/y.Dot(y), delta.Dot(z)/z.Dot(z));
}

static void RotateCampaignBodyMatrix(const float* source, float yaw, float* output)
{
    const float cosine = (float)cos(yaw), sine = (float)sin(yaw);
    memcpy(output, source, 12 * sizeof(float));
    for (int row = 0; row < 12; row += 4)
    {
        output[row] = source[row]*cosine + source[row + 1]*sine;
        output[row + 1] = source[row + 1]*cosine - source[row]*sine;
    }
}

typedef const ArmJoint* (*ArmGetJoint)(void*, int);
typedef short (*ArmJointId)(void*, const char*);
typedef short (*ArmParentId)(void*, int);
typedef void (*ArmSetJoint)(void*, int, const ArmJoint*);
typedef bool (*ArmSlotInfo)(void*, int, void*);
typedef void (*ArmSetSlotLocal)(void*, int, const float*);

struct CampaignArmRig
{
    void* entity;
    void* skeleton;
    unsigned int stockFlags, appliedFlags;
    int joints[2][3], parents[2][3], clavicleParent[2];
    int pelvis, slot;
    float boneLength[2][2];
    ArmJoint bindPose[2][3], clavicleBind[2];
    ArmVector shoulderFromClavicle[2];
    ArmRotation gripToWrist[2];
    ArmVector wristToPalm[2];
    ArmRotation weaponWristBasis[2];
    ArmVector weaponWristToPalm[2];
    bool scaled;
    float drawYaw;
    ULONGLONG drawYawTick;
    float stockLocal[12], scaledLocal[12];
};
static CampaignArmRig g_campaignArms;
static ULONGLONG g_nextArmReport;

typedef int (*ArmLoadCharacter)(void*, int, const char*, int);

static const int g_firstPersonArmsSlot = 24;
static void* g_firstPersonArmsActor;
static void* g_firstPersonArmsCharacter;
static bool g_firstPersonArmsMarine;
static void RestoreCampaignArms(void* actorEntity);
static bool g_firstPersonBodyHidden;
static unsigned int g_firstPersonBodyFlags;

static bool CampaignFirstPersonArmsEnabled()
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-first-person-arms") != NULL;
    return enabled;
}

static bool LoadCampaignFirstPersonArms(void* actor, const ULONG_PTR* methods, ULONG_PTR* info)
{
    const ArmSlotInfo slotInfo = (ArmSlotInfo)methods[0x240 / 8];
    const RifleGetSlotFlags getFlags = (RifleGetSlotFlags)(g_rifleEntities + 0x82C0);
    const RifleSetSlotFlags setFlags = (RifleSetSlotFlags)(g_rifleEntities + 0x8280);
    const bool marine = (g_riflePose.handFlags & (1u << 25)) != 0;
    if (slotInfo(actor, g_firstPersonArmsSlot, info))
    {
        if (actor != g_firstPersonArmsActor || !info[6] ||
            (void*)info[6] != g_firstPersonArmsCharacter) return false;
        if (g_firstPersonArmsMarine == marine) return true;
        // The slot is ours, but an old-level rig must stay hidden until its replacement binds.
        RestoreCampaignArms(actor);
    }
    if (methods[0x2C0 / 8] != (ULONG_PTR)(g_rifleEntities + 0xBDF0)) return false;
    static void* lastAttemptActor;
    static ULONGLONG nextAttempt;
    const ULONGLONG now = GetTickCount64();
    if (lastAttemptActor == actor && now < nextAttempt) return false;
    lastAttemptActor = actor;
    nextAttempt = now + 1000;
    const char* model = marine ? "objects/characters/human/generic/hands/arms_marines.chr" :
        "objects/characters/human/us/nanosuit_v2/nanosuit_v2_arms.cdf";
    const int slot = ((ArmLoadCharacter)methods[0x2C0 / 8])(actor, g_firstPersonArmsSlot, model, 0);
    if (slot != g_firstPersonArmsSlot || !slotInfo(actor, slot, info) || !info[6]) return false;
    g_firstPersonArmsActor = actor;
    g_firstPersonArmsCharacter = (void*)info[6];
    const unsigned int flags = getFlags(actor, slot);
    setFlags(actor, slot, flags & ~3u);
    g_firstPersonArmsMarine = marine;
    const char* note = marine ? "Loaded the stock Marine first-person arms in slot 24.\n" :
        "Loaded a separate Nanosuit first-person arm character in slot 24.\n";
    AppendTextFile("campaign_arms.txt", note, (DWORD)strlen(note));
    return true;
}

static void TraceCampaignTorso(void* skeleton, const ULONG_PTR* table, const float* slotWorld,
    const float* base, float drawYaw, ULONGLONG now)
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-body-twist-check") != NULL;
    if (!enabled) return;
    const ArmJointId id = (ArmJointId)table[3];
    const int pelvis = id(skeleton, "Bip01 Pelvis");
    const int spine = id(skeleton, "Bip01 Spine");
    const int torso = g_campaignArms.clavicleParent[0];
    const ArmGetJoint get = (ArmGetJoint)table[7], bind = (ArmGetJoint)table[11];
    if (pelvis < 0 || torso < 0) return;
    const ArmRotation root = get(skeleton, pelvis)->rotation * bind(skeleton, pelvis)->rotation.Inverse();
    const ArmRotation chest = get(skeleton, torso)->rotation * bind(skeleton, torso)->rotation.Inverse();
    const ArmRotation chestRelative = root.Inverse() * chest;
    const ArmVector chestForward = chestRelative.Rotate(ArmVector(0,1,0));
    const ArmVector modelForward = chest.Rotate(ArmVector(0,1,0));
    const ArmVector chestRight = chestRelative.Rotate(ArmVector(1,0,0));
    const ArmVector back = spine >= 0 ?
        (root.Inverse() * get(skeleton, spine)->rotation * bind(skeleton, spine)->rotation.Inverse()).Rotate(ArmVector(0,1,0)) :
        ArmVector(0,1,0);
    const ArmJoint& right = *get(skeleton, g_campaignArms.joints[0][0]);
    const ArmJoint& left = *get(skeleton, g_campaignArms.joints[1][0]);
    const ArmVector shoulderSpan = right.point - left.point;
    const ArmVector trackingForward = (ArmMatrixRotation(slotWorld).Inverse() * ArmMatrixRotation(base)).Rotate(ArmVector(0,1,0));
    const float degrees = 57.29578f;
    char line[330];
    const int count = sprintf(line, "Torso tick=%I64u ids=(%d,%d,%d,%d) chest=(%.1f,%.1f,%.1f) modelYaw=%.1f modelPitch=%.1f drawYaw=%.1f drawnChestYaw=%.1f spineYaw=%.1f bodyViewYaw=%.1f shoulders=(%.3f,%.3f,%.3f)\n",
        now, pelvis, spine, torso, g_campaignArms.clavicleParent[1],
        atan2(-chestForward.x,chestForward.y)*degrees,
        atan2(chestForward.z,sqrt(chestForward.x*chestForward.x+chestForward.y*chestForward.y))*degrees,
        atan2(chestRight.z,sqrt(chestRight.x*chestRight.x+chestRight.y*chestRight.y))*degrees,
        atan2(-modelForward.x,modelForward.y)*degrees,
        atan2(modelForward.z,sqrt(modelForward.x*modelForward.x+modelForward.y*modelForward.y))*degrees, drawYaw*degrees,
        (atan2(-modelForward.x,modelForward.y) + drawYaw)*degrees,
        atan2(-back.x,back.y)*degrees, atan2(-trackingForward.x,trackingForward.y)*degrees,
        shoulderSpan.x, shoulderSpan.y, shoulderSpan.z);
    AppendTextFile("campaign_arms.txt", line, count);
}

// This renderer passes a unit matrix and a separate scale for the character. The world-space
// skinned draw reads the matrix, so give it the same scale used by the arm targets.
typedef void (*ArmCharacterRender)(void*, const float* const*, const float*, void*);
static ArmCharacterRender g_armRenderOriginal;
static PVOID volatile* g_armRenderSlot;
static PVOID volatile g_armRenderCharacter;
static volatile LONG g_armDrawYawBits;
static volatile LONG g_armPoseThread;
static void RepairCampaignDrawPose(const float* matrix, const float* offset);
struct CampaignGrabDrawSample
{
    void* character;
    void* skeleton;
    DWORD targetId;
    int neck;
    ArmVector neckTarget, palmTarget;
    ULONGLONG tick;
};
static CampaignGrabDrawSample g_campaignGrabDraw;

static bool CampaignGrabAuditEnabled()
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-grab-hand-audit") != NULL;
    return enabled;
}

static void LogCampaignGrabWorld(const char* part, ULONGLONG now, const ArmVector& point,
    const ArmVector& goal, int accepted)
{
    const CampaignGrabDrawSample& grab = g_campaignGrabDraw;
    char line[260];
    const LONG64 eyeKey = g_renderPair.key;
    const int count = sprintf(line,
        "%I64u,%I64d,%I64u,%u,%s,%.5f,%.5f,%.5f,%.5f,%.5f,%.5f,%d\n",
        now, eyeKey, grab.tick, grab.targetId, part, point.x, point.y, point.z, goal.x, goal.y, goal.z, accepted);
    AppendTextFile("grab_pose_capture.csv", line, count);
}

static bool DrawCampaignGrabCharacter(void* character, const float* const* params, const float* offset, void* drawn)
{
    const CampaignGrabDrawSample& grab = g_campaignGrabDraw;
    const float* matrix = params ? *params : NULL;
    if (!grab.targetId || character != grab.character || !matrix ||
        GetCurrentThreadId() != (DWORD)InterlockedCompareExchange(&g_armPoseThread, 0, 0)) return false;
    const ULONGLONG now = GetTickCount64();
    if (!grab.tick || now - grab.tick > 100) return false;
    const unsigned char* instance = (const unsigned char*)character;
    const unsigned char* render = (const unsigned char*)g_armRenderOriginal;
    // The retail character draw adds Offset.t in world space unless its location is fixed.
    static const unsigned char addOffset[] = {0x80,0xBB,0xFC,0x05,0x00,0x00,0x00};
    if (memcmp(render + 0x8B, addOffset, sizeof(addOffset)) || (instance[0xF9C] & 1)) return false;
    const ULONG_PTR* table = *(const ULONG_PTR**)grab.skeleton;
    const ArmJoint* neck = ((ArmGetJoint)table[7])(grab.skeleton, grab.neck);
    if (!neck) return false;
    const ArmVector translation = offset && !instance[0x5FC]
        ? ArmVector(offset[4], offset[5], offset[6]) : ArmVector();
    const ArmVector point = ArmWorldPoint(matrix, neck->point) + translation;
    const ArmVector shift = grab.neckTarget - point;
    const bool inRange = shift.Dot(shift) <= 2.25f;
    if (CampaignGrabAuditEnabled())
    {
        LogCampaignGrabWorld("stock_neck", now, point, grab.neckTarget, inRange);
        LogCampaignGrabWorld("neck", now, inRange ? point + shift : point, grab.neckTarget, inRange);
    }
    if (!inRange) return false;
    // Draw the held actor at the same world anchor as the arm solve. The engine keeps its own throw state.
    float adjusted[12];
    memcpy(adjusted, matrix, sizeof(adjusted));
    adjusted[3] += shift.x;
    adjusted[7] += shift.y;
    adjusted[11] += shift.z;
    const float** renderMatrix = const_cast<const float**>(params);
    *renderMatrix = adjusted;
    g_armRenderOriginal(character, params, offset, drawn);
    *renderMatrix = matrix;
    return true;
}

static bool DrawManualReloadCharacter(void* character, const float* const* params, const float* offset, void* drawn);

static bool DrawHeldInventorySkin(void* character, const float* const* params, void* drawn);
static bool DrawRightCostumeArt(void* character, const float* const* params, void* drawn);

static void DrawScaledCampaignCharacter(void* character, const float* const* params, const float* offset, void* drawn)
{
    const float scale = offset ? offset[7] : 1.0f;
    if (DrawRightCostumeArt(character, params, drawn)) return;
    if (DrawCampaignGrabCharacter(character, params, offset, drawn)) return;
    if (DrawManualReloadCharacter(character, params, offset, drawn)) return;
    if (DrawHeldInventorySkin(character, params, drawn)) return;
    if (character != InterlockedCompareExchangePointer(&g_armRenderCharacter, NULL, NULL) ||
        !params || !*params)
    {
        g_armRenderOriginal(character, params, offset, drawn);
        return;
    }

    const float* original = *params;
    const float basisLength = ArmVector(original[0], original[4], original[8]).Length();
    const bool foldScale = offset && scale >= 0.72f && scale <= 1.16f && fabs(scale - 1.0f) >= 0.0001f &&
        fabs(basisLength - 1.0f) < 0.0001f;
    const LONG bits = InterlockedCompareExchange(&g_armDrawYawBits, 0, 0);
    float drawYaw;
    memcpy(&drawYaw, &bits, sizeof(drawYaw));
    if (!foldScale && fabs(drawYaw) < 0.0001f)
    {
        RepairCampaignDrawPose(original, offset);
        g_armRenderOriginal(character, params, offset, drawn);
        return;
    }
    float matrix[12], unitOffset[8];
    RotateCampaignBodyMatrix(original, drawYaw, matrix);
    static const bool trace = strstr(GetCommandLineA(), "-vr-body-twist-check") != NULL;
    static volatile LONG tracedYaw;
    if (trace && fabs(drawYaw) >= 0.0001f && InterlockedCompareExchange(&tracedYaw, 1, 0) == 0)
    {
        const char line[] = "Avatar draw used the corrected body basis.\n";
        AppendTextFile("campaign_arms.txt", line, sizeof(line) - 1);
    }
    if (foldScale)
    {
        memcpy(unitOffset, offset, sizeof(unitOffset));
        for (int i = 0; i < 12; ++i)
            if (i % 4 != 3) matrix[i] *= scale;
        unitOffset[7] = 1.0f;
    }

    // The renderer consumes the matrix during this draw. Keep the supplied params intact for other passes.
    const float** renderMatrix = const_cast<const float**>(params);
    *renderMatrix = matrix;
    RepairCampaignDrawPose(matrix, foldScale ? unitOffset : offset);
    g_armRenderOriginal(character, params, foldScale ? unitOffset : offset, drawn);
    *renderMatrix = original;
}

static bool BindCampaignCharacterDraw(void* character, const ULONG_PTR* table, ULONG_PTR animation)
{
    if (!g_armRenderSlot)
    {
        if (table[24] != animation + 0x1000) return false;
        PVOID volatile* slot = (PVOID volatile*)table + 24;
        g_armRenderOriginal = (ArmCharacterRender)table[24];
        if (!SetCameraProbeSlot(slot, (PVOID)g_armRenderOriginal, (PVOID)DrawScaledCampaignCharacter))
            return false;
        g_armRenderSlot = slot;
    }
    InterlockedExchangePointer(&g_armRenderCharacter, character);
    return true;
}

static void StopCampaignCharacterDraw()
{
    InterlockedExchangePointer(&g_armRenderCharacter, NULL);
    if (g_armRenderSlot)
        SetCameraProbeSlot(g_armRenderSlot, (PVOID)DrawScaledCampaignCharacter, (PVOID)g_armRenderOriginal);
    g_armRenderSlot = NULL;
}

struct ArmFinger
{
    short id;
    ArmJoint open, stockGrip;
    ArmVector curlAxis;
    ArmVector restOffset;
    ArmRotation rest, relaxedRest, fist, point;
    ArmRotation magazineThumb, grenadeThumb, pinch;
};
#include "CampaignFingerContact.h"

static bool NovaReloadModelAvailable()
{
    return g_campaignNovaGripBounds.Valid();
}

static void CenterNovaMagazine(float* world)
{
    const ArmVector center = (g_campaignNovaGripBounds.low + g_campaignNovaGripBounds.high) * 0.5f;
    for (int row = 0; row < 12; row += 4)
        world[row + 3] -= world[row] * center.x + world[row + 1] * center.y + world[row + 2] * center.z;
}

static bool CampaignHeldGripContact(const float* base, const ArmVector& palm, bool magazine, bool grenade,
    CampaignGripContact& contact);

static void CampaignHeldMagazineMatrix(const float* base, const ArmVector& solvedPalm, float (&world)[12], bool nova)
{
    const ArmVector trackedPalm = ArmWorldPoint(base,
        ArmVector(g_riflePose.hands[11], g_riflePose.hands[12], g_riflePose.hands[13]));
    const ArmVector correction = solvedPalm - trackedPalm;
    memcpy(world, base, sizeof(world));
    ApplyRendererEye(world, g_riflePose.inventoryPropTransforms[2]);
    if (nova) CenterNovaMagazine(world);
    world[3] += correction.x;
    world[7] += correction.y;
    world[11] += correction.z;
}
static void* g_fingerEntity;
static void* g_fingerSkeleton;
static ArmFinger g_fingers[2][5][3];
static struct CampaignPalmBone
{
    short id;
    ArmJoint free, original;
    bool overridden;
} g_palmBones[2][5];
static ArmVector g_ringPadTuck[2];
static const ArmVector g_leftThumbAxis[] = {
    ArmVector(0.0f, -0.08504f, 0.99638f),
    ArmVector(0.0f, -0.94664f, -0.32229f),
    ArmVector(0.0f, -0.04820f, -0.99884f)
};

static ArmRotation BlendFingerRotation(const ArmRotation& from, const ArmRotation& to, float amount);

static void FitHeldDigit(ArmFinger* digit, ArmRotation parent, const ArmVector& forward,
    const ArmVector& across, const ArmVector& palm, const ArmVector (&directions)[3],
    ArmRotation ArmFinger::* pose)
{
    for (int segment = 0; segment < 3; ++segment)
    {
        ArmFinger& joint = digit[segment];
        const ArmVector bone = segment < 2 ? digit[segment + 1].open.point : ArmVector(1,0,0);
        const ArmVector& direction = directions[segment];
        const ArmVector target = forward * direction.x + across * direction.y + palm * direction.z;
        const ArmRotation rest = parent * joint.rest;
        const ArmRotation fitted = NormalizeArmRotation(ArmDirectionChange(rest.Rotate(bone), target) * rest);
        joint.*pose = NormalizeArmRotation(parent.Inverse() * fitted);
        parent = fitted;
    }
}

#include "CampaignFreeHand.h"

static void CacheCampaignFingers(void* entity, void* skeleton)
{
    if (g_fingerEntity == entity && g_fingerSkeleton == skeleton) return;
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    const ArmGetJoint bind = (ArmGetJoint)table[11];
    const ArmParentId parentId = (ArmParentId)table[4];
    for (int side = 0; side < 2; ++side)
    {
        for (int finger = 0; finger < 5; ++finger)
        {
            g_palmBones[side][finger].id = -1;
            g_palmBones[side][finger].overridden = false;
        }
        g_ringPadTuck[side] = ArmVector();
    }
    for (int side = 0; side < 2; ++side)
        for (int finger = 0; finger < 5; ++finger)
            for (int segment = 0; segment < 3; ++segment)
            {
                char name[48];
                if (segment == 0) sprintf(name, "Bip01 %c Finger%d", side == 0 ? 'R' : 'L', finger);
                else sprintf(name, "Bip01 %c Finger%d%d", side == 0 ? 'R' : 'L', finger, segment);
                ArmFinger& joint = g_fingers[side][finger][segment];
                joint.id = ((ArmJointId)table[3])(skeleton, name);
                joint.curlAxis = ArmVector(0,0,1);
                joint.restOffset = ArmVector();
                if (joint.id < 0) continue;
                joint.stockGrip = *((ArmGetJoint)table[9])(skeleton, joint.id);
                joint.open = *((ArmGetJoint)table[10])(skeleton, joint.id);
                joint.relaxedRest = joint.rest = joint.fist = joint.point = joint.open.rotation;
                joint.magazineThumb = joint.grenadeThumb = joint.pinch = joint.open.rotation;
                const float norm = joint.open.rotation.axis.Dot(joint.open.rotation.axis) +
                    joint.open.rotation.w*joint.open.rotation.w;
                if (!(norm > 0.98f && norm < 1.02f)) joint.id = -1;
            }
    // Segment directions in Valve's closed hand, measured in its open palm frame.
    // Fit the closed shape directly because the Crysis bind fingers already have curl.
    static const float closedDirection[5][3][3] = {
        {{0.60458f, 0.48378f, 0.63281f}, {0.87106f, -0.32732f, 0.36623f}, {0.08078f, -0.97206f, -0.22037f}},
        {{-0.16871f, -0.06520f, 0.98351f}, {-0.83084f, -0.18856f, -0.52360f}, {0.37868f, 0.23095f, -0.89625f}},
        {{-0.11441f, -0.04311f, 0.99250f}, {-0.95493f, 0.02805f, -0.29551f}, {0.42099f, -0.00796f, -0.90703f}},
        {{-0.105f, 0.015f, 0.994f}, {-0.961f, 0.060f, -0.270f}, {0.415f, 0.010f, -0.910f}},
        {{-0.12215f, 0.04418f, 0.99153f}, {-0.95183f, 0.27050f, -0.14442f}, {0.23325f, -0.00883f, -0.97238f}}
    };
    for (int side = 0; side < 2; ++side)
    {
        ArmFinger (*digits)[3] = g_fingers[side];
        if (digits[1][0].id < 0 || digits[2][0].id < 0 || digits[4][0].id < 0) continue;
        const float mirror = side == 0 ? -1.0f : 1.0f;
        const ArmVector hand = bind(skeleton, digits[2][0].id)->point - g_campaignArms.bindPose[side][2].point;
        const ArmVector width = bind(skeleton, digits[1][0].id)->point - bind(skeleton, digits[4][0].id)->point;
        const ArmVector palmNormal = hand.Cross(width);
        if (palmNormal.Length() <= 0.000001f) continue;
        const ArmVector across = width * (1.0f / width.Length());
        const ArmVector palm = palmNormal * (mirror / palmNormal.Length());
        const ArmVector forward = across.Cross(palm) * mirror;
        const ArmRotation wristInverse = g_campaignArms.bindPose[side][2].rotation.Inverse();
        g_ringPadTuck[side] = wristInverse.Rotate(palm * 0.004f - forward * 0.007f);
        // A relaxed open palm with a little more flex on the ulnar side.
        static const float restBend[5][3] = {
            {0.25f, 0.20f, 0.12f}, {0.05f, 0.10f, 0.16f}, {0.10f, 0.22f, 0.34f},
            {0.15f, 0.29f, 0.43f}, {0.17f, 0.32f, 0.48f}
        };
        // Unloaded fingers form a cascade toward the little finger. These are
        // absolute palmward slopes (proximal, middle, distal), not joint angles.
        // Keep the original rest as the reference for every fitted contact pose.
        static const float relaxedSlope[4][3] = {
            {0.13f, 0.295f, 0.42f}, {0.17f, 0.395f, 0.58f},
            {0.20f, 0.485f, 0.70f}, {0.24f, 0.585f, 0.83f}
        };
        static const float restSpread[5][3] = {
            {0.57f, 0.35f, 0.12f}, {0.09f, 0.06f, -0.02f}, {0.01f, 0.01f, 0.00f},
            {0.075f, 0.05f, 0.025f}, {0.25f, 0.16f, 0.10f}
        };
        // Fan the resting fingers around the middle of the palm. These
        // adjustments belong to the relaxed pose and fade with each finger's curl.
        static const float restFan[] = {0.0f, 0.085f, 0.025f, -0.030f, -0.095f};
        static const float restFlex[] = {0.060f, 0.085f, 0.110f};
        for (int finger = 0; finger < 5; ++finger)
        {
            ArmFinger* digit = digits[finger];
            if (digit[0].id < 0 || digit[1].id < 0 || digit[2].id < 0) continue;
            ArmRotation parent = bind(skeleton, digit[0].id)->rotation * digit[0].open.rotation.Inverse();
            ArmRotation pointingParent = parent;
            ArmRotation restingParent = parent, relaxedParent = parent;
            const ArmRotation rootParent = parent;
            if (finger != 0)
            {
                const short metacarpal = parentId(skeleton, digit[0].id);
                const int wrist = g_campaignArms.joints[side][2];
                if (metacarpal >= 0 && parentId(skeleton, metacarpal) == wrist)
                {
                    // Wrist-local fits from the settled tracked hand. The stock animation
                    // moves these four bones even when the finger curls are overridden.
                    static const ArmRotation freeFit[] = {
                        ArmRotation(ArmVector(-0.18253f,-0.02661f,-0.04887f),0.98162f),
                        ArmRotation(ArmVector(-0.09110f,0.00227f,-0.07364f),0.99311f),
                        ArmRotation(ArmVector(0.01127f,-0.03236f,-0.19429f),0.98034f),
                        ArmRotation(ArmVector(0.02193f,-0.04455f,-0.17334f),0.98361f)
                    };
                    CampaignPalmBone& bone = g_palmBones[side][finger];
                    bone.id = metacarpal;
                    bone.free = bind(skeleton, wrist)->Inverse() * *bind(skeleton, metacarpal);
                    const ArmRotation fit = FreePalmFit(side, freeFit[finger-1], g_campaignArms.gripToWrist);
                    bone.free.rotation = NormalizeArmRotation(fit * bone.free.rotation);
                    if (finger == 2)
                        pointingParent = g_campaignArms.bindPose[side][2].rotation * bone.free.rotation;
                }
            }
            if (finger == 4)
                digit[0].restOffset = parent.Inverse().Rotate(across * 0.0015f + palm * 0.0075f);

            for (int segment = 0; segment < 3; ++segment)
            {
                ArmFinger& joint = digit[segment];
                const ArmRotation bindRotation = bind(skeleton, joint.id)->rotation;
                const ArmVector direction = bind(skeleton, digit[min(segment + 1, 2)].id)->point -
                    bind(skeleton, digit[min(segment, 1)].id)->point;
                const ArmVector flex = direction.Cross(palmNormal * mirror);
                if (flex.Length() > 0.000001f)
                    joint.curlAxis = bindRotation.Inverse().Rotate(flex * (1.0f / flex.Length()));

                // The terminal phalanx extends along its local +X on this rig.
                const ArmVector bone = segment < 2 ? digit[segment + 1].open.point : ArmVector(1,0,0);
                const float* target = closedDirection[finger][segment];
                const ArmVector aim = forward * target[0] + across * target[1] + palm * target[2];
                const ArmRotation inherited = parent * joint.open.rotation;
                const ArmRotation fitted = ArmDirectionChange(inherited.Rotate(bone), aim) * inherited;
                joint.fist = NormalizeArmRotation(parent.Inverse() * fitted);
                parent = fitted;
                const bool relaxedFinger = finger != 0;
                const float restingSpread = restSpread[finger][segment] + (relaxedFinger ? restFan[finger] : 0.0f);
                const float restingBend = restBend[finger][segment] + (relaxedFinger ? restFlex[segment] : 0.0f);
                const ArmVector relaxed = forward + across*restingSpread + palm*restingBend;
                const ArmRotation open = restingParent * joint.open.rotation;
                const ArmRotation resting = ArmDirectionChange(open.Rotate(bone), relaxed) * open;
                const ArmRotation rest = NormalizeArmRotation(restingParent.Inverse() * resting);
                // Fit the thumb gently to preserve its opposition and the glove's skin weights.
                joint.rest = finger == 0 ? BlendFingerRotation(joint.open.rotation, rest, 0.48f) : rest;
                restingParent = restingParent * joint.rest;
                joint.relaxedRest = joint.rest;
                if (relaxedFinger)
                {
                    const ArmVector direction = forward + across * restingSpread + palm * relaxedSlope[finger - 1][segment];
                    const ArmRotation inheritedRest = relaxedParent * joint.open.rotation;
                    const ArmRotation natural = ArmDirectionChange(inheritedRest.Rotate(bone), direction) * inheritedRest;
                    joint.relaxedRest = NormalizeArmRotation(relaxedParent.Inverse() * natural);
                    relaxedParent = relaxedParent * joint.relaxedRest;
                }
                if (side == 1 && (finger == 1 || finger == 2))
                {
                    const ArmRotation straight = pointingParent * joint.open.rotation;
                    // Keep the salute extended with a little more flex toward the fingertip.
                    static const float saluteBend[] = {0.025f, 0.180f, 0.340f};
                    const ArmVector aim = finger == 2 ? forward + palm * saluteBend[segment] : forward;
                    const ArmRotation pointed = ArmDirectionChange(straight.Rotate(bone), aim) * straight;
                    joint.point = NormalizeArmRotation(pointingParent.Inverse() * pointed);
                    pointingParent = pointed;
                }
            }
            if (side == 1 && finger <= 1)
            {
                // Oppose the pads in the free palm's frame, without driving controller input.
                static const ArmVector pinch[2][3] = {
                    {ArmVector(0.66f,0.56f,0.50f), ArmVector(0.83f,-0.15f,0.54f), ArmVector(0.92f,-0.38f,0.05f)},
                    {ArmVector(0.75f,0.02f,0.66f), ArmVector(-0.15f,0.08f,0.98f), ArmVector(-0.85f,0.07f,0.52f)}
                };
                const ArmRotation base = finger == 1 && g_palmBones[1][1].id >= 0 ?
                    g_campaignArms.bindPose[1][2].rotation * g_palmBones[1][1].free.rotation : rootParent;
                FitHeldDigit(digit, base, forward, across, palm, pinch[finger], &ArmFinger::pinch);
            }
            if (finger == 0)
            {
                // Rotate the relaxed thumb at its root so the distal joints follow naturally.
                const ArmVector opposition = rootParent.Inverse().Rotate(forward.Cross(across));
                digit[0].rest = NormalizeArmRotation(ArmAxisRotation(opposition, 0.523599f) * digit[0].rest);
                // Use a relaxed C-shape for the free glove. The base opens away
                // from the index and toward the palm, then the tip turns back
                // slightly. The palm basis already mirrors across the two wrists.
                static const ArmVector freeThumb[] = {
                    ArmVector(0.47f, 0.65f, 0.61f),
                    ArmVector(0.71f, 0.36f, 0.60f),
                    ArmVector(0.90f, 0.05f, 0.42f)
                };
                FitHeldDigit(digit, rootParent, forward, across, palm, freeThumb, &ArmFinger::relaxedRest);

                if (side == 1)
                {
                    // Move toward the narrow edge, across it, then curl back onto the outside face.
                    static const ArmVector magazineWrap[] = {
                        ArmVector(0.62f,0.88f,0.16f), ArmVector(0.45f,0.30f,0.82f), ArmVector(0.35f,-0.86f,0.10f)
                    };
                    // Cup the round model with a wider base and a gradual inward curve.
                    static const ArmVector grenadeWrap[] = {
                        ArmVector(0.52f,0.87f,0.39f), ArmVector(0.48f,0.06f,0.87f), ArmVector(0.46f,-0.78f,0.24f)
                    };
                    FitHeldDigit(digit, rootParent, forward, across, palm, magazineWrap, &ArmFinger::magazineThumb);
                    FitHeldDigit(digit, rootParent, forward, across, palm, grenadeWrap, &ArmFinger::grenadeThumb);
                }
            }
        }
    }
    g_fingerEntity = entity;
    g_fingerSkeleton = skeleton;
}

struct CampaignFingerPose
{
    float rightSqueeze, leftSqueeze;
    bool armed, grenade, marine, menuPointing, holdingObject, salute, magazine, pinch;
    WeaponSupportStyle support;
    WeaponFingerCurl supportCurl;
    DWORD inputs[2];
};

typedef ArmJoint CampaignFingerJoints[5][3];

static bool UsesFreePalm(int side, const CampaignFingerPose& hand)
{
    if (side == 0) return !hand.armed;
    return !hand.grenade && !hand.holdingObject && hand.support == WeaponSupportNone;
}

static float GloveSqueeze(float raw, float rest)
{
    // Same dead zone and travel as the free fingers in SolveCampaignFingers.
    const float squeeze = max(0.025f, min(0.95f, raw));
    return 0.95f * rest + squeeze * (1.0f - rest);
}

// Both resting gloves share the same curl. Leave special gestures alone.
// Blend the visual bias away with the fitted surface, not the button edge.
// The controller signal and the independent thumb/index inputs stay raw.
static CampaignFingerPose AnimatedGlovePose(int side, const CampaignFingerPose& input,
                                            float contact)
{
    if (!UsesFreePalm(side, input) || input.marine || contact >= 1.0f ||
        (side == 1 && (input.pinch || input.salute || input.magazine || input.menuPointing)))
        return input;
    CampaignFingerPose visual = input;
    float& squeeze = side == 0 ? visual.rightSqueeze : visual.leftSqueeze;
    const float biased = GloveSqueeze(squeeze, 0.30f);
    squeeze = biased + max(0.0f, contact) * (squeeze - biased);
    return visual;
}

static ArmRotation BlendFingerRotation(const ArmRotation& from, const ArmRotation& to, float amount)
{
    const float sign = from.axis.Dot(to.axis) + from.w*to.w < 0 ? -1.0f : 1.0f;
    return NormalizeArmRotation(ArmRotation(from.axis*(1-amount) + to.axis*(amount*sign),
        from.w*(1-amount) + to.w*(amount*sign)));
}

static void SolveCampaignFingers(int side, const CampaignFingerPose& hand, CampaignFingerJoints& solved)
{
    const float curl[] = {1.12f, 1.24f, 0.58f};
    const bool foregrip = side == 1 && hand.support == WeaponSupportForegrip;
    const bool pistolBrace = side == 1 && hand.support == WeaponSupportPistol;
    const bool supported = foregrip || pistolBrace;
    const bool stockGrip = side == 0 && hand.armed;
    const bool grenadeGrip = side == 1 && hand.grenade;
    const bool magazineGrip = side == 1 && hand.magazine;
    const float squeeze = side == 0 ? hand.rightSqueeze : supported ? 1.0f : hand.leftSqueeze;
    const bool freeHand = UsesFreePalm(side, hand);
    const float freeCurl = max(0.0f, min(1.0f, (squeeze - 0.025f) / 0.925f));
    const float fistTravel = !stockGrip && !supported && !grenadeGrip ? max(0.0f, min(1.0f, (squeeze - 0.60f) / 0.32f)) : 0.0f;
    const float fistBlend = fistTravel * fistTravel * (3.0f - 2.0f * fistTravel);
    const DWORD input = hand.inputs[side];
    const bool indexTracked = (input & 0x100) != 0;
    const bool thumbTracked = (input & 0x20000) != 0;
    const float index = (input & 0xFF) / 255.0f;
    const float thumb = ((input >> 9) & 0xFF) / 255.0f;
    const WeaponFingerCurl foregripCurl = hand.supportCurl ? hand.supportCurl : g_rifleHandguardCurl;
    // The pistol support hand cups the firing hand. Use a grip pose rather
    // than the animation that happened to be playing when this rig bound.
    static const float pistolCurl[4][3] = {
        {0.50f, 0.73f, 0.34f},
        {0.57f, 0.81f, 0.38f},
        {0.64f, 0.87f, 0.42f},
        {0.71f, 0.91f, 0.45f}
    };
    const float leftThumbCurl[] = {0.70f, 0.09f, 0.40f};
    const float foregripThumbCurl[] = {0.36f, 0.07f, 0.25f};
    const float weaponTriggerCurl[] = {0.10f, 0.18f, 0.08f};
    static const float magazineCurl[4][3] = {
        {0.73f, 0.88f, 0.46f},
        {0.87f, 1.00f, 0.52f},
        {0.93f, 1.07f, 0.57f},
        {0.99f, 1.13f, 0.62f}
    };
    // The round grenade needs a wider grip across the palm than the magazine.
    static const float grenadeCurl[4][3] = {
        {0.42f, 0.62f, 0.32f},
        {0.53f, 0.70f, 0.36f},
        {0.62f, 0.79f, 0.40f},
        {0.69f, 0.84f, 0.44f}
    };
    const float (*heldCurl)[3] = magazineGrip ? magazineCurl : grenadeGrip ? grenadeCurl : NULL;
    for (int finger = 0; finger < 5; ++finger)
        for (int segment = 0; segment < 3; ++segment)
        {
            const ArmFinger& joint = g_fingers[side][finger][segment];
            if (joint.id < 0) continue;
            ArmJoint pose = joint.open;
            // Keep the original contact translations on an attached right hand only.
            if (stockGrip) pose.point = joint.stockGrip.point;
            if (heldCurl)
            {
                if (finger == 0)
                    pose.rotation = magazineGrip ? joint.magazineThumb : joint.grenadeThumb;
                else
                    pose.rotation = NormalizeArmRotation(joint.open.rotation *
                        ArmAxisRotation(joint.curlAxis, heldCurl[finger - 1][segment]));
                solved[finger][segment] = pose;
                continue;
            }
            if (freeHand)
            {
                if (side == 1 && hand.pinch)
                {
                    pose.rotation = finger < 2 ? joint.pinch : joint.fist;
                    solved[finger][segment] = pose;
                    continue;
                }
                if (side == 1 && hand.salute)
                {
                    pose.rotation = finger == 2 ? joint.point : joint.fist;
                    solved[finger][segment] = pose;
                    continue;
                }
                const bool menuIndex = side == 1 && finger == 1 && hand.menuPointing;
                const float curlAmount = FreeDigitCurl(finger, freeCurl, input);
                pose.point = pose.point + joint.restOffset * (1 - curlAmount);
                pose.rotation = BlendFingerRotation(menuIndex ? joint.point : joint.relaxedRest,
                    joint.fist, curlAmount);
                solved[finger][segment] = pose;
                continue;
            }
            if (side == 1 && finger == 0)
            {
                const float bend = supported ? foregripThumbCurl[segment] : leftThumbCurl[segment];
                const float amount = !supported && thumbTracked ? thumb : squeeze;
                pose.rotation = pose.rotation * ArmAxisRotation(g_leftThumbAxis[segment], bend * amount);
            }
            else if (stockGrip || finger == 0)
            {
                const float amount = finger == 0 && !stockGrip && thumbTracked ? thumb : squeeze;
                pose.rotation = BlendFingerRotation(joint.open.rotation, joint.stockGrip.rotation, amount);
                if (stockGrip && finger == 1 && indexTracked)
                    pose.rotation = pose.rotation * ArmAxisRotation(joint.curlAxis, weaponTriggerCurl[segment] * (index - 1.0f));
            }
            else
            {
                const float bend = foregrip ? foregripCurl[finger - 1][segment] :
                    pistolBrace ? pistolCurl[finger - 1][segment] : curl[segment];
                const ArmVector axis = side == 0 && !indexTracked && !thumbTracked ? ArmVector(0,0,1) : joint.curlAxis;
                const float amount = finger == 1 && !supported && indexTracked ? index : squeeze;
                pose.rotation = pose.rotation * ArmAxisRotation(axis, bend * amount);
            }
            // Blend only the avatar. Keep the existing live primary index
            // and all special poses, which already have their own animation.
            if ((supported || stockGrip) && !(stockGrip && finger == 1))
            {
                const float weight = ContactDigitWeight(finger, side == 0 ? hand.rightSqueeze : hand.leftSqueeze, input);
                if (weight < 1.0f)
                    pose.rotation = BlendFingerRotation(joint.open.rotation, pose.rotation, weight);
            }
            if (fistBlend > 0.0f)
                pose.rotation = BlendFingerRotation(pose.rotation, joint.fist, fistBlend);
            solved[finger][segment] = pose;
        }
}

static void FitFreePalm(int side, const CampaignFingerPose& hand, CampaignFingerJoints& fingers)
{
    const CampaignPalmBone* bones = g_palmBones[side];
    if (!UsesFreePalm(side, hand) || bones[2].id < 0 || bones[3].id < 0 || bones[4].id < 0)
        return;

    const ArmJoint& middleBase = bones[2].free;
    const ArmJoint& ringBase = bones[3].free;
    const ArmJoint& littleBase = bones[4].free;
    ArmJoint middleRoot = fingers[2][0];
    if (side == 1 && hand.salute) middleRoot.rotation = g_fingers[1][2][0].fist;
    const ArmJoint middle = middleBase * middleRoot, little = littleBase * fingers[4][0];
    ArmJoint ring = ringBase * fingers[3][0];
    // Keep the ring knuckle and proximal segment in the row formed by its neighbors
    // as they curl. Their spacing on the rig is slightly closer to the little finger.
    const ArmVector center = middle.point * 0.45f + little.point * 0.55f;
    const ArmVector delta = center - ring.point;
    const float shift = delta.Length();
    ring.point = ring.point + delta * (shift > 0.025f ? 0.025f / shift : 1.0f);
    const ArmVector next = (middle * fingers[2][1]).point * 0.45f + (little * fingers[4][1]).point * 0.55f;
    const ArmVector bone = fingers[3][1].point;
    const ArmVector direction = next - ring.point;
    if (bone.Length() > 0.001f && direction.Length() > 0.001f)
        ring.rotation = NormalizeArmRotation(ArmDirectionChange(ring.rotation.Rotate(bone), direction) * ring.rotation);
    const float closureInput = side == 0 ? hand.rightSqueeze : hand.pinch ? 1.0f : hand.leftSqueeze;
    if (closureInput > 0.40f)
    {
        // Seat the raised glove plate as the free hand closes. Rebase the next
        // joint so this small adjustment does not change the finger silhouette past it.
        const ArmJoint nextJoint = ring * fingers[3][1];
        const float closure = min(1.0f, (closureInput - 0.40f) / 0.50f);
        const float ease = closure * closure * (3.0f - 2.0f * closure);
        ring.point = ring.point + g_ringPadTuck[side] * ease;
        fingers[3][1] = ring.Inverse() * nextJoint;
    }
    fingers[3][0] = ringBase.Inverse() * ring;
}

static float MeasureGripCurl(const CampaignGripContact& contact, ArmJoint parent,
    const ArmFinger (&digit)[3], const ArmJoint (&pose)[3], const ArmRotation& spread,
    const float (&closure)[3], float scale, float radius, float* pad = NULL)
{
    float clearance = 1.0f;
    if(pad) *pad = 1.0f;
    for (int segment = 0; segment < 3; ++segment)
    {
        ArmRotation rotation = BlendFingerRotation(digit[segment].rest, digit[segment].fist, closure[segment]);
        if (segment == 0) rotation = spread * rotation;
        parent = parent * ArmJoint(rotation, pose[segment].point * scale);
        const ArmVector bone = segment < 2 ? pose[segment + 1].point :
            ArmVector(min(0.022f, max(0.012f, pose[2].point.Length() * 0.8f)), 0, 0);
        const ArmVector span = parent.rotation.Rotate(bone * scale);
        for (int sample = 1; sample <= 3; ++sample)
        {
            const float gap=contact.Distance(parent.point + span * (sample / 3.0f)) - radius;
            clearance = min(clearance,gap);
            if(pad && segment==2 && sample>=2) *pad=min(*pad,gap);
        }
    }
    return clearance;
}

struct CampaignGripCurl
{
    ArmRotation spread;
    float joints[3];
    float clearance;

    float Amount() const { return (joints[0] + joints[1] + joints[2]) / 3.0f; }
};

static CampaignGripCurl FitGripCurl(const CampaignGripContact& contact, const ArmJoint& parent,
    const ArmFinger (&digit)[3], const ArmJoint (&pose)[3], const ArmRotation& spread, float scale, float radius)
{
    float best = 0, bestClearance = -1.0f, lastClear = -1.0f;
    const int steps = 8;
    for (int step = 0; step <= steps; ++step)
    {
        const float amount = step / (float)steps;
        const float sample[] = {amount, amount, amount};
        const float gap = MeasureGripCurl(contact, parent, digit, pose, spread, sample, scale, radius);
        if (gap > bestClearance)
        {
            best = amount;
            bestClearance = gap;
        }
        if (gap >= 0) lastClear = amount;
        else if (lastClear >= 0)
        {
            float blocked = amount;
            for (int refine = 0; refine < 4; ++refine)
            {
                const float mid = (lastClear + blocked) * 0.5f;
                const float sample[] = {mid, mid, mid};
                if (MeasureGripCurl(contact, parent, digit, pose, spread, sample, scale, radius) >= 0) lastClear = mid;
                else blocked = mid;
            }
            break;
        }
    }
    // A blocked base joint can still leave room for the tip to close.
    const float amount = lastClear >= 0 ? lastClear : best;
    CampaignGripCurl fit = {spread, {amount, amount, amount}, 0};
    const float clearance = min(0.0f, MeasureGripCurl(contact, parent, digit, pose, spread, fit.joints, scale, radius));
    for (int segment = 2; segment >= 0 && amount < 0.999f; --segment)
    {
        float previous = amount;
        for (int step = 1; step <= steps; ++step)
        {
            fit.joints[segment] = amount + (1.0f - amount) * step / steps;
            if (MeasureGripCurl(contact, parent, digit, pose, spread, fit.joints, scale, radius) < clearance)
            {
                fit.joints[segment] = previous;
                break;
            }
            previous = fit.joints[segment];
        }
    }
    fit.clearance = MeasureGripCurl(contact, parent, digit, pose, spread, fit.joints, scale, radius);
    return fit;
}

// Per-segment refinement for the visible glove. A knuckle touching the
// outside hull cannot certify fingertip contact. Relax that joint as needed
// and curl the outer two towards the local profile, checking the whole chain.
static float RefineGlovePads(const CampaignGripContact& contact, const ArmJoint& parent,
    const ArmFinger (&digit)[3], const ArmJoint (&pose)[3], CampaignGripCurl& fit, float scale, float radius)
{
    float pad;
    fit.clearance=MeasureGripCurl(contact,parent,digit,pose,fit.spread,fit.joints,scale,radius,&pad);
    const float floor=min(-.00035f,fit.clearance);
    float score=(float)fabs(pad)+max(0.f,-fit.clearance)*6.f;
    const float options[][3]={{-.16f,.21f,.13f},{-.10f,.08f,.27f},{.14f,-.10f,0},
        {0,.16f,0},{0,0,.21f},{.12f,0,0},{0,-.12f,0},{0,0,-.13f},{-.12f,0,0}};
    for(int pass=0; pass<3 && score>.0004f; ++pass)
    {
        const float step=pass==0?1.f:pass==1?.45f:.18f;
        for(int i=0; i<ARRAYSIZE(options); ++i)
        {
            float candidate[3];
            for(int j=0; j<3; ++j)
                candidate[j]=min(1.f,max(0.f,fit.joints[j]+step*options[i][j]));
            float trialPad;
            const float gap=MeasureGripCurl(contact,parent,digit,pose,fit.spread,candidate,scale,radius,&trialPad);
            const float cost=(float)fabs(trialPad)+max(0.f,-gap)*6.f;
            if(gap<floor || cost+.00001f>=score) continue;
            score=cost;
            pad=trialPad;
            fit.clearance=gap;
            memcpy(fit.joints,candidate,sizeof(candidate));
        }
    }
    return pad;
}

static void LimitCampaignHeldFingers(void* skeleton, const ULONG_PTR* table, const CampaignFingerPose& hand,
    const CampaignGripContact& contact, const ArmJoint& wristWorld, float scale, CampaignFingerJoints& fingers,
    ULONGLONG now)
{
    const ArmParentId parentId = (ArmParentId)table[4];
    const ArmGetJoint bind = (ArmGetJoint)table[11];
    const ArmJoint bindToWrist = g_campaignArms.bindPose[1][2].Inverse();
    const ArmJoint wristInContact = contact.modelFromWorld * wristWorld;
    int fitted = 0, limited = 0;
    float thumbClosure = -1.0f, thumbGap = 0.0f;
    float pads[5]={}, worst=1.f;
    for (int finger = 0; finger < 5; ++finger)
    {
        const ArmFinger (&digit)[3] = g_fingers[1][finger];
        if (digit[0].id < 0 || digit[1].id < 0 || digit[2].id < 0 ||
            parentId(skeleton, digit[1].id) != digit[0].id || parentId(skeleton, digit[2].id) != digit[1].id) continue;
        const short jointParent = parentId(skeleton, digit[0].id);
        if (jointParent < 0) continue;
        const CampaignPalmBone& palm = g_palmBones[1][finger];
        const ArmJoint relativeParent = finger > 0 && UsesFreePalm(1, hand) && palm.id == jointParent ?
            palm.free : bindToWrist * *bind(skeleton, jointParent);
        const ArmJoint parent = wristInContact * ArmJoint(relativeParent.rotation, relativeParent.point * scale);
        const float radius = (finger == 0 ? 0.008f : 0.006f) * scale;
        ArmJoint (&pose)[3] = fingers[finger];
        CampaignGripCurl fit = FitGripCurl(contact, parent, digit, pose, ArmRotation(), scale, radius);
        if (finger == 0 && (fit.Amount() < 0.65f || fit.clearance < 0))
        {
            // Let the thumb open around the object at its base before curling the tip.
            const ArmVector center = (contact.bounds.low + contact.bounds.high) * 0.5f;
            const ArmVector outward = pose[0].point * scale - parent.rotation.Inverse().Rotate(center - parent.point);
            const ArmVector along = digit[0].rest.Rotate(pose[1].point);
            const ArmVector axis = along.Cross(outward);
            const float length = axis.Length();
            for (int step = 1; length > 0.00001f && step <= 4; ++step)
            {
                const ArmRotation spread = ArmAxisRotation(axis * (1.0f / length), step * 0.1745329f);
                const CampaignGripCurl candidate = FitGripCurl(contact, parent, digit, pose, spread, scale, radius);
                const bool clearsWithMoreCurl = candidate.clearance >= 0 && candidate.clearance < 0.012f &&
                    candidate.Amount() > fit.Amount() + 0.025f;
                const bool reducesClipping = fit.clearance < 0 && candidate.clearance > fit.clearance + 0.001f;
                if (clearsWithMoreCurl || reducesClipping)
                    fit = candidate;
            }
        }
        if (hand.magazine && !(g_scarabReloadAmmo & g_manualReloadNova))
        {
            pads[finger]=RefineGlovePads(contact,parent,digit,pose,fit,scale,radius)*1000.f;
            worst=min(worst,fit.clearance);
        }
        if (finger == 0)
        {
            thumbClosure = fit.Amount();
            thumbGap = fit.clearance;
        }
        for (int segment = 0; segment < 3; ++segment)
        {
            const ArmRotation rotation = BlendFingerRotation(digit[segment].rest, digit[segment].fist, fit.joints[segment]);
            pose[segment].rotation = segment == 0 ? fit.spread * rotation : rotation;
        }
        ++fitted;
        if (fit.Amount() < 0.999f) ++limited;
    }
    static ULONGLONG next;
    if (CampaignWeaponAuditEnabled() && now >= next)
    {
        next = now + 400;
        char line[160];
        AppendTextFile("campaign_arms.txt", line, sprintf(line,
            "Held finger contact item=%s fitted=%d limited=%d thumb=%.3f thumbGap=%.2fmm\n",
            hand.magazine ? "magazine" : "frag", fitted, limited, thumbClosure, thumbGap * 1000.0f));
        if(hand.magazine && !(g_scarabReloadAmmo & g_manualReloadNova))
            AppendTextFile("campaign_arms.txt",line,sprintf(line,
                "Glove tip gaps tick=%I64u mm=(%.2f %.2f %.2f %.2f %.2f) min=%.2f shape=%d\n",
                now,pads[0],pads[1],pads[2],pads[3],pads[4],worst*1000.f,contact.palm != NULL));
    }
}

// Forward kinematics in wrist space. Read the actual posed digits, never the menu ray.
static bool LeftPinchMidpoint(void* skeleton, const ULONG_PTR* table, const CampaignFingerJoints& pose, ArmVector& midpoint)
{
    const ArmParentId parent = (ArmParentId)table[4];
    const ArmGetJoint bind = (ArmGetJoint)table[11];
    const ArmJoint toWrist = g_campaignArms.bindPose[1][2].Inverse();
    ArmVector tips[2];
    for (int d = 0; d < 2; ++d)
    {
        const ArmFinger* bones = g_fingers[1][d];
        if (bones[0].id < 0 || bones[1].id < 0 || bones[2].id < 0 ||
            parent(skeleton, bones[1].id) != bones[0].id || parent(skeleton, bones[2].id) != bones[1].id) return false;
        const int root = parent(skeleton, bones[0].id);
        if (root < 0) return false;
        ArmJoint tip = root == g_palmBones[1][d].id ? g_palmBones[1][d].free : toWrist * *bind(skeleton, root);
        for (int j = 0; j < 3; ++j) tip = tip * pose[d][j];
        const float tipLength = min(0.022f, max(0.012f, bones[2].open.point.Length() * 0.8f));
        tips[d] = tip.point + tip.rotation.Rotate(ArmVector(tipLength,0,0));
    }
    midpoint = (tips[0] + tips[1]) * 0.5f;
    return midpoint.Length() < 0.25f;
}

// Compute the contact frame from the glove in grip space. The unoccupied
// visual slot carries this result to the bridge so free and guided poses agree.
static void PublishGloveFit(const ArmVector* points, ULONGLONG now)
{
    float* words=g_rifleData->inventoryPropTransforms[0];
    memset(words,0,28);
    const CampaignInventoryShape& shape = ActiveInventoryShape();
    const CampaignGripBounds& box = shape.bounds;
    if(!g_rifleSlot.id || g_rifleSlot.item!=g_scarabReloadItem ||
        (g_scarabReloadAmmo & g_manualReloadNova) || !box.Valid()) return;
    const ArmRotation inverse=g_freeWristPitch.Inverse();
    const ArmVector roots=inverse.Rotate((points[9]+points[13])*.5f);
    const float width=(points[5]-points[17]).Length();
    const float reach=((points[10]-points[9]).Length()+(points[14]-points[13]).Length())*.5f;
    if (!(width>.024f && width<.135f && reach>.012f && reach<.085f)) return;
    const float* section=shape.palm.support[CampaignPalmProfile::Layers/2];
    const float nearFace=(shape.palm.ready?section[6]:-box.low.x)*g_rifleModelScale;
    const float farEdge=(shape.palm.ready?section[3]:box.high.y)*g_rifleModelScale;
    // Surface against the padded palm. Leave the first segment extending
    // around the edge. Preserve the original alignment across the palm.
    const float x=max(.023f,min(.058f,nearFace+width*.33f));
    const float y=max(-reach*.72f,min(.0f,roots.z-reach*.58f+farEdge));
    const float z=-width*.235f;
    const DWORD tag=0x54494647u;
    const float v[3]={x,y,z};
    memcpy(words,v,sizeof(v));
    memcpy(words+3,&g_rifleSlot.id,sizeof(DWORD));
    memcpy(words+4,&now,sizeof(now));
    memcpy(words+6,&tag,sizeof(tag));
    static ULONGLONG next;
    if(CampaignWeaponAuditEnabled() && now>=next && (g_riflePose.inventoryPropMask&4u))
    {
        next=now+900;
        char line[180];
        AppendTextFile("campaign_arms.txt",line,sprintf(line,
            "Glove fit local=(%.4f %.4f %.4f) shape=%d edge=%.4f roots=%.4f width=%.4f span=%.4f\n",
            x,y,z,shape.palm.ready,farEdge,roots.z,width,reach));
    }
}

static bool PublishCampaignMenuHand(void* skeleton, const ULONG_PTR* table,
    const CampaignFingerJoints& fingers, float scale, ULONGLONG now, ArmVector* wristPoints)
{
    static const bool audit = strstr(GetCommandLineA(), "-vr-menu-hand-audit") != NULL;
    const bool boltContact = (g_riflePose.handFlags & g_rifleScarabReload) &&
        g_scarabReloadAmmo && (!(g_scarabReloadAmmo & g_manualReloadNova) ||
            ((g_scarabReloadAmmo & g_scarabBoltOpen) && !(g_scarabReloadAmmo & g_scarabMagazineOut)));
    if (!g_rifleData || (!(g_riflePose.handFlags & g_rifleMenuPointing) && !audit && !boltContact)) return false;
    const ArmParentId parent = (ArmParentId)table[4];
    const ArmGetJoint bind = (ArmGetJoint)table[11];
    const ArmJoint modelToWrist = g_campaignArms.bindPose[1][2].Inverse();
    const ArmVector wristToPalm = g_campaignArms.wristToPalm[1];
    const ArmRotation wristInGrip = g_freeWristPitch * g_campaignArms.gripToWrist[1];
    ArmVector points[kMenuHandPoints];
    wristPoints[0] = ArmVector();
    points[0] = wristInGrip.Rotate(wristToPalm * -scale);
    ArmVector ray[2];
    for (int digit = 0; digit < 5; ++digit)
    {
        const ArmFinger* bones = g_fingers[1][digit];
        if (bones[0].id < 0 || bones[1].id < 0 || bones[2].id < 0 ||
            parent(skeleton, bones[1].id) != bones[0].id || parent(skeleton, bones[2].id) != bones[1].id)
            return false;
        const int root = parent(skeleton, bones[0].id);
        if (root < 0) return false;
        // This hand is free. Use the same palm pose for the pointer and the glove.
        ArmJoint solved = root == g_palmBones[1][digit].id ? g_palmBones[1][digit].free : modelToWrist * *bind(skeleton, root);
        ArmJoint extended = solved;
        ArmVector* stem = points + 1 + 4*digit;
        ArmVector* wristStem = wristPoints + 1 + 4*digit;
        for (int segment = 0; segment < 3; ++segment)
        {
            solved = solved * fingers[digit][segment];
            wristStem[segment] = solved.point;
            stem[segment] = wristInGrip.Rotate(wristStem[segment] - wristToPalm) * scale;
            if (digit == 1)
                extended = extended * ArmJoint(bones[segment].point, fingers[digit][segment].point);
        }
        const float tipLength = min(0.022f, max(0.012f, bones[2].open.point.Length() * 0.8f));
        const ArmVector forward(tipLength,0,0);
        wristStem[3] = solved.point + solved.rotation.Rotate(forward);
        stem[3] = wristInGrip.Rotate(wristStem[3] - wristToPalm) * scale;
        if (digit == 1)
        {
            ray[0] = wristInGrip.Rotate(extended.point + extended.rotation.Rotate(forward) - wristToPalm) * scale;
            ray[1] = wristInGrip.Rotate(extended.rotation.Rotate(ArmVector(1,0,0)));
        }
    }
    const DWORD lock = WaitForSingleObject(g_rifleMutex, 0);
    if (lock == WAIT_OBJECT_0)
    {
        PublishGloveFit(points, now);
        memcpy(g_rifleData->menuHandPoints, points, sizeof(points));
        memcpy(g_rifleData->menuPointingLine, ray, sizeof(ray));
        g_rifleData->menuHandTick = now;
    }
    if (lock == WAIT_OBJECT_0 || lock == WAIT_ABANDONED) ReleaseMutex(g_rifleMutex);
    return true;
}

static void SetFreePalm(int side, void* skeleton, ArmSetJoint set, bool active)
{
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    const ArmGetJoint relative = (ArmGetJoint)table[9];
    for (int finger = 1; finger < 5; ++finger)
    {
        CampaignPalmBone& bone = g_palmBones[side][finger];
        if (bone.id < 0 || (!active && !bone.overridden)) continue;
        const ArmJoint live = *relative(skeleton, bone.id);
        const float orientation = (float)fabs(live.rotation.axis.Dot(bone.free.rotation.axis) +
            live.rotation.w * bone.free.rotation.w);
        const bool ours = bone.overridden && orientation > 0.99999f &&
            (live.point - bone.free.point).Length() < 0.0001f;
        // A new animation sample wins over the free-hand pose during the handoff.
        if (active)
        {
            if (!ours) bone.original = live;
            set(skeleton, bone.id, &bone.free);
        }
        else if (ours) set(skeleton, bone.id, &bone.original);
        bone.overridden = active;
    }
}

// Use the free glove's thumb arc for all equipped poses. The palm stays
// animated and the live thumb channel remains independent of squeeze.
static void PoseEquippedGloveThumb(DWORD input, CampaignFingerJoints& solved)
{
    const ArmFinger* thumb = g_fingers[0][0];
    if (thumb[0].id < 0 || thumb[1].id < 0 || thumb[2].id < 0) return;
    const float amount = FreeDigitCurl(0, 0.0f, input);
    for (int i = 0; i < 3; ++i)
        solved[0][i].rotation = BlendFingerRotation(thumb[i].relaxedRest, thumb[i].fist, amount);
}

// Preserve the animated palm, joint positions, thumb and index. Use the same
// relaxed-to-fist rotation as the free glove, before caching for stereo draws.
static void CurlRightLowerDigits(float raw, CampaignFingerJoints& solved)
{
    const float amount = max(0.0f, min(1.0f, (GloveSqueeze(raw, 0.65f) - 0.025f) / 0.925f));
    for (int digit = 2; digit < 5; ++digit)
        for (int joint = 0; joint < 3; ++joint)
        {
            const ArmFinger& bone = g_fingers[0][digit][joint];
            if (bone.id >= 0)
                solved[digit][joint].rotation = BlendFingerRotation(bone.relaxedRest, bone.fist, amount);
        }
}

static void ApplyCampaignFingers(int side, void* skeleton, ArmSetJoint set, const CampaignFingerPose& hand,
    const CampaignFingerJoints& solved)
{
    SetFreePalm(side, skeleton, set, UsesFreePalm(side, hand));
    for (int finger = 0; finger < 5; ++finger)
        for (int segment = 0; segment < 3; ++segment)
        {
            const int joint = g_fingers[side][finger][segment].id;
            if (joint >= 0) set(skeleton, joint, &solved[finger][segment]);
        }
}

static void RestoreCampaignArms(void* actorEntity)
{
    void* lastCharacter = InterlockedExchangePointer(&g_armRenderCharacter, NULL);
    InterlockedExchange(&g_armDrawYawBits, 0);
    InterlockedExchange(&g_armPoseThread, 0);
    if (actorEntity && actorEntity == g_campaignArms.entity &&
        *(const void**)actorEntity == g_rifleEntities + 0xC9680)
    {
        const RifleGetSlotFlags getFlags = (RifleGetSlotFlags)(g_rifleEntities + 0x82C0);
        const RifleSetSlotFlags setFlags = (RifleSetSlotFlags)(g_rifleEntities + 0x8280);
        const int slot = g_campaignArms.slot;
        if (lastCharacter && g_fingerSkeleton && g_fingerSkeleton == g_campaignArms.skeleton)
        {
            ULONG_PTR info[16] = {};
            const ULONG_PTR* entityTable = *(const ULONG_PTR**)actorEntity;
            if (((ArmSlotInfo)entityTable[0x240 / 8])(actorEntity, slot, info) && (void*)info[6] == lastCharacter)
            {
                const ULONG_PTR* characterTable = *(const ULONG_PTR**)lastCharacter;
                if (((RifleGetObject)characterTable[5])(lastCharacter) == g_fingerSkeleton)
                {
                    const ULONG_PTR* table = *(const ULONG_PTR**)g_fingerSkeleton;
                    for (int side = 0; side < 2; ++side)
                        SetFreePalm(side, g_fingerSkeleton, (ArmSetJoint)table[15], false);
                }
            }
        }
        if (g_firstPersonBodyHidden && slot == g_firstPersonArmsSlot)
        {
            const unsigned int body = getFlags(actorEntity, 0);
            if (!(body & 3u)) setFlags(actorEntity, 0, body | (g_firstPersonBodyFlags & 3u));
            g_firstPersonBodyHidden = false;
        }
        if (g_campaignArms.scaled)
        {
            const float* local = ((RifleSlotLocal)(g_rifleEntities + 0x81D0))(actorEntity, slot, false);
            if (local && SameRifleMatrix(local, g_campaignArms.scaledLocal))
                ((ArmSetSlotLocal)(g_rifleEntities + 0xBB10))(actorEntity, slot, g_campaignArms.stockLocal);
        }
        if (getFlags(actorEntity, slot) == g_campaignArms.appliedFlags)
            setFlags(actorEntity, slot, g_campaignArms.stockFlags);
    }
    g_firstPersonBodyHidden = false;
    g_campaignArms.entity = NULL;
    g_campaignArms.skeleton = NULL;
    g_campaignArms.scaled = false;
    g_campaignArms.drawYawTick = 0;
}

static float CampaignCharacterScale()
{
    const DWORD percentage = (g_riflePose.handFlags >> 16) & 0xFFu;
    return percentage >= 72 && percentage <= 116 ? percentage / 100.0f : 1.0f;
}

static float ScaleCampaignArmSlot(void* actor, const ULONG_PTR* methods)
{
    const float scale = CampaignCharacterScale();
    if (methods[0x258 / 8] != (ULONG_PTR)(g_rifleEntities + 0xBB10)) return 1.0f;
    const float* local = ((RifleSlotLocal)(g_rifleEntities + 0x81D0))(actor, g_campaignArms.slot, false);
    if (!local) return 1.0f;
    if (!g_campaignArms.scaled || !SameRifleMatrix(local, g_campaignArms.scaledLocal))
        memcpy(g_campaignArms.stockLocal, local, sizeof(g_campaignArms.stockLocal));
    memcpy(g_campaignArms.scaledLocal, g_campaignArms.stockLocal, sizeof(g_campaignArms.scaledLocal));
    // Scale render geometry without changing the gameplay capsule.
    for (int i = 0; i < 12; ++i)
        if (i % 4 != 3) g_campaignArms.scaledLocal[i] *= scale;
    // The skeleton already moves the arms to the tracked shoulders. A slot
    // translation is applied again by CryAnimation and shifts both grips.
    if (!SameRifleMatrix(local, g_campaignArms.scaledLocal))
        ((ArmSetSlotLocal)methods[0x258 / 8])(actor, g_campaignArms.slot, g_campaignArms.scaledLocal);
    g_campaignArms.scaled = scale != 1.0f;
    return scale;
}

static bool ReadControllerGrip(void* skeleton, const ULONG_PTR* table, int side,
    const ArmJoint& wrist, ArmRotation& gripToWrist, ArmVector& wristToPalm)
{
    // After conversion to Cry coordinates, +Y points from little finger to index.
    // +X points out of the left palm and into the right palm.
    const ArmVector fallbackForward(1,0,0);
    gripToWrist = ArmDirectionChange(fallbackForward, ArmVector(0,0,-1));
    wristToPalm = fallbackForward * g_wristToPalm[side].Length();
    const char* fingersBySide[2][3] = {
        {"Bip01 R Finger1", "Bip01 R Finger2", "Bip01 R Finger4"},
        {"Bip01 L Finger1", "Bip01 L Finger2", "Bip01 L Finger4"}
    };
    const ArmJointId id = (ArmJointId)table[3];
    const int index = id(skeleton, fingersBySide[side][0]);
    const int middle = id(skeleton, fingersBySide[side][1]);
    const int little = id(skeleton, fingersBySide[side][2]);
    if (index < 0 || middle < 0 || little < 0) return false;
    const ArmGetJoint bind = (ArmGetJoint)table[11];
    const ArmRotation toWrist = wrist.rotation.Inverse();
    const ArmVector fingers = toWrist.Rotate(bind(skeleton, middle)->point - wrist.point);
    const ArmVector across = toWrist.Rotate(bind(skeleton, index)->point - bind(skeleton, little)->point);
    const ArmVector normal = fingers.Cross(across);
    const float width = across.Length(), area = normal.Length();
    if (!(width > 0.012f && area > 0.0003f)) return false;
    const ArmVector x = normal*(1.0f / area), y = across*(1.0f / width), z = x.Cross(y);
    const float grip[12] = { x.x,y.x,z.x,0, x.y,y.y,z.y,0, x.z,y.z,z.z,0 };
    gripToWrist = ArmMatrixRotation(grip).Inverse();
    wristToPalm = fingers * (g_wristToPalm[side].Length() / fingers.Length());
    return true;
}

static void BindArmsOnlyWeaponGrip(void* actor, const bool* calibrated)
{
    ULONG_PTR body[16] = {};
    const ULONG_PTR* entity = *(const ULONG_PTR**)actor;
    if (!((ArmSlotInfo)entity[0x240 / 8])(actor, 0, body) || !body[6]) return;
    const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
    const ULONG_PTR* character = *(const ULONG_PTR**)body[6];
    if (!animation || (ULONG_PTR)character != animation + 0x1871A0) return;
    void* skeleton = ((RifleGetObject)character[5])((void*)body[6]);
    if (!skeleton || *(const ULONG_PTR*)skeleton != animation + 0x187ED0) return;
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    for (int side = 0; side < 2; ++side)
    {
        if (!calibrated[side]) continue;
        const short hand = ((ArmJointId)table[3])(skeleton, side == 0 ? "Bip01 R Hand" : "Bip01 L Hand");
        if (hand < 0) continue;
        ArmRotation stockBasis;
        ArmVector stockPalm;
        if (!ReadControllerGrip(skeleton, table, side, *((ArmGetJoint)table[11])(skeleton, hand), stockBasis, stockPalm))
            continue;
        // The grip profiles were measured on the full-body rig. Preserve their
        // world palm anchor while mapping the wrist axes to the arms-only mesh.
        const ArmRotation basis = NormalizeArmRotation(stockBasis.Inverse() * g_campaignArms.gripToWrist[side]);
        g_campaignArms.weaponWristBasis[side] = basis;
        const ArmVector stockCalibration = stockBasis.Inverse().Rotate(g_wristToPalm[side] - stockPalm);
        g_campaignArms.weaponWristToPalm[side] = g_campaignArms.wristToPalm[side] +
            g_campaignArms.gripToWrist[side].Rotate(stockCalibration);
    }
}

static bool BindCampaignArms(void* actorEntity, void* skeleton, unsigned int flags, int slot, bool marine)
{
    if (actorEntity == g_campaignArms.entity && skeleton == g_campaignArms.skeleton) return true;
    RestoreCampaignArms(actorEntity);
    const char* joints[2][3] = {
        {"Bip01 R UpperArm", "Bip01 R Forearm", "Bip01 R Hand"},
        {"Bip01 L UpperArm", "Bip01 L Forearm", "Bip01 L Hand"}
    };
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    const ArmGetJoint bind = (ArmGetJoint)table[11];
    const ArmParentId parent = (ArmParentId)table[4];
    bool calibrated[2] = {};
    for (int side = 0; side < 2; ++side)
    {
        for (int bone = 0; bone < 3; ++bone)
        {
            const short joint = ((ArmJointId)table[3])(skeleton, joints[side][bone]);
            if (joint < 0 || parent(skeleton, joint) < 0)
            {
                if (slot == g_firstPersonArmsSlot)
                {
                    static bool logged;
                    if (!logged)
                    {
                        logged = true;
                        char line[140];
                        const int count = sprintf(line, "First-person arm rig is missing required joint %s.\n", joints[side][bone]);
                        AppendTextFile("campaign_arms.txt", line, count);
                    }
                }
                return false;
            }
            g_campaignArms.joints[side][bone] = joint;
            g_campaignArms.parents[side][bone] = parent(skeleton, joint);
            g_campaignArms.bindPose[side][bone] = *bind(skeleton, joint);
        }
        for (int bone = 0; bone < 2; ++bone)
        {
            const ArmVector a = g_campaignArms.bindPose[side][bone].point;
            const ArmVector b = g_campaignArms.bindPose[side][bone + 1].point;
            g_campaignArms.boneLength[side][bone] = (b - a).Length();
        }
        const short clavicle = ((ArmJointId)table[3])(skeleton, side == 0 ? "Bip01 R Clavicle" : "Bip01 L Clavicle");
        const int torso = !marine && clavicle >= 0 && clavicle == g_campaignArms.parents[side][0]
            ? parent(skeleton, clavicle) : -1;
        g_campaignArms.clavicleParent[side] = torso;
        if (torso >= 0)
        {
            const ArmJoint claviclePose = *bind(skeleton, clavicle);
            g_campaignArms.clavicleBind[side] = bind(skeleton, torso)->Inverse() * claviclePose;
            g_campaignArms.shoulderFromClavicle[side] = claviclePose.Inverse().rotation.Rotate(
                g_campaignArms.bindPose[side][0].point - claviclePose.point);
        }
        calibrated[side] = ReadControllerGrip(skeleton, table, side, g_campaignArms.bindPose[side][2],
            g_campaignArms.gripToWrist[side], g_campaignArms.wristToPalm[side]);
        g_campaignArms.weaponWristBasis[side] = ArmRotation();
        g_campaignArms.weaponWristToPalm[side] = g_wristToPalm[side];
    }
    if (slot == g_firstPersonArmsSlot) BindArmsOnlyWeaponGrip(actorEntity, calibrated);
    g_campaignArms.entity = actorEntity;
    g_campaignArms.skeleton = skeleton;
    g_campaignArms.slot = slot;
    g_campaignArms.pelvis = ((ArmJointId)table[3])(skeleton, "Bip01 Pelvis");
    g_campaignArms.stockFlags = g_campaignArms.appliedFlags = flags;
    CacheCampaignFingers(actorEntity, skeleton);
    char line[180];
    const int count = sprintf(line, "Bound tracked arms rig=%s tick=%I64u: right lengths %.3f/%.3f, left lengths %.3f/%.3f.\n",
        slot == g_firstPersonArmsSlot ? "arms-only" : "full", GetTickCount64(),
        g_campaignArms.boneLength[0][0], g_campaignArms.boneLength[0][1],
        g_campaignArms.boneLength[1][0], g_campaignArms.boneLength[1][1]);
    AppendTextFile("campaign_arms.txt", line, count);
    return true;
}

static float CampaignBodyDrawYaw(void* skeleton, const ULONG_PTR* table, ULONGLONG now)
{
    const int pelvis = g_campaignArms.pelvis;
    if (pelvis < 0) return 0.0f;
    const ArmGetJoint get = (ArmGetJoint)table[7], bind = (ArmGetJoint)table[11];
    const ArmRotation motion = get(skeleton, pelvis)->rotation * bind(skeleton, pelvis)->rotation.Inverse();
    const ArmVector right = motion.Rotate(ArmVector(1,0,0));
    const float yaw = (float)atan2(right.y, right.x);
    const float bias = max(-0.20944f, min(0.20944f, yaw)) - yaw;
    const float target = fabs(yaw) <= 1.57f ? max(-0.69813f, min(0.69813f, bias)) : 0.0f;
    const ULONGLONG elapsed = now - g_campaignArms.drawYawTick;
    const float blend = elapsed < 160 ? (float)elapsed / 160.0f : 1.0f;
    g_campaignArms.drawYaw += (target - g_campaignArms.drawYaw)*blend;
    g_campaignArms.drawYawTick = now;
    return g_campaignArms.drawYaw;
}

static bool LimitCampaignChestMotion(const ArmRotation& motion, ArmRotation& limited)
{
    const ArmVector up(0,0,1);
    const ArmVector forward = motion.Rotate(ArmVector(0,1,0));
    const float flatLength = ArmVector(forward.x, forward.y, 0).Length();
    if (!(flatLength > 0.01f)) return false;
    const ArmVector flatForward = ArmVector(forward.x, forward.y, 0) * (1.0f / flatLength);
    const ArmVector levelRight = flatForward.Cross(up);
    const float pitch = (float)atan2(forward.z, flatLength);
    const ArmVector right = motion.Rotate(ArmVector(1,0,0));
    const float roll = (float)atan2(forward.Dot(levelRight.Cross(right)), levelRight.Dot(right));
    const float limitedPitch = max(-0.663225f, min(0.663225f, pitch)); // 38 degrees
    const float limitedRoll = max(-0.157080f, min(0.157080f, roll));  // 9 degrees
    if (limitedPitch == pitch && limitedRoll == roll) return false;

    const ArmVector aim = flatForward * (float)cos(limitedPitch) + up * (float)sin(limitedPitch);
    limited = NormalizeArmRotation(ArmAxisRotation(aim, limitedRoll - roll) *
        ArmDirectionChange(forward, aim) * motion);
    return true;
}

struct CampaignTorsoCorrection
{
    int joint;
    ArmJoint model, relative;
    float shoulderHeight;
    bool fitHeight;
};

static ArmVector CampaignShoulderOffset(float side, float scale)
{
    const DWORD height = g_riflePose.standingEyeCm;
    const float fit = height >= 85 && height <= 235 ? height / 165.0f : 1.0f;
    const float drop = max(0.16f, min(0.34f, 0.24f * fit));
    return ArmVector(side * scale, -0.08f * scale, -drop);
}

static CampaignTorsoCorrection FitCampaignChest(void* skeleton, const ULONG_PTR* table,
    bool firstPerson, bool trackedHeight, float shoulderHeight)
{
    CampaignTorsoCorrection result = {};
    result.joint = -1;
    const int pelvis = g_campaignArms.pelvis;
    const int chest = g_campaignArms.clavicleParent[0];
    if (chest < 0 || chest != g_campaignArms.clavicleParent[1]) return result;
    const int parentId = ((ArmParentId)table[4])(skeleton, chest);
    if (parentId < 0) return result;
    const ArmGetJoint get = (ArmGetJoint)table[7], bind = (ArmGetJoint)table[11];
    const ArmJoint& rest = *bind(skeleton, chest);
    result.model = *get(skeleton, chest);
    result.model.rotation = NormalizeArmRotation(result.model.rotation);
    if (!firstPerson && pelvis >= 0)
    {
        const ArmRotation pelvisRest = NormalizeArmRotation(bind(skeleton, pelvis)->rotation);
        const ArmRotation pelvisMotion = NormalizeArmRotation(get(skeleton, pelvis)->rotation) * pelvisRest.Inverse();
        const ArmRotation chestRest = NormalizeArmRotation(rest.rotation);
        const ArmRotation chestMotion = pelvisMotion.Inverse() * result.model.rotation * chestRest.Inverse();
        ArmRotation limited;
        if (LimitCampaignChestMotion(chestMotion, limited))
            result.model.rotation = NormalizeArmRotation(pelvisMotion * limited * chestRest);
    }

    const float restShoulder = (g_campaignArms.bindPose[0][0].point.z + g_campaignArms.bindPose[1][0].point.z) * 0.5f;
    const float collarHeight = restShoulder - rest.point.z;
    const float desired = shoulderHeight - collarHeight;
    if (trackedHeight && fabs(desired - rest.point.z) <= 1.35f)
    {
        // Keep the full-body spine attached to the stock hips while bringing
        // both rigs as close as possible to the same eye-relative shoulder line.
        const float correction = desired - result.model.point.z;
        const float fittedChestZ = result.model.point.z +
            (firstPerson ? correction : max(-0.22f, min(0.22f, correction)));
        // Diagnostic control: keep the calibrated arm targets and suppress only
        // the applied Full Body chest translation.
        static const bool stockChestHeight = true;
        if (firstPerson || !stockChestHeight)
            result.model.point.z = fittedChestZ;
        result.fitHeight = true;
        result.shoulderHeight = fittedChestZ + collarHeight;
    }
    ArmJoint parent = *get(skeleton, parentId);
    parent.rotation = NormalizeArmRotation(parent.rotation);
    result.relative = parent.Inverse() * result.model;
    result.relative.rotation = NormalizeArmRotation(result.relative.rotation);
    result.joint = chest;
    return result;
}

struct CampaignDrawPose
{
    void* skeleton;
    ULONGLONG tick;
    ArmJoint clavicle[2];
    CampaignTorsoCorrection torso;
    ArmJoint arms[2][3];
    ArmJoint shoulders[2];
    ArmJoint lower[2][2];
    ArmJoint solvedRightWrist;
    ArmVector palmTarget[2];
    CampaignFingerPose fingers;
    CampaignFingerJoints fingerJoints[2];
    float eyeHeight;
    float world[12];
};
static CampaignDrawPose g_campaignDrawPose;

// Relative rotations of intermediate twist bones can change between the pose
// solve and the draw. Read only those bones, never a cached absolute parent
// from before the upper arm was set. Fall back for an unknown hierarchy.
static bool CurrentArmParent(void* skeleton, const ULONG_PTR* table, int side, int joint,
    const ArmJoint& previous, ArmJoint& parent)
{
    const int stop = g_campaignArms.joints[side][joint-1];
    int id = g_campaignArms.parents[side][joint];
    if (id == stop) { parent = previous; return true; }
    const ArmParentId parentOf = (ArmParentId)table[4];
    const ArmGetJoint local = (ArmGetJoint)table[9];
    ArmJoint link;
    for (int depth = 0; id >= 0 && id != stop && depth < 4; ++depth)
    {
        link = *local(skeleton, id) * link;
        id = parentOf(skeleton, id);
    }
    if (id != stop || !(link.point.Length() < .65f)) return false;
    parent = previous * link;
    return true;
}

static float DrawWristError(const CampaignDrawPose& pose, const ULONG_PTR* table,
    int side, const ArmJoint& shoulderParent, const float* matrix)
{
    const ArmGetJoint local = (ArmGetJoint)table[9];
    ArmJoint actual = shoulderParent * *local(pose.skeleton, g_campaignArms.joints[side][0]);
    for (int j=1; j<3; ++j)
    {
        ArmJoint parent;
        if (!CurrentArmParent(pose.skeleton,table,side,j,actual,parent)) return -1;
        actual = parent * *local(pose.skeleton, g_campaignArms.joints[side][j]);
    }
    const ArmVector expected = ArmWorldPoint(pose.world, pose.lower[side][1].point);
    return (ArmWorldPoint(matrix,actual.point)-expected).Length();
}

static void RepairCampaignDrawPose(const float* matrix, const float* offset)
{
    const DWORD owner = (DWORD)InterlockedCompareExchange(&g_armPoseThread, 0, 0);
    if (!owner || GetCurrentThreadId() != owner) return;
    const CampaignDrawPose& tracked = g_campaignDrawPose;
    const ULONGLONG now = GetTickCount64();
    if (!tracked.skeleton || tracked.skeleton != g_campaignArms.skeleton ||
        !tracked.tick || now - tracked.tick > 100) return;

    const ULONG_PTR* table = *(const ULONG_PTR**)tracked.skeleton;
    const bool firstPerson = g_campaignArms.slot == g_firstPersonArmsSlot;
    CampaignTorsoCorrection torso = tracked.torso;
    const ArmSetJoint set = (ArmSetJoint)table[15];
    const ArmVector origin(matrix[3], matrix[7], matrix[11]);
    const ArmVector solveOrigin(tracked.world[3], tracked.world[7], tracked.world[11]);
    const float drawScale = ArmVector(matrix[0], matrix[4], matrix[8]).Length();
    const float solveScale = ArmVector(tracked.world[0], tracked.world[4], tracked.world[8]).Length();
    const bool rebase = (origin - solveOrigin).Dot(origin - solveOrigin) <= 0.35f*0.35f &&
        drawScale >= 0.70f && drawScale <= 1.20f && solveScale >= 0.70f && solveScale <= 1.20f;
    const ArmRotation drawFromSolve = rebase ?
        ArmMatrixRotation(matrix).Inverse() * ArmMatrixRotation(tracked.world) : ArmRotation();
    const float lengthRatio = rebase ? solveScale / drawScale : 1.0f;
    const ArmGetJoint absolute = (ArmGetJoint)table[7];
    static const bool checkDraw = GetEnvironmentVariableA("C2VR_TRAY_DRAW_CHECK", NULL, 0) != 0;
    static ULONGLONG nextWristCheck;
    const bool sample = checkDraw && rebase && now >= nextWristCheck;
    if (sample) nextWristCheck = now + 33;

    if (torso.joint >= 0 && rebase)
    {
        const int parent = ((ArmParentId)table[4])(tracked.skeleton, torso.joint);
        torso.model.point = ArmLocalPoint(matrix, ArmWorldPoint(tracked.world, torso.model.point));
        torso.model.rotation = NormalizeArmRotation(drawFromSolve * torso.model.rotation);
        torso.relative = absolute(tracked.skeleton, parent)->Inverse() * torso.model;
    }
    if (torso.joint >= 0) set(tracked.skeleton, torso.joint, &torso.relative);
    for (int side = 0; side < 2; ++side)
    {
        const int parentJoint = g_campaignArms.parents[side][0];
        ArmJoint shoulderParent = *absolute(tracked.skeleton, parentJoint);
        const int chest = g_campaignArms.clavicleParent[side];
        if (chest >= 0 && !tracked.fingers.marine)
        {
            const ArmJoint& parent = torso.joint == chest ? torso.model : *absolute(tracked.skeleton, chest);
            shoulderParent = tracked.clavicle[side];
            if (rebase)
            {
                shoulderParent.point = ArmLocalPoint(matrix, ArmWorldPoint(tracked.world, shoulderParent.point));
                shoulderParent.rotation = NormalizeArmRotation(drawFromSolve * shoulderParent.rotation);
            }
            const ArmJoint collar = parent.Inverse() * shoulderParent;
            set(tracked.skeleton, parentJoint, &collar);
        }

        ArmJoint upper = tracked.arms[side][0], previous;
        if (rebase)
        {
            // Retarget the frozen world-space chain to this draw's actual basis.
            // A draw of the other eye must start from the same world goal.
            const ArmJoint& solved = tracked.shoulders[side];
            const ArmJoint desired(NormalizeArmRotation(drawFromSolve * solved.rotation),
                ArmLocalPoint(matrix, ArmWorldPoint(tracked.world, solved.point)));
            upper = shoulderParent.Inverse() * desired;
            previous = desired;
        }
        set(tracked.skeleton, g_campaignArms.joints[side][0], &upper);
        bool useSolved = rebase && !tracked.fingers.marine;
        for (int joint = 1; joint < 3; ++joint)
        {
            ArmJoint lower = tracked.arms[side][joint];
            lower.point = lower.point * lengthRatio;
            ArmJoint parent;
            if (useSolved && CurrentArmParent(tracked.skeleton, table, side, joint, previous, parent))
            {
                const ArmJoint& solved = tracked.lower[side][joint-1];
                const ArmJoint desired(NormalizeArmRotation(drawFromSolve * solved.rotation),
                    ArmLocalPoint(matrix, ArmWorldPoint(tracked.world, solved.point)));
                lower = parent.Inverse() * desired;
                lower.rotation = NormalizeArmRotation(lower.rotation);
                previous = desired;
            }
            else useSolved = false;
            set(tracked.skeleton, g_campaignArms.joints[side][joint], &lower);
        }
        if (!tracked.fingers.marine)
            ApplyCampaignFingers(side, tracked.skeleton, set, tracked.fingers, tracked.fingerJoints[side]);
        if (useSolved)
        {
            // Compare against the solved wrist, not the controller beyond reach.
            const float error = DrawWristError(tracked,table,side,shoulderParent,matrix);
            static ULONGLONG nextWarning[2];
            if (sample || (error > .035f && now >= nextWarning[side]))
            {
                if (error > .035f) nextWarning[side]=now+300;
                char log[168];
                int size = sprintf(log,"Wrist draw tick=%I64u side=%d complete=%d age=%I64u offsetMm=%.3f\n",
                    now,side,error>=0,now-tracked.tick,error*1000.f);
                AppendTextFile("campaign_arms.txt",log,size);
            }
        }
    }

    if (CampaignGrabAuditEnabled() && g_campaignGrabDraw.targetId && g_campaignGrabDraw.tick == tracked.tick)
    {
        const ArmJoint& wrist = *absolute(tracked.skeleton, g_campaignArms.joints[1][2]);
        ArmVector palm = ArmWorldPoint(matrix, wrist.point + wrist.rotation.Rotate(g_campaignArms.wristToPalm[1]));
        const unsigned char* instance = (const unsigned char*)InterlockedCompareExchangePointer(&g_armRenderCharacter, NULL, NULL);
        if (instance && offset && !instance[0x5FC]) palm = palm + ArmVector(offset[4], offset[5], offset[6]);
        LogCampaignGrabWorld("palm", now, palm, tracked.palmTarget[1], rebase);
    }
    static const bool grabTrace = CampaignGrabAuditEnabled();
    static ULONGLONG nextGrabTrace;
    if (grabTrace && g_campaignGrabDraw.tick == tracked.tick && now >= nextGrabTrace)
    {
        nextGrabTrace = now + 110;
        const ArmJoint& wrist = *absolute(tracked.skeleton, g_campaignArms.joints[1][2]);
        const ArmVector palm = ArmWorldPoint(matrix, wrist.point + wrist.rotation.Rotate(g_campaignArms.wristToPalm[1]));
        const ArmVector error = palm - g_campaignGrabDraw.palmTarget;
        char line[222];
        const int count = sprintf(line,
            "Grab drawn palm tick=%I64u rig=%s rebase=%d error=(%.4f,%.4f,%.4f) offset=(%.4f,%.4f,%.4f) scale=%.4f\n",
            now, firstPerson ? "arms" : "full", rebase, error.x, error.y, error.z,
            offset ? offset[4] : 0.0f, offset ? offset[5] : 0.0f, offset ? offset[6] : 0.0f,
            offset ? offset[7] : 1.0f);
        AppendTextFile("campaign_arms.txt", line, count);
    }

    static const bool trace = strstr(GetCommandLineA(), "-vr-body-twist-check") != NULL ||
        strstr(GetCommandLineA(), "-vr-arm-draw-trace") != NULL;
    static const bool transitionTrace = strstr(GetCommandLineA(), "-vr-pose-transition-trace") != NULL;
    static const bool palmAudit = GetEnvironmentVariableA("CRYSIS2VR_RING_FIT_AUDIT", NULL, 0) != 0;
    static ULONGLONG nextReport;
    if (trace && now >= nextReport)
    {
        nextReport = now + 1000;
        char line[420];
        AppendTextFile("campaign_arms.txt", line, sprintf(line, "Reapplied tracked %s at character draw. tick=%I64u support=%d\n",
            firstPerson ? "first-person arms" : "torso and arms", now, tracked.fingers.support));
        const int ring = g_fingers[1][3][1].id, little = g_fingers[1][4][1].id;
        if (!tracked.fingers.marine && ring >= 0 && little >= 0)
        {
            const ArmGetJoint relative = (ArmGetJoint)table[9];
            const ArmRotation& a = relative(tracked.skeleton, ring)->rotation;
            const ArmRotation& b = relative(tracked.skeleton, little)->rotation;
            AppendTextFile("campaign_arms.txt", line, sprintf(line,
                "Draw left fingers tick=%I64u rig=%s grip=%d ring=(%.4f,%.4f,%.4f,%.4f) little=(%.4f,%.4f,%.4f,%.4f)\n",
                now, firstPerson ? "arms-only" : "full", tracked.fingers.support,
                a.axis.x, a.axis.y, a.axis.z, a.w, b.axis.x, b.axis.y, b.axis.z, b.w));
        }
        const ArmFinger& knuckle = g_fingers[1][3][0];
        if (palmAudit && !tracked.fingers.marine && knuckle.id >= 0)
        {
            const short wristId = g_campaignArms.joints[1][2];
            const ArmJoint wristInverse = absolute(tracked.skeleton, wristId)->Inverse();
            const ArmGetJoint bind = (ArmGetJoint)table[11];
            const ArmJoint bindWristInverse = bind(tracked.skeleton, wristId)->Inverse();
            const ArmParentId parent = (ArmParentId)table[4];
            for (int finger = 0; finger < 5; ++finger)
            {
                const ArmFinger* digit = g_fingers[1][finger];
                if (digit[0].id < 0 || digit[1].id < 0 || digit[2].id < 0) continue;
                const short base = parent(tracked.skeleton, digit[0].id);
                if (base < 0) continue;
                const ArmJoint liveBase = wristInverse * *absolute(tracked.skeleton, base);
                const ArmJoint bindBase = bindWristInverse * *bind(tracked.skeleton, base);
                const ArmRotation delta = NormalizeArmRotation(liveBase.rotation * bindBase.rotation.Inverse());
                const ArmVector root = (wristInverse * *absolute(tracked.skeleton, digit[0].id)).point;
                const ArmVector next = (wristInverse * *absolute(tracked.skeleton, digit[1].id)).point;
                const ArmVector end = (wristInverse * *absolute(tracked.skeleton, digit[2].id)).point;
                AppendTextFile("campaign_arms.txt", line, sprintf(line,
                    "Palm audit tick=%I64u rig=%s armed=%d point=%d grip=%d squeeze=%.2f salute=%d digit=%d base=%d parent=%d delta=(%.5f,%.5f,%.5f,%.5f) root=(%.4f,%.4f,%.4f) next=(%.4f,%.4f,%.4f) end=(%.4f,%.4f,%.4f)\n",
                    now, firstPerson ? "arms-only" : "full", tracked.fingers.armed, tracked.fingers.menuPointing,
                    tracked.fingers.support, tracked.fingers.leftSqueeze, tracked.fingers.salute,
                    finger, base, parent(tracked.skeleton, base),
                    delta.axis.x, delta.axis.y, delta.axis.z, delta.w, root.x, root.y, root.z,
                    next.x, next.y, next.z, end.x, end.y, end.z));
            }
        }
        if (!tracked.fingers.marine && knuckle.id >= 0)
        {
            const ArmGetJoint relative = (ArmGetJoint)table[9];
            const ArmVector actual = relative(tracked.skeleton, knuckle.id)->point - knuckle.open.point;
            const ArmVector expected = tracked.fingerJoints[1][3][0].point - knuckle.open.point;
            const ArmParentId parent = (ArmParentId)table[4];
            const int parentId = parent(tracked.skeleton, knuckle.id);
            const ArmJoint& drawnKnuckle = *absolute(tracked.skeleton, knuckle.id);
            const ArmJoint expectedModel = parentId < 0 ? tracked.fingerJoints[1][3][0] :
                *absolute(tracked.skeleton, parentId) * tracked.fingerJoints[1][3][0];
            const ArmJoint fromWrist = absolute(tracked.skeleton, g_campaignArms.joints[1][2])->Inverse();
            const ArmVector root = (fromWrist * drawnKnuckle).point;
            const ArmVector next = ring < 0 ? ArmVector() : (fromWrist * *absolute(tracked.skeleton, ring)).point;
            const float rotationMatch = (float)fabs(drawnKnuckle.rotation.axis.Dot(expectedModel.rotation.axis) +
                drawnKnuckle.rotation.w * expectedModel.rotation.w);
            AppendTextFile("campaign_arms.txt", line, sprintf(line,
                "Draw ring knuckle tick=%I64u rig=%s grip=%d squeeze=%.2f applied=%.2fmm expected=%.2fmm error=%.2fmm modelError=%.2fmm dot=%.5f armed=%d point=%d wristRoot=(%.3f,%.3f,%.3f) wristNext=(%.3f,%.3f,%.3f)\n",
                now, firstPerson ? "arms-only" : "full", tracked.fingers.support, tracked.fingers.leftSqueeze,
                actual.Length() * 1000, expected.Length() * 1000, (actual - expected).Length() * 1000,
                (drawnKnuckle.point - expectedModel.point).Length() * 1000, rotationMatch,
                tracked.fingers.armed, tracked.fingers.menuPointing, root.x, root.y, root.z, next.x, next.y, next.z));
            if (g_palmBones[1][3].id >= 0 && UsesFreePalm(1, tracked.fingers))
            {
                const ArmJoint liveParent = fromWrist * *absolute(tracked.skeleton, g_palmBones[1][3].id);
                const ArmJoint& fitted = g_palmBones[1][3].free;
                const float palmMatch = (float)fabs(liveParent.rotation.axis.Dot(fitted.rotation.axis) +
                    liveParent.rotation.w * fitted.rotation.w);
                AppendTextFile("campaign_arms.txt", line, sprintf(line,
                    "Ring palm fit tick=%I64u positionError=%.2fmm rotationMatch=%.5f\n",
                    now, (liveParent.point - fitted.point).Length() * 1000, palmMatch));
            }
        }
        if (!tracked.fingers.marine && (tracked.fingers.pinch || tracked.fingers.inputs[0] || tracked.fingers.inputs[1] ||
            tracked.fingers.magazine || tracked.fingers.grenade))
        {
            const ArmGetJoint relative = (ArmGetJoint)table[9];
            for (int side = 0; side < 2; ++side)
            {
                const int thumbJoint = g_fingers[side][0][0].id, indexJoint = g_fingers[side][1][1].id;
                const int ringJoint = g_fingers[side][3][1].id, pinkyJoint = g_fingers[side][4][0].id;
                if (thumbJoint < 0 || indexJoint < 0 || ringJoint < 0 || pinkyJoint < 0) continue;
                const ArmRotation& t = relative(tracked.skeleton, thumbJoint)->rotation;
                const ArmRotation& i = relative(tracked.skeleton, indexJoint)->rotation;
                const ArmRotation& r = relative(tracked.skeleton, ringJoint)->rotation;
                const ArmRotation& p = relative(tracked.skeleton, pinkyJoint)->rotation;
                AppendTextFile("campaign_arms.txt", line, sprintf(line,
                    "Finger draw tick=%I64u rig=%s side=%d grip=%d magazine=%d grenade=%d pinch=%d input=%lu thumb=(%.4f,%.4f,%.4f,%.4f) index=(%.4f,%.4f,%.4f,%.4f) ring=(%.4f,%.4f,%.4f,%.4f) pinky=(%.4f,%.4f,%.4f,%.4f)\n",
                    now, firstPerson ? "arms-only" : "full", side, tracked.fingers.support, tracked.fingers.magazine, tracked.fingers.grenade,
                    side == 1 && tracked.fingers.pinch, tracked.fingers.inputs[side], t.axis.x,t.axis.y,t.axis.z,t.w, i.axis.x,i.axis.y,i.axis.z,i.w,
                    r.axis.x,r.axis.y,r.axis.z,r.w, p.axis.x,p.axis.y,p.axis.z,p.w));
            }
        }
        if (rebase && tracked.fingers.armed)
        {
            ArmVector error[2];
            for (int side = 0; side < 2; ++side)
            {
                const ArmJoint& hand = *absolute(tracked.skeleton, g_campaignArms.joints[side][2]);
                const ArmVector palm = ArmWorldPoint(matrix,
                    hand.point + hand.rotation.Rotate(g_campaignArms.weaponWristToPalm[side]));
                error[side] = palm - tracked.palmTarget[side];
            }
            AppendTextFile("campaign_arms.txt", line, sprintf(line,
                "Draw weapon palm tick=%I64u rig=%s support=%d rightError=%.4f leftError=%.4f\n", now,
                firstPerson ? "arms-only" : "full", tracked.fingers.support != WeaponSupportNone,
                error[0].Length(), error[1].Length()));
        }
        if (!tracked.fingers.marine)
        {
            const ArmVector rightShoulder = ArmWorldPoint(matrix, absolute(tracked.skeleton, g_campaignArms.joints[0][0])->point);
            const ArmVector leftShoulder = ArmWorldPoint(matrix, absolute(tracked.skeleton, g_campaignArms.joints[1][0])->point);
            AppendTextFile("campaign_arms.txt", line, sprintf(line,
                "Draw arms height tick=%I64u eye=%.4f right=%.4f left=%.4f rig=%s\n", now,
                tracked.eyeHeight, rightShoulder.z, leftShoulder.z, firstPerson ? "arms-only" : "full"));
            if (torso.joint >= 0)
                AppendTextFile("campaign_arms.txt", line, sprintf(line,
                    "Draw arms chest tick=%I64u joint=%d height=%.4f\n", now, torso.joint,
                    ArmWorldPoint(matrix, absolute(tracked.skeleton, torso.joint)->point).z));
            const int rightRoot = g_campaignArms.parents[0][0];
            const int leftRoot = g_campaignArms.parents[1][0];
            const ArmVector rightParent = ArmWorldPoint(matrix, absolute(tracked.skeleton, rightRoot)->point);
            const ArmVector leftParent = ArmWorldPoint(matrix, absolute(tracked.skeleton, leftRoot)->point);
            AppendTextFile("campaign_arms.txt", line, sprintf(line,
                "Draw arm parents tick=%I64u rightJoint=%d leftJoint=%d rightZ=%.4f leftZ=%.4f\n", now,
                rightRoot, leftRoot, rightParent.z, leftParent.z));
            const ArmVector translate(matrix[3] - tracked.world[3], matrix[7] - tracked.world[7],
                matrix[11] - tracked.world[11]);
            const ArmVector originOffset = offset ? ArmVector(offset[4], offset[5], offset[6]) : ArmVector();
            const float worldHeading = ArmVector(tracked.world[0], tracked.world[4], tracked.world[8]).Length();
            const float drawHeading = ArmVector(matrix[0], matrix[4], matrix[8]).Length();
            AppendTextFile("campaign_arms.txt", line, sprintf(line,
                "Arms draw basis tick=%I64u translation delta=(%.4f,%.4f,%.4f) scale=%.4f/%.4f offset=(%.4f,%.4f,%.4f) offsetScale=%.4f\n",
                now, translate.x, translate.y, translate.z, worldHeading, drawHeading,
                originOffset.x, originOffset.y, originOffset.z, offset ? offset[7] : 1.0f));
        }
    }
    static ULONGLONG nextTransition;
    if (transitionTrace && !firstPerson && tracked.fingers.armed && now >= nextTransition)
    {
        nextTransition = now + 30;
        const ArmJoint& rightWrist = *absolute(tracked.skeleton, g_campaignArms.joints[0][2]);
        const float rightError = (ArmWorldPoint(matrix, rightWrist.point +
            rightWrist.rotation.Rotate(g_campaignArms.weaponWristToPalm[0])) -
            tracked.palmTarget[0]).Length();
        const ArmJoint& leftWrist = *absolute(tracked.skeleton, g_campaignArms.joints[1][2]);
        const float leftError = (ArmWorldPoint(matrix, leftWrist.point +
            leftWrist.rotation.Rotate(tracked.fingers.support != WeaponSupportNone ?
                g_campaignArms.weaponWristToPalm[1] : g_campaignArms.wristToPalm[1])) - tracked.palmTarget[1]).Length();
        char line[260];
        const int size = sprintf(line,
            "Pose transition tick=%I64u age=%I64u rebase=%d torso=%d delta=(%.4f,%.4f,%.4f) right=%.4f left=%.4f\n",
            now, now - tracked.tick, rebase, torso.joint, origin.x - solveOrigin.x, origin.y - solveOrigin.y,
            origin.z - solveOrigin.z, rightError, leftError);
        AppendTextFile("campaign_pose_transitions.txt", line, size);
    }
}

struct CampaignForearmWorld
{
    ULONGLONG tick;
    ArmVector elbow, wrist, dorsal;
    float radius;
    ArmVector menuHand[kMenuHandPoints];
    float menuHandScale;
};
static CampaignForearmWorld g_forearmWorld;
static SRWLOCK g_forearmLock = SRWLOCK_INIT;

static void CaptureCampaignForearm(const float* camera, StereoForearm& sample, bool menuOnly)
{
    if (!g_interfaceEnabled || !TryAcquireSRWLockShared(&g_forearmLock)) return;
    const CampaignForearmWorld arm = g_forearmWorld;
    ReleaseSRWLockShared(&g_forearmLock);
    const ULONGLONG now = GetTickCount64();
    if (!arm.tick || arm.tick > now || now - arm.tick > 100 || (menuOnly && arm.menuHandScale <= 0.0f)) return;
    const ArmVector wrist = ArmLocalPoint(camera, arm.wrist);
    const ArmVector elbow = ArmLocalPoint(camera, arm.elbow);
    const ArmVector dorsal = ArmMatrixRotation(camera).Inverse().Rotate(arm.dorsal);
    sample.wrist[0] = wrist.x; sample.wrist[1] = wrist.z; sample.wrist[2] = -wrist.y;
    sample.elbow[0] = elbow.x; sample.elbow[1] = elbow.z; sample.elbow[2] = -elbow.y;
    sample.dorsal[0] = dorsal.x; sample.dorsal[1] = dorsal.z; sample.dorsal[2] = -dorsal.y;
    sample.radius = arm.radius;
    sample.mapPose[0] = camera[3]; sample.mapPose[1] = camera[7];
    sample.mapPose[2] = camera[1]; sample.mapPose[3] = camera[5];
    if (arm.menuHandScale > 0.0f)
    {
        sample.menuHandScale = arm.menuHandScale;
        for (int i = 0; i < kMenuHandPoints; ++i)
        {
            const ArmVector point = ArmLocalPoint(camera, arm.menuHand[i]);
            sample.menuHand[i][0] = point.x;
            sample.menuHand[i][1] = point.z;
            sample.menuHand[i][2] = -point.y;
        }
    }

    static const bool trace = strstr(GetCommandLineA(), "-vr-interface-trace") != NULL;
    static ULONGLONG next;
    if (trace && now >= next)
    {
        next = now + 1500;
        char line[190];
        const int n = sprintf(line, "VR forearm eye sample wrist=(%.3f,%.3f,%.3f) length=%.3f radius=%.3f\n",
            wrist.x, wrist.z, -wrist.y, (wrist - elbow).Length(), arm.radius);
        AppendTextFile("vr_interface_native.txt", line, n);
    }
}

static bool SolveCampaignArm(int side, ArmVector shoulder, const ArmVector& palm,
    const ArmRotation& wristRotation, const ArmVector& wristToPalm, float lengthScale, bool freeHand, ArmJoint* relative,
    float freeReachLimit, float drawYaw, bool trackShoulderHeight, const ArmJoint* correctedChest, ArmJoint& clavicleLocal, ArmJoint& clavicleModel,
    float& elbowRoll, float& forearmRoll,
    ArmVector* solvedPalm, ArmJoint* solvedLower, ArmJoint& solvedUpper)
{
    void* skeleton = g_campaignArms.skeleton;
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    const ArmGetJoint get = (ArmGetJoint)table[7];
    ArmJoint old[3], parent[3];
    for (int i = 0; i < 3; ++i)
    {
        old[i] = *get(skeleton, g_campaignArms.joints[side][i]);
        parent[i] = *get(skeleton, g_campaignArms.parents[side][i]);
    }
    const ArmJoint* bindPose = g_campaignArms.bindPose[side];
    ArmRotation chestBasis;
    const float upperLength = g_campaignArms.boneLength[side][0] * lengthScale;
    const float lowerLength = g_campaignArms.boneLength[side][1] * lengthScale;
    if (!(upperLength > 0.08f && upperLength < 0.65f && lowerLength > 0.08f && lowerLength < 0.65f)) return false;
    const float maxReach = (upperLength + lowerLength) * 0.99f;
    const float comfortableReach = 0.8f * (float)sqrt(upperLength*upperLength + lowerLength*lowerLength);
    ArmVector wrist = palm - wristRotation.Rotate(wristToPalm);
    if (g_campaignArms.clavicleParent[side] >= 0)
    {
        const int torsoId = g_campaignArms.clavicleParent[side];
        const ArmJoint torso = *get(skeleton, torsoId);
        const ArmJoint& restTorso = *((ArmGetJoint)table[11])(skeleton, torsoId);
        const ArmVector forward = (torso.rotation * restTorso.rotation.Inverse()).Rotate(ArmVector(0,1,0));
        const float yaw = (float)atan2(-forward.x, forward.y);
        const float pitch = (float)atan2(forward.z, sqrt(forward.x*forward.x + forward.y*forward.y));
        const float visualYaw = max(-0.20944f, min(0.20944f, yaw + drawYaw));
        chestBasis = ArmAxisRotation(ArmVector(0,0,1), visualYaw - drawYaw) *
            ArmAxisRotation(ArmVector(1,0,0), max(-0.26180f, min(0.26180f, pitch)));
        // The full-body shoulders belong to the chest. The separate arms also need to follow head height.
        const ArmJoint neutralTorso(chestBasis * restTorso.rotation,
            trackShoulderHeight && correctedChest ? correctedChest->point : torso.point);
        parent[0] = neutralTorso * g_campaignArms.clavicleBind[side];
        const ArmVector collar = parent[0].rotation.Rotate(g_campaignArms.shoulderFromClavicle[side]);
        if (trackShoulderHeight) parent[0].point.z = shoulder.z - collar.z;
        const ArmVector neutralShoulder = parent[0].point + collar;
        const ArmVector reachFromBody = wrist - neutralShoulder;
        const float reachDistance = reachFromBody.Length();
        const float collarLength = collar.Length();
        if (collarLength > 0.04f)
        {
            ArmVector shift = shoulder - neutralShoulder;
            if (reachDistance > 0.015f)
            {
                const float reachAssist = max(-0.035f, min(0.035f,
                    reachDistance - max(comfortableReach, min(maxReach, reachDistance))));
                shift = shift + reachFromBody * (reachAssist / reachDistance);
            }
            const float shiftLimit = min(0.05f, collarLength * 0.28f);
            shift = shift * (shiftLimit / max(shiftLimit, shift.Length()));
            // Pivot the collarbone at the torso and keep its original shoulder span.
            parent[0].rotation = ArmDirectionChange(collar, collar + shift) * parent[0].rotation;
        }
        shoulder = parent[0].point + parent[0].rotation.Rotate(g_campaignArms.shoulderFromClavicle[side]);
        clavicleModel = parent[0];
        clavicleLocal = (correctedChest ? *correctedChest : torso).Inverse() * clavicleModel;
    }
    const float outwardSide = side == 0 ? 1.0f : -1.0f;
    ArmVector pole(outwardSide * 0.48f, -0.2f, -1.0f);
    if (freeHand)
    {
        const ArmVector gripNormal = g_campaignArms.gripToWrist[side].Inverse().Rotate(ArmVector(-outwardSide,0,0));
        const float palmDown = max(0.0f, -wristRotation.Rotate(gripNormal).z);
        const float raised = max(0.0f, min(1.0f, (palm.z - shoulder.z + 0.12f)/0.34f));
        pole.x += outwardSide*0.28f*raised*palmDown;
        pole.z += raised*(0.36f + 0.32f*palmDown);
    }
    const ArmVector reach = wrist - shoulder;
    const float actualDistance = reach.Length();
    if (!(actualDistance >= 0.0f)) return false;
    const ArmVector axis = actualDistance > 0.001f ? reach * (1.0f / actualDistance) : ArmVector(0,1,0);
    const float reachScale = max(1.0f, actualDistance / maxReach);
    const float stretch = freeHand ? min(freeReachLimit, reachScale) : reachScale;
    const float upper = upperLength * stretch, lower = lowerLength * stretch;
    const float distance = max(fabs(upper - lower) + 0.001f,
        freeHand ? min(maxReach*stretch, actualDistance) : actualDistance);
    const ArmVector solvedWrist = shoulder + axis*distance;
    ArmVector bend = pole - axis*pole.Dot(axis);
    if (bend.Dot(bend) < 0.0001f)
    {
        const ArmVector fallback = fabs(axis.z) < 0.8f ? ArmVector(0,0,-1) : ArmVector(0,-1,0);
        bend = fallback - axis*fallback.Dot(axis);
    }
    const float along = (upper*upper + distance*distance - lower*lower) / (2*distance);
    const float outward = (float)sqrt(max(0.0f, upper*upper - along*along));
    const ArmVector upperRest = chestBasis.Rotate(bindPose[1].point - bindPose[0].point);
    const ArmVector lowerRest = chestBasis.Rotate(bindPose[2].point - bindPose[1].point);
    ArmVector elbowOffset = bend*(outward / bend.Length());
    elbowRoll = forearmRoll = 0.0f;
    if (freeHand)
    {
        const ArmVector initialLower = solvedWrist - (shoulder + axis*along + elbowOffset);
        const ArmRotation neutral = ArmDirectionChange(lowerRest, initialLower) * chestBasis * bindPose[2].rotation;
        elbowRoll = 0.45f * RelativeWristRoll(neutral, wristRotation, initialLower * (1.0f / initialLower.Length()));
        elbowOffset = ArmAxisRotation(axis, elbowRoll).Rotate(elbowOffset);
        wrist = solvedWrist;
    }
    const ArmVector elbow = shoulder + axis*along + elbowOffset;
    const ArmVector lowerDirection = wrist - elbow;
    const ArmRotation lowerSwing = ArmDirectionChange(lowerRest, lowerDirection) * chestBasis;
    ArmRotation lowerRotation = lowerSwing * bindPose[1].rotation;
    if (freeHand)
    {
        const ArmVector lowerAxis = lowerDirection * (1.0f / lowerDirection.Length());
        forearmRoll = 0.80f * RelativeWristRoll(lowerSwing * bindPose[2].rotation, wristRotation, lowerAxis);
        lowerRotation = ArmAxisRotation(lowerAxis, forearmRoll) * lowerRotation;
    }
    const ArmJoint next[3] = {
        ArmJoint(ArmDirectionChange(upperRest, elbow - shoulder) * chestBasis * bindPose[0].rotation, shoulder),
        ArmJoint(lowerRotation, elbow),
        ArmJoint(wristRotation, wrist)
    };
    solvedUpper = next[0];
    if (solvedPalm) *solvedPalm = wrist + wristRotation.Rotate(wristToPalm);
    if (solvedLower)
    {
        solvedLower[0] = next[1];
        solvedLower[1] = next[2];
    }
    relative[0] = parent[0].Inverse() * next[0];
    for (int joint = 1; joint < 3; ++joint)
    {
        const ArmJoint nextParent = next[joint - 1] * old[joint - 1].Inverse() * parent[joint];
        relative[joint] = nextParent.Inverse() * next[joint];
    }
    return true;
}

static bool ReportMenuArmPoseFailure(const char* reason, ULONGLONG now)
{
    if (WeaponSetupIsOpen() || CampaignSuitModulesMenuActive(now))
    {
        static const char* lastReason;
        static ULONGLONG lastTick;
        if (reason != lastReason || now - lastTick >= 250)
        {
            char line[140];
            int count = sprintf(line, "Menu arm pose rejected tick=%I64u reason=%s\n", now, reason);
            AppendTextFile("campaign_arms.txt", line, count);
            lastReason = reason;
            lastTick = now;
        }
    }
    return false;
}

// The avatar's reach limit can leave a short calibrated arm behind its controller.
// Predict where the glove would be *without* that limit using the last local
// skeleton and this frame's tracked poses. This can ease the arm limit only.
// Selection still requires a separate intersection on the final, drawn glove.
static ArmVector ScarabControlBox(float scale)
{
    return ArmVector(0.042f, 0.038f, 0.034f) * scale;
}

static float ScarabGloveReach(const float* base, const float* weapon, const ArmRotation& hand,
    const ArmVector& palm, float scale, ULONGLONG now)
{
    if (g_riflePose.scarabBoltItem != g_rifleSlot.id || now - g_riflePose.scarabBoltTick > 125 ||
        now - g_riflePose.menuHandTick > 125) return 0;
    const ArmRotation inverse = ArmMatrixRotation(weapon).Inverse();
    const float* aim = g_riflePose.matrix;
    const float* offset = g_riflePose.scarabBoltOffset;
    const ArmVector local = inverse.Rotate(palm - ArmWorldPoint(base, ArmVector(aim[3], aim[7], aim[11]))) -
        ArmVector(offset[0], -offset[2], offset[1]);
    const ArmRotation wrist = inverse * ArmMatrixRotation(base) * hand;
    const ArmVector box = ScarabControlBox(scale);
    float blend = 0;
    for (int j = 0; j < 4; ++j)
    {
        const int joint = (j < 2 ? 7 : 3) + (j & 1);
        const float* finger = g_riflePose.menuHandPoints[joint];
        const ArmVector p = local + wrist.Rotate(ArmVector(finger[0], finger[1], finger[2]));
        const float span = (float)max(fabs(p.x)/box.x, max(fabs(p.y)/box.y, fabs(p.z)/box.z));
        blend = max(blend, min(1.0f, (5.0f - span) / 3.0f));
    }
    return blend * blend * (3.0f - 2.0f * blend);
}

// A visual constraint only. Raw controller positions and actions remain untouched.
struct CampaignPinchRail
{
    DWORD owner;
    ULONGLONG tick;
    float start, fraction;
    ArmVector point;
    bool Update(DWORD id, ULONGLONG now, const ArmVector& raw, const ArmVector& origin,
        const ArmVector& path, float initial)
    {
        const float length2 = path.Dot(path);
        if (!(length2 > 0.000001f) || !id) return false;
        const float along = (raw - origin).Dot(path) / length2;
        if (owner != id || !tick || now < tick || now - tick > 125) start = along - initial;
        fraction = max(0.0f, min(1.0f, along - start));
        point = origin + path * fraction;
        // A stale sample must never pull the arm across the room.
        if (!((point - raw).Length() < 0.16f)) { tick = 0; return false; }
        tick = now;
        owner = id;
        return true;
    }
};
static CampaignPinchRail g_gloveRail;
static bool AttachGloveToSlider(const float* world, float scale, ULONGLONG now, const ArmVector& raw);

#include "SceneCarry.h"

// One world-space interaction on the upper landing in Warehouse.
// Switch1 local bounds x=0..0.04007, scale 1.8698. Only the center of the plate responds.
struct GouldDoorbell {
    struct Contact {
        ArmVector last;
        ULONGLONG tick;
        bool armed;
    } hand[2];
    bool nearby, pending;
    ULONGLONG nextHint, pressed, sample, debug;
    ArmVector Center() const {return ArmVector(111.35668f+.0400725f*1.8698f,365.38354f,74.658913f);}
    void Update(const float* base,bool active,ULONGLONG now){
        ArmVector delta=Center()-ArmVector(base[3],base[7],base[11]);
        nearby=active && delta.x<0 && delta.Dot(delta)<1.75f &&
               delta.Dot(ArmVector(base[1],base[5],base[9]))>.45f*delta.Length() && UpgradeGameFocused();
        if(!nearby){pending=false;hand[0].armed=hand[1].armed=false;return;}
        if(pending && now>=sample && now-sample<100 && now-pressed>500){
            pressed=now;nextHint=now+650;
            RunConsoleCommand("#if not C2VRGouldBell then Script.ReloadScript('Scripts/Crysis2VR/GouldBell.lua') end if C2VRGouldBell then C2VRGouldBell(true) end");
#ifdef C2VR_BELL_TRACE
            AppendTextFile("campaign_arms.txt","VRBell request\n",15);
#endif
        }else if(now>=nextHint){
            nextHint=now+300;
            RunConsoleCommand("#if not C2VRGouldBell then Script.ReloadScript('Scripts/Crysis2VR/GouldBell.lua') end if C2VRGouldBell then C2VRGouldBell(false) end");
        }
        pending=false;
    }
    void Finger(int side,void* skeleton,const ULONG_PTR* table,const ArmJoint& wrist,const float* world,
                const CampaignFingerJoints& pose,bool freeHand,DWORD input,ULONGLONG now){
        if(!nearby)return;
        Contact& c=hand[side];
        const ArmFinger* bones=g_fingers[side][1];
        if(!freeHand || (input&255)>64 || bones[0].id<0 || bones[1].id<0 || bones[2].id<0){c.armed=false;return;}
        const int root=((ArmParentId)table[4])(skeleton,bones[0].id);
        if(root<0){c.armed=false;return;}
        ArmJoint index=root==g_palmBones[side][1].id ? g_palmBones[side][1].free :
            g_campaignArms.bindPose[side][2].Inverse()* *((ArmGetJoint)table[11])(skeleton,root);
        for(int i=0;i<3;i++)index=index*pose[1][i];
        const float extent=min(.022f,max(.012f,bones[2].open.point.Length()*.8f));
        const ArmJoint joint=wrist*index;
        const ArmVector tip=ArmWorldPoint(world,joint.point+joint.rotation.Rotate(ArmVector(extent,0,0)));
        const ArmVector v=tip-Center();
        const float facing=(tip-ArmWorldPoint(world,joint.point)).x/extent;
        if(now-c.tick>120)c.armed=false;
        if(v.x>.055f)c.armed=true;
        if(c.armed && v.x<=.012f && c.last.x>.012f){
            const float t=(c.last.x-.012f)/(c.last.x-v.x);
            const ArmVector hit=c.last+(v-c.last)*t;
            const ArmVector travel=v-c.last;
            if(facing<-.28f && travel.Dot(travel)<.0225f && hit.y*hit.y+hit.z*hit.z<.065f*.065f){
                pending=true;sample=now;
            }
            c.armed=false;
        }
        c.last=v;c.tick=now;
#ifdef C2VR_BELL_TRACE
        if(now>=debug){
            debug=now+80;
            char msg[160];AppendTextFile("campaign_arms.txt",msg,sprintf(msg,"VRBell side=%d delta=%.3f,%.3f,%.3f facing=%.2f armed=%d tick=%I64u\n",side,v.x,v.y,v.z,facing,c.armed,now));
        }
#endif
    }
};
static GouldDoorbell g_gouldBell;
static struct PanelContact {
    struct Contact {ArmVector last; ULONGLONG tick;bool armed;} hand[2];
    ArmVector center;
    int pending;
    ULONGLONG sample;
    bool nearby;
    void Finger(int side,void* skeleton,const ULONG_PTR* table,const ArmJoint& wrist,const float* world,
                const CampaignFingerJoints& pose,bool freeHand,DWORD input,ULONGLONG now){
        if(!nearby)return;
        Contact& c=hand[side];
        const ArmFinger* bones=g_fingers[side][1];
        if(!freeHand || (input&255)>64 || bones[0].id<0 || bones[1].id<0 || bones[2].id<0){c.armed=false;return;}
        const int root=((ArmParentId)table[4])(skeleton,bones[0].id);
        if(root<0){c.armed=false;return;}
        ArmJoint index=root==g_palmBones[side][1].id ? g_palmBones[side][1].free :
            g_campaignArms.bindPose[side][2].Inverse()* *((ArmGetJoint)table[11])(skeleton,root);
        for(int i=0;i<3;i++)index=index*pose[1][i];
        const float extent=min(.022f,max(.012f,bones[2].open.point.Length()*.8f));
        const ArmJoint joint=wrist*index;
        const ArmVector tip=ArmWorldPoint(world,joint.point+joint.rotation.Rotate(ArmVector(extent,0,0)));
        const ArmVector v=tip-center;
        const float radius=v.Length();
        static const bool trace=strstr(GetCommandLineA(),"-vr-panel-test")!=NULL;
        static ULONGLONG last;
        if(trace && now-last>65){last=now;char msg[192];ArmVector dir=tip-ArmWorldPoint(world,joint.point);
            int len=sprintf(msg,"Panel sample side=%d delta=%.3f,%.3f,%.3f dir=%.3f,%.3f,%.3f\n",side,v.x,v.y,v.z,dir.x,dir.y,dir.z);
            AppendTextFile("campaign_arms.txt",msg,len);}
        
        if(now-c.tick>120)c.armed=false;
        if(radius>.145f)c.armed=true;
        if(c.armed && radius<.095f){
            const ArmVector approach=v-c.last;
            const ArmVector finger=tip-ArmWorldPoint(world,joint.point);
            if(approach.Length()<.12f && approach.Dot(v)<0 && finger.Dot(v)<-.24f*extent*radius){
                pending=side+1;sample=now;
            }
            c.armed=false;
        }
        c.last=v;c.tick=now;
    }
} g_panelContact;


static bool ApplyCampaignArms(void* actorEntity, const float* base, const float* weapon, float weaponScale,
    bool inspecting, ULONGLONG now, ArmVector* leftPalmWorld = NULL, const ArmVector* leftGrabTarget = NULL,
    bool combatGrab = false, bool holdingMagazine = false, const ArmJoint* rightCostume = NULL)
{
    if (!inspecting && !(g_riflePose.handFlags & 1))
        return ReportMenuArmPoseFailure("hand pose unavailable", now);
    if (!actorEntity || *(const void**)actorEntity != g_rifleEntities + 0xC9680)
        return ReportMenuArmPoseFailure("player entity unavailable", now);
    const float* poses = g_riflePose.hands;
    for (int i = 0; i < 14; ++i)
        if (!(fabs(poses[i]) <= (i % 7 < 4 ? 1.001 : 1.8)))
            return ReportMenuArmPoseFailure("hand pose outside valid range", now);
    ULONG_PTR info[16] = {};
    const ULONG_PTR* entityTable = *(const ULONG_PTR**)actorEntity;
    const bool marine = (g_riflePose.handFlags & (1u << 25)) != 0;
    const bool firstPerson = CampaignFirstPersonArmsEnabled() && (marine || !(g_riflePose.handFlags & (1u << 24)));
    const int slot = firstPerson ? g_firstPersonArmsSlot : 0;
    if (g_campaignArms.entity == actorEntity && g_campaignArms.slot != slot)
    {
        RestoreCampaignArms(actorEntity);
        const char* note = firstPerson ? "VR body setting: arms only.\n" : "VR body setting: full body.\n";
        AppendTextFile("campaign_arms.txt", note, (DWORD)strlen(note));
    }
    if (firstPerson)
    {
        if (!LoadCampaignFirstPersonArms(actorEntity, entityTable, info))
            return ReportMenuArmPoseFailure("first-person rig unavailable", now);
    }
    else if (!((ArmSlotInfo)entityTable[0x240 / 8])(actorEntity, slot, info) || !info[6])
        return ReportMenuArmPoseFailure("full-body rig unavailable", now);
    const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
    void* character = (void*)info[6];
    const ULONG_PTR* characterTable = *(const ULONG_PTR**)character;
    if (!animation || (ULONG_PTR)characterTable != animation + 0x1871A0) return false;
    void* skeleton = ((RifleGetObject)characterTable[5])(character);
    if (!skeleton || *(const ULONG_PTR*)skeleton != animation + 0x187ED0) return false;
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    if (table[15] != animation + 0x330A0 || table[11] != animation + 0x33160) return false;
    const RifleGetSlotFlags getFlags = (RifleGetSlotFlags)(g_rifleEntities + 0x82C0);
    const RifleSetSlotFlags setFlags = (RifleSetSlotFlags)(g_rifleEntities + 0x8280);
    const unsigned int flags = getFlags(actorEntity, slot);
    const bool retained = actorEntity == g_campaignArms.entity && skeleton == g_campaignArms.skeleton;
    const unsigned int stock = retained && flags == g_campaignArms.appliedFlags ? g_campaignArms.stockFlags : flags;
    if ((!firstPerson && !(stock & 1)) || !BindCampaignArms(actorEntity, skeleton, stock, slot, marine))
        return ReportMenuArmPoseFailure("rig binding rejected", now);
    g_campaignArms.stockFlags = stock;
    g_campaignArms.appliedFlags = (firstPerson && !inspecting ? stock | 1u : stock) & ~(inspecting ? 3u : 2u);
    if (!firstPerson && flags != g_campaignArms.appliedFlags)
        setFlags(actorEntity, slot, g_campaignArms.appliedFlags);
    if (inspecting)
    {
        if (firstPerson && flags != g_campaignArms.appliedFlags)
            setFlags(actorEntity, slot, g_campaignArms.appliedFlags);
        InterlockedExchangePointer(&g_armRenderCharacter, NULL);
        return true;
    }

    const ArmVector head = g_riflePose.handFlags & 4 ?
        ArmVector(g_riflePose.head[0], g_riflePose.head[1], g_riflePose.head[2]) : ArmVector();
    if (!(head.Dot(head) <= 1.21f)) return ReportMenuArmPoseFailure("head pose outside valid range", now);
    const bool drawBound = BindCampaignCharacterDraw(character, characterTable, animation);
    const float characterScale = drawBound ? ScaleCampaignArmSlot(actorEntity, entityTable) : 1.0f;
    const float* stockSlotWorld = ((RifleSlotWorld)(g_rifleEntities + 0x8190))(actorEntity, slot);
    if (!stockSlotWorld) return false;
    const float drawYaw = drawBound && !firstPerson ? CampaignBodyDrawYaw(skeleton, table, now) : 0.0f;
    float slotWorld[12];
    RotateCampaignBodyMatrix(stockSlotWorld, drawYaw, slotWorld);
    const bool followShoulders = !marine && (g_riflePose.handFlags & 4) != 0;
    const ArmVector shoulderCenter = ArmLocalPoint(slotWorld,
        ArmWorldPoint(base, head + CampaignShoulderOffset(0, characterScale)));
    const CampaignTorsoCorrection torso = FitCampaignChest(skeleton, table, firstPerson, followShoulders, shoulderCenter.z);
    static const bool tracePoseChain = strstr(GetCommandLineA(), "-vr-audit-torso-chain") != NULL;
    static ULONGLONG nextPoseChain = 0;
    if (tracePoseChain && !firstPerson && torso.joint >= 0 && now >= nextPoseChain)
    {
        nextPoseChain = now + 45;
        const ArmGetJoint read = (ArmGetJoint)table[7];
        const ArmJointId id = (ArmJointId)table[3];
        const int pelvisId = g_campaignArms.pelvis;
        const int leftFootId = id(skeleton, "Bip01 L Foot"), rightFootId = id(skeleton, "Bip01 R Foot");
        const float pelvisZ = pelvisId < 0 ? -9999.0f : ArmWorldPoint(slotWorld, read(skeleton, pelvisId)->point).z;
        const float leftFootZ = leftFootId < 0 ? -9999.0f : ArmWorldPoint(slotWorld, read(skeleton, leftFootId)->point).z;
        const float rightFootZ = rightFootId < 0 ? -9999.0f : ArmWorldPoint(slotWorld, read(skeleton, rightFootId)->point).z;
        const float beforeZ = ArmWorldPoint(slotWorld, read(skeleton, torso.joint)->point).z;
        const float targetZ = ArmWorldPoint(slotWorld, torso.model.point).z;
        char line[320];
        const int size = sprintf(line,
            "tick=%I64u baseEye=%.4f trackedEye=%.4f slot=%.4f pelvis=%.4f leftFoot=%.4f rightFoot=%.4f chestBefore=%.4f chestApplied=%.4f\n",
            now, base[11], ArmWorldPoint(base, head).z, slotWorld[11], pelvisZ, leftFootZ, rightFootZ, beforeZ, targetZ);
        AppendTextFile("upper-body-audit.txt", line, (DWORD)size);
    }
    const DWORD measuredReach = g_riflePose.handFlags & 16 ? (g_riflePose.handFlags >> 8) & 0xFFu : 0;
    const bool armed = weapon != NULL;
    const WeaponGrip* grip = g_rifleSlot.grip;
    const bool support = armed && grip->support != WeaponSupportNone && g_riflePose.supportingItem == g_rifleSlot.id;
    const bool rightAttached = armed && !(support && (g_riflePose.handFlags & g_freeRightHand));
    ArmVector palms[] = {
        rightAttached ? ArmWorldPoint(weapon, grip->right.point*weaponScale) :
            ArmWorldPoint(base, ArmVector(poses[4], poses[5], poses[6])),
        support ? ArmWorldPoint(weapon, (grip->left.point + grip->leftPalmOffset)*weaponScale) :
            ArmWorldPoint(base, ArmVector(poses[11], poses[12], poses[13]))
    };
    const ArmVector sceneReach[2]={palms[1],palms[0]};
    if (leftGrabTarget) palms[1] = *leftGrabTarget;
    if (rightCostume) palms[0] = rightCostume->point;
    const ArmRotation actorInWorld = ArmMatrixRotation(slotWorld);
    const ArmRotation rifleInActor = armed ? actorInWorld.Inverse() * ArmMatrixRotation(weapon) : ArmRotation();
    const ArmRotation trackingInActor = actorInWorld.Inverse() * ArmMatrixRotation(base);
    const float rightSqueeze = max((rightAttached || rightCostume) ? 0.90f : 0.0f, (g_riflePose.gripLevels & 0xFFFFu) / 65535.0f);
    const bool holdingGrenade = (g_riflePose.handFlags & g_rifleHoldingGrenade) != 0;
    const bool heldContact = !marine && (holdingMagazine || holdingGrenade);
    const float leftGripLimit = holdingGrenade ? 0.72f : 1.0f;
    const float leftSqueeze = holdingMagazine ? 0.92f : leftGrabTarget ? 0.72f :
        min(leftGripLimit, (g_riflePose.gripLevels >> 16) / 65535.0f);
    const bool menuPointing = (g_riflePose.handFlags & g_rifleMenuPointing) != 0;
    const bool salute = (g_riflePose.handFlags & g_rifleLeftSalute) && !support && !holdingGrenade && !holdingMagazine &&
        !menuPointing && !leftGrabTarget && !marine;
    const bool pinch = (g_riflePose.handFlags & g_rifleLeftPinch) && armed && g_rifleSlot.id &&
        g_riflePose.scarabBoltGripItem == g_rifleSlot.id && !menuPointing && !support && !holdingGrenade &&
        !holdingMagazine && !leftGrabTarget && !marine && !salute;
    const CampaignFingerPose fingers = {rightSqueeze, leftSqueeze, rightAttached || rightCostume, holdingGrenade, marine, menuPointing, leftGrabTarget != NULL,
        salute, holdingMagazine, pinch, support ? grip->support : WeaponSupportNone, support ? g_rifleSlot.supportCurl : NULL,
        {g_riflePose.fingerInputs[0], g_riflePose.fingerInputs[1]}};

    ArmJoint relative[2][3], clavicles[2], claviclesInModel[2], shoulders[2];
    ArmRotation rotations[2];
    ArmVector pinchMid;
    if (pinch) SolveCampaignFingers(1, fingers, g_campaignDrawPose.fingerJoints[1]);
    const bool pinchReady = pinch && LeftPinchMidpoint(skeleton, table, g_campaignDrawPose.fingerJoints[1], pinchMid);
    if (!pinchReady) g_gloveRail.tick = 0;
    bool pinned = false;
    ArmVector solvedLeftPalm, scenePalms[2];
    ArmJoint lower[2][2];
    ArmJoint* solvedLeft = lower[1];
    ArmJoint* solvedRight = lower[0];
    float reach[2], elbowRoll[2], forearmRoll[2];
    for (int side = 0; side < 2; ++side)
    {
        const ArmRotation hand(ArmVector(poses[side*7], poses[side*7+1], poses[side*7+2]), poses[side*7+3]);
        const float norm = hand.axis.Dot(hand.axis) + hand.w*hand.w;
        if (!(norm > 0.98f && norm < 1.02f)) return ReportMenuArmPoseFailure("invalid wrist rotation", now);
        const float width = 0.18f;
        ArmVector shoulder = ArmWorldPoint(base,
            head + (marine ? ArmVector(side == 0 ? width : -width, -0.08f, -0.31f)*characterScale :
                CampaignShoulderOffset(side == 0 ? width : -width, characterScale)));
        ArmVector localShoulder = ArmLocalPoint(slotWorld, shoulder);
        if (torso.fitHeight)
        {
            localShoulder.z = torso.shoulderHeight;
            shoulder = ArmWorldPoint(slotWorld, localShoulder);
        }
        const bool freeHand = side == 0 ? !(rightAttached || rightCostume) : !support;
        if (freeHand && !(side == 1 && leftGrabTarget)) palms[side] = LimitCampaignHandReach(side, shoulder, palms[side], now);
        else ResetCampaignHandContact(side);
        const ArmVector wristToPalm = freeHand ? g_campaignArms.wristToPalm[side] : g_campaignArms.weaponWristToPalm[side];
        const ArmRotation gripAdjustment = !marine ? g_freeWristPitch : ArmRotation();
        if (side == 0 && rightCostume)
            rotations[side] = NormalizeArmRotation(actorInWorld.Inverse() * rightCostume->rotation);
        else rotations[side] = NormalizeArmRotation(freeHand
            ? trackingInActor*hand*gripAdjustment*g_campaignArms.gripToWrist[side] :
            rifleInActor*(side == 0 ? grip->right.rotation : grip->left.rotation)*g_campaignArms.weaponWristBasis[side]);
        // A height-only fit keeps the original proportions. A reach reading refines the arm length.
        if (side == 1 && pinchReady)
        {
            const ArmVector delta = rotations[side].Rotate(pinchMid - wristToPalm);
            const ArmVector raw = ArmWorldPoint(slotWorld, ArmLocalPoint(slotWorld, palms[side]) + delta);
            pinned = AttachGloveToSlider(weapon, weaponScale, now, raw);
            if (pinned) palms[side] = ArmWorldPoint(slotWorld, ArmLocalPoint(slotWorld, g_gloveRail.point) - delta);
        }
        const float stockReach = characterScale*(g_campaignArms.boneLength[side][0] + g_campaignArms.boneLength[side][1]);
        const float fit = measuredReach >= 30 && measuredReach <= 95 && stockReach > 0.16f ?
            max(0.86f, min(1.14f, measuredReach / (100.0f * stockReach))) : 1.0f;
        reach[side] = stockReach*fit;
        float freeReachLimit = side == 1 && combatGrab ? 1.28f : 1.0f;
        if (side == 1 && holdingMagazine && !(g_scarabReloadAmmo & g_manualReloadNova))
        {
            // Allow contact at the tracked hand near the other hand. Blend back to
            // normal proportions at the shoulder. Keep environment collision intact.
            float nearHands = (0.60f - (palms[1] - palms[0]).Length()) / 0.28f;
            freeReachLimit += 0.52f * max(0.0f, min(1.0f, nearHands));
        }
        else if (side == 1 && freeHand && armed && !marine && !holdingGrenade && !leftGrabTarget &&
            !menuPointing && !holdingMagazine && !combatGrab && g_rifleSlot.item == g_scarabReloadItem &&
            (g_riflePose.handFlags & g_rifleScarabReload) && g_scarabReloadAmmo && !(g_scarabReloadAmmo & g_manualReloadNova))
        {
            freeReachLimit += 0.52f * (pinned ? 1.0f : ScarabGloveReach(base, weapon, hand, palms[1], characterScale, now));
        }
        if(freeHand && !menuPointing && !leftGrabTarget && !heldContact && g_riflePose.sceneryRequest)
            freeReachLimit=max(freeReachLimit,1.f+.52f*g_sceneryEase[side]);
        if (!SolveCampaignArm(side, localShoulder, ArmLocalPoint(slotWorld, palms[side]),
            rotations[side], wristToPalm, fit, freeHand, relative[side], freeReachLimit, drawYaw,
            torso.fitHeight,
            torso.joint >= 0 ? &torso.model : NULL, clavicles[side], claviclesInModel[side], elbowRoll[side], forearmRoll[side],
            &scenePalms[side],
            lower[side], shoulders[side]))
            return false;
    }

    const ArmSetJoint set = (ArmSetJoint)table[15];
    if (torso.joint >= 0) set(skeleton, torso.joint, &torso.relative);
    for (int side = 0; side < 2; ++side)
    {
        if (g_campaignArms.clavicleParent[side] >= 0)
            set(skeleton, g_campaignArms.parents[side][0], &clavicles[side]);
        for (int i = 0; i < 3; ++i)
            set(skeleton, g_campaignArms.joints[side][i], &relative[side][i]);
    }
    ArmVector palmWorld;
    solvedLeftPalm=scenePalms[1];
    if (leftPalmWorld || heldContact) palmWorld = ArmWorldPoint(slotWorld, solvedLeftPalm);
    if (leftPalmWorld) *leftPalmWorld = palmWorld;
    CampaignGripContact contact;
    const bool useContact = heldContact && CampaignHeldGripContact(base, palmWorld, holdingMagazine, holdingGrenade, contact);
    ArmVector menuPoints[kMenuHandPoints];
    bool menuHand = false;
    if(g_rifleData && !menuPointing && !inspecting)
    {
        const ArmVector targets[2]={ArmWorldPoint(slotWorld,scenePalms[1]),ArmWorldPoint(slotWorld,scenePalms[0])};
        const ArmRotation wrist[2]={actorInWorld*rotations[1],actorInWorld*rotations[0]};
        UpdateSceneryHands(targets,sceneReach,wrist,(!support && !heldContact && !leftGrabTarget && !leftPalmWorld?1:0) |
            (!rightAttached && !rightCostume ? 2 : 0),now);
    }
    // Marine fingers keep their native animation.
    if (!marine)
    {
        for (int side = 0; side < 2; ++side)
        {
            // Only consume a fit when the prop solver actually runs this frame.
            const bool useSurface = g_rifleData && !menuPointing && !inspecting &&
                g_riflePose.sceneryRequest && g_sceneAttachment[side].surface &&
                (side==0 ? !rightAttached && !rightCostume : !support && !heldContact && !leftGrabTarget && !leftPalmWorld);
            const CampaignFingerPose visual = AnimatedGlovePose(side, fingers,
                useSurface ? g_sceneAttachment[side].amount : 0.0f);
            if (!(side == 1 && pinch)) SolveCampaignFingers(side, visual, g_campaignDrawPose.fingerJoints[side]);
            if (side == 0 && rightAttached)
                PoseEquippedGloveThumb(visual.inputs[0], g_campaignDrawPose.fingerJoints[0]);
            if (side == 0 && rightAttached && !holdingGrenade && g_rifleSlot.item == g_campaignThumbFlick.item)
            {
                // Blend from this frame's solved pose, never from the previous flick.
                const float amount = g_campaignThumbFlick.Weight(g_rifleSlot.id, now);
                if (amount > 0)
                {
                    static const float flex[3] = {-0.19f, -0.21f, 0.15f};
                    for (int segment = 0; segment < 3; ++segment)
                    {
                        const ArmFinger& bone = g_fingers[0][0][segment];
                        if (bone.id < 0 || bone.curlAxis.Dot(bone.curlAxis) < 0.9f) continue;
                        ArmJoint& joint = g_campaignDrawPose.fingerJoints[0][0][segment];
                        joint.rotation = NormalizeArmRotation(BlendFingerRotation(joint.rotation,
                            bone.open.rotation, amount * 0.32f) * ArmAxisRotation(bone.curlAxis, flex[segment]*amount));
                    }
                }
            }
            FitFreePalm(side, visual, g_campaignDrawPose.fingerJoints[side]);
            if (side == 1 && useContact)
            {
                const ArmJoint& wrist = solvedLeft[1];
                const ArmJoint wristWorld(NormalizeArmRotation(actorInWorld * wrist.rotation),
                    ArmWorldPoint(slotWorld, wrist.point));
                const float handScale = ArmVector(slotWorld[0], slotWorld[4], slotWorld[8]).Length();
                LimitCampaignHeldFingers(skeleton, table, fingers, contact, wristWorld, handScale,
                    g_campaignDrawPose.fingerJoints[side], now);
            }
            if (useSurface)
                FitHeldScenery(side,skeleton,table,ArmVector(slotWorld[0],slotWorld[4],slotWorld[8]).Length(),
                    fingers,g_campaignDrawPose.fingerJoints[side]);
            if (side == 0 && rightAttached)
                CurlRightLowerDigits((g_riflePose.gripLevels & 0xFFFFu) / 65535.0f, g_campaignDrawPose.fingerJoints[0]);
            if(g_gouldBell.nearby)
                g_gouldBell.Finger(side,skeleton,table,side==0?solvedRight[1]:solvedLeft[1],slotWorld,
                    g_campaignDrawPose.fingerJoints[side],!menuPointing && !inspecting && !useSurface &&
                    (side==0 ? !rightAttached && !rightCostume : !pinch && !support && !heldContact &&
                     !leftGrabTarget && !leftPalmWorld && !holdingGrenade && !holdingMagazine && !combatGrab),
                    visual.inputs[side],now);
            if(g_panelContact.nearby)
                g_panelContact.Finger(side,skeleton,table,side==0?solvedRight[1]:solvedLeft[1],slotWorld,
                    g_campaignDrawPose.fingerJoints[side],!menuPointing && !inspecting && !useSurface &&
                    (side==0 ? !rightAttached && !rightCostume : !pinch && !support && !heldContact &&
                     !leftGrabTarget && !leftPalmWorld && !holdingGrenade && !holdingMagazine && !combatGrab),
                    visual.inputs[side],now);
            ApplyCampaignFingers(side, skeleton, set, fingers, g_campaignDrawPose.fingerJoints[side]);
        }
        if (!support && !holdingGrenade && !leftGrabTarget)
            menuHand = PublishCampaignMenuHand(skeleton, table, g_campaignDrawPose.fingerJoints[1], characterScale, now, menuPoints);
    }
    if (pinned && g_interfaceEnabled && menuHand)
    {
        static ULONGLONG nextPinch;
        if (now >= nextPinch)
        {
            nextPinch = now + 90;
            const ArmJoint& wrist = solvedLeft[1];
            const ArmVector mid = (menuPoints[4] + menuPoints[8]) * 0.5f;
            const ArmVector actual = ArmWorldPoint(slotWorld, wrist.point + wrist.rotation.Rotate(mid));
            char line[144];
            AppendTextFile("campaign_arms.txt", line, sprintf(line,
                "Glove pinch tick=%I64u visual=%.3f errorMm=%.2f squeeze=%.2f\n",
                now, g_gloveRail.fraction, (actual - g_gloveRail.point).Length() * 1000, leftSqueeze));
        }
    }
    if (g_interfaceEnabled && TryAcquireSRWLockExclusive(&g_forearmLock))
    {
        // Publish the inner forearm mount after the arm solve.
        const ArmVector dorsalAtWrist = g_campaignArms.gripToWrist[1].Inverse().Rotate(ArmVector(-1,0,0));
        g_forearmWorld.elbow = ArmWorldPoint(slotWorld, solvedLeft[0].point);
        g_forearmWorld.wrist = ArmWorldPoint(slotWorld, solvedLeft[1].point);
        const ArmVector gloveBack = solvedLeft[1].rotation.Rotate(dorsalAtWrist);
        // Capture the grip's mounting angle once. Roll with the sleeve bone
        // thereafter, even if the rifle changes the glove's orientation.
        static DWORD cuffItem;
        static ArmVector sleeveLocal;
        const DWORD held = support && grip->support == WeaponSupportForegrip ? g_rifleSlot.id : 0;
        if (held && (held != cuffItem || now - g_forearmWorld.tick > 250))
            sleeveLocal = solvedLeft[0].rotation.Inverse().Rotate(gloveBack);
        cuffItem = held;
        const ArmVector sleeveBack = held ? solvedLeft[0].rotation.Rotate(sleeveLocal) : gloveBack;
        g_forearmWorld.dorsal = actorInWorld.Rotate(sleeveBack);
        g_forearmWorld.radius = 0.032f * characterScale;
        g_forearmWorld.tick = now;
        g_forearmWorld.menuHandScale = menuHand ? characterScale : 0.0f;
        if (menuHand)
        {
            const ArmJoint& wrist = solvedLeft[1];
            for (int i = 0; i < kMenuHandPoints; ++i)
                g_forearmWorld.menuHand[i] = ArmWorldPoint(slotWorld, wrist.point + wrist.rotation.Rotate(menuPoints[i]));
        }
        ReleaseSRWLockExclusive(&g_forearmLock);
    }
    if (firstPerson)
    {
        if (flags != g_campaignArms.appliedFlags)
            setFlags(actorEntity, slot, g_campaignArms.appliedFlags);
        const unsigned int body = getFlags(actorEntity, 0);
        if (body & 3u)
        {
            g_firstPersonBodyFlags = body;
            g_firstPersonBodyHidden = true;
            setFlags(actorEntity, 0, body & ~3u);
        }
    }
    g_campaignDrawPose.skeleton = skeleton;
    g_campaignDrawPose.tick = now;
    g_campaignDrawPose.solvedRightWrist = solvedRight[1];
    g_campaignDrawPose.torso = torso;
    memcpy(g_campaignDrawPose.clavicle, claviclesInModel, sizeof(claviclesInModel));
    memcpy(g_campaignDrawPose.arms, relative, sizeof(relative));
    memcpy(g_campaignDrawPose.shoulders, shoulders, sizeof(shoulders));
    memcpy(g_campaignDrawPose.lower, lower, sizeof(lower));
    memcpy(g_campaignDrawPose.palmTarget, palms, sizeof(palms));
    memcpy(g_campaignDrawPose.world, slotWorld, sizeof(g_campaignDrawPose.world));
    g_campaignDrawPose.fingers = fingers;
    g_campaignDrawPose.eyeHeight = ArmWorldPoint(base, head).z;
    InterlockedExchange(&g_armPoseThread, (LONG)GetCurrentThreadId());
    LONG yawBits;
    memcpy(&yawBits, &drawYaw, sizeof(yawBits));
    InterlockedExchange(&g_armDrawYawBits, yawBits);

    if (now >= g_nextArmReport)
    {
        g_nextArmReport = now + 300;
        const ArmGetJoint current = (ArmGetJoint)table[7];
        const ArmJoint& rightHand = *current(skeleton, g_campaignArms.joints[0][2]);
        const ArmJoint& leftHand = *current(skeleton, g_campaignArms.joints[1][2]);
        const ArmVector visiblePalm = ArmWorldPoint(slotWorld, rightHand.point +
            rightHand.rotation.Rotate(rightAttached ? g_campaignArms.weaponWristToPalm[0] : g_campaignArms.wristToPalm[0]));
        const ArmVector leftPalm = ArmWorldPoint(slotWorld, leftHand.point +
            leftHand.rotation.Rotate(support ? g_campaignArms.weaponWristToPalm[1] : g_campaignArms.wristToPalm[1]));
        const float leftAlignment = (float)fabs(leftHand.rotation.axis.Dot(rotations[1].axis) + leftHand.rotation.w*rotations[1].w);
        const float leftGripX = support ? ArmLocalPoint(weapon, leftPalm).x - grip->left.point.x*weaponScale : 0.0f;
        char line[360];
        const int count = sprintf(line, "Arm targets tick=%I64u support=%d character=%.3f reach=(%.3f,%.3f) measured=%u previousGripError=%.3f leftAlignment=%.4f armed=%d leftPalmError=%.3f armRootZ=%.3f elbowRoll=(%.3f,%.3f) forearmRoll=(%.3f,%.3f) leftGripX=%.4f\n",
            now, support, ArmVector(slotWorld[0],slotWorld[4],slotWorld[8]).Length(), reach[0], reach[1], measuredReach,
            (visiblePalm - palms[0]).Length(), leftAlignment, armed, (leftPalm - palms[1]).Length(), g_campaignArms.scaledLocal[11],
            elbowRoll[0], elbowRoll[1], forearmRoll[0], forearmRoll[1], leftGripX);
        AppendTextFile("campaign_arms.txt", line, count);
        TraceCampaignTorso(skeleton, table, stockSlotWorld, base, drawYaw, now);
    }
    return true;
}


