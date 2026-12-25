// Opt-in first-person rifle test for the verified SDK campaign build.
typedef void* (*RifleGetObject)(void*);
typedef void* (*RifleGetItem)(void*, void*);
typedef void (*RiflePlayerView)(void*, const void*);
typedef void (*RifleAttachmentUpdate)(void*, void*);
typedef const float* (*RifleEntityWorld)(void*);
typedef const float* (*RifleSlotWorld)(void*, int);
typedef const float* (*RifleSlotLocal)(void*, int, bool);
typedef void (*RifleSetEntityWorld)(void*, const float*, int);
typedef unsigned int (*RifleGetSlotFlags)(void*, int);
typedef void (*RifleSetSlotFlags)(void*, int, unsigned int);
typedef float* (*RifleHelperPos)(void*, float*, int, const char*, bool, bool);

struct RiflePoseSample
{
    ULONGLONG tick;
    float matrix[12];
    DWORD handFlags, gripLevels;
    float hands[14];
    ULONGLONG receiverTick;
    float head[3];
    volatile LONG stanceSample;
    ULONGLONG bodyTick;
    float body[4];
    DWORD gripItem;
    float gripOffset[3];
    DWORD supportingItem;
    DWORD supportStyle;
    float roomTurnYaw;
    DWORD hasRoomTurnYaw;
    volatile LONG64 vehicleSeatSample;
    volatile LONG64 headContact;
    DWORD fingerInputs[2]; // Right, left. Each digit has eight value bits and one validity bit.
    DWORD standingEyeCm;
    volatile LONG sequenceState;
    ULONGLONG opticTick;
    float opticOffset[3], opticDiameter;
    DWORD opticKind;
    volatile LONG scopeViewRequest;
    volatile LONG64 heldGrabSample; // Tick in the high word, native entity ID in the low word.
    ULONGLONG menuHandTick;
    float menuHandPoints[kMenuHandPoints][3]; // wrist, then four points for each digit
    float menuPointingLine[2][3]; // extended index tip and direction
    ULONGLONG menuMountTick;
    DWORD menuMountItem, menuMountHelpers;
    float menuMounts[5][3]; // sight, barrel, underbarrel, selector, magazine in tracked-grip space
    DWORD scarabReloadAmmo; // Bolt open, magazine out, Nova, then capacity, total in weapon and reserve.
    DWORD scarabReloadItem, scarabReloadCommand;
    ULONGLONG scarabSampleTick;
    DWORD scarabSampleItem, inventoryPropMask;
    float inventoryPropTransforms[4][12]; // Slot 0: native fit words 0..6, bridge visual owner at word 7.
    DWORD ejectedPropItem, beltGrenadeCount;
    ULONGLONG scarabBoltTick;
    DWORD scarabBoltItem;
    float scarabBoltOffset[3];
    float scarabBoltProgress;
    DWORD scarabBoltGripItem;
    DWORD slideAck, dockItem;
    float dockHalf[3], dockCenter[3], dockRotation[4];
    DWORD sliderContact, visualGesture;
    DWORD sceneryRequest; volatile LONG guidedTick;
    volatile LONG64 sceneryContact;
    float reflexTarget[3]; // Glass to predicted surface, OpenXR axes in weapon space.
    DWORD reflexReserved;
};
C_ASSERT(sizeof(RiflePoseSample) == 984);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, guidedTick) == 956);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, reflexTarget) == 968);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, sceneryContact) == 960);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, sliderContact) == 944);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, visualGesture) == 948);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, slideAck) == 896);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, dockRotation) == 928);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, menuHandPoints) == 280);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, menuPointingLine) == 532);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, menuMounts) == 576);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, scarabReloadAmmo) == 636);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, scarabReloadItem) == 640);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, scarabReloadCommand) == 644);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, scarabSampleTick) == 648);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, scarabSampleItem) == 656);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, inventoryPropTransforms) == 664);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, inventoryPropTransforms) + 7 * sizeof(float) == 692);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, ejectedPropItem) == 856);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, beltGrenadeCount) == 860);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, scarabBoltTick) == 864);
C_ASSERT(FIELD_OFFSET(RiflePoseSample, scarabBoltProgress) == 888);
static const DWORD g_freeRightHand = 1u << 7;
static const DWORD g_releaseItem = 1u << 31;
static const DWORD g_rifleMenuPointing = 1u << 26;
static const DWORD g_rifleLeftSalute = 1u << 27;
static const DWORD g_rifleScarabReload = 1u << 28;
static const DWORD g_rifleHoldingMagazine = 1u << 29;
static const DWORD g_rifleLeftPinch = 1u << 30; // Render only. Never synthesize a grip input.
static const DWORD g_rifleHandsOnly = 32;
static const DWORD g_rifleHoldingGrenade = 64;

static unsigned char *g_rifleGame, *g_rifleEntities;
static PVOID volatile* g_riflePlayerViewSlot;
static PVOID volatile* g_rifleAttachmentSlot;
static RifleAttachmentUpdate g_rifleOriginalAttachment;
static volatile LONG64 g_rifleActiveAttachment, g_campaignPropAttachment;
static volatile LONG g_loggedRifleAttachment;
static RiflePlayerView g_rifleOriginalView;
static HANDLE g_rifleMap, g_rifleMutex;
static PVOID volatile* g_handActionTraceSlot;
static RiflePoseSample* g_rifleData;
static ULONGLONG g_nextRifleOpen, g_nextRifleReport;
static ULONGLONG g_nextStanceSample;
static RiflePoseSample g_riflePose;

static void TraceStockHandAction(void* input, const char* const* action, int activation, float value)
{
    if (action && *action && (activation == 1 || activation == 2) &&
        (strstr(*action, "grenade") || !strcmp(*action, "special")))
    {
        char line[120];
        const int count = sprintf(line, "Stock hand action %s mode=%d\n", *action, activation);
        AppendTextFile("quest_movement.txt", line, count);
    }
    typedef void (*StockAction)(void*, const char* const*, int, float);
    ((StockAction)(g_rifleGame + 0x929D0))(input, action, activation, value);
}

struct WeaponGrip;
struct TrackedRifleSlot
{
    void* item;
    void* entity;
    DWORD id, stockFlags, appliedFlags;
    const WeaponGrip* grip;
    const float (*supportCurl)[3];
    float stock[12];
    float applied[12], world[12];
    float muzzle[3];
    ULONGLONG viewTick;
    DWORD magnifier;
    bool sniperScope;
    bool visualOnly;
    bool swarmAim;
};
static TrackedRifleSlot g_rifleSlot;
static ULONGLONG g_lastCampaignShot;
static void* g_campaignShotWeapon;

static bool CampaignWeaponAuditEnabled()
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-weapon-audit") != NULL;
    return enabled;
}

static bool ReadRiflePose(ULONGLONG& now)
{
    if (!g_rifleData && now >= g_nextRifleOpen)
    {
        g_nextRifleOpen = now + 250;
        g_rifleMap = OpenFileMappingA(FILE_MAP_WRITE, FALSE, "Local\\Crysis2-ArmsVehicle-Rifle-Scene21");
        if (g_rifleMap)
        {
            g_rifleData = (RiflePoseSample*)MapViewOfFile(g_rifleMap, FILE_MAP_WRITE, 0, 0, sizeof(RiflePoseSample));
            if (!g_rifleData) { CloseHandle(g_rifleMap); g_rifleMap = NULL; }
        }
    }
    if (!g_rifleData || !g_rifleMutex) return false;
    const DWORD held = WaitForSingleObject(g_rifleMutex, 0);
    if (held == WAIT_OBJECT_0)
    {
        g_riflePose = *g_rifleData;
        ReleaseMutex(g_rifleMutex);
    }
    else if (held == WAIT_ABANDONED)
    {
        g_riflePose.tick = 0;
        ReleaseMutex(g_rifleMutex);
    }
    // The input publisher can write a new sample while we acquire the shared snapshot.
    now = GetTickCount64();
    if (!g_riflePose.tick || g_riflePose.tick > now || now - g_riflePose.tick > 150) return false;
    if (g_riflePose.handFlags & g_rifleHandsOnly) return (g_riflePose.handFlags & 1) != 0;
    const float* matrix = g_riflePose.matrix;
    for (int i = 0; i < 12; ++i)
        if (!(fabs(matrix[i]) <= (i % 4 == 3 ? 1.8f : 1.001f))) return false;
    for (int column = 0; column < 3; ++column)
    {
        const float length = matrix[column] * matrix[column] + matrix[column + 4] * matrix[column + 4] +
            matrix[column + 8] * matrix[column + 8];
        if (!(length > 0.98f && length < 1.02f)) return false;
    }
    return true;
}

static void* RifleGameFramework()
{
    ULONG_PTR game = 0;
    if (!SafePeek(g_rifleGame + 0xA18BB0, &game) || !game) return NULL;
    const ULONG_PTR* table = *(const ULONG_PTR**)game;
    return ((RifleGetObject)table[0x70 / 8])((void*)game);
}

static void* RifleClientActor()
{
    void* framework = RifleGameFramework();
    if (!framework) return NULL;
    const ULONG_PTR* table = *(const ULONG_PTR**)framework;
    return ((RifleGetObject)table[0x238 / 8])(framework);
}

static bool CampaignSeatHasWeapons(void* seat)
{
    // Match CryAction's GetWeaponCount script binding before reading the seat actions.
    static const unsigned char signature[] = {
        0x48, 0x8B, 0xA8, 0xE8, 0x00, 0x00, 0x00, 0x48, 0x89, 0x7C, 0x24, 0x60,
        0x48, 0x8B, 0xB8, 0xE0, 0x00, 0x00, 0x00
    };
    static const unsigned char* actionModule = (const unsigned char*)GetModuleHandleA("CryAction.dll");
    static const bool layoutKnown = actionModule && !memcmp(actionModule + 0x63064, signature, sizeof(signature));
    if (!layoutKnown) return false;

    ULONG_PTR begin, end;
    const unsigned char* byteSeat = (const unsigned char*)seat;
    if (!SafePeek(byteSeat + 0xE0, &begin) || !SafePeek(byteSeat + 0xE8, &end) ||
        !begin || end <= begin || end - begin > 32 * 16 || ((end - begin) % 16)) return false;

    const int weaponActionType = *(const int*)(actionModule + 0x4A2D24);
    for (ULONG_PTR entry = begin; entry < end; entry += 16)
    {
        ULONG_PTR action, table, getType;
        if (!SafePeek((void*)entry, &action) || !action ||
            !SafePeek((void*)action, &table) || !table ||
            !SafePeek((void*)(table + 0x10), &getType) || !getType) continue;
        if (((int (*)(void*))getType)((void*)action) == weaponActionType) return true;
    }
    return false;
}

static CampaignVehicleSeat ReadCampaignVehicleSeat(void* actor)
{
    const ULONG_PTR* actorTable = *(const ULONG_PTR**)actor;
    if (actorTable[0x2c8 / 8] != (ULONG_PTR)(g_rifleGame + 0x1e5f0)) return CampaignOnFoot;
    void* vehicle = ((RifleGetObject)actorTable[0x2c8 / 8])(actor);
    if (!vehicle) return CampaignOnFoot;

    const DWORD actorId = *(const DWORD*)((const unsigned char*)actor + 0x10);
    const ULONG_PTR* vehicleTable = *(const ULONG_PTR**)vehicle;
    void* seat = ((void* (*)(void*, DWORD))vehicleTable[0x1b0 / 8])(vehicle, actorId);
    if (!seat) return CampaignPassenger;
    const ULONG_PTR* seatTable = *(const ULONG_PTR**)seat;
    if (((bool (*)(void*))seatTable[0x68 / 8])(seat))
        return CampaignSeatHasWeapons(seat) ? CampaignArmedDriver : CampaignDriver;
    if (((bool (*)(void*))seatTable[0x70 / 8])(seat)) return CampaignGunner;
    return CampaignPassenger;
}

static void* CampaignVehicleById(DWORD id)
{
    // The linked-vehicle getter resolves the entity id through these two stock slots.
    static const unsigned char lookup[] = {
        0xFF,0x92,0xF8,0x00,0x00,0x00,0x8B,0x13,0x4C,0x8B,0x00,0x48,0x8B,0xC8,0x41,0xFF,0x50,0x60
    };
    if (!id || memcmp(g_rifleGame + 0xA045, lookup, sizeof(lookup))) return NULL;
    void* framework = RifleGameFramework();
    if (!framework) return NULL;
    const ULONG_PTR* frameworkTable = *(const ULONG_PTR**)framework;
    void* system = ((RifleGetObject)frameworkTable[0xF8 / 8])(framework);
    if (!system) return NULL;
    const ULONG_PTR* systemTable = *(const ULONG_PTR**)system;
    return ((void* (*)(void*, DWORD))systemTable[0x60 / 8])(system, id);
}

static bool CampaignVehicleCanEnter(void* vehicle, DWORD actorId)
{
    // CryAction's Vehicle.IsUsable binding returns the native free seat for this actor.
    static const unsigned char query[] = {0x41,0xFF,0x90,0x18,0x01,0x00,0x00,0x66,0x0F,0x6E,0xC0};
    static const unsigned char* action = (const unsigned char*)GetModuleHandleA("CryAction.dll");
    static const bool known = action && !memcmp(action + 0x5D6B1, query, sizeof(query));
    if (!known || !vehicle || !actorId) return false;
    const ULONG_PTR* table = *(const ULONG_PTR**)vehicle;
    return ((int (*)(void*, DWORD))table[0x118 / 8])(vehicle, actorId) > 0;
}

static const char* CampaignEntityClass(void* entity)
{
    ULONG_PTR entityTable, entityClassTable;
    if (!entity || !SafePeek(entity, &entityTable) || entityTable != (ULONG_PTR)(g_rifleEntities + 0xC9680)) return "";
    const ULONG_PTR getClass = ((const ULONG_PTR*)entityTable)[3];
    if (getClass != (ULONG_PTR)(g_rifleEntities + 0x904F0)) return "";
    void* entityClass = ((RifleGetObject)getClass)(entity);
    if (!entityClass || !SafePeek(entityClass, &entityClassTable) || !entityClassTable) return "";
    typedef const char* (*GetClassName)(void*);
    ULONG_PTR getName;
    if (!SafePeek((const ULONG_PTR*)entityClassTable + 2, &getName) || !getName) return "";
    const char* name = ((GetClassName)getName)(entityClass);
    return name ? name : "";
}

static const char* CampaignItemClass(void* item)
{
    ULONG_PTR entity;
    return item && SafePeek((unsigned char*)item + 0x18, &entity) ? CampaignEntityClass((void*)entity) : "";
}

static bool IsCampaignGrenadeItem(const char* name)
{
    return !_stricmp(name, "FragGrenades") || !_stricmp(name, "FlashBangGrenades") || !_stricmp(name, "SmokeGrenades");
}

static void* CampaignItemById(DWORD id)
{
    ULONG_PTR system, table, method;
    if (!id || !SafePeek(g_rifleGame + 0xA2E938, &system) || !system ||
        !SafePeek((void*)system, &table) || !table || !SafePeek((void*)(table + 0xA8), &method) || !method) return NULL;
    return ((void* (*)(void*, DWORD))method)((void*)system, id);
}

static void* CampaignGrenadeMode(void* item)
{
    if (!item || *(void**)item != g_rifleGame + 0x81AF28) return NULL;
    void* fireMode = *(void**)((unsigned char*)item + 0x6C0);
    return fireMode && *(void**)fireMode == g_rifleGame + 0x813958 ? fireMode : NULL;
}

static int CampaignGrenadeAmmo(void* inventory, void* mode)
{
    if (!inventory || !mode) return 0;
    const ULONG_PTR* modeTable = *(const ULONG_PTR**)mode;
    void* ammoClass = ((RifleGetObject)modeTable[52])(mode);
    const ULONG_PTR* inventoryTable = *(const ULONG_PTR**)inventory;
    return ammoClass ? ((int (*)(void*, void*))inventoryTable[0x228 / 8])(inventory, ammoClass) : 0;
}

// IFireMode's type is separate from its index, which can change with attachments.
static unsigned int CampaignHudFireMode(void* fireMode)
{
    const ULONG_PTR* methods = *(const ULONG_PTR**)fireMode;
    const char* type = ((const char* (*)(void*))methods[51])(fireMode);
    if (!type) return 0;
    if (!_stricmp(type, "Single") || !_stricmp(type, "Shotgun")) return 1;
    if (!_stricmp(type, "Burst")) return 2;
    if (!_stricmp(type, "Automatic") || !_stricmp(type, "Rapid") || !_stricmp(type, "AutomaticShotgun")) return 3;
    if (!_stricmp(type, "Charge") || !_stricmp(type, "LTagSingle")) return 4;
    return 0;
}

// Cosmetic response to a confirmed HUD change, independent of any physical binding.
struct CampaignThumbFlick
{
    void* item;
    DWORD id;
    int mode;
    ULONGLONG sample, start;
    void Observe(void* current, DWORD currentId, int value, ULONGLONG now)
    {
        const bool same = current && currentId && current == item && currentId == id &&
            sample && now >= sample && now - sample < 210;
        if (!same) start = 0;
        else if (value != mode)
        {
            start = now;
            if (CampaignWeaponAuditEnabled())
            {
                char line[125];
                AppendTextFile("weapon-audit.log", line, sprintf(line,
                    "VR thumb flick tick=%I64u item=%u previous=%d current=%d\n", now, currentId, mode, value));
            }
        }
        item = current;
        id = currentId;
        mode = value;
        sample = now;
    }

    float Weight(DWORD currentId, ULONGLONG now) const
    {
        if (!start || currentId != id || now < start || now - start >= 245) return 0;
        const float ms = (float)(now - start);
        const float t = ms < 80 ? ms / 80 : (245 - ms) / 165;
        return t*t*(3 - 2*t);
    }
};
static CampaignThumbFlick g_campaignThumbFlick = {};
#include "CampaignInventoryProfiles.h"
static unsigned g_inventoryIndex;
static bool InventoryShapeAvailable(unsigned index);
static void* g_scarabReloadItem;
static DWORD g_scarabReloadAmmo;
static const DWORD g_scarabMagazineOut = 1u << 30;
static const DWORD g_scarabBoltOpen = 1u << 31;
static const DWORD g_manualReloadNova = 1u << 29;

static bool IsNovaReloadItem(void* item)
{
    return kInventoryProfiles[CampaignInventoryIndex(CampaignItemClass(item))].layout == InventoryCompact;
}
static bool NovaReloadModelAvailable();

#include "ScarabMagazine.h"
static DWORD g_scarabSlideAck;
static void StartScarabDiscardEffect(DWORD itemId);
#include "Mechanical.inl"
#include "ScarabAmmo.h"

