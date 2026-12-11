// The Scarab and Feline have an iron sight bound in the first-person
// character definition as well as the stock scope accessory slot.
struct CampaignIronSightState
{
    DWORD weapon;
    void* bone;
    void* binding;
    DWORD addedHideFlags;
};

static CampaignIronSightState g_campaignIronSight;
static const DWORD kSightHidden = 0x70000;

static void* CampaignIronSightBone(void* entity)
{
    const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
    if (!animation || !entity || *(const void**)entity != g_rifleEntities + 0xC9680) return NULL;
    const ULONG_PTR* entityMethods = *(const ULONG_PTR**)entity;
    ULONG_PTR info[16] = {};
    if (!((ArmSlotInfo)entityMethods[0x240 / 8])(entity, 0, info) || !info[6]) return NULL;
    void* character = (void*)info[6];
    const ULONG_PTR* characterMethods = *(const ULONG_PTR**)character;
    if ((ULONG_PTR)characterMethods != animation + 0x1871A0 || characterMethods[7] != animation + 0x1C1B0)
        return NULL;
    void* manager = ((RifleGetObject)characterMethods[7])(character);
    if (!manager || *(const ULONG_PTR*)manager != animation + 0x187B10) return NULL;
    const ULONG_PTR* managerMethods = *(const ULONG_PTR**)manager;
    void* bone = ((void* (*)(void*, const char*))managerMethods[6])(manager, "attachment_top");
    return bone && *(const ULONG_PTR*)bone == animation + 0x186CA0 ? bone : NULL;
}

static void RestoreCampaignIronSight()
{
    const CampaignIronSightState saved = g_campaignIronSight;
    memset(&g_campaignIronSight, 0, sizeof(g_campaignIronSight));
    if (!saved.weapon || !saved.addedHideFlags) return;
    void* bone = CampaignIronSightBone(CampaignRenderEntity(saved.weapon));
    if (bone != saved.bone) return;
    const ULONG_PTR* methods = *(const ULONG_PTR**)bone;
    const DWORD flags = ((DWORD (*)(void*))methods[5])(bone);
    ((void (*)(void*, DWORD))methods[6])(bone, flags & ~saved.addedHideFlags);
    const char message[] = "Restored the weapon's bound iron sight.\n";
    AppendTextFile("optics-audit.log", message, sizeof(message) - 1);
}

static bool IsCampaignBoundIronSight(void* binding, const char* name, bool optic)
{
    if (!binding || *(const void**)binding != g_rifleGame + 0x7B7BF8) return false;
    const ULONG_PTR engine = (ULONG_PTR)GetModuleHandleA("Cry3DEngine.dll");
    ULONG_PTR mesh, methods, path;
    if (!engine || !SafePeek((const unsigned char*)binding + 8, &mesh) || !mesh ||
        !SafePeek((const void*)mesh, &methods) || methods != engine + 0x267EB0 ||
        !SafePeek((const void*)(mesh + 0xB0), &path) || !path) return false;
    char filename[192];
    if (!ReadProcessMemory(GetCurrentProcess(), (const void*)path, filename, sizeof(filename), NULL))
        return false;
    filename[sizeof(filename) - 1] = 0;

    static const bool audit = strstr(GetCommandLineA(), "-vr-sight-audit") != NULL;
    static ULONG_PTR previousMesh;
    static bool previousOptic;
    if (audit && (previousMesh != mesh || previousOptic != optic))
    {
        previousMesh = mesh;
        previousOptic = optic;
        char line[254];
        AppendTextFile("optics-audit.log", line, sprintf(line,
            "Optic mesh %.24s active=%d %.180s\n", name, optic, filename));
    }
    const char* suffix = strrchr(filename, '_');
    const char ironSuffix[] = "_ironsight_fp.cgf";
    const size_t length = strlen(filename);
    return suffix && length >= sizeof(ironSuffix) - 1 &&
        !_stricmp(filename + length - sizeof(ironSuffix) + 1, ironSuffix);
}

static void UpdateCampaignIronSight(void* item, ULONGLONG now)
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-optic-irons") != NULL;
    if (!enabled) return;
    static ULONGLONG next;
    static void* previousItem;
    if (item == previousItem && now < next) return;
    next = now + 75;
    previousItem = item;
    const char* name = CampaignItemClass(item);
    if (_stricmp(name, "Scarab") && _stricmp(name, "Feline") &&
        _stricmp(name, "CellSCARAB") && _stricmp(name, "CellFeline"))

    {
        RestoreCampaignIronSight();
        return;
    }

    void* entity = *(void**)((unsigned char*)item + 0x18);
    void* bone = CampaignIronSightBone(entity);
    if (!bone) { RestoreCampaignIronSight(); return; }
    const ULONG_PTR* methods = *(const ULONG_PTR**)bone;
    void* binding = ((RifleGetObject)methods[24])(bone);
    const bool optic = FindCampaignOpticAccessory(item, "Reflex") ||
        FindCampaignOpticAccessory(item, "AssaultScope") || FindCampaignOpticAccessory(item, "SniperScope");
    const bool ironBinding = IsCampaignBoundIronSight(binding, name, optic);
    if (!optic) { RestoreCampaignIronSight(); return; }
    // A static binding is the weapon's CDF sight. A separately equipped optic
    // is drawn by its own entity in this build.
    if (!ironBinding)
    {
        RestoreCampaignIronSight();
        return;
    }
    const DWORD id = *(const DWORD*)((const unsigned char*)entity + 8);
    if (g_campaignIronSight.weapon != id || g_campaignIronSight.bone != bone ||
        g_campaignIronSight.binding != binding)
    {
        RestoreCampaignIronSight();
        g_campaignIronSight.weapon = id;
        g_campaignIronSight.bone = bone;
        g_campaignIronSight.binding = binding;
    }
    const DWORD flags = ((DWORD (*)(void*))methods[5])(bone);
    if ((flags & kSightHidden) == kSightHidden) return;
    const bool first = !g_campaignIronSight.addedHideFlags;
    g_campaignIronSight.addedHideFlags |= kSightHidden & ~flags;
    ((void (*)(void*, DWORD))methods[6])(bone, flags | kSightHidden);
    if (first)
    {
        char message[112];
        AppendTextFile("optics-audit.log", message,
            sprintf(message, "Hid %s's bound iron sight while an optic is equipped.\n", name));
    }
}
