// Bridge the test build's PerkCustomization menu to the OpenXR layer. The
// game still owns the localized labels, unlock rules, purchases and equipped perks.
struct UpgradeFlashValue
{
    unsigned int type, padding;
    union { int number; unsigned char truth; const char* text; };
};
typedef bool (*UpgradeFlashInvoke)(void*, const char*, const UpgradeFlashValue*, unsigned int, void*);
typedef bool (*UpgradeFlashSet)(void*, const char*, const UpgradeFlashValue*);
typedef void (*UpgradeMenuFn)(void*);
typedef void (*UpgradeMenuCommand)(void*, const char*, const char*);

enum { kUpgradeRows = 16, kUpgradeOwned = 1, kUpgradeUnlocked = 2, kUpgradeEquipped = 4 };
struct UpgradeRow
{
    int slot, price;
    DWORD flags;
    char id[36], label[108];
};
struct UpgradeSnapshot
{
    ULONGLONG tick, session;
    DWORD revision, count;
    int catalyst, purchases, progress;
    DWORD hidden;
    UpgradeRow rows[kUpgradeRows];
};
struct UpgradeRequest
{
    ULONGLONG visibleTick, session, serial, commandTick;
    DWORD revision;
    int row;
    DWORD kind, reserved;
};
struct UpgradeBridge { UpgradeSnapshot native; UpgradeRequest host; };
C_ASSERT(sizeof(UpgradeRow) == 156);
C_ASSERT(sizeof(UpgradeSnapshot) == 2536);
C_ASSERT(sizeof(UpgradeBridge) == 2584);

static unsigned char* g_upgradeGame, *g_upgradeSystem;
static PVOID volatile* g_upgradeMenuTable, *g_upgradeObjectTable;
static UpgradeMenuFn g_upgradeFrameOriginal, g_upgradeExitOriginal, g_upgradeRefresh;
static UpgradeMenuCommand g_upgradeCommand;
static UpgradeFlashInvoke g_upgradeInvoke;
static UpgradeFlashSet g_upgradeSet;
static HANDLE g_upgradeMapping, g_upgradeMutex;
static UpgradeBridge* g_upgradeBridge;
static void* g_upgradeMenu, *g_upgradeRoot, *g_upgradeCapture;
static volatile LONG64 g_suitModulesFrameTick;

static bool CampaignSuitModulesMenuActive(ULONGLONG now)
{
    const ULONGLONG tick = (ULONGLONG)InterlockedCompareExchange64(&g_suitModulesFrameTick, 0, 0);
    return tick && tick <= now && now - tick <= 300;
}
static UpgradeSnapshot g_upgradeSnapshot;
static ULONGLONG g_upgradeSerial;
static bool g_upgradeRenderingHidden, g_upgradeChanged;

static bool LockUpgrades()
{
    if (!g_upgradeMutex || !g_upgradeBridge) return false;
    const DWORD status = WaitForSingleObject(g_upgradeMutex, 0);
    return status == WAIT_OBJECT_0 || status == WAIT_ABANDONED;
}

static bool CopyUpgradeText(char* out, size_t size, const char* source)
{
    if (!source || !*source) return false;
    const size_t length = strlen(source);
    if (length >= size) return false;
    memcpy(out, source, length + 1);
    return true;
}

static void CaptureWeaponFlash(void* object, const char* method, const UpgradeFlashValue* args, unsigned int count);