static void PublishCampaignEquipment(void* actor, void* item, DWORD beltItem, LONG64 now, bool trackedReload = false)
{
    if (!g_interfaceEnabled) return;
    static LONG64 next;
    static DWORD previousRequest;
    const DWORD request = trackedReload && (g_riflePose.handFlags & g_rifleScarabReload)
        ? g_riflePose.scarabReloadCommand : 0;
    // A new UI transaction needn't wait for the next HUD refresh.
    // Never publish a previous item's glove profile during a quick switch.
    static DWORD lastInventoryId;
    const DWORD currentId = item ? *(const DWORD*)((const unsigned char*)item + 0x10) : 0;
    const bool changedItem = currentId != lastInventoryId;
    if (!changedItem && now < next && (!request || request == previousRequest)) return;
    lastInventoryId = currentId;
    const unsigned previousProfile = g_inventoryIndex;
    g_inventoryIndex = 0;
    previousRequest = request;
    next = now + 65;
    g_scarabReloadItem = NULL;
    g_scarabReloadAmmo = 0;

    LONG64 ammo = 0;
    LONG64 suit = 0;
    int belt = 0;
    int minRecharge = -1;
    unsigned int modes = 0;
    int displayedMode = -1;
    const ULONG_PTR* actorTable = *(const ULONG_PTR**)actor;
    void* inventory = ((RifleGetObject)actorTable[0x1D0 / 8])(actor);
    if (inventory && beltItem) belt = CampaignGrenadeAmmo(inventory, CampaignGrenadeMode(CampaignItemById(beltItem)));
    // Method order verified against the game's GetAmmoCount and GetNanoSuitEnergy script bindings.
    if (item && inventory)
    {
        const ULONG_PTR* itemTable = *(const ULONG_PTR**)item;
        void* weapon = ((RifleGetObject)itemTable[0x270 / 8])(item);
        if (weapon)
        {
            const ULONG_PTR* table = *(const ULONG_PTR**)weapon;
            const int mode = ((int (*)(void*))table[0x100 / 8])(weapon);
            void* fireMode = ((void* (*)(void*, int))table[0xF0 / 8])(weapon, mode);
            if (fireMode)
            {
                const ULONG_PTR* methods = *(const ULONG_PTR**)fireMode;
                int magazine = ((int (*)(void*))methods[0x60 / 8])(fireMode);
                const int capacity = ((int (*)(void*))methods[0x68 / 8])(fireMode);
                int reserve = ReadManualReloadReserve(inventory, fireMode, CampaignGrenadeAmmo(inventory, fireMode));
                if (CampaignWeaponAuditEnabled())
                {
                    static void* lastMode;
                    static int lastMagazine = -1;
                    if (fireMode != lastMode || magazine != lastMagazine)
                    {
                        lastMode = fireMode;
                        lastMagazine = magazine;
                        const char* type = ((const char* (*)(void*))methods[51])(fireMode);
                        const void* parameters = *(const void**)((const unsigned char*)fireMode + 0x10);
                        const char* helper = parameters ? *(const char* const*)parameters : NULL;
                        char line[180];
                        AppendTextFile("weapon-audit.log", line, sprintf(line,
                            "Fire mode tick=%I64d index=%d type=%.24s helper=%.32s magazine=%d reserve=%d\n",
                            now, mode, type ? type : "", helper ? helper : "", magazine, reserve));
                    }
                }
                if (capacity > 0 && magazine >= 0 && reserve >= 0 && belt >= 0)
                {
                    const char* itemClass = CampaignItemClass(item);
                    const unsigned index = CampaignInventoryIndex(itemClass);
                    const CampaignInventoryProfile& profile = kInventoryProfiles[index];
                    const bool trackedProfile = profile.layout == InventoryTracked && InventoryShapeAvailable(index);
                    const bool nova = profile.layout == InventoryCompact && NovaReloadModelAvailable();
                    if ((trackedProfile || nova) && capacity >= 5 && capacity <= 100 && magazine <= capacity + 1)
                    {
                        const char* type = ((const char* (*)(void*))methods[51])(fireMode);
                        if (type && (!_stricmp(type, "Single") || !_stricmp(type, "Burst") ||
                            !_stricmp(type, "Rapid") || !_stricmp(type, "Automatic")) &&
                            (nova || profile.embedded || ReadCampaignMagazineMesh(item)))
                        {
                            const DWORD state = UpdateScarabAmmo(item, weapon, inventory, fireMode, capacity,
                                trackedReload, magazine, reserve);
                            // Cover both the transition and the stock animation retries.
                            // Return to normal HUD cadence once its startup window passes.
                            static void* emptyOwner;
                            static LONG64 watchUntil;
                            if (trackedProfile && trackedReload && (g_riflePose.handFlags & g_rifleScarabReload))
                            {
                                if (magazine > 0) emptyOwner = NULL;
                                else if (emptyOwner != item) { emptyOwner = item; watchUntil = now + 1600; }
                                if ((magazine > 0 && magazine <= 2 && !state) || (!magazine && now < watchUntil))
                                    next = now + 10;
                            }
                            g_scarabReloadItem = item;
                            g_inventoryIndex = index;
                            g_scarabReloadAmmo = state | (nova ? g_manualReloadNova : 0u) |
                                (DWORD)(capacity << 20) | (DWORD)(magazine << 10) | (DWORD)min(reserve, 1023);
                        }
                    }
                    ammo = (now << 26) | ((LONG64)min(belt, 63) << 20) |
                        ((LONG64)min(reserve, 1023) << 10) | min(magazine, 1023);
                    modes = CampaignHudFireMode(fireMode);
                    if (trackedProfile && modes) displayedMode = mode;
                }
            }
        }
    }

    if (CampaignWeaponAuditEnabled() && (previousProfile != g_inventoryIndex || changedItem))
    {
        char line[154];
        AppendTextFile("campaign_rifle.txt", line, sprintf(line,
            "VR inventory class=%.36s profile=%.24s id=%u tick=%I64d\n", CampaignItemClass(item),
            g_inventoryIndex ? kInventoryProfiles[g_inventoryIndex].name : "default", currentId, now));
    }
    g_campaignThumbFlick.Observe(displayedMode >= 0 ? item : NULL,
        displayedMode >= 0 ? *(const DWORD*)((const unsigned char*)item + 0x10) : 0, displayedMode, now);
    if (g_rifleData)
    {
        const DWORD lock = WaitForSingleObject(g_rifleMutex, 0);
        if (lock == WAIT_OBJECT_0 || lock == WAIT_ABANDONED)
        {
            g_rifleData->scarabSampleTick = now;
            g_rifleData->scarabSampleItem = g_scarabReloadItem
                ? *(const DWORD*)((const unsigned char*)g_scarabReloadItem + 0x10) : 0;
            g_rifleData->scarabReloadAmmo = g_scarabReloadAmmo;
            g_rifleData->slideAck = g_scarabSlideAck;
            g_rifleData->beltGrenadeCount = (DWORD)max(belt, 0);
            ReleaseMutex(g_rifleMutex);
        }
        // One missed 65 ms publication would exceed the bridge's 125 ms
        // freshness limit. Retry on the next frame without blocking rendering.
        else if (trackedReload) next = now;
    }

    if (((int (*)(void*))actorTable[0x250 / 8])(actor) == 1 && ((bool (*)(void*))actorTable[0x390 / 8])(actor))
    {
        const unsigned char* energy = (const unsigned char*)((RifleGetObject)actorTable[0x3A0 / 8])(actor);
        if (energy)
        {
            // The shipped GetNanoSuitMode and GetNanoSuitEnergy script bindings read these fields.
            const unsigned int mode = *(const unsigned int*)(energy + 0x90);
            if (mode == 1 || mode == 2) modes |= mode << 3;
            const unsigned char* vision = (const unsigned char*)((RifleGetObject)actorTable[0x388 / 8])(actor);
            // The game's NanoSuit:NanoVision check returns on for vision mode 1.
            if (vision && *(const unsigned int*)(vision + 0x48) == 1) modes |= 32;
            const float percent = *(const float*)(energy + 0x98);
            const float reserve = *(const float*)(energy + 0xDC);
            if (percent >= 0.0f && percent <= 100.5f)
            {
                const int rounded = min(100, (int)(percent + 0.5f));
                // The stock Energy HUD compares the rounded charge to this suit threshold.
                if (reserve >= 0.0f && reserve <= 100.0f) minRecharge = (int)(reserve + 0.5f);
                const bool lowEnergy = rounded == 0 || rounded < minRecharge;
                suit = (now << 8) | (lowEnergy ? 0x80 : 0) | rounded;
            }
        }
    }
    InterlockedExchange64(&g_interfaceState->ammunition, ammo);
    InterlockedExchange64(&g_interfaceState->suitEnergy, suit);
    InterlockedExchange64(&g_interfaceState->modes, (now << 6) | modes);
    static const bool trace = strstr(GetCommandLineA(), "-vr-interface-trace") != NULL;
    static LONG64 previousAmmo = -1, previousSuit = -1;
    static unsigned int previousModes = (unsigned int)-1;
    if (trace && ((ammo & 0x3FFFFFF) != previousAmmo || (suit & 0xFF) != previousSuit || modes != previousModes))
    {
        previousAmmo = ammo & 0x3FFFFFF;
        previousSuit = suit & 0xFF;
        previousModes = modes;
        char line[180];
        const int count = sprintf(line, "VR equipment clip=%d reserve=%d belt=%d energy=%d fire=%u suit=%u nano=%u lowEnergy=%d rechargeAt=%d\n",
            ammo ? (int)(ammo & 0x3FF) : -1, ammo ? (int)((ammo >> 10) & 0x3FF) : -1,
            ammo ? (int)((ammo >> 20) & 0x3F) : -1, suit ? (int)(suit & 0x7F) : -1,
            modes & 7, (modes >> 3) & 3, (modes >> 5) & 1, (suit & 0x80) != 0, minRecharge);
        AppendTextFile("vr_interface_native.txt", line, count);
    }
}

static DWORD FindCampaignGrenades(void* actor, const char* selected, ULONGLONG now)
{
    static ULONGLONG next;
    static void* lastActor;
    static DWORD available;
    static char previous[520];
    if (actor == lastActor && now < next) return available;
    lastActor = actor;
    next = now + 200;
    available = 0;
    unsigned char* action = (unsigned char*)GetModuleHandleA("CryAction.dll");
    ULONG_PTR environment, entitySystem;
    if (!action || !SafePeek(action + 0x4E2B68, &environment) || !environment ||
        !SafePeek((void*)(environment + 0x98), &entitySystem) || !entitySystem) return false;
    const ULONG_PTR* entities = *(const ULONG_PTR**)entitySystem;
    const ULONG_PTR* actorTable = *(const ULONG_PTR**)actor;
    void* inventory = ((RifleGetObject)actorTable[0x1D0 / 8])(actor);
    if (!inventory) return false;
    const ULONG_PTR* items = *(const ULONG_PTR**)inventory;
    typedef int (*GetCount)(void*);
    typedef DWORD (*GetItemId)(void*, int);
    typedef void* (*GetEntity)(void*, DWORD);
    const int count = ((GetCount)items[0x138 / 8])(inventory);
    char line[520];
    int written = g_handActionTraceSlot ? sprintf(line, "Test inventory count=%d selected=%.42s", count, selected) : 0;
    int priority = 0;
    for (int i = 0; i < min(count, 64); ++i)
    {
        const DWORD id = ((GetItemId)items[0x160 / 8])(inventory, i);
        void* entity = ((GetEntity)entities[0x50 / 8])((void*)entitySystem, id);
        const char* name = CampaignEntityClass(entity);
        if (IsCampaignGrenadeItem(name))
        {
            const int candidate = !_stricmp(name, selected) ? 3 : !_stricmp(name, "FragGrenades") ? 2 : 1;
            if (candidate > priority && CampaignGrenadeAmmo(inventory, CampaignGrenadeMode(CampaignItemById(id))) > 0)
            {
                priority = candidate;
                available = id;
            }
        }
        if (g_handActionTraceSlot && i < 7) written += sprintf(line + written, " %.42s", name);
    }
    if (g_handActionTraceSlot) written += sprintf(line + written, " hasGrenadeAmmo=%d", available != 0);
    if (g_handActionTraceSlot && strcmp(previous, line))
    {
        strcpy(previous, line);
        line[written++] = '\n';
        AppendTextFile("quest_movement.txt", line, written);
    }
    return available;
}

static void MakeRifleBase(const float* view, float* output)
{
    const float x = view[3], y = view[4], z = view[5], w = view[6];
    const float level[12] = {
        1 - 2 * (y*y + z*z), 2 * (x*y - w*z), 2 * (x*z + w*y), view[0],
        2 * (x*y + w*z), 1 - 2 * (x*x + z*z), 2 * (y*z - w*x), view[1],
        2 * (x*z - w*y), 2 * (y*z + w*x), 1 - 2 * (x*x + y*y), view[2]
    };
    memcpy(output, level, sizeof(level));
    LevelCampaignCamera(output);
}

// Retain the pre-shot camera position and heading relative to the player.
struct CampaignFiringHeading
{
    void* actor;
    void* weapon;
    ULONGLONG referenceTick, correctionTick;
    float viewOffset, localX, localY;
    float targetYaw, targetX, targetY, sourcePosition[3];
    bool recovering;
};
static CampaignFiringHeading g_campaignFiringHeading;

static float WrapCampaignAngle(float angle)
{
    return (float)atan2(sin(angle), cos(angle));
}

static void ApplyCampaignFiringHeading(float* camera)
{
    const CampaignFiringHeading& heading = g_campaignFiringHeading;
    const ULONGLONG now = GetTickCount64();
    if (!heading.correctionTick || now - heading.correctionTick > 75 ||
        fabs(camera[3] - heading.sourcePosition[0]) > 0.22f ||
        fabs(camera[7] - heading.sourcePosition[1]) > 0.22f ||
        fabs(camera[11] - heading.sourcePosition[2]) > 0.20f) return;
    // Camera effects can be added after Player::PostUpdateView.
    const float difference = WrapCampaignAngle(heading.targetYaw - (float)atan2(camera[1], camera[5]));
    if (!(fabs(difference) <= 0.75f)) return;
    const float s = (float)sin(difference), c = (float)cos(difference);
    for (int i = 0; i < 3; ++i)
    {
        const float x = camera[i], y = camera[i + 4];
        camera[i] = c*x + s*y;
        camera[i + 4] = c*y - s*x;
    }
    camera[3] = heading.targetX;
    camera[7] = heading.targetY;
}

static void UpdateCampaignFiringHeading(void* actor, void* weapon, const float* actorWorld, float* view, ULONGLONG now)
{
    CampaignFiringHeading& heading = g_campaignFiringHeading;
    heading.correctionTick = 0;
    if (!weapon || !actorWorld || fabs(view[3] - actorWorld[3]) > 0.8f ||
        fabs(view[7] - actorWorld[7]) > 0.8f ||
        !(view[11] - actorWorld[11] >= 0.25f && view[11] - actorWorld[11] <= 2.25f))
    {
        heading.referenceTick = 0;
        heading.recovering = false;
        return;
    }

    const float yaw = (float)atan2(view[1], view[5]);
    const float bodyYaw = (float)atan2(actorWorld[1], actorWorld[5]);
    const float offset = WrapCampaignAngle(yaw - bodyYaw);
    const float c = (float)cos(bodyYaw), s = (float)sin(bodyYaw);
    const float x = view[3] - actorWorld[3], y = view[7] - actorWorld[7];
    const bool freshShot = g_campaignShotWeapon == weapon && g_lastCampaignShot && now - g_lastCampaignShot <= 340;
    const bool sameView = heading.actor == actor && heading.weapon == weapon &&
        heading.referenceTick && now - heading.referenceTick <= 100;
    float targetX = heading.localX*c + heading.localY*s;
    float targetY = heading.localY*c - heading.localX*s;
    const float lateral = fabs(targetX - x) + fabs(targetY - y);
    const float angular = fabs(WrapCampaignAngle(heading.viewOffset - offset));

    // A shotgun's camera animation can stay off-center after the trigger is
    // released. Keep the reference until the animation settles or the view changes.
    const bool displaced = lateral > 0.012f || angular > 0.009f;
    heading.recovering = sameView && (freshShot || (heading.recovering && displaced)) &&
        lateral <= 0.45f && angular <= 0.70f;
    heading.actor = actor;
    heading.weapon = weapon;
    heading.referenceTick = now;
    if (!heading.recovering)
    {
        heading.viewOffset = offset;
        heading.localX = x*c - y*s;
        heading.localY = x*s + y*c;
        return;
    }
    heading.targetYaw = bodyYaw + heading.viewOffset;
    heading.targetX = actorWorld[3] + targetX;
    heading.targetY = actorWorld[7] + targetY;
    for (int i = 0; i < 3; ++i) heading.sourcePosition[i] = view[i*4 + 3];
    heading.correctionTick = now;
    ApplyCampaignFiringHeading(view);
}

static void WorldToRifleLocal(const float* base, const float* world, float* output)
{
    for (int row = 0; row < 3; ++row)
    {
        for (int column = 0; column < 3; ++column)
            output[row*4 + column] = base[row] * world[column] + base[row + 4] * world[4 + column] +
                base[row + 8] * world[8 + column];
        output[row*4 + 3] = base[row] * (world[3] - base[3]) + base[row + 4] * (world[7] - base[7]) +
            base[row + 8] * (world[11] - base[11]);
    }
}

static bool SameRifleMatrix(const float* a, const float* b)
{
    for (int i = 0; i < 12; ++i)
        if (!(fabs(a[i] - b[i]) < 0.0001f)) return false;
    return true;
}

static void* FindCampaignNamedEntity(const char* name);
#include "CampaignArms.h"

static void PublishWeaponSupport(ULONGLONG now, DWORD item, const WeaponGrip* grip)
{
    if (!g_rifleData) return;
    const DWORD held = WaitForSingleObject(g_rifleMutex, 0);
    if (held == WAIT_OBJECT_0)
    {
        const WeaponSupportStyle style = grip ? grip->support : WeaponSupportNone;
        const bool available = style != WeaponSupportNone;
        g_rifleData->receiverTick = available ? now : 0;
        g_rifleData->gripItem = available ? item : 0;
        g_rifleData->supportStyle = style;
        if (available)
        {
            const ArmVector offset = (grip->left.point - grip->right.point) * g_rifleModelScale;
            // The aim pose in the OpenXR bridge uses right, up, and backward.
            g_rifleData->gripOffset[0] = offset.x;
            g_rifleData->gripOffset[1] = offset.z;
            g_rifleData->gripOffset[2] = -offset.y;
        }
        ReleaseMutex(g_rifleMutex);
    }
    else if (held == WAIT_ABANDONED) ReleaseMutex(g_rifleMutex);
}

struct CampaignHeadRay
{
    void* foreignData;
    int foreignId;
    void* callback;
    ArmVector origin, direction;
    int entities;
    unsigned int flags;
    void* hit;
    int maxHits;
    void* cachedHit;
    int skipCount;
    void** skip;
};
C_ASSERT(sizeof(CampaignHeadRay) == 0x60);
C_ASSERT(FIELD_OFFSET(CampaignHeadRay, skip) == 0x58);
typedef int (*CampaignRayIntersection)(void*, const CampaignHeadRay*, const char*, int);
static volatile LONG64 g_headClearance, g_headClearanceTick;
static bool g_reportedHeadRay;
static CampaignContact g_headContact, g_weaponContact, g_handContact[2];
static void* g_contactActor;

static void ResetCampaignContacts()
{
    if (!g_headContact.tick && !g_weaponContact.tick && !g_handContact[0].tick && !g_handContact[1].tick)
        return;
    g_headContact.Reset();
    g_weaponContact.Reset();
    g_handContact[0].Reset();
    g_handContact[1].Reset();
    InterlockedExchange64(&g_headClearanceTick, 0);
    InterlockedExchange64(&g_headClearance, 0);
    if (g_rifleData) InterlockedExchange64(&g_rifleData->headContact, 0);
}

static int TraceCampaignRay(CampaignHeadRay& ray, const char* purpose)
{
    ULONG_PTR environment, world, table, method;
    if (!SafePeek(g_rifleGame + 0xA0E8C0, &environment) || !environment ||
        !SafePeek((void*)(environment + 0x20), &world) || !world ||
        !SafePeek((void*)world, &table) || !table || !SafePeek((void*)(table + 0x108), &method))
        return 0;
    const unsigned char* physics = (const unsigned char*)GetModuleHandleA("CryPhysics.dll");
    if (!physics || method < (ULONG_PTR)physics + 0x1000 ||
        method >= (ULONG_PTR)physics + 0x200000) return 0;
    return ((CampaignRayIntersection)method)((void*)world, &ray, purpose, 4);
}

static float CampaignEnvironmentHit(const ArmVector& origin, const ArmVector& direction)
{
    // Static geometry and terrain are solid. The local player's living capsule is excluded.
    ULONGLONG storage[16] = {};
    CampaignHeadRay ray = {};
    ray.origin = origin;
    ray.direction = direction;
    ray.entities = 0x101;
    ray.flags = 0xA000150F;
    ray.hit = storage;
    ray.maxHits = 1;
    const int hits = TraceCampaignRay(ray, "RayWorldIntersection(VR head)");
    float distance;
    memcpy(&distance, storage, sizeof(distance));
    return hits > 0 && distance >= 0 && distance <= direction.Length() ? distance : -1.0f;
}

static ArmVector LimitCampaignReach(const ArmVector& origin, const ArmVector& target, float margin)
{
    const ArmVector displacement = target - origin;
    const float length = displacement.Length();
    if (!(length >= 0.015f && length <= 1.5f)) return target;
    const float hit = CampaignEnvironmentHit(origin, displacement*((length + margin) / length));
    return hit >= 0 && hit - margin < length
        ? origin + displacement*(max(0.0f, hit - margin) / length) : target;
}

static ArmVector LimitCampaignHandReach(int side, const ArmVector& origin, const ArmVector& target, ULONGLONG now)
{
    const ArmVector bounded = LimitCampaignReach(origin, target, 0.065f);
    return target + g_handContact[side].Resolve(bounded - target, now);
}

static void ResetCampaignHandContact(int side) { g_handContact[side].Reset(); }

static void ApplyCampaignHeadClearance(float* camera, int eye)
{
    static float bothEyes[2];
    if (eye == 0)
    {
        const ULONGLONG now = GetTickCount64();
        const ULONGLONG sampled = (ULONGLONG)InterlockedCompareExchange64(&g_headClearanceTick, 0, 0);
        const LONG64 correction = sampled && sampled <= now && now - sampled <= 120
            ? InterlockedCompareExchange64(&g_headClearance, 0, 0) : 0;
        memcpy(bothEyes, &correction, sizeof(bothEyes));
    }
    camera[3] += bothEyes[0];
    camera[7] += bothEyes[1];
}

static void UpdateCampaignHeadClearance(float* base, ULONGLONG now)
{
    ArmVector hitCorrection;
    if (g_riflePose.handFlags & 4)
    {
        const float* head = g_riflePose.head;
        const ArmVector origin(base[3], base[7], base[11] + head[2]);
        const ArmVector shift = ArmWorldPoint(base, ArmVector(head[0], head[1], 0)) -
            ArmVector(base[3], base[7], base[11]);
        const float length = shift.Length();
        static const bool contactAudit = strstr(GetCommandLineA(), "-vr-contact-audit") != NULL;
        static ULONGLONG nextProbe;
        if (contactAudit && now >= nextProbe)
        {
            nextProbe = now + 700;
            const ArmVector right(base[0], base[4], 0), forward(base[1], base[5], 0);
            const ArmVector axes[] = {right, right * -1, forward, forward * -1};
            for (int side = 0; side < 4; ++side)
            {
                const float span = axes[side].Length();
                if (span < 0.1f) continue;
                const ArmVector direction = axes[side] * (1.0f / span);
                const float distance = CampaignEnvironmentHit(origin, direction*4.0f);
                if (distance < 0) continue;
                char line[200];
                const int count = sprintf(line, "Contact scan x=%.4f y=%.4f side=%d dx=%.5f dy=%.5f distance=%.4f\n",
                    origin.x, origin.y, side, direction.x, direction.y, distance);
                AppendTextFile("campaign_contact_scan.txt", line, count);
            }
        }
        if (!g_reportedHeadRay)
        {
            g_reportedHeadRay = true;
            const float ground = CampaignEnvironmentHit(origin, ArmVector(0,0,-2.5f));
            if (ground >= 0)
            {
                const ArmVector aboveGround = origin + ArmVector(0,0,0.25f - ground);
                const ArmVector acrossGround = aboveGround + ArmVector(0,0,-0.50f);
                const ArmVector clear = LimitCampaignReach(aboveGround, acrossGround, 0.10f);
                char line[144];
                const int size = sprintf(line, "VR head collision ray hit ground at %.3f m, probe clearance %.3f m.\n",
                    ground, clear.z - (origin.z - ground));
                AppendTextFile("campaign_arms.txt", line, size);
            }
        }
        if (length >= 0.015f && length <= 1.50f)
        {
            const ArmVector target = origin + shift;
            hitCorrection = LimitCampaignReach(origin, target, 0.10f) - target;
        }
    }
    const ArmVector corrected = g_headContact.Resolve(hitCorrection, now);
    const float axes[] = {corrected.x, corrected.y};
    LONG64 packed;
    memcpy(&packed, axes, sizeof(packed));
    InterlockedExchange64(&g_headClearance, packed);
    InterlockedExchange64(&g_headClearanceTick, (LONG64)now);

    if (g_rifleData)
    {
        LONG64 contact = 0;
        const float length = corrected.Length();
        if (g_headContact.hitTick && now - g_headContact.hitTick <= 65 && length > 0.007f)
        {
            // Publish the inward direction in tracking coordinates for room walking.
            const float x = -(base[0]*corrected.x + base[4]*corrected.y) / length;
            const float y = -(base[1]*corrected.x + base[5]*corrected.y) / length;
            const unsigned int dx = (unsigned char)(int)(x * 127.0f);
            const unsigned int dy = (unsigned char)(int)(y * 127.0f);
            contact = ((LONG64)now << 16) | (dy << 8) | dx;
        }
        InterlockedExchange64(&g_rifleData->headContact, contact);
    }
    base[3] += axes[0];
    base[7] += axes[1];
    static const bool trace = strstr(GetCommandLineA(), "-vr-arm-draw-trace") != NULL;
    if (trace && (hitCorrection.Dot(hitCorrection) > 0.000001f || corrected.Dot(corrected) > 0.000001f))
    {
        char line[180];
        const int count = sprintf(line, "Head contact tick=%I64u raw=(%.4f,%.4f) resolved=(%.4f,%.4f)\n",
            now, hitCorrection.x, hitCorrection.y, corrected.x, corrected.y);
        AppendTextFile("campaign_contact.txt", line, count);
    }
}


#include "GrenadeMotionPower.h"
#include "Trace.inl"
static bool motionEnabled, motionTrace;
static void MotionLog(const char*);
struct CampaignGrenadeThrow
{
    void* actor;
    DWORD item, shown, carrier;
    ULONGLONG handTick, drawnTick, waitingSince, requestedUntil, releaseAfter, acceptedUntil;
    ArmVector hand, drawnPoint, origin, direction;
    struct HandSample { ULONGLONG tick; ArmVector point; };
    HandSample samples[8];
    unsigned int sampleIndex, sampleCount;
    bool wasHeld, trackedDirection;
    float motionFraction;
    void* motionMode;
    ULONGLONG motionRelease;
    bool motionApplied, motionMatched;
    int ammoBefore;
    unsigned int stockFlags;
    float stockWorld[12], heldWorld[12];
    char previous[48];
};
static CampaignGrenadeThrow g_campaignGrenade;

static bool SelectCampaignItem(void* actor, const char* name)
{
    if (!name || !*name) return false;
    const ULONG_PTR method = (*(const ULONG_PTR**)actor)[0x310 / 8];
    if (method < (ULONG_PTR)g_rifleGame + 0x1000 || method >= (ULONG_PTR)g_rifleGame + 0x7B4000)
        return false;
    ((void (*)(void*, const char*, bool, bool))method)(actor, name, true, false);
    return true;
}

static void RestoreCampaignGrenadeModel(CampaignGrenadeThrow& grenade)
{
    void* item = CampaignItemById(grenade.shown);
    grenade.shown = 0;
    if (!CampaignGrenadeMode(item)) return;
    void* entity = *(void**)((unsigned char*)item + 0x18);
    if (!entity || *(void**)entity != g_rifleEntities + 0xC9680) return;
    const float* current = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(entity);
    if (current && SameRifleMatrix(current, grenade.heldWorld))
        ((RifleSetEntityWorld)(g_rifleEntities + 0xB7D0))(entity, grenade.stockWorld, 0);
    const unsigned int flags = ((RifleGetSlotFlags)(g_rifleEntities + 0x82C0))(entity, 0);
    if (flags == (grenade.stockFlags & ~2u))
        ((RifleSetSlotFlags)(g_rifleEntities + 0x8280))(entity, 0, grenade.stockFlags);
}

static ArmRotation CampaignGrenadeRotation(const float* base)
{
    const float* left = g_riflePose.hands + 7;
    const ArmRotation hand(ArmVector(left[0], left[1], left[2]), left[3]);
    return NormalizeArmRotation(ArmMatrixRotation(base) * hand * g_freeWristPitch);
}

static ArmRotation CampaignGrenadeModelRotation(const ArmRotation& grip)
{
    // Quarter turn around the palm normal to hold the grenade upright.
    static const ArmRotation grenadeInGrip(ArmVector(-0.70710678f, 0, 0), 0.70710678f);
    return grip * grenadeInGrip;
}

static const float g_campaignGrenadeModelCenterHeight = 0.06f;

static ArmVector CampaignGrenadeCenter(const ArmRotation& grip, const ArmRotation& model, const ArmVector& palm)
{
    return palm + grip.Rotate(ArmVector(0.046f, 0.014f, -0.031f)) -
        model.Rotate(ArmVector(0, 0, g_campaignGrenadeModelCenterHeight));
}

static bool CampaignHeldGripContact(const float* base, const ArmVector& palm, bool magazine, bool grenade,
    CampaignGripContact& contact)
{
    ArmJoint model;
    const bool nova = (g_scarabReloadAmmo & g_manualReloadNova) != 0;
    const CampaignInventoryShape& shape = ActiveInventoryShape();
    contact.palm = magazine && !nova && shape.palm.ready ? &shape.palm : NULL;
    const CampaignGripBounds& magBounds = nova ? g_campaignNovaGripBounds : shape.bounds;
    if (magazine && (g_riflePose.inventoryPropMask & 4u) && magBounds.Valid())
    {
        float world[12];
        CampaignHeldMagazineMatrix(base, palm, world, nova);
        model = ArmJoint(ArmMatrixRotation(world), ArmVector(world[3], world[7], world[11]));
        contact.bounds = magBounds;
        if (!nova)
        {
            contact.bounds.low = magBounds.low * g_rifleModelScale;
            contact.bounds.high = magBounds.high * g_rifleModelScale;
        }
        contact.rounded = false;
    }
    else if (grenade && g_campaignFragGripBounds.Valid() &&
        !_stricmp(CampaignItemClass(CampaignItemById(g_campaignGrenade.item)), "FragGrenades"))
    {
        const ArmRotation grip = CampaignGrenadeRotation(base);
        const ArmRotation rotation = CampaignGrenadeModelRotation(grip);
        model = ArmJoint(rotation, CampaignGrenadeCenter(grip, rotation, palm));
        contact.bounds = g_campaignFragGripBounds;
        contact.rounded = true;
    }
    else return false;
    contact.modelFromWorld = model.Inverse();
    return true;
}

static ArmVector CampaignGrenadeSwing(const CampaignGrenadeThrow& grenade, ULONGLONG tick)
{
    const CampaignGrenadeThrow::HandSample* oldest = NULL;
    for (unsigned int index = 0; index < grenade.sampleCount; ++index)
    {
        const CampaignGrenadeThrow::HandSample& sample = grenade.samples[index];
        const ULONGLONG age = tick - sample.tick;
        if (age >= 30 && age <= 110 && (!oldest || sample.tick < oldest->tick))
            oldest = &sample;
    }
    return oldest ? (grenade.hand - oldest->point)*(1000.0f / (float)(tick - oldest->tick)) : ArmVector();
}

static ArmVector CampaignGrenadeAim(const ArmVector& swing, const ArmVector& handForward, const ArmVector& bodyForward)
{
    const float speed = swing.Length();
    const ArmVector horizontal(swing.x, swing.y, 0);
    const bool swinging = speed >= 0.65f && speed <= 10.0f && horizontal.Length() >= 0.40f;
    ArmVector aim = swinging ? swing : handForward;
    if (ArmVector(aim.x, aim.y, 0).Length() < 0.16f)
        aim = ArmVector(bodyForward.x, bodyForward.y, aim.z);
    const float flat = ArmVector(aim.x, aim.y, 0).Length();
    if (!(flat > 0.001f)) return ArmVector(0,1,0);
    aim.z = max(-0.24f*flat, min(1.1f*flat, aim.z));
    return aim * (1.0f / aim.Length());
}

static void DrawCampaignGrenade(CampaignGrenadeThrow& grenade, void* item, const float* base,
    const ArmVector& palm, ULONGLONG now)
{
    void* entity = *(void**)((unsigned char*)item + 0x18);
    if (!entity || *(void**)entity != g_rifleEntities + 0xC9680) return;
    const float* local = ((RifleSlotLocal)(g_rifleEntities + 0x81D0))(entity, 0, false);
    const float* current = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(entity);
    const unsigned int flags = ((RifleGetSlotFlags)(g_rifleEntities + 0x82C0))(entity, 0);
    if (!local || !current || !(flags & 1)) return;
    const bool firstDraw = grenade.shown != grenade.item;
    if (firstDraw || (flags & 2)) grenade.stockFlags = flags;
    if (firstDraw || !SameRifleMatrix(current, grenade.heldWorld))
        memcpy(grenade.stockWorld, current, sizeof(grenade.stockWorld));
    const ArmRotation grip = CampaignGrenadeRotation(base);
    const ArmRotation model = CampaignGrenadeModelRotation(grip);
    const ArmVector side = model.Rotate(ArmVector(1,0,0));
    const ArmVector forward = model.Rotate(ArmVector(0,1,0));
    const ArmVector up = model.Rotate(ArmVector(0,0,1));
    const ArmVector point = CampaignGrenadeCenter(grip, model, palm);
    float world[12] = {
        side.x, forward.x, up.x, point.x,
        side.y, forward.y, up.y, point.y,
        side.z, forward.z, up.z, point.z
    };
    static const float identity[12] = {1,0,0,0, 0,1,0,0, 0,0,1,0};
    float inverseSlot[12];
    WorldToRifleLocal(local, identity, inverseSlot);
    ApplyRendererEye(world, inverseSlot);
    memcpy(grenade.heldWorld, world, sizeof(world));
    ((RifleSetEntityWorld)(g_rifleEntities + 0xB7D0))(entity, world, 0);
    if (flags & 2) ((RifleSetSlotFlags)(g_rifleEntities + 0x8280))(entity, 0, flags & ~2u);
    grenade.shown = grenade.item;
    grenade.drawnPoint = point;
    grenade.drawnTick = now;
    InterlockedExchange64(&g_rifleActiveAttachment, (LONG64)(((ULONGLONG)(DWORD)now << 32) | grenade.item));
    if (firstDraw)
    {
        const float* actual = ((RifleSlotWorld)(g_rifleEntities + 0x8190))(entity, 0);
        const float error = actual ? (ArmVector(actual[3], actual[7], actual[11]) - point).Length() : -1.0f;
        char line[190];
        const int count = sprintf(line, "Stock grenade drawn at left palm (%.4f,%.4f,%.4f), slot error=%.4f.\n",
            point.x, point.y, point.z, error);
        AppendTextFile("quest_movement.txt", line, count);
    }
}

static void FinishCampaignGrenade(CampaignGrenadeThrow& grenade, void* actor, void* selected)
{
    RestoreCampaignGrenadeModel(grenade);
    if (grenade.actor == actor && CampaignItemById(grenade.item) == selected)
        SelectCampaignItem(actor, grenade.previous);
    grenade.item = 0;
    grenade.drawnTick = grenade.waitingSince = grenade.requestedUntil = grenade.releaseAfter = grenade.acceptedUntil = 0;
    grenade.trackedDirection = false;
    grenade.carrier=0;grenade.motionMode=NULL;grenade.motionRelease=0;grenade.motionMatched=false;
    if(motionEnabled)grenade.sampleCount=grenade.sampleIndex=0;
}

static bool UpdateCampaignGrenade(void* actor, void* item, const float* base, DWORD available,
    bool visor, bool tracked, ULONGLONG now)
{
    CampaignGrenadeThrow& grenade = g_campaignGrenade;
    TraceFlight(now); const bool handTracked = tracked && (g_riflePose.handFlags & 5) == 5;
    const bool held = handTracked && (g_riflePose.handFlags & g_rifleHoldingGrenade) != 0;
    if (motionEnabled && !handTracked) grenade.sampleCount=grenade.sampleIndex=0;
    if (held && !grenade.wasHeld) grenade.sampleIndex = grenade.sampleCount = 0;
    if (handTracked && (held || grenade.wasHeld) && g_riflePose.tick != grenade.handTick)
    {
        const ArmVector relative(g_riflePose.hands[11], g_riflePose.hands[12], g_riflePose.hands[13]);
        const ULONGLONG elapsed = g_riflePose.tick - grenade.handTick;
        if (elapsed > 90 || (relative - grenade.hand).Length() > 0.28f)
            grenade.sampleIndex = grenade.sampleCount = 0;
        grenade.hand = relative;
        grenade.handTick = g_riflePose.tick;
        grenade.samples[grenade.sampleIndex].tick = grenade.handTick;
        grenade.samples[grenade.sampleIndex].point = relative;
        grenade.sampleIndex = (grenade.sampleIndex + 1) % _countof(grenade.samples);
        grenade.sampleCount = min(grenade.sampleCount + 1, (unsigned int)_countof(grenade.samples));
    }
    grenade.wasHeld = held;
    const ULONGLONG request = (ULONGLONG)InterlockedExchange64(&g_questGrenadeTick, 0);
    if (grenade.item && (grenade.actor != actor || visor || (!handTracked && !grenade.releaseAfter && !grenade.acceptedUntil)))
        FinishCampaignGrenade(grenade, actor, item);

    if (!grenade.item)
    {
        if (!held || !available || visor) return false;
        void* carried = CampaignItemById(available);
        if (!CampaignGrenadeMode(carried)) return false;
        const char* current=CampaignItemClass(item);
        bool rifle=motionEnabled && item && current && !IsCampaignGrenadeItem(current) && !visor && *current &&
            !strstr(current,"Fists") && !strstr(current,"PickAndThrow") && !strstr(current,"Binocular");
        grenade.carrier=rifle ? *(DWORD*)((BYTE*)item+0x10) : 0;
        if (!grenade.carrier && item != carried && !SelectCampaignItem(actor, CampaignItemClass(carried))) return false;
        const char* selected = CampaignItemClass(item);
        strncpy(grenade.previous, item != carried ? selected : "", sizeof(grenade.previous) - 1);
        grenade.actor = actor;
        grenade.item = available;
    }

    if(grenade.carrier && (!item || CampaignItemById(grenade.carrier)!=item || available!=grenade.item)){
        FinishCampaignGrenade(grenade,actor,item);
        return false;
    }
    if (request && request <= now && now - request <= 160 && !grenade.releaseAfter && !grenade.acceptedUntil)
    {
        if (handTracked && now - grenade.handTick <= 95 && (!motionEnabled || !grenade.motionRelease))
        {
            const ArmRotation rotation = CampaignGrenadeRotation(base);
            const ArmVector baseOrigin(base[3], base[7], base[11]);
            const ArmVector localSwing = CampaignGrenadeSwing(grenade, grenade.handTick);
            const ArmVector swing = ArmWorldPoint(base, localSwing) - baseOrigin;
            if(motionTrace){char logSwing[160];sprintf(logSwing,"Swing %.4f velocity=%.4f,%.4f,%.4f\n",swing.Length(),swing.x,swing.y,swing.z);AppendTextFile("quest_movement.txt",logSwing,(int)strlen(logSwing));}grenade.origin = grenade.drawnTick && now - grenade.drawnTick <= 95 ? grenade.drawnPoint :
                CampaignGrenadeCenter(rotation, CampaignGrenadeModelRotation(rotation), ArmWorldPoint(base, grenade.hand));
            grenade.direction = CampaignGrenadeAim(swing, rotation.Rotate(ArmVector(0,1,0)),
                ArmVector(base[1], base[5], base[9]));
            // Freeze one input sample in tracking space before the campaign animation starts.
            if (motionEnabled)
            {
                C2VRGrenadeMotion::Swing result;
                const C2VRGrenadeMotion::PowerTuning tuning = {0.65f, 3.0f};
                if (!grenade.sampleCount || !C2VRGrenadeMotion::GetSwing(
                    {swing.x,swing.y,swing.z},tuning,result) || result.speed>10.0f ||
                    !UpgradeGameFocused() || !CampaignGrenadeMode(CampaignItemById(grenade.item)))
                {
                    MotionLog("Motion cancelled: no reliable swing.\n");
                    FinishCampaignGrenade(grenade,actor,item);
                    return false;
                }
                grenade.motionFraction=result.fraction;
                grenade.motionRelease=now;
                grenade.motionMode=CampaignGrenadeMode(CampaignItemById(grenade.item));
                grenade.motionApplied=false;
                grenade.motionMatched=false;
                grenade.direction=ArmVector(result.direction.x,result.direction.y,result.direction.z);
                char diagnostic[160];
                sprintf(diagnostic,"Release %llu fraction=%.5f speed=%.4f\n",now,result.fraction,result.speed);
                MotionLog(diagnostic);
            }
            if(grenade.carrier){
                void* mode=CampaignGrenadeMode(CampaignItemById(grenade.item));
                void* inv=((RifleGetObject)(*(const ULONG_PTR**)actor)[0x1D0/8])(actor);
                grenade.ammoBefore=CampaignGrenadeAmmo(inv,mode);
                if(motionEnabled && mode && grenade.ammoBefore>0 && UpgradeGameFocused() &&
                   (*(ULONG_PTR**)mode)[96]==(ULONG_PTR)(g_rifleGame+0x2A9C70)){
                    grenade.trackedDirection=true;
                    grenade.acceptedUntil=now+160;
                    bool ok=((bool(*)(void*))(g_rifleGame+0x2A9C70))(mode);
                    char line[192];sprintf(line,"Offhand release %s ok=%d dt=%llu before=%d after=%d matched=%d\n",grenade.previous,ok,GetTickCount64()-now,grenade.ammoBefore,CampaignGrenadeAmmo(inv,mode),grenade.motionMatched);
                    MotionLog(line);
                }
                FinishCampaignGrenade(grenade,actor,item);
                return false;
            }
            grenade.trackedDirection = true;
            grenade.requestedUntil = now + 1200;
        }
    }
    if (!held && !grenade.waitingSince) grenade.waitingSince = now;

    void* mode = CampaignItemById(grenade.item) == item ? CampaignGrenadeMode(item) : NULL;
    const bool active = mode && mode == *(void**)((unsigned char*)item + 0x4E0);
    if (grenade.acceptedUntil)
    {
        void* inventory = ((RifleGetObject)(*(const ULONG_PTR**)actor)[0x1D0 / 8])(actor);
        if (active && CampaignGrenadeAmmo(inventory, mode) < grenade.ammoBefore)
        {
            const char line[] = "The stock belt throw consumed one grenade.\n";
            AppendTextFile("quest_movement.txt", line, sizeof(line) - 1);
        }
        else if (now < grenade.acceptedUntil && active) return true;
        FinishCampaignGrenade(grenade, actor, item);
        return false;
    }

    if (grenade.releaseAfter && !active)
    {
        FinishCampaignGrenade(grenade, actor, item);
        return false;
    }
    if (active && grenade.releaseAfter && now >= grenade.releaseAfter)
    {
        RestoreCampaignGrenadeModel(grenade);
        grenade.acceptedUntil = now + 1400;
        grenade.releaseAfter = 0;
        ((bool (*)(void*, DWORD, const void*, int, float))(g_rifleGame + 0x2CE800))(item, 0, NULL, 2, 0.0f);
        return true;
    }
    if (active && !grenade.releaseAfter && grenade.requestedUntil > now)
    {
        const ULONG_PTR* modeTable = *(const ULONG_PTR**)mode;
        if (((bool (*)(void*, bool))modeTable[33])(mode, true))
        {
            void* inventory = ((RifleGetObject)(*(const ULONG_PTR**)actor)[0x1D0 / 8])(actor);
            grenade.ammoBefore = CampaignGrenadeAmmo(inventory, mode);
            if (grenade.ammoBefore > 0 && ((bool (*)(void*, DWORD, const void*, int, float))(g_rifleGame + 0x2CE800))(item, 0, NULL, 1, 1.0f))
                grenade.releaseAfter = now + 265;
        }
    }
    if (!held && grenade.shown) RestoreCampaignGrenadeModel(grenade);
    if (!held && !grenade.releaseAfter &&
        (grenade.requestedUntil ? now >= grenade.requestedUntil : now - grenade.waitingSince > 130))
        FinishCampaignGrenade(grenade, actor, item);
    return active && grenade.item != 0;
}

static void PublishCampaignStance(const float* actorWorld, const float* view, const float* bodyView,
    ULONGLONG now, bool unarmed, bool grenades)
{
    if (!g_rifleData || now < g_nextStanceSample || !actorWorld) return;
    g_nextStanceSample = now + 30;
    const float eyeHeight = view[2] - actorWorld[11];
    if (!(eyeHeight >= 0.25f && eyeHeight <= 2.25f))
    {
        InterlockedExchange(&g_rifleData->stanceSample, 0);
        return;
    }
    ULONG_PTR game, options;
    const char* value = NULL;
    if (g_detailGame && SafePeek(g_rifleGame + 0xA18BB0, &game) && game &&
        SafePeek((void*)(game + 0xD8), &options) && options)
        value = ReadPauseOption(FindPauseOption((void*)options, "CrouchToggle"));
    const LONG mode = value && !strcmp(value, "1") ? 2 : value && !strcmp(value, "0") ? 1 : 0;
    const DWORD height = (DWORD)(eyeHeight * 1000.0f + 0.5f);
    const DWORD sample = ((DWORD)(now & 0xFFFF) << 16) | (grenades ? 0x8000u : 0u) |
        (unarmed ? 0x4000u : 0u) | (height << 2) | mode;
    InterlockedExchange(&g_rifleData->stanceSample, (LONG)sample);

    if (g_rifleMutex && fabs(view[0] - actorWorld[3]) < 0.8f &&
        fabs(view[1] - actorWorld[7]) < 0.8f)
    {
        const DWORD held = WaitForSingleObject(g_rifleMutex, 0);
        if (held == WAIT_OBJECT_0 || held == WAIT_ABANDONED)
        {
            g_rifleData->body[0] = actorWorld[3];
            g_rifleData->body[1] = actorWorld[7];
            g_rifleData->body[2] = actorWorld[11];
            // Room-scale compensation must use the same reference as the VR camera.
            g_rifleData->body[3] = (float)atan2(bodyView[1], bodyView[5]);
            g_rifleData->bodyTick = now;
            ReleaseMutex(g_rifleMutex);
        }
    }
}

static void* CampaignRenderVariable(const char* name)
{
    // CryScriptSystem's GetCVar binding validates the console lookup and its environment slot.
    static const unsigned char binding[] = {0x48, 0x8B, 0x05, 0x85, 0xE4, 0x04, 0x00};
    const unsigned char* scripts = (const unsigned char*)GetModuleHandleA("CryScriptSystem.dll");
    if (!scripts || memcmp(scripts + 0x3C254, binding, sizeof(binding))) return NULL;

    ULONG_PTR environment, console, table, getVariable;
    if (!SafePeek(scripts + 0x8A6E0, &environment) || !environment ||
        !SafePeek((const void*)(environment + 0xA0), &console) || !console ||
        !SafePeek((const void*)console, &table) || !table ||
        !SafePeek((const void*)(table + 0xA8), &getVariable) || !getVariable) return NULL;
    return ((void* (*)(void*, const char*))getVariable)((void*)console, name);
}

static bool CampaignHasPlayer()
{
    return g_rifleGame && RifleClientActor();
}

static bool CampaignStealthGrabActive()
{
    // The stock player serializer reads inStealthKill from this byte.
    static const unsigned char readInStealthKill[] = {0x0F,0xB6,0x81,0xBA,0x1B,0x00,0x00};
    if (!g_rifleGame || memcmp(g_rifleGame + 0x70030, readInStealthKill, sizeof(readInStealthKill))) return false;
    const unsigned char* actor = (const unsigned char*)RifleClientActor();
    ULONG_PTR state;
    return actor && SafePeek(actor + 0x1BBA, &state) && (BYTE)state == 1;
}

static DWORD CampaignStealthGrabTarget(void* actor)
{
    // The stock stealth sequence reads its target ID at offset 0x2C.
    static const unsigned char getTarget[] = {0x8B,0x53,0x2C,0x4C,0x8B,0x00};
    ULONG_PTR target;
    return !memcmp(g_rifleGame + 0xC9DD8, getTarget, sizeof(getTarget)) &&
        SafePeek((const unsigned char*)actor + 0x1BB4, &target) ? (DWORD)target : 0;
}