static bool CaptureUpgradeFlash(void* object, const char* method, const UpgradeFlashValue* args, unsigned int count, void* result)
{
    CaptureWeaponFlash(object, method, args, count);
    if (object == g_upgradeCapture && method)
    {
        if (!strcmp(method, "setUpgradeProgress") && count == 1 && args && args[0].type == 3)
            g_upgradeSnapshot.progress = args[0].number;
        else if (!strcmp(method, "clearPerks"))
            g_upgradeSnapshot.count = 0;
        else if (!strcmp(method, "addPerk") && count == 8 && args && g_upgradeSnapshot.count < kUpgradeRows &&
            args[0].type == 7 && args[1].type == 7 && args[2].type == 7 && args[3].type == 2 &&
            args[4].type == 2 && args[5].type == 2 && args[7].type == 3 && args[1].text &&
            !strncmp(args[1].text, "Slot", 4) && args[1].text[4] >= '0' && args[1].text[4] <= '3' &&
            args[1].text[5] == 0 && args[7].number >= 0)
        {
            UpgradeRow& row = g_upgradeSnapshot.rows[g_upgradeSnapshot.count];
            memset(&row, 0, sizeof(row));
            if (CopyUpgradeText(row.id, sizeof(row.id), args[0].text) &&
                CopyUpgradeText(row.label, sizeof(row.label), args[2].text))
            {
                row.slot = args[1].text[4] - '0';
                row.price = args[7].number;
                row.flags = (args[3].truth ? kUpgradeOwned : 0) |
                    (args[4].truth ? kUpgradeUnlocked : 0) | (args[5].truth ? kUpgradeEquipped : 0);
                ++g_upgradeSnapshot.count;
            }
        }
    }
    return g_upgradeInvoke(object, method, args, count, result);
}

static void* UpgradeEconomy()
{
    ULONG_PTR game = 0, manager = 0;
    if (!SafePeek(g_upgradeGame + 0xA18BB0, &game) || !game ||
        !SafePeek((void*)(game + 0x378), &manager)) return NULL;
    return (void*)manager;
}