static void UseCampaignStockNear(bool enabled, const char* reason = "")
{
    static void* variable;
    static bool usingStock;
    static float previous;
    if (enabled == usingStock) return;
    if (!variable) variable = CampaignRenderVariable("r_NoDrawNear");
    if (!variable) return;

    const ULONG_PTR* table = *(const ULONG_PTR**)variable;
    typedef float (*ReadFloat)(void*);
    typedef void (*WriteFloat)(void*, float);
    const ReadFloat read = (ReadFloat)table[0x18 / 8];
    const WriteFloat write = (WriteFloat)table[0x30 / 8];
    const float current = read(variable);

    if (enabled)
    {
        previous = strstr(GetCommandLineA(), "+r_NoDrawNear 1") ? 1.0f : current;
        if (current != 0.0f) write(variable, 0.0f);
    }
    else if (current == 0.0f && previous != 0.0f) write(variable, previous);
    usingStock = enabled;

    char line[180];
    const int length = sprintf(line, "Native near rendering %s, item=%.50s, cvar=%.0f tick=%I64u\n",
        enabled ? "restored" : "returned to VR", reason, read(variable), GetTickCount64());
    AppendTextFile("campaign_rifle.txt", line, length);
}

static void* CampaignRenderEntity(DWORD id)
{
    if (!id) return NULL;
    const unsigned char* action = (const unsigned char*)GetModuleHandleA("CryAction.dll");
    ULONG_PTR environment, entitySystem, table, getEntity;
    if (!action || !SafePeek(action + 0x4E2B68, &environment) || !environment ||
        !SafePeek((const void*)(environment + 0x98), &entitySystem) || !entitySystem ||
        !SafePeek((const void*)entitySystem, &table) || !table ||
        !SafePeek((const void*)(table + 0x50), &getEntity) || !getEntity) return NULL;
    void* entity = ((void* (*)(void*, DWORD))getEntity)((void*)entitySystem, id);
    return entity && *(const void**)entity == g_rifleEntities + 0xC9680 ? entity : NULL;
}

#include "CampaignBeltProps.h"
#include "Offhand.inl"
#include "CampaignCarryArt.h"

struct CampaignGrab
{
    void* entity;
    DWORD id;
    bool itemSelected, actor;
};

static CampaignGrab ReadCampaignGrab(void* item)
{
    // Validate the pickup item's stock serializer, which reads its held entity and grab flag.
    CampaignGrab grab = {};
    if (!item || *(void**)item != g_rifleGame + 0x820378) return grab;
    static const unsigned char objectField[] = {0x4C,0x8D,0x87,0x58,0x07,0x00,0x00};
    static const unsigned char heldField[] = {0x4C,0x8D,0x87,0x71,0x07,0x00,0x00};
    if (memcmp(g_rifleGame + 0x2DCDCF, objectField, sizeof(objectField)) ||
        memcmp(g_rifleGame + 0x2DCDEB, heldField, sizeof(heldField))) return grab;
    grab.itemSelected = true;
    // Stock sets this flag when the grabbed entity resolves through the actor system.
    static const unsigned char classifyActor[] = {0xC6,0x85,0x73,0x07,0x00,0x00,0x01};
    ULONG_PTR held, object;
    if (memcmp(g_rifleGame + 0x2D9375, classifyActor, sizeof(classifyActor)) ||
        !SafePeek((unsigned char*)item + 0x771, &held) || (BYTE)held != 1 ||
        !SafePeek((unsigned char*)item + 0x758, &object)) return grab;
    grab.id = (DWORD)object;
    grab.entity = CampaignRenderEntity(grab.id);
    grab.actor = ((held >> 16) & 0xFF) == 1;
    return grab;
}

static void PublishCampaignHeldGrab(DWORD held, ULONGLONG now)
{
    if (g_rifleData)
        InterlockedExchange64(&g_rifleData->heldGrabSample, held ? ((LONG64)(DWORD)now << 32) | held : 0);
}

static UINT64 CampaignHeldGrabSample(ULONGLONG now)
{
    if (!g_rifleData) return 0;
    const UINT64 sample = (UINT64)InterlockedCompareExchange64(&g_rifleData->heldGrabSample, 0, 0);
    return (DWORD)now - (DWORD)(sample >> 32) <= 150 ? sample : 0;
}

static DWORD CampaignHeldGrab(ULONGLONG now)
{
    return (DWORD)CampaignHeldGrabSample(now);
}

static bool CampaignCanThrowHeldGrab(ULONGLONG now)
{
    const DWORD held = CampaignHeldGrab(now);
    if (!held) return false;
    void* actor = RifleClientActor();
    void* item = actor ? ((RifleGetItem)(g_rifleGame + 0x225010))(NULL, actor) : NULL;
    const CampaignGrab grab = ReadCampaignGrab(item);
    return grab.id == held && grab.entity;
}

static void DrawCampaignGrabInWorld(const CampaignGrab& grab, ULONGLONG now)
{
    void* entity = grab.entity;
    if (!entity) return;

    // Draw the same native held entity through the VR world camera. The game still owns the grab and throw.
    const ULONG_PTR* table = *(const ULONG_PTR**)entity;
    const ULONG_PTR countSlots = table[0x238 / 8];
    if (countSlots < (ULONG_PTR)g_rifleEntities || countSlots >= (ULONG_PTR)g_rifleEntities + 0xC9680) return;
    int count = ((int (*)(void*))countSlots)(entity);
    if (count <= 0 || count > 32) return;
    const RifleGetSlotFlags getFlags = (RifleGetSlotFlags)(g_rifleEntities + 0x82C0);
    const RifleSetSlotFlags setFlags = (RifleSetSlotFlags)(g_rifleEntities + 0x8280);
    int changed = 0;
    for (int slot = 0; slot < count; slot++)
    {
        unsigned int flags = getFlags(entity, slot);
        if ((flags & 3u) == 3u)
        {
            setFlags(entity, slot, flags & ~2u);
            changed++;
        }
    }
    if (changed)
    {
        char line[128];
        const int length = sprintf(line, "VR grab drew held entity in world tick=%I64u id=%u slots=%d actor=%u\n", now, grab.id, changed, grab.actor);
        AppendTextFile("campaign_rifle.txt", line, length);
    }
}

struct CampaignHeldActorSlot
{
    DWORD id;
    float stock[12], applied[12];
};
static CampaignHeldActorSlot g_campaignHeldActorSlot;

static void RestoreCampaignHeldActorSlot()
{
    CampaignHeldActorSlot& held = g_campaignHeldActorSlot;
    void* entity = CampaignRenderEntity(held.id);
    if (entity)
    {
        const float* current = ((RifleSlotLocal)(g_rifleEntities + 0x81D0))(entity, 0, false);
        if (current && SameRifleMatrix(current, held.applied))
            ((ArmSetSlotLocal)(g_rifleEntities + 0xBB10))(entity, 0, held.stock);
    }
    held.id = 0;
}

static ArmVector PlaceCampaignHeldActor(void* entity, DWORD id, const float* base,
    const ArmVector& eye, ArmVector neck, ULONGLONG now)
{
    CampaignHeldActorSlot& held = g_campaignHeldActorSlot;
    const ULONG_PTR* methods = *(const ULONG_PTR**)entity;
    if (methods[0x258 / 8] != (ULONG_PTR)(g_rifleEntities + 0xBB10)) return neck;
    const float* root = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(entity);
    const float* local = ((RifleSlotLocal)(g_rifleEntities + 0x81D0))(entity, 0, false);
    if (!root || !local) return neck;

    const ArmVector forward(base[1], base[5], 0);
    const float length = forward.Length();
    if (!(length > 0.15f)) return neck;
    const ArmVector heading = forward*(1.0f / length);
    const ArmVector right(heading.y, -heading.x, 0);
    const float scale = CampaignCharacterScale();
    const ArmVector chest = CampaignShoulderOffset(0, scale);
    // Stand the visible neck in front of the player's body at a reachable height.
    // The entity root stays attached to the stock grab, so the enemy AI and release keep their native state.
    const ArmVector away = heading*(0.56f*scale) - right*(0.29f*scale) + ArmVector(0, 0, chest.z + 0.05f);
    const ArmVector desired = eye + away;
    const bool first = held.id != id;
    float stock[12];
    memcpy(stock, !first && SameRifleMatrix(local, held.applied) ? held.stock : local, sizeof(stock));
    const ArmVector stockOffset(stock[3] - local[3], stock[7] - local[7], stock[11] - local[11]);
    const ArmVector stockNeck = neck + ArmWorldPoint(root, stockOffset) - ArmWorldPoint(root, ArmVector());
    const ArmVector delta = desired - stockNeck;
    if (!(delta.Dot(delta) <= 2.25f))
    {
        RestoreCampaignHeldActorSlot();
        return stockNeck;
    }
    const ArmVector move = ArmLocalPoint(root, ArmWorldPoint(root, ArmVector()) + delta);
    held.id = id;
    memcpy(held.stock, stock, sizeof(stock));
    memcpy(held.applied, stock, sizeof(stock));
    held.applied[3] += move.x;
    held.applied[7] += move.y;
    held.applied[11] += move.z;
    if (!SameRifleMatrix(local, held.applied))
        ((ArmSetSlotLocal)methods[0x258 / 8])(entity, 0, held.applied);
    static const bool trace = strstr(GetCommandLineA(), "-vr-grab-clearance-audit") != NULL;
    static ULONGLONG nextReport;
    if (first || (trace && now >= nextReport))
    {
        nextReport = now + 180;
        char line[184];
        const ArmVector original = stockNeck - eye;
        const int count = sprintf(line,
            "VR held enemy placement tick=%I64u id=%u stock forward=%.3f height=%.3f VR forward=%.3f height=%.3f\n",
            now, id, original.Dot(heading), original.z, away.Dot(heading), away.z);
        AppendTextFile("campaign_rifle.txt", line, count);
    }
    return desired;
}

static bool CampaignGrabNeck(void* entity, DWORD combatTarget, const float* base, ULONGLONG now, ArmVector& target)
{
    if (!entity) return false;
    ULONG_PTR slot[16] = {};
    const ULONG_PTR* methods = *(const ULONG_PTR**)entity;
    if (!((ArmSlotInfo)methods[0x240 / 8])(entity, 0, slot) || !slot[6]) return false;
    void* character = (void*)slot[6];
    const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
    const ULONG_PTR* characterTable = *(const ULONG_PTR**)character;
    if (!animation || (ULONG_PTR)characterTable != animation + 0x1871A0) return false;
    void* skeleton = ((RifleGetObject)characterTable[5])(character);
    if (!skeleton || *(const ULONG_PTR*)skeleton != animation + 0x187ED0) return false;
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    const ArmJointId jointId = (ArmJointId)table[3];
    int neck = jointId(skeleton, "Bip01 Neck");
    if (neck < 0) neck = jointId(skeleton, "neck");
    if (neck < 0)
    {
        int head = jointId(skeleton, "Bip01 Head");
        if (head < 0) head = jointId(skeleton, "head");
        if (head >= 0) neck = ((ArmParentId)table[4])(skeleton, head);
    }
    if (neck < 0) return false;
    const ArmJoint* joint = ((ArmGetJoint)table[7])(skeleton, neck);
    const float* world = ((RifleSlotWorld)(g_rifleEntities + 0x8190))(entity, 0);
    if (!joint || !world) return false;
    ArmVector center = ArmWorldPoint(world, joint->point);
    const ArmVector head = (g_riflePose.handFlags & 4) != 0
        ? ArmVector(g_riflePose.head[0], g_riflePose.head[1], g_riflePose.head[2]) : ArmVector();
    const ArmVector eye = ArmWorldPoint(base, head);
    if (combatTarget) center = PlaceCampaignHeldActor(entity, combatTarget, base, eye, center, now);
    CampaignGrabDrawSample& draw = g_campaignGrabDraw;
    const ArmVector distance = center - eye;
    if (!(distance.Dot(distance) <= 1.44f)) return false;
    // Put the palm against the near surface rather than through the neck joint.
    const ArmVector side(eye.x - center.x, eye.y - center.y, 0);
    const float length = side.Length();
    target = center + (length > 0.01f ? side*(0.07f / length) : ArmVector());
    draw.character = character;
    draw.skeleton = skeleton;
    draw.targetId = combatTarget;
    draw.neck = neck;
    draw.neckTarget = center;
    draw.palmTarget = target;
    draw.tick = now;
    return true;
}

static void DrawCampaignPropAtPalm(const CampaignGrab& grab, void* item, const float* base,
    const ArmVector& palm, ULONGLONG now)
{
    // The stock grip matrix includes the prop's authored pickup helper and original scale.
    static const unsigned char gripTransform[] = {0x48,0x89,0x5C,0x24,0x10,0x48,0x89,0x74,0x24,0x18,0x57};
    if (memcmp(g_rifleGame + 0x2DAD20, gripTransform, sizeof(gripTransform))) return;
    const ArmRotation grip = CampaignGrenadeRotation(base);
    const ArmVector right = grip.Rotate(ArmVector(1,0,0)), forward = grip.Rotate(ArmVector(0,1,0)),
        up = grip.Rotate(ArmVector(0,0,1));
    float world[12] = {
        right.x, forward.x, up.x, palm.x,
        right.y, forward.y, up.y, palm.y,
        right.z, forward.z, up.z, palm.z
    };
    float local[12];
    ((void (*)(void*, float*))(g_rifleGame + 0x2DAD20))(item, local);
    for (int i = 0; i < 12; ++i)
        if (!(fabs(local[i]) <= 6.0f)) return;
    ApplyRendererEye(world, local);
    const LONG64 previous = InterlockedExchange64(&g_campaignPropAttachment, ((LONG64)(DWORD)now << 32) | grab.id);
    ((RifleSetEntityWorld)(g_rifleEntities + 0xB7D0))(grab.entity, world, 0);
    if ((DWORD)previous != grab.id)
    {
        char line[146];
        const int count = sprintf(line, "VR prop followed left palm tick=%I64u id=%u class=%s\n",
            now, grab.id, CampaignEntityClass(grab.entity));
        AppendTextFile("campaign_rifle.txt", line, count);
    }
}

static bool CampaignHeldEntityHidden(void* entity)
{
    const ULONG_PTR* methods = *(const ULONG_PTR**)entity;
    static const unsigned char hiddenGetter[] = {0x8B,0x41,0x08,0xC1,0xE8,0x04,0x83,0xE0,0x01,0xC3};
    if (methods[0x180 / 8] != (ULONG_PTR)(g_rifleEntities + 0xC690) ||
        memcmp(g_rifleEntities + 0xC690, hiddenGetter, sizeof(hiddenGetter))) return false;
    return ((bool (*)(void*))methods[0x180 / 8])(entity);
}

static void RestoreCampaignHeldVisibility(void* entity, DWORD id, ULONGLONG now)
{
    if (!CampaignHeldEntityHidden(entity)) return;
    const ULONG_PTR* methods = *(const ULONG_PTR**)entity;
    static const unsigned char hideSetter[] = {0x48,0x89,0x6C,0x24,0x18,0x57,0x48,0x83,0xEC,0x50};
    if (methods[0x178 / 8] != (ULONG_PTR)(g_rifleEntities + 0xD4F0) ||
        memcmp(g_rifleEntities + 0xD4F0, hideSetter, sizeof(hideSetter))) return;
    // Level flows can leave the held entity hidden after a scene-layer change.
    // Restore the equipped model through the engine, including its render proxy.
    ((void (*)(void*, bool))methods[0x178 / 8])(entity, false);
    char line[120];
    AppendTextFile("campaign_rifle.txt", line, sprintf(line,
        "Restored held weapon visibility tick=%I64u id=%u hidden=%d\n", now, id, CampaignHeldEntityHidden(entity)));
}

static void TraceCampaignHeldVisibility(void* entity, DWORD id, unsigned int slotFlags, ULONGLONG now)
{
    static const bool trace = strstr(GetCommandLineA(), "-vr-rig-visibility-trace") != NULL;
    if (!trace) return;
    const unsigned char* object = (const unsigned char*)entity;
    ULONG_PTR state, flags, render = 0, proxies, proxy = 0;
    if (!SafePeek(object + 8, &state) || !SafePeek(object + 0x20, &flags) ||
        !SafePeek(object + 0xB8, &proxies)) return;
    // The SDK's slot-flag getter uses the first proxy in either storage layout.
    if (state & 0x40)
    {
        ULONG_PTR count;
        if (proxies && SafePeek(object + 0xC0, &count) && (DWORD)count)
            SafePeek((const void*)proxies, &proxy);
    }
    else proxy = proxies;
    if (proxy) SafePeek((const void*)(proxy + 0x9C), &render);
    char line[180];
    AppendTextFile("campaign_rifle.txt", line, sprintf(line,
        "Held render tick=%I64u id=%u hidden=%d slot=0x%x entity=0x%x proxy=0x%x\n",
        now, id, CampaignHeldEntityHidden(entity), slotFlags, (DWORD)flags, (DWORD)render));
}

struct CampaignWorldDrawSlot
{
    void* entity;
    DWORD itemId;
    unsigned int stockFlags;
};

static CampaignWorldDrawSlot g_mountedBodyDraw, g_mountedItemDraw;

static void SetCampaignWorldDraw(CampaignWorldDrawSlot& slot, void* entity, DWORD itemId, void* actorEntity, const char* label)
{
    const RifleGetSlotFlags getFlags = (RifleGetSlotFlags)(g_rifleEntities + 0x82C0);
    const RifleSetSlotFlags setFlags = (RifleSetSlotFlags)(g_rifleEntities + 0x8280);
    if (slot.entity && (slot.entity != entity || slot.itemId != itemId))
    {
        void* originalEntity = slot.itemId ? CampaignRenderEntity(slot.itemId) : actorEntity;
        if (originalEntity == slot.entity && getFlags(originalEntity, 0) == (slot.stockFlags & ~2u))
            setFlags(originalEntity, 0, slot.stockFlags);
        slot.entity = NULL;
    }

    if (!entity || *(const void**)entity != g_rifleEntities + 0xC9680) return;
    unsigned int flags = getFlags(entity, 0);
    if ((flags & 3) != 3) return;
    if (!slot.entity)
    {
        char line[110];
        const int count = sprintf(line, "%s draws through the world lens, stock flags=0x%x.\n", label, flags);
        AppendTextFile("campaign_rifle.txt", line, count);
    }
    slot.entity = entity;
    slot.itemId = itemId;
    slot.stockFlags = flags;
    setFlags(entity, 0, flags & ~2u);
}

static void DrawMountedGunInWorld(void* actorEntity, void* item)
{
    const DWORD id = item ? *(const DWORD*)((const unsigned char*)item + 0x10) : 0;
    void* entity = id ? *(void* const*)((const unsigned char*)item + 0x18) : NULL;
    SetCampaignWorldDraw(g_mountedBodyDraw, id ? actorEntity : NULL, 0, actorEntity, "Mounted body");
    SetCampaignWorldDraw(g_mountedItemDraw, entity, id, actorEntity, "Mounted gun");
}

#include "CampaignOpticAudit.h"
#include "CampaignScopePlacement.h"
#include "ScarabBolt.h"

// Restrict selection to the exposed part of this frame's rendered prop.
// Use the palm and first finger segments, not the extended pointer ray.
static bool CampaignPropOverlapsHand(const CampaignForearmWorld& hand, const ArmRotation& inverse,
    const ArmVector& center, const ArmVector& extent)
{
    const float pad = .016f * hand.menuHandScale;
    const ArmVector half = extent + ArmVector(pad, pad, pad);
    const ArmVector across = (hand.menuHand[5] + hand.menuHand[17]) * .5f;
    const ArmVector heel = hand.menuHand[0] * .55f + across * .45f;
    if (ScarabGloveOverlap(inverse.Rotate(heel - center), inverse.Rotate(across - center), half)) return true;
    for (int i = 5; i <= 17; i += 4)
        if (ScarabGloveOverlap(inverse.Rotate(hand.menuHand[i] - center),
            inverse.Rotate(hand.menuHand[i+1] - center), half)) return true;
    return false;
}

static bool CampaignPropContact(const float* world, const ArmVector& mount, float scale, ULONGLONG now)
{
    const CampaignGripBounds& bounds = ActiveInventoryShape().bounds;
    if (!bounds.Valid() || !TryAcquireSRWLockShared(&g_forearmLock)) return false;
    const CampaignForearmWorld hand = g_forearmWorld;
    ReleaseSRWLockShared(&g_forearmLock);
    if (hand.tick != now || !(hand.menuHandScale > 0)) return false;
    const ArmVector low = bounds.low;
    const ArmVector high(bounds.high.x, bounds.high.y, low.z + .62f * (bounds.high.z - low.z));
    return CampaignPropOverlapsHand(hand, ArmMatrixRotation(world).Inverse(),
        ArmWorldPoint(world, (mount + (high + low) * .5f) * scale), (high - low) * (.5f * scale));
}

static void PublishWeaponMenuMounts(const float* base, float scale, ULONGLONG now, const ArmVector* heldPalm,
    void* actor, DWORD actorId, CampaignDockedFrame& docked, ScarabMagazineFrame& mask)
{
    if (!g_rifleData || !g_rifleSlot.item) return;
    const DWORD scarabAmmo = g_rifleSlot.item == g_scarabReloadItem &&
        (g_riflePose.handFlags & g_rifleScarabReload) ? g_scarabReloadAmmo : 0;
    const bool nova = (scarabAmmo & g_manualReloadNova) != 0;
    const bool menuOpen = WeaponSetupIsOpen();
    if (!menuOpen && !scarabAmmo) return;
    static ULONGLONG nextSample;
    static DWORD lastItem;
    static ArmVector model[5];
    static DWORD helpers;
    const bool manualOpen = !nova && (scarabAmmo & g_scarabBoltOpen) != 0;
    const bool keepMount = manualOpen && lastItem == g_rifleSlot.id && (helpers & 16u);
    if (lastItem != g_rifleSlot.id || (now >= nextSample && (!keepMount || menuOpen)))
    {
        const ArmVector grip = g_rifleSlot.grip->right.point;
        const ArmVector muzzle(g_rifleSlot.muzzle[0], g_rifleSlot.muzzle[1], g_rifleSlot.muzzle[2]);
        model[1] = muzzle.Dot(muzzle) > 0.0025f ? muzzle : grip + ArmVector(0, 0.30f, 0.10f);
        model[0] = ArmVector(0, grip.y + (model[1].y - grip.y) * 0.32f, model[1].z + 0.025f);
        model[2] = g_rifleSlot.grip->support == WeaponSupportForegrip ? g_rifleSlot.grip->left.point :
            ArmVector(0, grip.y + (model[1].y - grip.y) * 0.58f, model[1].z - 0.04f);
        model[3] = grip + ArmVector(0.015f, 0.022f, 0.078f);
        const ArmVector cachedMount = model[4];
        const bool pistol = g_rifleSlot.grip->support == WeaponSupportPistol;
        const float magForward = pistol ? 0.012f : max(0.05f, min(0.16f, (model[1].y - grip.y) * 0.22f));
        model[4] = grip + ArmVector(0, magForward, pistol ? -0.055f : -0.035f);
        helpers = muzzle.Dot(muzzle) > 0.0025f ? 2u : 0u;
        const char* names[] = { g_rifleSlot.sniperScope ? "attachment_sniper" : "attachment_top",
            "attachment_barrel", "attachment_bottom" };
        const RifleHelperPos read = (RifleHelperPos)(g_rifleGame + 0x2415A0);
        for (int i = 0; i < 3; ++i)
        {
            float point[3] = {};
            read(g_rifleSlot.item, point, 0, names[i], false, false);
            const ArmVector mount(point[0], point[1], point[2]);
            const float radius = mount.Dot(mount);
            if (radius >= 0.0004f && radius <= 1.6f)
            {
                model[i] = mount;
                helpers |= 1u << i;
            }
        }
        float clip[3] = {};
        const bool embedded = scarabAmmo && kInventoryProfiles[g_inventoryIndex].embedded;
        if (!nova && !embedded) read(g_rifleSlot.item, clip, 0, "magazine", false, false);
        const ArmVector magazine = nova ? g_campaignNovaMagazineSocket :
            (embedded ? ActiveInventoryShape().skinCenter : ArmVector(clip[0], clip[1], clip[2]));
        if (keepMount)
        {
            model[4] = cachedMount;
            helpers |= 16u;
        }
        else if (magazine.Dot(magazine) >= 0.0004f && magazine.Dot(magazine) <= 1.6f)
        {
            model[4] = magazine;
            helpers |= 16u;
        }
        if (menuOpen && lastItem != g_rifleSlot.id)
        {
            char line[200];
            const ArmVector sight = model[0] - grip, barrel = model[1] - grip, lower = model[2] - grip;
            int count = sprintf(line, "Weapon menu mounts id=%u helpers=%u forward=(%.3f,%.3f,%.3f)\n",
                g_rifleSlot.id, helpers, sight.y, barrel.y, lower.y);
            AppendTextFile("campaign_rifle.txt", line, count);
        }
        lastItem = g_rifleSlot.id;
        nextSample = now + 150;
    }

    const float* world = g_rifleSlot.world;
    const bool attached = scarabAmmo && !nova && !(scarabAmmo & g_scarabMagazineOut) && (helpers & 16u);
    if (attached && manualOpen && !kInventoryProfiles[g_inventoryIndex].embedded &&
        docked.Draw(actor, actorId, g_rifleSlot.item, world, model[4], scale))
        mask.Hide(g_rifleSlot.id, g_rifleSlot.entity);
    DWORD visualGesture = attached && !heldPalm && !menuOpen && !g_riflePose.supportingItem &&
        CampaignPropContact(world, model[4], scale, now) ? 1u : 0u;
    if (scarabAmmo && !nova && !menuOpen && g_gloveRail.tick == now && g_gloveRail.owner == g_rifleSlot.id)
        visualGesture |= 2u | ((DWORD)(g_gloveRail.fraction * 1000.0f + 0.5f) << 2);
    float bolt[3] = {};
    const float* aim = g_riflePose.matrix;
    ArmJoint drawnSurface;
    const bool hasBolt = PlaceManualReloadParts(base, world, scale, now, scarabAmmo, bolt, drawnSurface);
    DWORD sliderContact = 256u;
    if (hasBolt && !nova && !heldPalm && !menuOpen)
        sliderContact = ScarabDrawnContact(drawnSurface, scale, now);
    else
        g_glovePinchSweep.tick = 0;
    const ArmVector palm = ArmWorldPoint(base, ArmVector(aim[3], aim[7], aim[11]));
    float offsets[5][3];
    for (int i = 0; i < 5; ++i)
    {
        const ArmVector delta = ArmWorldPoint(world, model[i] * scale) - palm;
        offsets[i][0] = delta.Dot(ArmVector(world[0], world[4], world[8]));
        offsets[i][1] = delta.Dot(ArmVector(world[2], world[6], world[10]));
        offsets[i][2] = -delta.Dot(ArmVector(world[1], world[5], world[9]));
    }
    // Sample both objects in the same draw, after wall contact and the arm solve.
    // Pair the held visual with the same entity's current interaction shape.
    const CampaignGripBounds& box = ActiveInventoryShape().bounds;
    const bool pair = heldPalm && (scarabAmmo & g_scarabMagazineOut) && !nova &&
        box.Valid() && (g_riflePose.inventoryPropMask & 4u);
    ArmVector center, half;
    ArmRotation rotation;
    if (pair)
    {
        float prop[12];
        CampaignHeldMagazineMatrix(base, *heldPalm, prop, false);
        half = (box.high - box.low) * (0.5f * scale);
        const ArmVector pivot = (box.high + box.low) * (0.5f * scale);
        const ArmRotation inverse = ArmMatrixRotation(world).Inverse();
        center = inverse.Rotate(ArmWorldPoint(prop, pivot) - ArmWorldPoint(world, model[4] * scale + pivot));
        rotation = NormalizeArmRotation(inverse * ArmMatrixRotation(prop));
    }
    const DWORD lock = WaitForSingleObject(g_rifleMutex, 0);
    if (lock == WAIT_OBJECT_0)
    {
        g_rifleData->dockItem = pair ? g_rifleSlot.id : 0;
        if (pair)
        {
            // Convert the solved CryEngine shape to the socket's OpenXR axes.
            const float shape[10] = {half.x, half.z, half.y, center.x, center.z, -center.y,
                rotation.axis.x, rotation.axis.z, -rotation.axis.y, rotation.w};
            memcpy(g_rifleData->dockHalf, shape, 3 * sizeof(float));
            memcpy(g_rifleData->dockCenter, shape + 3, 3 * sizeof(float));
            memcpy(g_rifleData->dockRotation, shape + 6, 4 * sizeof(float));
        }
        g_rifleData->menuMountTick = now;
        g_rifleData->menuMountItem = g_rifleSlot.id;
        g_rifleData->menuMountHelpers = helpers;
        memcpy(g_rifleData->menuMounts, offsets, sizeof(offsets));
        g_rifleData->sliderContact = sliderContact;
        g_rifleData->visualGesture = visualGesture;
        g_rifleData->scarabBoltTick = hasBolt ? now : 0;
        g_rifleData->scarabBoltItem = hasBolt ? g_rifleSlot.id : 0;
        memcpy(g_rifleData->scarabBoltOffset, bolt, sizeof(bolt));
    }
    if (lock == WAIT_OBJECT_0 || lock == WAIT_ABANDONED) ReleaseMutex(g_rifleMutex);
}

static bool AttachCampaignSightForAudit(void* actor, const char* name)
{
    // Follow ScriptBind_Weapon::AttachAccessory's interned name and item call.
    static const unsigned char call[] = {0x41, 0xFF, 0x92, 0x68, 0x04, 0x00, 0x00};
    if (memcmp(g_rifleGame + 0x265DE6, call, sizeof(call))) return false;
    void* item = ((RifleGetItem)(g_rifleGame + 0x225010))(NULL, actor);
    if (!item || item != g_rifleSlot.item) return false;
    const ULONG_PTR target = (*(const ULONG_PTR**)item)[0x468 / 8];
    if (target < (ULONG_PTR)g_rifleGame || target >= (ULONG_PTR)g_rifleGame + 0x7B4000) return false;
    void* pool = ((void* (*)())(g_rifleGame + 0x26B40))();
    if (!pool) return false;
    unsigned char* entry = ((unsigned char* (*)(void*, const char*))(g_rifleGame + 0x26FA0))(pool, name);
    if (!entry) return false;
    const char* interned = (const char*)entry + 0x10;
    ++*(int*)entry;
    ((void (*)(void*, const char**, bool, bool, bool, bool))target)(item, &interned, true, true, true, false);
    if (--*(int*)entry <= 0)
    {
        ((void (*)(void*, const char**))(g_rifleGame + 0x26C60))(pool, &interned);
        ((void (*)(void*))(g_rifleGame + 0x3920))(entry);
    }
    return true;
}

static void PollCampaignWeaponAudit(void* actor, ULONGLONG now)
{
    static ULONGLONG due;
    static const bool transportFixture = strstr(GetCommandLineA(), "-vr-fdr-transport-fixture") != NULL;
    if ((!CampaignWeaponAuditEnabled() && !transportFixture) || now < due) return;
    due = now + 100;
    const char path[] = "weapon-audit-next.txt";
    FILE* request = fopen(path, "r");
    if (!request) return;
    char command[100] = {};
    const bool read = fgets(command, sizeof(command), request) != NULL;
    fclose(request);
    if (!DeleteFileA(path) || !read) return;
    command[strcspn(command, "\r\n")] = 0;
    if (!CampaignWeaponAuditEnabled() &&
        strcmp(command, "i_giveitem DSG1") && strcmp(command, "select DSG1")) return;
    const char itemCharacters[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-";
    const bool give = !strncmp(command, "i_giveitem ", 11) && command[11] &&
        strspn(command + 11, itemCharacters) == strlen(command + 11);
    const bool select = !strncmp(command, "select ", 7) && command[7] &&
        strspn(command + 7, itemCharacters) == strlen(command + 7);
    static const bool sightAudit = strstr(GetCommandLineA(), "-vr-sight-audit") != NULL;
    const bool attach = sightAudit && !strncmp(command, "attach ", 7) &&
        (!strcmp(command + 7, "LaserSight") || !strcmp(command + 7, "PistolLaserSight") ||
         !strcmp(command + 7, "Reflex") || !strcmp(command + 7, "AssaultScope"));
    const bool magnify = sightAudit && (!strcmp(command, "qa_magnify 1") || !strcmp(command, "qa_magnify 0"));
    static const bool contactAudit = strstr(GetCommandLineA(), "-vr-contact-audit") != NULL;
    float x, y, z, yaw, pitch, roll;
    char trailing;
    const bool contactMove = contactAudit && !strncmp(command, "playerGoto ", 11) &&
        strspn(command + 11, "0123456789. -") == strlen(command + 11) &&
        sscanf(command + 11, "%f %f %f %f %f %f %c", &x, &y, &z, &yaw, &pitch, &roll, &trailing) == 6 &&
        fabs(x) <= 4096 && fabs(y) <= 4096 && fabs(z) <= 4096 &&
        fabs(yaw) <= 360 && fabs(pitch) <= 360 && fabs(roll) <= 360;
    bool sent = false;
    if (select)
    {
        const ULONG_PTR function = (*(const ULONG_PTR**)actor)[0x310 / 8];
        if (function > (ULONG_PTR)g_rifleGame && function < (ULONG_PTR)g_rifleGame + 0x7B4000)
        {
            ((void (*)(void*, const char*, bool, bool))function)(actor, command + 7, true, false);
            sent = true;
        }
    }
    else if (attach) sent = AttachCampaignSightForAudit(actor, command + 7);
    else if (magnify)
    {
        g_sightAuditMagnify = command[11] == '1';
        sent = true;
    }
    else if (give || contactMove || !strcmp(command, "i_noweaponlimit 1") || !strcmp(command, "i_unlimitedammo 1"))
        sent = RunConsoleCommand(command);
    char line[160];
    AppendTextFile("weapon-audit.log", line, sprintf(line, "Audit command sent=%d %s\n", sent, command));
}

static void* ReadWeaponHandSkeleton(void* entity, int slot, const char* required="Bip01 L Finger31")
{
    if (!entity || *(const void**)entity != g_rifleEntities + 0xC9680) return NULL;
    ULONG_PTR info[16] = {};
    const ULONG_PTR* methods = *(const ULONG_PTR**)entity;
    if (!((ArmSlotInfo)methods[0x240 / 8])(entity, slot, info) || !info[6]) return NULL;
    const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
    const ULONG_PTR* character = *(const ULONG_PTR**)info[6];
    if (!animation || (ULONG_PTR)character != animation + 0x1871A0) return NULL;
    void* skeleton = ((RifleGetObject)character[5])((void*)info[6]);
    if (!skeleton || *(const ULONG_PTR*)skeleton != animation + 0x187ED0) return NULL;
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    return ((ArmJointId)table[3])(skeleton, required) >= 0 ? skeleton : NULL;
}

static void AuditStockLeftHand(void* actorEntity, void* item, ULONGLONG now)
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-stock-grip-audit") != NULL;
    static void* previous;
    static ULONGLONG sampleAt;
    if (!enabled || !item) return;
    if (item != previous) { previous = item; sampleAt = now + 1000; return; }
    if (!sampleAt || now < sampleAt) return;
    sampleAt = 0;
    InspectCampaignOptics(item, now);
    const char* itemClass = CampaignItemClass(item);
    if (!itemClass || !*itemClass) return;
    void* itemEntity = *(void**)((unsigned char*)item + 0x18);
    const int slots[] = {2, 0, 1, 3, 4, 5, 6, 7, 8};
    void* skeleton = NULL;
    int sourceSlot = -1;
    for (unsigned int i = 0; i < sizeof(slots)/sizeof(slots[0]) && !skeleton; ++i)
    {
        skeleton = ReadWeaponHandSkeleton(itemEntity, slots[i]);
        if (skeleton) sourceSlot = slots[i];
    }
    if (!skeleton) skeleton = ReadWeaponHandSkeleton(actorEntity, 0);
    if (!skeleton) return;
    char source[120];
    AppendTextFile("weapon-audit.log", source, sprintf(source, "Stock grip source %.32s itemSlot=%d\n", itemClass, sourceSlot));
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    const ArmJointId find = (ArmJointId)table[3];
    const ArmGetJoint relative = (ArmGetJoint)table[9], rest = (ArmGetJoint)table[10];
    for (int finger = 0; finger < 5; ++finger)
        for (int segment = 0; segment < 3; ++segment)
        {
            char name[40];
            if (segment) sprintf(name, "Bip01 L Finger%d%d", finger, segment);
            else sprintf(name, "Bip01 L Finger%d", finger);
            const int id = find(skeleton, name);
            if (id < 0) continue;
            const ArmRotation delta = rest(skeleton, id)->rotation.Inverse() * relative(skeleton, id)->rotation;
            const float sign = delta.w < 0 ? -1.0f : 1.0f;
            char line[130];
            AppendTextFile("weapon-audit.log", line, sprintf(line, "Stock grip %.30s %d %d %.5f %.5f %.5f %.5f\n",
                itemClass, finger, segment, delta.axis.x * sign, delta.axis.y * sign, delta.axis.z * sign, delta.w * sign));
        }
}

static DWORD g_lastCampaignVehicle;
static ArmVector g_lastCampaignVehicleSeat;

static void UpdateCampaignVehicleEntry(void* actor, const float* actorWorld, CampaignVehicleSeat seat, ULONGLONG now)
{
    bool canEnter = false;
    if (actorWorld)
    {
        const ArmVector position(actorWorld[3], actorWorld[7], actorWorld[11]);
        const ArmVector toSeat = g_lastCampaignVehicleSeat - position;
        if (seat != CampaignOnFoot && seat != CampaignStationaryGun)
        {
            // CActor stores the linked vehicle's id at the start of its validated EntityLink.
            const ULONG_PTR* table = *(const ULONG_PTR**)actor;
            if (table[0x2C8 / 8] == (ULONG_PTR)(g_rifleGame + 0x1E5F0))
            {
                g_lastCampaignVehicle = *(const DWORD*)((const unsigned char*)actor + 0xCA0);
                g_lastCampaignVehicleSeat = position;
            }
        }
        else if (seat == CampaignOnFoot && toSeat.Dot(toSeat) <= 6.0f*6.0f)
        {
            DWORD actorId = *(const DWORD*)((const unsigned char*)actor + 0x10);
            canEnter = CampaignVehicleCanEnter(CampaignVehicleById(g_lastCampaignVehicle), actorId);
        }
    }
    InterlockedExchange64(&g_campaignVehicleEntryTick, canEnter ? now : 0);
}

static void* CampaignVehicleEntity(DWORD id)
{
    if (!id || !CampaignVehicleById(id)) return NULL;
    const unsigned char* script = (const unsigned char*)GetModuleHandleA("CryScriptSystem.dll");
    static const unsigned char lookup[] = {0x48,0x8B,0x88,0x98,0,0,0,0x48,0x8B,0x01,0xFF,0x50,0x50};
    if (!script || memcmp(script + 0x37961, lookup, sizeof(lookup))) return NULL;
    ULONG_PTR env, system, table, find;
    if (!SafePeek(script + 0x8A6E0, &env) || !env ||
        !SafePeek((const void*)(env + 0x98), &system) || !system ||
        !SafePeek((const void*)system, &table) || !table ||
        !SafePeek((const void*)(table + 0x50), &find) || !find) return NULL;
    void* entity = ((void* (*)(void*, DWORD))find)((void*)system, id);
    return entity && *(const void**)entity == g_rifleEntities + 0xC9680 ? entity : NULL;
}

static volatile LONG64 garageTick;
static bool IsGarageTurret(){
    const ULONGLONG now=GetTickCount64(),at=InterlockedCompareExchange64(&garageTick,0,0);
    return at && now>=at && now-at<150;
}
static void ApplyCampaignChaseCamera(float* camera)
{
    const ULONGLONG now = GetTickCount64();
    if (CurrentCampaignVehicleSeat(now) != CampaignArmedDriver) return;
    void* entity = CampaignVehicleEntity(g_lastCampaignVehicle);
    if (_stricmp(CampaignEntityClass(entity), "icv")) return;
    const float* body = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(entity);
    if (!body) return;
    const ArmVector forward(body[1], body[5], 0);
    const float length = forward.Length();
    if (!(length > 0.25f && length < 1.1f)) return;
    const ArmVector heading = forward * (1.0f / length);
    const ArmVector origin(body[3], body[7], body[11]);
    const ArmVector nativePosition(camera[3], camera[7], camera[11]);

    // Keep the ICV's neutral chase framing anchored to the chassis. The engine
    // still owns turret rotation and the other seats' views.
    const ArmVector pivot = origin + ArmVector(0, 0, 3.0f);
    const ArmVector offset = heading * -5.7f + ArmVector(0, 0, 0.9f);
    const float distance = offset.Length();
    const float hit = CampaignEnvironmentHit(pivot, offset);
    const float fraction = hit >= 0.0f ? max(0.0f, hit - 0.30f) / distance : 1.0f;
    const ArmVector position = pivot + offset * fraction;
    const float pitch = -0.25f;
    const float horizontal = (float)sqrt(1.0f - pitch * pitch);
    camera[0] = heading.y; camera[1] = heading.x * horizontal; camera[2] = -heading.x * pitch; camera[3] = position.x;
    camera[4] = -heading.x; camera[5] = heading.y * horizontal; camera[6] = -heading.y * pitch; camera[7] = position.y;
    camera[8] = 0; camera[9] = pitch; camera[10] = horizontal; camera[11] = position.z;

    static const bool trace = strstr(GetCommandLineA(), "-vr-view-visibility-trace") != NULL;
    static ULONGLONG next;
    if (!trace || now < next) return;
    next = now + 180;
    const ArmVector right(heading.y, -heading.x, 0);
    const ArmVector nativeOffset = nativePosition - origin;
    const ArmVector chaseOffset = position - origin;
    char line[240];
    const int count = sprintf(line, "ICV chase tick=%I64u native=(%.3f,%.3f,%.3f) rear=(%.3f,%.3f,%.3f) wall=%.3f\n",
        now, nativeOffset.Dot(right), nativeOffset.Dot(heading), nativeOffset.z,
        chaseOffset.Dot(right), chaseOffset.Dot(heading), chaseOffset.z, hit);
    AppendTextFile("quest_movement.txt", line, count);
}