static bool ReadUpgradeEconomy(int& catalyst, int& purchases)
{
    const unsigned char* manager = (const unsigned char*)UpgradeEconomy();
    if (!manager) return false;
    __try
    {
        catalyst = *(const int*)(manager + 0x6B8);
        purchases = *(const int*)(manager + 0x6B0);
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
    if (catalyst < 0) catalyst = 0;
    if (purchases < 0) purchases = 0;
    return true;
}

static bool UpgradeGameFocused()
{
    DWORD process = 0;
    GetWindowThreadProcessId(GetForegroundWindow(), &process);
    return process == GetCurrentProcessId();
}

static void RefreshUpgradeSnapshot(void* menu, void* root, int catalyst, int purchases)
{
    g_upgradeSnapshot.count = 0;
    g_upgradeSnapshot.catalyst = catalyst;
    g_upgradeSnapshot.purchases = purchases;
    g_upgradeCapture = root;
    g_upgradeRefresh(menu);
    g_upgradeCapture = NULL;
    ++g_upgradeSnapshot.revision;
}

static void SetStockUpgradeVisibility(bool hide)
{
    if (!g_upgradeRoot || hide == g_upgradeRenderingHidden) return;
    UpgradeFlashValue visible = {};
    visible.type = 2;
    visible.truth = hide ? 0 : 1;
    if (g_upgradeSet(g_upgradeRoot, "_visible", &visible))
        g_upgradeRenderingHidden = hide;
}

static void EndUpgradeMenu()
{
    InterlockedExchange64(&g_suitModulesFrameTick, 0);
    SetStockUpgradeVisibility(false);
    g_upgradeMenu = g_upgradeRoot = NULL;
    g_upgradeRenderingHidden = false;
    memset(&g_upgradeSnapshot, 0, sizeof(g_upgradeSnapshot));
    if (LockUpgrades())
    {
        g_upgradeBridge->native = g_upgradeSnapshot;
        ReleaseMutex(g_upgradeMutex);
    }
}

static void UpdateUpgradeMenu(void* menu)
{
    g_upgradeFrameOriginal(menu);
    void* root = *(void**)((unsigned char*)menu + 0x20);
    if (!root || *(PVOID volatile**)root != g_upgradeObjectTable) return;
    const ULONGLONG now = GetTickCount64();
    InterlockedExchange64(&g_suitModulesFrameTick, (LONG64)now);
    if (menu != g_upgradeMenu || root != g_upgradeRoot)
    {
        g_upgradeMenu = menu;
        g_upgradeRoot = root;
        g_upgradeSerial = 0;
        g_upgradeRenderingHidden = false;
        memset(&g_upgradeSnapshot, 0, sizeof(g_upgradeSnapshot));
        g_upgradeSnapshot.session = now;
    }
    int catalyst, purchases;
    if (!ReadUpgradeEconomy(catalyst, purchases))
    {
        SetStockUpgradeVisibility(false);
        return;
    }
    if (!g_upgradeSnapshot.count || g_upgradeChanged ||
        catalyst != g_upgradeSnapshot.catalyst || purchases != g_upgradeSnapshot.purchases)
    {
        RefreshUpgradeSnapshot(menu, root, catalyst, purchases);
        g_upgradeChanged = false;
    }
    UpgradeRequest request = {};
    if (LockUpgrades())
    {
        request = g_upgradeBridge->host;
        ReleaseMutex(g_upgradeMutex);
    }
    const bool visible = g_upgradeSnapshot.count && request.session == g_upgradeSnapshot.session &&
        request.visibleTick && request.visibleTick <= now && now - request.visibleTick <= 300;
    SetStockUpgradeVisibility(visible);
    if (visible && g_upgradeRenderingHidden && request.serial && request.serial != g_upgradeSerial)
    {
        g_upgradeSerial = request.serial;
        if (request.commandTick && request.commandTick <= now && now - request.commandTick <= 200 &&
            request.revision == g_upgradeSnapshot.revision && request.row >= 0 &&
            (unsigned int)request.row < g_upgradeSnapshot.count &&
            UpgradeGameFocused())
        {
            const UpgradeRow& row = g_upgradeSnapshot.rows[request.row];
            const char* command = NULL;
            if (request.kind == 1 && (row.flags & kUpgradeOwned)) command = "switch_perk";
            if (request.kind == 2 && !(row.flags & kUpgradeOwned) && (row.flags & kUpgradeUnlocked) &&
                purchases > 0 && catalyst >= row.price) command = "buy_perk";
            if (command)
            {
                char id[sizeof(row.id)];
                memcpy(id, row.id, sizeof(id));
                g_upgradeCommand(menu, command, id);
                // The original command may spend catalyst and immediately re-read the stock menu.
                if (ReadUpgradeEconomy(catalyst, purchases))
                    RefreshUpgradeSnapshot(menu, root, catalyst, purchases);
                char log[106];
                const int length = sprintf(log, "Upgrade command %s %s, catalyst %d, available purchases %d\n",
                    command, id, g_upgradeSnapshot.catalyst, g_upgradeSnapshot.purchases);
                AppendTextFile("campaign_upgrades.txt", log, length);
            }
        }
    }
    g_upgradeSnapshot.tick = now;
    g_upgradeSnapshot.hidden = g_upgradeRenderingHidden ? 1 : 0;
    if (LockUpgrades())
    {
        g_upgradeBridge->native = g_upgradeSnapshot;
        ReleaseMutex(g_upgradeMutex);
    }
}

static void ObserveUpgradeCommand(void* menu, const char* command, const char* argument)
{
    g_upgradeCommand(menu, command, argument);
    if (menu == g_upgradeMenu && command &&
        (!strcmp(command, "buy_perk") || !strcmp(command, "switch_perk") || !strcmp(command, "update")))
        g_upgradeChanged = true;
}

static void CloseUpgradeMenu(void* menu)
{
    if (menu == g_upgradeMenu) EndUpgradeMenu();
    g_upgradeExitOriginal(menu);
}

#include "CampaignWeaponMenu.h"

static void StopCampaignUpgrades()
{
    StopCampaignWeaponMenu();
    if (g_upgradeMenuTable)
    {
        SetCameraProbeSlot(g_upgradeMenuTable + 4, (PVOID)UpdateUpgradeMenu, (PVOID)g_upgradeFrameOriginal);
        SetCameraProbeSlot(g_upgradeMenuTable + 5, (PVOID)ObserveUpgradeCommand, (PVOID)g_upgradeCommand);
        SetCameraProbeSlot(g_upgradeMenuTable + 6, (PVOID)CloseUpgradeMenu, (PVOID)g_upgradeExitOriginal);
        g_upgradeMenuTable = NULL;
    }
    if (g_upgradeObjectTable)
    {
        SetCameraProbeSlot(g_upgradeObjectTable + 13, (PVOID)CaptureUpgradeFlash, (PVOID)g_upgradeInvoke);
        g_upgradeObjectTable = NULL;
    }
    if (g_upgradeBridge) UnmapViewOfFile(g_upgradeBridge);
    if (g_upgradeMapping) CloseHandle(g_upgradeMapping);
    if (g_upgradeMutex) CloseHandle(g_upgradeMutex);
    g_upgradeBridge = NULL;
    g_upgradeMapping = g_upgradeMutex = NULL;
}

static void StartCampaignUpgrades()
{
    g_upgradeGame = (unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    g_upgradeSystem = (unsigned char*)GetModuleHandleA("CrySystem.dll");
    if (!g_upgradeGame || !g_upgradeSystem) return;

    // Only the matching SDK campaign binaries have these menu and Flash interfaces.
    ULONG_PTR frame, close, command, invoke, set;
    const ULONG_PTR game = (ULONG_PTR)g_upgradeGame, system = (ULONG_PTR)g_upgradeSystem;
    PVOID volatile* menu = (PVOID volatile*)(game + 0x8612A8);
    PVOID volatile* flash = (PVOID volatile*)(system + 0x4619E0);
    if (!SafePeek((const void*)(menu + 4), &frame) || frame != game + 0x4232D0 ||
        !SafePeek((const void*)(menu + 5), &command) || command != game + 0x424200 ||
        !SafePeek((const void*)(menu + 6), &close) || close != game + 0x421D70 ||
        !SafePeek((const void*)(flash + 13), &invoke) || invoke != system + 0x128930 ||
        !SafePeek((const void*)(flash + 8), &set) || set != system + 0x1280B0) return;

    g_upgradeMapping = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(UpgradeBridge),
        "Local\\Crysis2-XR-Upgrades-v1");
    g_upgradeMutex = CreateMutexA(NULL, FALSE, "Local\\Crysis2-XR-UpgradesLock-v1");
    if (g_upgradeMapping)
        g_upgradeBridge = (UpgradeBridge*)MapViewOfFile(g_upgradeMapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(UpgradeBridge));
    if (!g_upgradeBridge || !g_upgradeMutex) { StopCampaignUpgrades(); return; }

    g_upgradeFrameOriginal = (UpgradeMenuFn)frame;
    g_upgradeExitOriginal = (UpgradeMenuFn)close;
    g_upgradeCommand = (UpgradeMenuCommand)command;
    g_upgradeRefresh = (UpgradeMenuFn)(game + 0x4211D0);
    g_upgradeInvoke = (UpgradeFlashInvoke)invoke;
    g_upgradeSet = (UpgradeFlashSet)set;
    g_upgradeMenuTable = menu;
    g_upgradeObjectTable = flash;
    if (!SetCameraProbeSlot(flash + 13, (PVOID)invoke, (PVOID)CaptureUpgradeFlash) ||
        !SetCameraProbeSlot(menu + 5, (PVOID)command, (PVOID)ObserveUpgradeCommand) ||
        !SetCameraProbeSlot(menu + 6, (PVOID)close, (PVOID)CloseUpgradeMenu) ||
        !SetCameraProbeSlot(menu + 4, (PVOID)frame, (PVOID)UpdateUpgradeMenu))
    {
        StopCampaignUpgrades();
        return;
    }
    const char line[] = "Campaign upgrade menu bridge installed.\n";
    AppendTextFile("campaign_upgrades.txt", line, sizeof(line) - 1);
    StartCampaignWeaponMenu();
}