static bool SequenceHead(void* entity, const float* root, float* eye) {if (!entity) return false;
    ULONG_PTR slot[16] = {};
    const ULONG_PTR* methods = *(const ULONG_PTR**)entity;
    if (!((ArmSlotInfo)methods[0x240 / 8])(entity, 0, slot) || !slot[6]) return false;
    void* character = (void*)slot[6];
    const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
    const ULONG_PTR* characterTable = *(const ULONG_PTR**)character;
    if (!animation || (ULONG_PTR)characterTable != animation + 0x1871A0) return false;
    void* skeleton = ((RifleGetObject)characterTable[5])(character);
    if (!skeleton || *(const ULONG_PTR*)skeleton != animation + 0x187ED0) return false;
    const ULONG_PTR* table = *(const ULONG_PTR**)skeleton;
    const ArmJointId jointId = (ArmJointId)table[3];
        int head=jointId(skeleton,"Bip01 Head");
    if(head<0)head=jointId(skeleton,"head");
    if(head<0)return false;
    const ArmJoint* joint=((ArmGetJoint)table[7])(skeleton,head);
    const float* world=((RifleSlotWorld)(g_rifleEntities+0x8190))(entity,0);
    if(!joint||!world)return false;
    ArmVector p=ArmWorldPoint(world,joint->point);
    ArmVector delta=p-ArmVector(root[3],root[7],root[11]);
    if(!(delta.Dot(delta)>.04f && delta.Dot(delta)<9.f))return false;
    eye[0]=p.x;eye[1]=p.y;eye[2]=p.z+.055f;
    return true;
}
#include "CarryFire.inl"
static void UpdateCellSwitch(const float*,bool,ULONGLONG);
static void UpdateRifleView(void* viewObject, const void* params)
{
    g_rifleOriginalView(viewObject, params);
    ULONGLONG now = GetTickCount64();
    StageHandEyes();now=GetTickCount64();const bool fresh = ReadRiflePose(now);
    const bool inspecting = fresh && (g_riflePose.handFlags & 8) != 0;
    const unsigned int campaign = CampaignBridgeState();
    const bool stockIntro = (campaign & 4) != 0;
    const bool suitCall = (campaign & 8) != 0;
    const bool tracked = !stockIntro && fresh && !(g_riflePose.handFlags & g_rifleHandsOnly) && (!inspecting || WeaponSetupIsOpen());
    void* actor = (unsigned char*)viewObject - 0x20;
    if (actor != RifleClientActor()) return;
    EndCampaignVisualPose();
    ScarabMagazineFrame magazine;
    CampaignCostumeFrame costume; CarryFireFrame carryFire;
    CampaignDockedFrame docked;
    CampaignBeltPropFrame beltProps; OffhandFrame offhand;
    void* actorEntity = *(void**)((unsigned char*)actor + 0x18);
    const bool sequencePose = CampaignKeepsTrackedSequencePose();
    const bool modulesPose = CampaignSuitModulesMenuActive(now);
    if (CampaignWeaponAuditEnabled())
    {
        static unsigned int last = (unsigned int)-1;
        const unsigned int state = (g_rifleData ? 1u : 0u) | (fresh ? 2u : 0u) | (tracked ? 4u : 0u) |
            (sequencePose ? 8u : 0u) | (CampaignPresentationIsFlat() ? 16u : 0u);
        if (last != state)
        {
            last = state;
            char line[180];
            AppendTextFile("weapon-audit.log", line, sprintf(line,
                "Rifle input state=0x%02X now=%I64u pose=%I64u flags=0x%08X\n",
                state, now, g_riflePose.tick, g_riflePose.handFlags));
        }
    }
    const float* actorWorld = actorEntity && *(const void**)actorEntity == g_rifleEntities + 0xC9680
        ? ((RifleEntityWorld)(g_rifleEntities + 0x7970))(actorEntity) : NULL;
    float base[12];
    MakeRifleBase((const float*)params, base);
    const float* qView=(const float*)params;
    InterlockedExchange(&swimElevation,(LONG)(20000.f*(qView[4]*qView[5]+qView[6]*qView[3])));
        g_gouldBell.Update(base,actorWorld && fresh && tracked && !sequencePose && !modulesPose &&
        !CampaignPresentationIsFlat() && !CampaignScriptedCamera(),now);
    UpdateCellSwitch(base,actorWorld && fresh && tracked && !sequencePose && !modulesPose &&
        !CampaignPresentationIsFlat() && !CampaignScriptedCamera(),now);
    static ULONGLONG nextWater;
    static void* waterActor;
    if(actorWorld && (actorEntity!=waterActor || now>=nextWater)){
        waterActor=actorEntity;nextWater=now+150;
        RunConsoleCommand("#if not C2VRSampleWater then Script.ReloadScript('Scripts/Crysis2VR/Swim.lua') end if C2VRSampleWater then C2VRSampleWater() end");
    }
    const bool anchor=sequencePose || (stockIntro && CampaignScriptedCamera());
    float eye[3];
    bool valid=anchor && actorWorld && !suitCall && SequenceHead(actorEntity,actorWorld,eye);
    UpdateCampaignSequencePlayerView(actorEntity, actorWorld, base, anchor,valid?eye:NULL);
    if (g_rifleData)
        InterlockedExchange(&g_rifleData->sequenceState, (LONG)(((DWORD)now << 1) | (sequencePose ? 1u : 0u)));
    if (sequencePose)
    {
        ReadCampaignTrackedSequenceView(base);
        g_riflePose.supportingItem = 0;
    }
    if (g_contactActor != actorEntity)
    {
        g_lastCampaignVehicle = 0;
        ResetCampaignContacts();
        g_contactActor = actorEntity;
    }
    if (CampaignPresentationIsFlat() || (CampaignScriptedCamera() && !sequencePose && !modulesPose && !(suitCall && tracked)))
    {
        PublishCampaignHeldGrab(0, now);
        InterlockedExchange64(&g_campaignPropAttachment, 0);
        RestoreCampaignHeldActorSlot();
        ResetCampaignContacts();
        RestoreCampaignArms(actorEntity);
        DrawMountedGunInWorld(actorEntity, NULL);
        UseCampaignStockNear(true, "scripted scene");
        InterlockedExchange64(&g_campaignVehicleEntryTick, 0);
        return;
    }
    PollCampaignWeaponAudit(actor, now);
    CampaignVehicleSeat seat = ReadCampaignVehicleSeat(actor);
    void* item = (seat == CampaignOnFoot || seat == CampaignGunner) ? ((RifleGetItem)(g_rifleGame + 0x225010))(NULL, actor) : NULL;
    if (!fresh) AuditStockLeftHand(actorEntity, item, now);
    if (item)
    {
        // These are the IsMounted and IsUsed slots from this build's ScriptBind_Item.
        const ULONG_PTR* table = *(const ULONG_PTR**)item;
        if (((bool (*)(void*))table[0x300 / 8])(item) && ((bool (*)(void*))table[0x1a8 / 8])(item))
        {
            if(seat==CampaignOnFoot)seat = CampaignStationaryGun;
        } else if(seat==CampaignGunner)item=NULL;
    }
    UpdateCampaignVehicleEntry(actor, actorWorld, seat, now);
    bool garageSeat=seat==CampaignGunner;
    if(seat==CampaignGunner && g_lastCampaignVehicle){
        void* gun=CampaignVehicleEntity(g_lastCampaignVehicle);
         // Gunner only. Drivers and standalone emplacements retain their routes.
        static DWORD lastGun;
        if(gun && lastGun!=g_lastCampaignVehicle){
            lastGun=g_lastCampaignVehicle;
            char msg[160];AppendTextFile("quest_movement.txt",msg,sprintf(msg,"Gunner vehicle=%u class=%.40s tick=%I64u\n",lastGun,CampaignEntityClass(gun),now));
        }
    }
    InterlockedExchange64(&garageTick,garageSeat?now:0);
    const LONG64 seatSample = ((LONG64)now << 3) | seat;
    const LONG64 previousSeat = InterlockedExchange64(&g_campaignSeatSample, seatSample);
    if (g_rifleData) InterlockedExchange64(&g_rifleData->vehicleSeatSample, seatSample);
    if ((previousSeat & 7) != seat)
    {
        char line[100];
        const int length = sprintf(line, "Native mounted control tick=%I64u mode=%d\n", now, (int)seat);
        AppendTextFile("quest_movement.txt", line, (unsigned long)length);
    }
    if (!g_rifleData && !g_rifleSlot.item) return;
    if (seat != CampaignOnFoot)
    {
        PublishCampaignHeldGrab(0, now);
        InterlockedExchange64(&g_campaignPropAttachment, 0);
        RestoreCampaignHeldActorSlot();
        ResetCampaignContacts();
        RestoreCampaignArms(actorEntity);
        PublishCampaignVisor(false, now);
        if (seat == CampaignStationaryGun) PublishCampaignEquipment(actor, item, 0, now);
        const bool showMounted = seat == CampaignStationaryGun || (seat == CampaignGunner && item);
        DrawMountedGunInWorld(actorEntity, showMounted ? item : NULL);
        UseCampaignStockNear(showMounted, "StationaryGun");
        PublishWeaponSupport(0, 0, NULL);
        if (g_rifleData)
        {
            InterlockedExchange(&g_rifleData->stanceSample, 0);
        }
        g_rifleSlot.item = NULL;
        return;
    }
    DrawMountedGunInWorld(actorEntity, NULL);
    // A release is valid only for the item this view just drew in the left hand.
    // Consume an edge once even when several draws read the same bridge sample.
    static DWORD leftOwner;
    static ULONGLONG lastCarry;
    const bool release = (g_riflePose.handFlags & g_releaseItem) != 0;
    const bool sameOwner = tracked && !inspecting && !sequencePose && !modulesPose && !WeaponSetupIsOpen() &&
        item && item == g_rifleSlot.item && g_rifleSlot.id && g_riflePose.supportingItem == g_rifleSlot.id &&
        (g_riflePose.handFlags & 1) && *(const DWORD*)((const unsigned char*)item + 0x10) == g_rifleSlot.id;
    if (release && sameOwner && leftOwner == g_rifleSlot.id && now >= lastCarry && now - lastCarry <= 135)
    {
        leftOwner = 0;
        const bool sent = RunConsoleCommand("i_dropitem");
        char line[120];
        AppendTextFile("campaign_rifle.txt", line, sprintf(line, "VR item release tick=%I64u id=%u sent=%d\n",
            now, g_rifleSlot.id, sent));
        g_riflePose.supportingItem = 0;
        PublishWeaponSupport(0, 0, NULL);
        return;
    }
    if (release) g_riflePose.supportingItem = 0;
    leftOwner = sameOwner && !release && (g_riflePose.handFlags & g_freeRightHand) ? g_rifleSlot.id : 0;
    lastCarry = now;
    InspectCampaignOptics(item, now);
    const char* itemClass = CampaignItemClass(item);
    AuditCampaignMagazineMesh(item, itemClass);
    const bool swarmer = !_stricmp(itemClass,"Swarmer");
    if(g_rifleData) InterlockedExchange(&g_rifleData->guidedTick,
        swarmer && tracked && !inspecting && !sequencePose && !modulesPose && !suitCall &&
        !CampaignScriptedCamera() && !CampaignPresentationIsFlat() ? (LONG)now : 0);
    InterlockedExchange64(&s_swarmerSeen,swarmer && tracked && !sequencePose && !modulesPose ? now : 0);
    const bool carriedHmg = !_stricmp(itemClass, "HMG");
    const bool c4 = !_stricmp(itemClass, "C4");
    const bool visor = !_stricmp(itemClass, "Binoculars");
    PublishCampaignVisor(visor, now);
    const bool unarmed = !item || !_stricmp(itemClass, "NoWeapon") || !_stricmp(itemClass, "Fists");
    const bool stealthGrab = CampaignStealthGrabActive();
    static bool previousStealthGrab;
    if (stealthGrab != previousStealthGrab)
    {
        previousStealthGrab = stealthGrab;
        char line[104];
        const int length = sprintf(line, "VR stealth grab pose active=%d tick=%I64u\n", stealthGrab, now);
        AppendTextFile("campaign_rifle.txt", line, length);
    }
    const CampaignGrab grab = stockIntro || stealthGrab ? CampaignGrab() : ReadCampaignGrab(item);
    const DWORD combatTarget = fresh && grab.actor && grab.entity ? grab.id : 0;
    if (!combatTarget) g_campaignGrabDraw.targetId = 0;
    if (g_campaignHeldActorSlot.id && g_campaignHeldActorSlot.id != combatTarget)
        RestoreCampaignHeldActorSlot();
    DrawCampaignGrabInWorld(grab, now);
    const bool holdingProp = grab.entity && !grab.actor;
    PublishCampaignHeldGrab(grab.entity ? grab.id : 0, now);
    if (!holdingProp) InterlockedExchange64(&g_campaignPropAttachment, 0);
    const bool independentHands = modulesPose || stealthGrab || grab.itemSelected;
    const DWORD grenades = FindCampaignGrenades(actor, itemClass, now);
    PublishCampaignEquipment(actor, visor ? NULL : item, grenades, now,
        tracked && !inspecting && !sequencePose && !modulesPose && !holdingProp && !combatTarget);
    if (g_riflePose.inventoryPropMask & 4u)
    {
        DWORD owner;
        memcpy(&owner, &g_riflePose.inventoryPropTransforms[0][7], sizeof(owner));
        const DWORD current = item && item == g_scarabReloadItem ?
            *(const DWORD*)((const unsigned char*)item + 0x10) : 0;
        g_riflePose.inventoryPropMask = CampaignInventoryVisualMask(g_riflePose.inventoryPropMask, owner, current);
        if (!(g_riflePose.inventoryPropMask & 4u)) g_riflePose.handFlags &= ~g_rifleHoldingMagazine;
    }
    MechanicalRail(fresh && item==g_scarabReloadItem ? item : NULL, item ? *(DWORD*)((BYTE*)item+0x10):0,
        item && g_riflePose.scarabBoltGripItem==*(DWORD*)((BYTE*)item+0x10),g_riflePose.scarabBoltProgress);
    const bool boltBlocksFire = fresh && item && item == g_scarabReloadItem &&
        (g_riflePose.handFlags & g_rifleScarabReload) && ((g_scarabReloadAmmo & g_scarabBoltOpen) ||
        (g_riflePose.scarabBoltGripItem && g_riflePose.scarabBoltGripItem == *(const DWORD*)((const unsigned char*)item + 0x10)));
    InterlockedExchange64(&g_questScarabBoltBlocked, boltBlocksFire ? now : 0);
    if (item && item == g_scarabReloadItem && (g_scarabReloadAmmo & g_scarabMagazineOut) &&
        !(g_scarabReloadAmmo & g_manualReloadNova) && !kInventoryProfiles[g_inventoryIndex].embedded &&
        (g_riflePose.handFlags & g_rifleScarabReload))
    {
        const unsigned char* itemData = (const unsigned char*)item;
        magazine.Hide(*(const DWORD*)(itemData + 0x10), *(void* const*)(itemData + 0x18));
    }
    const LONG64 previousVisor = InterlockedExchange64(&g_questVisorTick, visor ? (LONG64)now : 0);
    if (visor != (previousVisor != 0))
    {
        const char* line = visor ? "Native tactical visor opened.\n" : "Native tactical visor closed.\n";
        AppendTextFile("quest_movement.txt", line, (unsigned long)strlen(line));
    }
    UpdateCampaignFiringHeading(actor, item, tracked && !c4 && !sequencePose ? actorWorld : NULL, base, now);
    PublishCampaignStance(actorWorld, (const float*)params, base, now, unarmed, grenades != 0);
    // Publish the unadjusted game heading before using the tracked pose's reference.
    const bool freshInventory = g_riflePose.inventoryPropMask && g_riflePose.tick && g_riflePose.tick <= now &&
        now - g_riflePose.tick <= 150;
    if ((fresh || freshInventory) && !sequencePose && g_riflePose.hasRoomTurnYaw == 1) ApplyRoomTurnBasis(base, g_riflePose.roomTurnYaw);
    if (stockIntro)
    {
        ResetCampaignContacts();
        RestoreCampaignArms(actorEntity);
        UseCampaignStockNear(true, "stock opening animation");
        PublishWeaponSupport(0, 0, NULL);
        g_rifleSlot.item = NULL;
        return;
    }
    if (fresh) UpdateCampaignHeadClearance(base, now);
    else ResetCampaignContacts();
    if (!inspecting && !sequencePose && !modulesPose && !visor && (freshInventory || (fresh && ScarabDiscardVisible(now))))
    {
        const DWORD actorId = *(const DWORD*)((const unsigned char*)actor + 0x10);
        beltProps.Draw(actorEntity, actorId, base, item == g_scarabReloadItem ? item : NULL, grenades);
    }
    const bool beltGrenade = UpdateCampaignGrenade(actor, item, base, grenades, visor, fresh && !inspecting, now);
    const bool offhandHeld=g_campaignGrenade.carrier && g_campaignGrenade.wasHeld;
    InterlockedExchange(&g_questBeltGrenadeActive, g_campaignGrenade.item != 0 && !g_campaignGrenade.carrier);
    if (!independentHands && !fresh && !g_rifleSlot.item)
    {
        RestoreCampaignArms(actorEntity);
        UseCampaignStockNear(true, "no current tracked hands");
        return;
    }
    bool emptyHands = fresh && !inspecting && (g_riflePose.handFlags & 1) != 0;
    if (emptyHands && actorEntity && *(const void**)actorEntity == g_rifleEntities + 0xC9680)
    {
        const float* actorWorld = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(actorEntity);
        // Leave the original animation in control for views away from the player's body.
        emptyHands = actorWorld && fabs(base[3] - actorWorld[3]) < 0.8f &&
            fabs(base[7] - actorWorld[7]) < 0.8f &&
            base[11] - actorWorld[11] >= 0.25f && base[11] - actorWorld[11] <= 2.25f;
    }
    else emptyHands = false;
    // Menus and grabs can draw a stock arm. Use the tracked hand rig independently of the native item.
    const bool independentHandPose = independentHands && fresh && (g_riflePose.handFlags & 1) != 0;
    void* entity = NULL;
    DWORD id = 0;
    const ULONG_PTR itemType = item ? *(const ULONG_PTR*)item - (ULONG_PTR)g_rifleGame : 0;
    if (!unarmed && (c4 || swarmer || carriedHmg || itemType == 0x80C628 || itemType == 0x81D918 || itemType == 0x81E438))
    {
        const unsigned char* data = (const unsigned char*)item;
        entity = *(void* const*)(data + 0x18);
        id = *(const DWORD*)(data + 0x10);
        if (entity && *(const void**)entity != g_rifleEntities + 0xC9680) entity = NULL;
    }
    if (beltGrenade || grab.itemSelected || stealthGrab || !entity || !id)
    {
        ArmVector leftPalm, neck;
        void* grabbedActor = stealthGrab ? CampaignRenderEntity(CampaignStealthGrabTarget(actor)) :
            grab.actor ? grab.entity : NULL;
        const bool gripNeck = independentHandPose && CampaignGrabNeck(grabbedActor, combatTarget, base, now, neck);
        if (!gripNeck && g_campaignHeldActorSlot.id) RestoreCampaignHeldActorSlot();
        // The temporary hand rig and the character pose may arrive on separate frames.
        // Retain only the snapshot while waiting. Never display art for an unknown target.
        const bool waitingForPose = grab.itemSelected && (!grab.entity || (grab.actor && !gripNeck));
        if ((waitingForPose || (unarmed && now - g_rightCostume.visibleAt <= 200)) &&
            !g_rightCostume.heldId && !inspecting && !holdingProp && !stealthGrab && !beltGrenade &&
            !modulesPose && !sequencePose && !WeaponSetupIsOpen() && fresh && now - g_rightCostume.visibleAt <= 1500)
            costume.keep = true;
        const bool showCostume = independentHandPose && combatTarget && !stealthGrab && !inspecting &&
            !beltGrenade && !modulesPose && !sequencePose && !WeaponSetupIsOpen() &&
            g_rightCostume.Prepare(actorEntity, *(const DWORD*)((const unsigned char*)actor + 0x10), combatTarget, now);
        const ArmJoint capturedGlove = showCostume ? g_rightCostume.Glove(base) : ArmJoint();
        const bool armsApplied = (independentHandPose || ((unarmed || beltGrenade) && emptyHands)) &&
            ApplyCampaignArms(actorEntity, base, NULL, 1.0f, false, now,
                beltGrenade || holdingProp ? &leftPalm : NULL, gripNeck ? &neck : NULL,
                gripNeck && combatTarget != 0, false, showCostume ? &capturedGlove : NULL);
        if (showCostume && armsApplied) costume.keep = g_rightCostume.Display(now);
        if(!costume.keep && g_rightCostume.heldId && (combatTarget==g_rightCostume.heldId || !combatTarget) &&
           grab.itemSelected && now-g_rightCostume.drawTick<300 && !stealthGrab) costume.keep=true;
        if(showCostume && armsApplied && costume.keep && (g_riflePose.gripLevels>>16)>27000 && !visor && !suitCall && UpgradeGameFocused() &&
            !CampaignPresentationIsFlat() && !(g_riflePose.handFlags & g_freeRightHand))
            carryFire.Poll(combatTarget, now);
        if (armsApplied && holdingProp) DrawCampaignPropAtPalm(grab, item, base, leftPalm, now);
        else InterlockedExchange64(&g_campaignPropAttachment, 0);
        static void* previousNeckTarget;
        if (gripNeck && armsApplied && grabbedActor != previousNeckTarget)
        {
            char line[145];
            const int count = sprintf(line, "VR grab anchored on neck tick=%I64u class=%s stealth=%u\n",
                now, CampaignEntityClass(grabbedActor), stealthGrab);
            AppendTextFile("campaign_rifle.txt", line, count);
        }
        previousNeckTarget = gripNeck && armsApplied ? grabbedActor : NULL;
        if (!armsApplied) RestoreCampaignArms(actorEntity);
        UseCampaignStockNear(!independentHands && !armsApplied && !beltGrenade, "stock item or unarmed fallback");
        if (beltGrenade && g_campaignGrenade.wasHeld)
        {
            if (!armsApplied) leftPalm = ArmWorldPoint(base, g_campaignGrenade.hand);
            DrawCampaignGrenade(g_campaignGrenade, item, base, leftPalm, now);
        }
        PublishWeaponSupport(0, 0, NULL);
        if (!beltGrenade) InterlockedExchange64(&g_rifleActiveAttachment, 0);
        g_rifleSlot.item = NULL;
        return;
    }
    const RifleSlotLocal getLocal = (RifleSlotLocal)(g_rifleEntities + 0x81D0);
    const RifleSetEntityWorld setWorld = (RifleSetEntityWorld)(g_rifleEntities + 0xB7D0);
    const RifleGetSlotFlags getFlags = (RifleGetSlotFlags)(g_rifleEntities + 0x82C0);
    const RifleSetSlotFlags setFlags = (RifleSetSlotFlags)(g_rifleEntities + 0x8280);
    const unsigned int flags = getFlags(entity, 0);
    const float* slotLocal = getLocal(entity, 0, false);
    const float* current = ((RifleEntityWorld)(g_rifleEntities + 0x7970))(entity);
    if (!current || !slotLocal)
    {
        if (!independentHandPose || !ApplyCampaignArms(actorEntity, base, NULL, 1.0f, false, now))
            RestoreCampaignArms(actorEntity);
        UseCampaignStockNear(!independentHands, "no tracked item slot");
        return;
    }
    const bool sameSlot = item == g_rifleSlot.item && entity == g_rifleSlot.entity && id == g_rifleSlot.id;
    const bool ownTransform = sameSlot && SameRifleMatrix(current, g_rifleSlot.applied);
    if (!tracked || independentHands)
    {
        if (ownTransform) setWorld(entity, g_rifleSlot.stock, 0);
        if (sameSlot && flags == g_rifleSlot.appliedFlags && flags != g_rifleSlot.stockFlags)
            setFlags(entity, 0, g_rifleSlot.stockFlags);
        const bool armsApplied = (independentHandPose || (!(flags & 1) && emptyHands)) &&
            ApplyCampaignArms(actorEntity, base, NULL, 1.0f, false, now);
        if (!armsApplied) RestoreCampaignArms(actorEntity);
        UseCampaignStockNear(!independentHands && !armsApplied, "stock first-person fallback");
        PublishWeaponSupport(0, 0, NULL);
        InterlockedExchange64(&g_rifleActiveAttachment, 0);
        g_rifleSlot.item = NULL;
        return;
    }

    const ULONG_PTR* itemTable = *(const ULONG_PTR**)item;
    const unsigned char* stats = (c4 || swarmer) ? NULL : (const unsigned char*)((RifleGetObject)itemTable[0x410 / 8])(item);
    if ((!c4 && !swarmer && (!stats || !(stats[0x20] & 1))) || !(flags & 1))
    {
        if (ownTransform) setWorld(entity, g_rifleSlot.stock, 0);
        if (sameSlot && flags == g_rifleSlot.appliedFlags && flags != g_rifleSlot.stockFlags)
            setFlags(entity, 0, g_rifleSlot.stockFlags);
        const bool armsApplied = !(flags & 1) && emptyHands &&
            ApplyCampaignArms(actorEntity, base, NULL, 1.0f, false, now);
        if (!armsApplied) RestoreCampaignArms(actorEntity);
        UseCampaignStockNear(!armsApplied, "stock first-person fallback");
        PublishWeaponSupport(0, 0, NULL);
        InterlockedExchange64(&g_rifleActiveAttachment, 0);
        g_rifleSlot.item = NULL;
        return;
    }

    if (!sameSlot)
    {
        g_weaponContact.Reset();
        float* muzzle = g_rifleSlot.muzzle;
        memset(muzzle, 0, sizeof(g_rifleSlot.muzzle));
        if (!c4 && !swarmer) ((RifleHelperPos)(g_rifleGame + 0x2415A0))(item, muzzle, 0, "weapon_term", false, false);
        g_rifleSlot.grip = &CampaignWeaponGrip(itemClass);
        g_rifleSlot.supportCurl = CampaignWeaponFingerCurl(itemClass);
        g_rifleSlot.magnifier = 0;
        g_rifleSlot.sniperScope = !_stricmp(itemClass, "DSG1") || !_stricmp(itemClass, "Gauss") ||
            !_stricmp(itemClass, "CellGauss");
        const ArmVector& right = g_rifleSlot.grip->right.point;
        const ArmVector& left = g_rifleSlot.grip->left.point;
        char line[240];
        const int count = sprintf(line, "Weapon grip %.40s id=%u right=(%.4f,%.4f,%.4f) left=(%.4f,%.4f,%.4f) support=%d\n",
            itemClass, id, right.x, right.y, right.z, left.x, left.y, left.z, g_rifleSlot.grip->support);
        AppendTextFile("campaign_rifle.txt", line, count);
    }
    if(swarmer && !inspecting){
        // Handle bar vertices lie 60-70 mm along negative local X from the moving hinge.
        static WeaponGrip live;
        live=CampaignWeaponGrip("Swarmer");
        void* sk=ReadWeaponHandSkeleton(entity,0,"handle_left");
        if(sk){
            const ULONG_PTR* methods=*(const ULONG_PTR**)sk;
            const int bone=((ArmJointId)methods[3])(sk,"handle_left");
            const ArmJoint* handle=bone>=0 ? ((ArmGetJoint)methods[7])(sk,bone) : NULL;
            if(handle){
                ArmVector palm=handle->point+handle->rotation.Rotate(ArmVector(-.063f,0,0));
                if((palm-live.left.point).Length()<.18f)live.left.point=palm;
            }
        }
        g_rifleSlot.grip=&live;
        if(CampaignWeaponAuditEnabled()){
            static ULONGLONG next;
            if(now>=next){
                next=now+350;
                char line[150]; const ArmVector& p=live.left.point;
                AppendTextFile("campaign_rifle.txt",line,sprintf(line,"Swarmer handle tick=%I64u skeleton=%d center=(%.4f,%.4f,%.4f) held=%d\n",now,sk!=NULL,p.x,p.y,p.z,g_riflePose.supportingItem==id));
            }
        }
    }
    PublishWeaponSupport(now, id, inspecting ? NULL : g_rifleSlot.grip);
    g_rifleSlot.item = item;
    g_rifleSlot.visualOnly = c4;
    g_rifleSlot.swarmAim = swarmer;
    g_rifleSlot.entity = entity;
    g_rifleSlot.id = id;
    if (!ownTransform) memcpy(g_rifleSlot.stock, current, sizeof(g_rifleSlot.stock));
    if (!sameSlot || flags != g_rifleSlot.appliedFlags) g_rifleSlot.stockFlags = flags;
    // Draw the detached rifle with the world lens. The stock near pass can
    // stay hidden, including the screen-space hands from the old animation.
    g_rifleSlot.appliedFlags = flags & ~2u;
    if (flags != g_rifleSlot.appliedFlags) setFlags(entity, 0, g_rifleSlot.appliedFlags);

    float* world = g_rifleSlot.world;
    memcpy(world, base, sizeof(base));
    ApplyRendererEye(world, g_riflePose.matrix);
    const float modelScale = inspecting ? 0.64f : g_rifleModelScale;
    const ArmVector palmInWeapon = g_rifleSlot.grip->right.point * modelScale;
    if (!inspecting)
    {
        const ArmVector offset = ArmWorldPoint(world, palmInWeapon) - ArmVector(world[3], world[7], world[11]);
        world[3] -= offset.x; world[7] -= offset.y; world[11] -= offset.z;
    }
    if (!inspecting && (g_riflePose.handFlags & 4))
    {
        const float* head = g_riflePose.head;
        const ArmVector shoulder = ArmWorldPoint(base,
            ArmVector(head[0],head[1],head[2]) + CampaignShoulderOffset(0.18f, CampaignCharacterScale()));
        const ArmVector goal = ArmWorldPoint(world, palmInWeapon);
        ArmVector grip = LimitCampaignReach(shoulder, goal, 0.075f);
        const float* muzzle = g_rifleSlot.muzzle;
        const ArmVector muzzleLocal(muzzle[0], muzzle[1], muzzle[2]);
        if (muzzleLocal.Dot(muzzleLocal) > 0.0025f)
        {
            const ArmVector muzzleTravel = ArmWorldPoint(world, muzzleLocal*g_rifleModelScale) - goal;
            const ArmVector muzzleTarget = grip + muzzleTravel;
            grip = grip + (LimitCampaignReach(grip, muzzleTarget, 0.04f) - muzzleTarget);
        }
        const ArmVector correction = g_weaponContact.Resolve(grip - goal, now);
        world[3] += correction.x; world[7] += correction.y; world[11] += correction.z;
    }
    else g_weaponContact.Reset();
    static const float identity[12] = {1,0,0,0, 0,1,0,0, 0,0,1,0};
    float inverseSlot[12];
    WorldToRifleLocal(slotLocal, identity, inverseSlot);
    memcpy(g_rifleSlot.applied, world, sizeof(g_rifleSlot.applied));
    for (int i = 0; i < 12; ++i)
        if (i % 4 != 3) g_rifleSlot.applied[i] *= modelScale;
    ApplyRendererEye(g_rifleSlot.applied, inverseSlot);
    setWorld(entity, g_rifleSlot.applied, 0);
    g_rifleSlot.viewTick = now;
    PublishCampaignScopePlacement(base, modelScale, now);
    const bool heldMagazine = (g_riflePose.handFlags & g_rifleHoldingMagazine) && beltProps.HasHeldMagazine(actorEntity);
    ArmVector leftPalm;
    if (!ApplyCampaignArms(actorEntity, base, world, modelScale, inspecting, now, (heldMagazine || offhandHeld) ? &leftPalm : NULL,
        NULL, false, heldMagazine))
    {
        RestoreCampaignArms(actorEntity);
        setWorld(entity, g_rifleSlot.stock, 0);
        if (g_rifleSlot.appliedFlags != g_rifleSlot.stockFlags)
            setFlags(entity, 0, g_rifleSlot.stockFlags);
        UseCampaignStockNear(true, "tracked arm rig unavailable");
        PublishWeaponSupport(0, 0, NULL);
        InterlockedExchange64(&g_rifleActiveAttachment, 0);
        g_rifleSlot.item = NULL;
        return;
    }
    if (tracked && !inspecting && !sequencePose && !modulesPose && !c4 && !swarmer && !carriedHmg && !visor && !release &&
        !WeaponSetupIsOpen() && g_campaignDrawPose.fingers.armed)
    {
        g_rightCostume.Remember(actorEntity, *(const DWORD*)((const unsigned char*)actor + 0x10),
            itemClass, base, world, modelScale, now);
        g_carryFire.Remember(id,item);
        costume.keep = true;
    }
    if(offhandHeld) offhand.Draw(actorEntity,base,leftPalm,now);
    if (heldMagazine) beltProps.AlignHeldMagazine(actorEntity, base, leftPalm);
    if (emptyHands && !c4 && !swarmer && !carriedHmg) RestoreCampaignHeldVisibility(entity, id, now);
    PublishWeaponMenuMounts(base, modelScale, now, (heldMagazine || offhandHeld) ? &leftPalm : NULL, actorEntity,
        *(const DWORD*)((const unsigned char*)actor + 0x10), docked, magazine);
    if(tracked && !inspecting && !sequencePose && !modulesPose && !suitCall && !CampaignScriptedCamera() && !CampaignPresentationIsFlat())
        InterlockedExchange64(&s_uprightTick,now);
    UseCampaignStockNear(false);
    const ULONGLONG stamp = ((ULONGLONG)(DWORD)now << 32) | id;
    InterlockedExchange64(&g_rifleActiveAttachment, (LONG64)stamp);

    if (now >= g_nextRifleReport)
    {
        g_nextRifleReport = now + 250;
        const float* actual = ((RifleSlotWorld)(g_rifleEntities + 0x8190))(entity, 0);
        TraceCampaignHeldVisibility(entity, id, getFlags(entity, 0), now);
        char line[320];
        if (actual)
        {
            const int count = sprintf(line,
                "Tracked rifle tick=%I64u id=%u wanted=(%.4f,%.4f,%.4f) drawn=(%.4f,%.4f,%.4f) forward=(%.4f,%.4f,%.4f) inspection=%d\n",
                now, id, world[3], world[7], world[11], actual[3], actual[7], actual[11], world[1], world[5], world[9], inspecting);
            AppendTextFile("campaign_rifle.txt", line, count);
        }
    }
}

static bool CampaignTrackedMuzzle(void* fireMode, ArmVector& point);

static bool CampaignScopeViewRequested(ULONGLONG now)
{
    if (!g_rifleData) return false;
    const DWORD request = (DWORD)InterlockedCompareExchange(&g_rifleData->scopeViewRequest, 0, 0);
    const DWORD age = ((DWORD)now - (request >> 1)) & 0x7FFFFFFFu;
    return (request & 1u) && age <= 150;
}

static bool CampaignHasMagnifiedOptic(ULONGLONG now)
{
    return g_rifleSlot.item && g_rifleSlot.viewTick <= now && now - g_rifleSlot.viewTick < 100 &&
        g_rifleSlot.magnifier >= 1 && g_rifleSlot.magnifier <= 2 &&
        !(g_riflePose.handFlags & (8 | g_rifleHandsOnly));
}

static bool GetCampaignScopeCamera(float* camera, float& zoomScale, float apertureTangent)
{
    const ULONGLONG now = GetTickCount64();
    if (!g_rifleSlot.item || now - g_rifleSlot.viewTick > 100 ||
        (g_riflePose.handFlags & (8 | g_rifleHandsOnly))) return false;
    if (CampaignLensEnabled() ? (g_rifleSlot.magnifier < 1 || g_rifleSlot.magnifier > 2) : !g_rifleSlot.sniperScope && g_rifleSlot.grip->support != WeaponSupportForegrip)
        return false;
    const float* world = g_rifleSlot.world;
    const ArmVector forward(world[1], world[5], world[9]);
    const ArmVector right = forward.Cross(ArmVector(0,0,1));
    const float length = right.Length();
    if (!(length > 0.08f)) return false;
    const ArmVector side = right*(1.0f / length);
    const ArmVector up = side.Cross(forward);
    void* fireMode = *(void**)((unsigned char*)g_rifleSlot.item + 0x4E0);
    ArmVector muzzle;
    if (!fireMode || !CampaignTrackedMuzzle(fireMode, muzzle)) return false;
    // The scope center and the tracked shot ray share the same origin and heading.
    const ArmVector origin = muzzle;
    const float scope[12] = {
        side.x, forward.x, up.x, origin.x,
        side.y, forward.y, up.y, origin.y,
        side.z, forward.z, up.z, origin.z
    };
    const float nativeZoom = zoomScale;
    if (CampaignLensEnabled())
    {
        const float aperture = apertureTangent > 0.0f ? apertureTangent : g_campaignScopeApertureTangent;
        const float maximum = apertureTangent > 0.0f ? 1.85f : 0.21f;
        if (g_campaignScopeApertureTick != g_rifleSlot.viewTick ||
            !(aperture > 0.012f && aperture < maximum)) return false;
        zoomScale *= aperture;
    }
    memcpy(camera, scope, sizeof(scope));
    if (CampaignWeaponAuditEnabled())
    {
        static ULONGLONG nextReport;
        if (now >= nextReport)
        {
            nextReport = now + 100;
            char line[180];
            AppendTextFile("weapon-audit.log", line, sprintf(line,
                "Scope ray tick=%I64u id=%u origin=(%.4f,%.4f,%.4f) direction=(%.4f,%.4f,%.4f) stock=%.3f capture=%.5f\n",
                now, g_rifleSlot.id, origin.x, origin.y, origin.z, forward.x, forward.y, forward.z, nativeZoom, zoomScale));
        }
    }
    return true;
}

static void KeepTrackedAttachmentInWorld(void* object, void* attachment)
{
    const ULONGLONG state = (ULONGLONG)InterlockedCompareExchange64(&g_rifleActiveAttachment, 0, 0);
    const DWORD id = *(const DWORD*)((const unsigned char*)object + 8);
    const DWORD age = (DWORD)GetTickCount64() - (DWORD)(state >> 32);
    const UINT64 prop = (UINT64)InterlockedCompareExchange64(&g_campaignPropAttachment, 0, 0);
    if (prop && (DWORD)prop == id && (DWORD)GetTickCount64() - (DWORD)(prop >> 32) <= 150) return;
    if (state && (DWORD)state == id && age <= 150)
    {
        if (InterlockedCompareExchange(&g_loggedRifleAttachment, 1, 0) == 0)
        {
            const char line[] = "Selected rifle using the hand transform through the attachment update.\n";
            AppendTextFile("campaign_rifle.txt", line, sizeof(line) - 1);
        }
        return;
    }
    g_rifleOriginalAttachment(object, attachment);
}

typedef float* (*RifleFirePos)(void*, float*, const float*);
typedef float* (*RifleFireDir)(void*, float*, const float*, const float*);
typedef float* (*RifleTracerOrigin)(void*, float*, const float*, const void*);
typedef float* (*RifleProbableHit)(void*, float*, float, bool*, void*);
static RifleFirePos g_rifleOriginalFirePos;
static RifleFireDir g_rifleOriginalFireDir;
static RifleTracerOrigin g_rifleOriginalTracerOrigin;
static RifleProbableHit g_rifleOriginalProbableHit;
static unsigned char* g_rifleFlashThunk;
static const unsigned int g_rifleFireModeTables[] = {
    0x812CF8, 0x80F258, 0x80F9E8, 0x811FA8, 0x813958,
    0x80E128, 0x80F608, // Marshall and Jackal
    0x810D78, 0x80FE18  // L-TAG and JAW
};
static PVOID volatile* g_rifleFireTables[sizeof(g_rifleFireModeTables) / sizeof(g_rifleFireModeTables[0])];
static PVOID volatile* g_rifleTracerSlots[sizeof(g_rifleFireModeTables) / sizeof(g_rifleFireModeTables[0])];
static PVOID volatile* g_rifleHitSlots[sizeof(g_rifleFireModeTables) / sizeof(g_rifleFireModeTables[0])];

static bool IsLocalBeltThrow(void* fireMode)
{
    const CampaignGrenadeThrow& grenade = g_campaignGrenade;
    return grenade.trackedDirection && grenade.item && grenade.acceptedUntil &&
        GetTickCount64() <= grenade.acceptedUntil &&
        fireMode == CampaignGrenadeMode(CampaignItemById(grenade.item));
}

static bool HasFreshRifleAim(void* fireMode)
{
    const ULONGLONG now = GetTickCount64();
    return !(g_riflePose.handFlags & (8 | g_rifleHandsOnly)) && CampaignAimSlot(fireMode).item && !CampaignAimSlot(fireMode).visualOnly &&
        *(void**)((unsigned char*)fireMode + 8) == CampaignAimSlot(fireMode).item &&
        g_riflePose.tick && g_riflePose.tick <= now && now - g_riflePose.tick <= 150;
}

static bool CampaignTrackedMuzzle(void* fireMode, ArmVector& point)
{
    if (*(void**)fireMode == g_rifleGame + 0x813958 || !HasFreshRifleAim(fireMode)) return false;
    const void* parameters = *(const void**)((const unsigned char*)fireMode + 0x10);
    const char* helper = parameters ? *(const char* const*)parameters : NULL;
    if (!helper || !*helper) helper = "weapon_term";
    // Use the model-space helper. The stock world query can still use the
    // first-person camera because the old viewmodel is detached.
    float muzzle[3] = {};
    ((RifleHelperPos)(g_rifleGame + 0x2415A0))(CampaignAimSlot(fireMode).item, muzzle, 0, helper, false, false);
    ArmVector local(muzzle[0], muzzle[1], muzzle[2]);
    if (!(local.Dot(local) > 0.0025f && local.Dot(local) <= 1.44f))
    {
        const float* fallback = CampaignAimSlot(fireMode).muzzle;
        local = ArmVector(fallback[0], fallback[1], fallback[2]);
    }
    if (!(local.Dot(local) > 0.0025f && local.Dot(local) <= 1.44f)) return false;
    point = ArmWorldPoint(CampaignAimSlot(fireMode).world, local * g_rifleModelScale);
    return true;
}

#include "CampaignLaserSight.h"

static float* UseTrackedFiringOrigin(void* fireMode, float* position, const float* target)
{
    if (IsLocalBeltThrow(fireMode))
        memcpy(position, &g_campaignGrenade.origin, 3 * sizeof(float));
    else
    {
        ArmVector point;
        if (!CampaignTrackedMuzzle(fireMode, point)) return g_rifleOriginalFirePos(fireMode, position, target);
        memcpy(position, &point, 3 * sizeof(float));
    }
    return position;
}

static float* UseTrackedProbableHit(void* fireMode, float* target, float range, bool* hit, void* detail)
{
    ArmVector origin;
    if (!(range > 0 && range <= 3000) || !CampaignTrackedMuzzle(fireMode, origin))
        return g_rifleOriginalProbableHit(fireMode, target, range, hit, detail);
    const float* world = CampaignAimSlot(fireMode).world;
    const ArmVector direction(world[1], world[5], world[9]);
    void* actor = RifleClientActor();
    void* skip[2] = {}, *entities[2] = {actor ? *(void**)((unsigned char*)actor + 0x18) : NULL, CampaignAimSlot(fireMode).entity};
    int skipCount = 0;
    for (int i = 0; i < 2; ++i)
    {
        if (!entities[i] || *(void**)entities[i] != g_rifleEntities + 0xC9680) continue;
        void* physical = ((RifleGetObject)(*(const ULONG_PTR**)entities[i])[0x1F0 / 8])(entities[i]);
        if (physical) skip[skipCount++] = physical;
    }
    ULONGLONG storage[10] = {};
    CampaignHeadRay ray = {};
    ray.origin = origin;
    ray.direction = direction * range;
    ray.entities = 0x11F;
    ray.flags = 0xA000150F;
    ray.hit = storage;
    ray.maxHits = 1;
    ray.skip = skipCount ? skip : NULL;
    ray.skipCount = skipCount;
    float distance = range;
    const bool surface = TraceCampaignRay(ray, "RayWorldIntersection(VR muzzle)") > 0;
    if (surface) memcpy(&distance, storage, sizeof(distance));
    const bool found = surface && distance >= 0 && distance <= range;
    if (hit) *hit = found;
    if (detail && found) memcpy(detail, storage, sizeof(storage));
    const ArmVector point = origin + direction*(found ? distance : range);
    if(CampaignAimSlot(fireMode).swarmAim && CampaignWeaponAuditEnabled()){
        static ULONGLONG nextRay;
        ULONGLONG t=GetTickCount64();
        if(t>=nextRay){
            char trace[180];AppendTextFile("campaign_rifle.txt",trace,sprintf(trace,"Swarm prediction tick=%I64u hit=%d range=%.2f point=%.3f,%.3f,%.3f\n",t,found,range,point.x,point.y,point.z));
            nextRay=t+100;
        }
    }
    memcpy(target, &point, 3*sizeof(float));
    return target;
}

static bool UseTrackedMuzzleFlash(void* fireMode, float* pose)
{
    ArmVector muzzle;
    if (!CampaignTrackedMuzzle(fireMode, muzzle))
        return ((bool (*)(void*, float*))(g_rifleGame + 0x2A1380))(fireMode, pose);
    const ArmRotation aim = ArmMatrixRotation(CampaignAimSlot(fireMode).world);
    memcpy(pose, &aim, sizeof(aim));
    memcpy(pose + 4, &muzzle, 3*sizeof(float));
    pose[7] = 1.0f;
    return true;
}

// Set the emission pose at the stock muzzle-particle call, including weapons
// whose flat-screen particle settings use the first-person attachment.
static const unsigned char g_stockMuzzleFlashCall[] = {0xE8, 0x0C, 0xE5, 0xFF, 0xFF};
static void StartRifleMuzzleFlash()
{
    unsigned char* call = g_rifleGame + 0x2A2E6F;
    if (memcmp(call, g_stockMuzzleFlashCall, sizeof(g_stockMuzzleFlashCall))) return;
    unsigned char* thunk = AllocCaveNear(call);
    if (!thunk) return;
    const unsigned char jump[] = {0xFF, 0x25, 0, 0, 0, 0};
    memcpy(thunk, jump, sizeof(jump));
    const ULONG_PTR handler = (ULONG_PTR)UseTrackedMuzzleFlash;
    memcpy(thunk + sizeof(jump), &handler, sizeof(handler));
    FlushInstructionCache(GetCurrentProcess(), thunk, sizeof(jump) + sizeof(handler));
    const LONG relative = (LONG)(thunk - (call + 5));
    unsigned char redirect[] = {0xE8, 0, 0, 0, 0};
    memcpy(redirect + 1, &relative, sizeof(relative));
    if (WriteBytes(call, redirect, sizeof(redirect))) g_rifleFlashThunk = thunk;
    else VirtualFree(thunk, 0, MEM_RELEASE);
}

static float* UseTrackedTracerOrigin(void* fireMode, float* position, const float* firingOrigin, const void* parameters)
{
    if (*(void**)fireMode == g_rifleGame + 0x813958 || !HasFreshRifleAim(fireMode))
        return g_rifleOriginalTracerOrigin(fireMode, position, firingOrigin, parameters);

    // The stock tracer has its own first-person helper. Use the origin
    // the projectile already received from the world-space muzzle.
    memcpy(position, firingOrigin, 3 * sizeof(float));
    if (g_handActionTraceSlot)
    {
        char line[176];
        const int count = sprintf(line, "Tracked tracer tick=%I64u id=%u origin=(%.4f,%.4f,%.4f)\n",
            GetTickCount64(), CampaignAimSlot(fireMode).id, position[0], position[1], position[2]);
        AppendTextFile("campaign_rifle.txt", line, count);
    }
    return position;
}

static float* UseTrackedFiringDirection(void* fireMode, float* output, const float* target, const float* position)
{
    const ULONG_PTR caller = (ULONG_PTR)_ReturnAddress() - (ULONG_PTR)g_rifleGame;
    const bool beltThrow = IsLocalBeltThrow(fireMode);
    // These grenade paths pass a writable stack vector as the origin.
    // The stock path can bypass the virtual firing-position call.
    static const unsigned char launchOriginA[] = {0x4C,0x8D,0x4C,0x24,0x60,0x4C,0x8D,0x44};
    static const unsigned char launchOriginB[] = {0x4C,0x8D,0x4C,0x24,0x70,0x4C,0x8D,0x84};
    const bool launch = beltThrow &&
        ((caller == 0x2A9E90 && !memcmp(g_rifleGame + 0x2A9E78, launchOriginA, sizeof(launchOriginA))) ||
         (caller == 0x2AA02A && !memcmp(g_rifleGame + 0x2AA009, launchOriginB, sizeof(launchOriginB))));
    if (launch && motionEnabled && caller==0x2A9E90 && fireMode==g_campaignGrenade.motionMode) g_campaignGrenade.motionMatched=true;
    if (launch) memcpy(const_cast<float*>(position), &g_campaignGrenade.origin, 3 * sizeof(float));
    g_rifleOriginalFireDir(fireMode, output, target, position);
    if (beltThrow)
    {
        memcpy(output, &g_campaignGrenade.direction, 3 * sizeof(float));
        if (g_handActionTraceSlot && launch)
        {
            char line[220];
            const int count = sprintf(line, "Tracked belt launch caller=%p origin=(%.4f,%.4f,%.4f) direction=(%.4f,%.4f,%.4f).\n",
                (void*)caller, position[0], position[1], position[2], output[0], output[1], output[2]);
            AppendTextFile("quest_movement.txt", line, count);
        }
        return output;
    }
    if (*(void**)fireMode == g_rifleGame + 0x813958) return output;
    if (!HasFreshRifleAim(fireMode)) return output;
    const float* world = CampaignAimSlot(fireMode).world;
    for (int row = 0; row < 3; ++row) output[row] = world[row*4 + 1];
    if (caller == 0x2A6363 || caller == 0x29D265)
    {
        g_lastCampaignShot = GetTickCount64();
        g_campaignShotWeapon = CampaignAimSlot(fireMode).item;
        if(CampaignAimSlot(fireMode).swarmAim && target && CampaignWeaponAuditEnabled()){
            char trace[160];AppendTextFile("campaign_rifle.txt",trace,sprintf(trace,"Swarm destination tick=%I64u point=%.3f,%.3f,%.3f\n",g_lastCampaignShot,target[0],target[1],target[2]));
        }
        char line[280];
        const int count = sprintf(line, "Campaign shot tick=%I64u id=%u origin=(%.4f,%.4f,%.4f) aim=(%.4f,%.4f,%.4f)\n",
            g_lastCampaignShot, CampaignAimSlot(fireMode).id, position[0], position[1], position[2], output[0], output[1], output[2]);
        AppendTextFile("campaign_rifle.txt", line, count);
    }
    return output;
}

typedef void (*CampaignMeleeFn)(void*, const float*, const float*, bool);
static unsigned char* g_campaignMeleeRelay;
static const unsigned char g_campaignMeleeCall[] = {0xE8,0xFD,0xF5,0xFF,0xFF};

static void* FindCampaignNamedEntity(const char* name)
{
    // CryScriptSystem's stock GetEntityByName calls this IEntitySystem entry.
    const unsigned char* script = (const unsigned char*)GetModuleHandleA("CryScriptSystem.dll");
    static const unsigned char lookup[] = {0x48,0x8B,0x88,0x98,0,0,0,0x48,0x8B,0x01,0xFF,0x50,0x58};
    if (!script || memcmp(script + 0x39753, lookup, sizeof(lookup))) return NULL;
    ULONG_PTR env, system, table, find;
    if (!SafePeek(script + 0x8A6E0, &env) || !env ||
        !SafePeek((const void*)(env + 0x98), &system) || !system ||
        !SafePeek((const void*)system, &table) || !table ||
        !SafePeek((const void*)(table + 0x58), &find) || !find) return NULL;
    void* entity = ((void* (*)(void*, const char*))find)((void*)system, name);
    return entity && *(const void**)entity == g_rifleEntities + 0xC9680 ? entity : NULL;
}

// The desk hides the switch from the stock reticle. Check the tracked view at
// the desk only. Never raycast through an intervening wall or another floor.
// Use live transforms, including switches parented to moving elevators.
static void UpdateCellSwitch(const float* base, bool active, ULONGLONG now)
{
    static ULONGLONG nextProbe, cooldown;
    static bool wasDown;
    static int focus=-1;
    const bool down = g_lastMovementPacket.tick && now>=g_lastMovementPacket.tick &&
        now-g_lastMovementPacket.tick<160 && (g_lastMovementPacket.buttons & 0x800000u);
    const bool press=down && !wasDown;
    wasDown=down;
    const int touch=g_panelContact.pending && now>=g_panelContact.sample && now-g_panelContact.sample<100 ? g_panelContact.pending:0;
    g_panelContact.pending=0;
    if(!active || !g_rifleEntities || now<cooldown){
        focus=-1;g_panelContact.nearby=false;return;
    }
    if(!touch && !press && now<nextProbe)return;
    nextProbe=now+165;
    CampaignCameraSample sample={};
    AcquireSRWLockShared(&g_campaignCameraLock);
    if(g_nextCampaignCamera)sample=g_campaignCameraSamples[(g_nextCampaignCamera-1)%16];
    ReleaseSRWLockShared(&g_campaignCameraLock);
    g_panelContact.nearby=false;
    if(!InterfaceSignalFresh(sample.tick,now,160) || sample.vehicle || sample.scripted || sample.scope || !UpgradeGameFocused()){focus=-1;return;}
    const float* view=sample.tracked;
    const ArmVector eye(view[3],view[7],view[11]), gaze(view[1],view[5],view[9]);
    const RifleEntityWorld world=(RifleEntityWorld)(g_rifleEntities+0x7970);
    static const char* names[]={"AB4_Elevator_switch_main",
        "Decon_Laptop_Switch_1",
        "Decon_Chamber_Switch_1",
        "Doughnut_Switch",
        "AB1_switch_keypad_right",
        "AB1_switch_keypad_left",
        "AB4_switch_keypad",
        "Switch_Found_Transmitter",
        "MissionObjective_ExplosiveA_switch",
        "MissionObjective_ExplosiveB_switch",
        "MissionObjective_ExplosiveC_switch",
        "AB2_FireAlarm1",
        "AB2_FireAlarm2",
        "AB2_FireAlarm3",
        "elevator_UP_Switch3",
        "elevator_UP_Switch1",
        "elevator_UP_Switch2",
        "AB2_Objective_gateswitch",
        "AB2_Objective_Indoor_switch",
        "Alarmpole_switch1",
        "Alarmpole_switch2",
        "Alarmpole_switch3",
        "Alarmpole_switch4",
        "switches.intfrn_gen_switches_security_lock_off1",
        "switches.elevator_switch1",
        "AB0_Elect.SwitchA",
        "AB0_Gate.SwitchA",
        "AB0_Elect.SwitchB",
        "AB0_Gate.SwitchB",
        "AB1_Transition.Switch",
        "PowerSwitch",
        "ElevatorSwitch",
        "ElevatorSwitch1",
        "ElevatorSwitch_CallDown",
        "ElevatorSwitch_CallUp",
        "ElevatorSwitch_CallDown_Elev_2",
        "ElevatorSwitch_CallUp_Elev_2",
        "AB2_Elect.SwitchA",
        "AB4_Elevator_switch_egg",
        "AB4_Elevator_switch6",
        "switches.mil_mon_equip_2",
        "switches.mil_mon_equip_1"};
    int pick=-1;
    float best=-1;
    ArmVector where;
    for(int i=0;i<(int)(sizeof(names)/sizeof(names[0]));++i){
        void* entity=FindCampaignNamedEntity(names[i]);
        if(!entity)continue;
        const float* m=world(entity);
        if(!m)continue;
        ArmVector center(m[3],m[7],m[11]), offset=center-eye;
        float d=offset.Length();
        const bool lift=!strncmp(names[i],"ElevatorSwitch",14);
        if(!(d>.12f && d<(lift?1.65f:1.56f)))continue;
        float alignment=gaze.Dot(offset)/d;
        float score=alignment-.045f*d;
        if(alignment<(lift?.76f:.87f) || score<=best)continue;
        float hit=CampaignEnvironmentHit(eye,offset);
        if(hit>=0 && hit<d-(i==0?.40f:(lift?.23f:.13f)))continue;
        best=score;pick=i;where=center;
    }
    if(pick<0){focus=-1;return;}
    bool same=focus==pick && (where-g_panelContact.center).Length()<.10f;
    if(!same)g_panelContact.hand[0].armed=g_panelContact.hand[1].armed=false;
    focus=pick;g_panelContact.nearby=true;g_panelContact.center=where;
    bool push=same && (press || touch);
    char command[512];
    sprintf(command,"#if not C2VRPanel then Script.ReloadScript('Scripts/Crysis2VR/CellSwitch.lua') end if C2VRPanel then C2VRPanel('%s',%s,%d) end",names[pick],push?"true":"false",touch==1?1:2);
    RunConsoleCommand(command);
    if(push){cooldown=now+650;g_panelContact.nearby=false;}
}

static bool CampaignKeypadInFocus(const ArmVector& eye, const ArmVector& facing, const ArmVector& panel)
{
    const ArmVector offset = panel - eye;
    const float distance = offset.Length();
    // Require the keypad to be near the center of the headset view, including pitch.
    if (!(distance >= 0.12f && distance <= 1.25f && facing.Dot(offset) >= 0.94f * distance))
        return false;
    const float hit = CampaignEnvironmentHit(eye, offset * ((distance + 0.15f) / distance));
    // The keypad model need not have static collision. A wall in front of it still blocks use.
    return hit < 0 || hit >= distance - 0.22f;
}

static bool ReportCampaignKeypad(bool available, const char* reason, const ArmVector* eye = NULL,
    const ArmVector* panel = NULL)
{
    static const bool trace = strstr(GetCommandLineA(), "-vr-interface-trace") != NULL;
    static const char* previous = NULL;
    if (trace && previous != reason)
    {
        previous = reason;
        char line[256];
        int length = sprintf(line, "VR keypad available=%d tick=%I64u: %s",
            available, GetTickCount64(), reason);
        if (eye && panel)
            length += sprintf(line + length, " eye=(%.2f,%.2f,%.2f) panel=(%.2f,%.2f,%.2f)",
                eye->x, eye->y, eye->z, panel->x, panel->y, panel->z);
        line[length++] = '\n';
        AppendTextFile("vr_interface_native.txt", line, length);
    }
    return available;
}

static bool CampaignKeypadAvailable(LONG64 now)
{
    if (!g_rifleEntities || CampaignPresentationIsFlat() || CampaignScriptedCamera()) return false;
    CampaignCameraSample view = {};
    AcquireSRWLockShared(&g_campaignCameraLock);
    if (g_nextCampaignCamera) view = g_campaignCameraSamples[(g_nextCampaignCamera - 1) % 16];
    ReleaseSRWLockShared(&g_campaignCameraLock);
    if (!InterfaceSignalFresh(view.tick, now, 160) || view.scripted || view.vehicle || view.scope) return false;

    const ArmVector eye(view.tracked[3], view.tracked[7], view.tracked[11]);
    // The authored switch starts the decontamination sequence without a stock HUD prompt.
    // Check this small area before looking up the two level entities.
    const ArmVector chamber(522.75f, 352.01f, 46.22f);
    if ((chamber - eye).Dot(chamber - eye) > 2.5f*2.5f) return false;
    const RifleEntityWorld world = (RifleEntityWorld)(g_rifleEntities + 0x7970);
    void* control = FindCampaignNamedEntity("Decon_Chamber_Switch_1");
    void* door = FindCampaignNamedEntity("decon_pressure_door");
    void* closedPosition = FindCampaignNamedEntity("decon_door_set_pos");
    if (!control || !door || !closedPosition) return ReportCampaignKeypad(false, "level entities missing");
    const float* panel = world(control);
    const float* entry = world(door);
    const float* closed = world(closedPosition);
    if (!panel || !entry || !closed) return ReportCampaignKeypad(false, "level transforms missing");
    // The authored sequence moves the door entity away from its closed marker.
    const ArmVector doorTravel(entry[3] - closed[3], entry[7] - closed[7], entry[11] - closed[11]);
    if (doorTravel.Dot(doorTravel) > 0.12f*0.12f) return ReportCampaignKeypad(false, "door moved away from its closed marker");
    const ArmVector facing(view.tracked[1], view.tracked[5], view.tracked[9]);
    const ArmVector keypad(panel[3], panel[7], panel[11]);
    const bool ready = CampaignKeypadInFocus(eye, facing, keypad);
    return ReportCampaignKeypad(ready, ready ? "keypad in focus" : "keypad out of focus, out of reach or blocked",
        &eye, &keypad);
}

static void AimCampaignPadlockMelee(void* mode, const float* origin, const float* direction, bool stockFlag)
{
    const CampaignMeleeFn original = (CampaignMeleeFn)(g_rifleGame + 0x292F90);
    const ULONGLONG now = GetTickCount64();
    const LONG64 input = InterlockedCompareExchange64(&g_questMeleeTick, 0, 0);
    if (input > 0 && (ULONGLONG)input <= now && now - input <= 900 &&
        CampaignPadlockPromptActive(now))
    {
        void* weapon = *(void**)((unsigned char*)mode + 8);
        void* owner = weapon ? ((void* (*)(void*))(g_rifleGame + 0x228E70))(weapon) : NULL;
        void* lock = owner && owner == RifleClientActor() ? FindCampaignNamedEntity("pier_padlock_01") : NULL;
        const float* object = lock ? ((RifleEntityWorld)(g_rifleEntities + 0x7970))(lock) : NULL;
        if (object)
        {
            const ArmVector target(object[3], object[7], object[11]);
            const ArmVector offset = target - ArmVector(origin[0], origin[1], origin[2]);
            const float distance = offset.Length();
            CampaignCameraSample view = {};
            AcquireSRWLockShared(&g_campaignCameraLock);
            if (g_nextCampaignCamera) view = g_campaignCameraSamples[(g_nextCampaignCamera - 1) % 16];
            ReleaseSRWLockShared(&g_campaignCameraLock);
            const ArmVector facing(view.tracked[1], view.tracked[5], view.tracked[9]);
            if (view.tick && view.tick <= now && now - view.tick <= 160 &&
                distance >= 0.10f && distance <= 1.70f && facing.Dot(offset) >= distance*0.76f)
            {
                // Keep the game's melee physics, damage and range. Use the lock under the VR view.
                const float length = ArmVector(direction[0], direction[1], direction[2]).Length();
                const ArmVector aim = offset * (length / distance);
                const float corrected[] = {aim.x, aim.y, aim.z};
                const char line[] = "VR melee aimed at the stock Battery Park padlock.\n";
                AppendTextFile("quest_movement.txt", line, sizeof(line) - 1);
                original(mode, origin, corrected, stockFlag);
                return;
            }
        }
    }
    original(mode, origin, direction, stockFlag);
}

#include "Motion.inl"
static void StartCampaignMeleeAim()
{
    unsigned char* call = g_rifleGame + 0x29398E;
    if (memcmp(call, g_campaignMeleeCall, sizeof(g_campaignMeleeCall))) return;
    unsigned char* relay = AllocCaveNear(call);
    if (!relay) return;
    const unsigned char jump[] = {0xFF,0x25,0,0,0,0};
    const ULONG_PTR handler = (ULONG_PTR)AimCampaignPadlockMelee;
    memcpy(relay, jump, sizeof(jump));
    memcpy(relay + sizeof(jump), &handler, sizeof(handler));
    FlushInstructionCache(GetCurrentProcess(), relay, sizeof(jump) + sizeof(handler));
    unsigned char redirect[] = {0xE8,0,0,0,0};
    const LONG displacement = (LONG)(relay - (call + sizeof(redirect)));
    memcpy(redirect + 1, &displacement, sizeof(displacement));
    if (WriteBytes(call, redirect, sizeof(redirect))) g_campaignMeleeRelay = relay;
    else VirtualFree(relay, 0, MEM_RELEASE);
}

static void StartRifleFiring()
{
    g_rifleOriginalFirePos = (RifleFirePos)(g_rifleGame + 0x29F6A0);
    g_rifleOriginalFireDir = (RifleFireDir)(g_rifleGame + 0x2A0F50);
    g_rifleOriginalTracerOrigin = (RifleTracerOrigin)(g_rifleGame + 0x29FCC0);
    g_rifleOriginalProbableHit = (RifleProbableHit)(g_rifleGame + 0x2A0680);
    StartRifleMuzzleFlash();
    for (unsigned int i = 0; i < sizeof(g_rifleFireModeTables)/sizeof(g_rifleFireModeTables[0]); ++i)
    {
        PVOID volatile* table = (PVOID volatile*)(g_rifleGame + g_rifleFireModeTables[i]);
        ULONG_PTR origin, direction;
        if (!SafePeek((const void*)(table + 59), &origin) || origin != (ULONG_PTR)g_rifleOriginalFirePos ||
            !SafePeek((const void*)(table + 60), &direction) || direction != (ULONG_PTR)g_rifleOriginalFireDir ||
            !SetCameraProbeSlot(table + 59, (PVOID)origin, (PVOID)UseTrackedFiringOrigin)) continue;
        if (SetCameraProbeSlot(table + 60, (PVOID)direction, (PVOID)UseTrackedFiringDirection))
        {
            g_rifleFireTables[i] = table;
            if (SetCameraProbeSlot(table + 102, (PVOID)g_rifleOriginalTracerOrigin, (PVOID)UseTrackedTracerOrigin))
                g_rifleTracerSlots[i] = table + 102;
            if (SetCameraProbeSlot(table + 98, (PVOID)g_rifleOriginalProbableHit, (PVOID)UseTrackedProbableHit))
                g_rifleHitSlots[i] = table + 98;
        }
        else
            SetCameraProbeSlot(table + 59, (PVOID)UseTrackedFiringOrigin, (PVOID)origin);
    }
}

static void StopRifleFiring()
{
    if (g_rifleFlashThunk && WriteBytes(g_rifleGame + 0x2A2E6F, g_stockMuzzleFlashCall, sizeof(g_stockMuzzleFlashCall)))
    {
        VirtualFree(g_rifleFlashThunk, 0, MEM_RELEASE);
        g_rifleFlashThunk = NULL;
    }
    for (unsigned int i = 0; i < sizeof(g_rifleFireTables)/sizeof(g_rifleFireTables[0]); ++i)
    {
        PVOID volatile* table = g_rifleFireTables[i];
        if (!table) continue;
        SetCameraProbeSlot(table + 59, (PVOID)UseTrackedFiringOrigin, (PVOID)g_rifleOriginalFirePos);
        SetCameraProbeSlot(table + 60, (PVOID)UseTrackedFiringDirection, (PVOID)g_rifleOriginalFireDir);
        if (g_rifleTracerSlots[i])
            SetCameraProbeSlot(g_rifleTracerSlots[i], (PVOID)UseTrackedTracerOrigin, (PVOID)g_rifleOriginalTracerOrigin);
        g_rifleTracerSlots[i] = NULL;
        if (g_rifleHitSlots[i])
            SetCameraProbeSlot(g_rifleHitSlots[i], (PVOID)UseTrackedProbableHit, (PVOID)g_rifleOriginalProbableHit);
        g_rifleHitSlots[i] = NULL;
        g_rifleFireTables[i] = NULL;
    }
}

static void StopCampaignRifle()
{
    EndCampaignVisualPose();
    RestoreScarabMagazine();
    g_rightCostume.Clear();
    OffhandFrame::Clear();ClearCampaignBeltProps();
    StopCampaignLaserSight();
    if (g_handActionTraceSlot)
    {
        SetCameraProbeSlot(g_handActionTraceSlot, (PVOID)TraceStockHandAction, (PVOID)(g_rifleGame + 0x929D0));
        g_handActionTraceSlot = NULL;
    }
    InterlockedExchange64(&g_rifleActiveAttachment, 0);
    InterlockedExchange64(&g_campaignPropAttachment, 0);
    InterlockedExchange(&g_questBeltGrenadeActive, 0);
    if (g_rifleAttachmentSlot)
        SetCameraProbeSlot(g_rifleAttachmentSlot, (PVOID)KeepTrackedAttachmentInWorld, (PVOID)g_rifleOriginalAttachment);
    g_rifleAttachmentSlot = NULL;
    if(g_rifleGame) MotionSites(false); if (g_campaignMeleeRelay && WriteBytes(g_rifleGame + 0x29398E, g_campaignMeleeCall, sizeof(g_campaignMeleeCall)))
    {
        VirtualFree(g_campaignMeleeRelay, 0, MEM_RELEASE);
        g_campaignMeleeRelay = NULL;
    }
    StopRifleFiring();
    if (g_riflePlayerViewSlot)
        SetCameraProbeSlot(g_riflePlayerViewSlot, (PVOID)UpdateRifleView, (PVOID)g_rifleOriginalView);
    StopCampaignCharacterDraw();
    if (g_rifleData) UnmapViewOfFile(g_rifleData);
    if (g_rifleMap) CloseHandle(g_rifleMap);
    if (g_rifleMutex) CloseHandle(g_rifleMutex);
    g_riflePlayerViewSlot = NULL;
    g_rifleData = NULL;
    g_rifleMap = g_rifleMutex = NULL;
}

static void StartCampaignRifle()
{
    g_rifleGame = (unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    g_rifleEntities = (unsigned char*)GetModuleHandleA("CryEntitySystem.dll");
    if (!g_rifleGame || !g_rifleEntities) return;
    PVOID volatile* view = (PVOID volatile*)(g_rifleGame + 0x7C4670 + 8);
    const ULONG_PTR* entityTable = (const ULONG_PTR*)(g_rifleEntities + 0xC9680);
    PVOID volatile* attachment = (PVOID volatile*)(g_rifleGame + 0x7BE818 + 3 * 8);
    ULONG_PTR viewAddress, attachmentAddress, local, set, world, getFlags, setFlags;
    if (!SafePeek((const void*)view, &viewAddress) || viewAddress != (ULONG_PTR)(g_rifleGame + 0x775D0) ||
        !SafePeek((const void*)attachment, &attachmentAddress) || attachmentAddress != (ULONG_PTR)(g_rifleGame + 0x4ABF0) ||
        !SafePeek(entityTable + 0x250 / 8, &local) || local != (ULONG_PTR)(g_rifleEntities + 0x81D0) ||
        !SafePeek(entityTable + 0xA8 / 8, &set) || set != (ULONG_PTR)(g_rifleEntities + 0xB7D0) ||
        !SafePeek(entityTable + 0x248 / 8, &world) || world != (ULONG_PTR)(g_rifleEntities + 0x8190) ||
        !SafePeek(entityTable + 0x278 / 8, &getFlags) || getFlags != (ULONG_PTR)(g_rifleEntities + 0x82C0) ||
        !SafePeek(entityTable + 0x270 / 8, &setFlags) || setFlags != (ULONG_PTR)(g_rifleEntities + 0x8280)) return;

    g_rifleOriginalView = (RiflePlayerView)viewAddress;
    g_rifleOriginalAttachment = (RifleAttachmentUpdate)attachmentAddress;
    g_rifleMutex = CreateMutexA(NULL, FALSE, "Local\\Crysis2-ArmsVehicle-RifleLock-Scene21");
    if (!g_rifleMutex) return;
    if (SetCameraProbeSlot(attachment, (PVOID)attachmentAddress, (PVOID)KeepTrackedAttachmentInWorld))
        g_rifleAttachmentSlot = attachment;
    if (g_rifleAttachmentSlot && SetCameraProbeSlot(view, (PVOID)viewAddress, (PVOID)UpdateRifleView))
    {
        g_riflePlayerViewSlot = view;
        StartRifleFiring();
        StartCampaignLaserSight();
        if (CampaignPresentationEnabled()) {StartCampaignMeleeAim(); MotionSites(true);}
        if (strstr(GetCommandLineA(), "-vr-hand-action-trace"))
        {
            PVOID volatile* actionSlot = (PVOID volatile*)(g_rifleGame + 0x7C5A90);
            if (SetCameraProbeSlot(actionSlot, (PVOID)(g_rifleGame + 0x929D0), (PVOID)TraceStockHandAction))
                g_handActionTraceSlot = actionSlot;
        }
        const char line[] = "Windowed campaign tracked rifle enabled.\n";
        AppendTextFile("campaign_rifle.txt", line, sizeof(line) - 1);
    }
    else StopCampaignRifle();
}


