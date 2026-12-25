// SDK 1.1 CrySystem Flash viewport and movie-path methods.
typedef void (*FlashViewportFn)(void*, int, int, int, int, float);
typedef const char* (*FlashMoviePathFn)(void*);
typedef void (*FlashRenderFn)(void*, bool);

struct CampaignPauseBridge
{
    volatile LONG64 panelTick, hiddenTick, request, handled, screen;
};
C_ASSERT(sizeof(CampaignPauseBridge) == 40);

typedef void (*PauseUpdateFn)(void*, float);
typedef void (*PauseExecuteFn)(void*, int, const char*);
static PauseUpdateFn g_pauseUpdateOriginal;
static PauseExecuteFn g_pauseExecute;
static PVOID volatile* g_pauseUpdateSlot;
static bool WeaponSetupIsOpen();
static bool CampaignHasPlayer();
static void* CampaignRenderVariable(const char* name);
static ULONGLONG g_pauseDisplayDeadline;

static int ActivePauseScreen(const unsigned char* frontend)
{
    ULONG_PTR first, last;
    if (!SafePeek(frontend + 0x728, &first) || !SafePeek(frontend + 0x730, &last) ||
        !first || last <= first || last - first > 256 || (last - first) % sizeof(int)) return 0;
    __try
    {
        const int index = ((const int*)last)[-1];
        return index >= 0 && index < 65535 ? index + 1 : 0;
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { return 0; }
}
static HANDLE g_pauseMapping;
static CampaignPauseBridge* g_pauseBridge;
static FlashRenderFn g_flashRenderOriginal;
static PVOID volatile* g_flashRenderSlot;
static PVOID volatile* g_flashRenderAlternate;

static FlashViewportFn g_flashViewportOriginal;
static FlashMoviePathFn g_flashMoviePath;
static PVOID volatile* g_flashViewportSlot;
static volatile LONG g_compactMenuLogged[2];

static int CampaignMenuMovie(void* player)
{
    ULONG_PTR movie = 0;
    if (!SafePeek((unsigned char*)player + 0xD8, &movie) || !movie) return -1;
    __try
    {
        const char* path = g_flashMoviePath(player);
        if (!path) return -1;
        const char* name = path;
        for (const char* cursor = path; *cursor; ++cursor)
            if (*cursor == '/' || *cursor == '\\') name = cursor + 1;
        if (_stricmp(name, "menus_startmenu.gfx") == 0) return 0;
        if (_stricmp(name, "menus_infictionmenu.gfx") == 0) return 1;
    }
    __except (EXCEPTION_EXECUTE_HANDLER) {}
    return -1;
}

static bool CampaignHudMovie(void* player, const char* expected)
{
    ULONG_PTR movie = 0;
    if (!SafePeek((unsigned char*)player + 0xD8, &movie) || !movie || !g_flashMoviePath) return false;
    const char* path = g_flashMoviePath(player);
    if (!path) return false;
    const char* pathName = path;
    for (const char* cursor = path; *cursor; ++cursor)
        if (*cursor == '/' || *cursor == '\\') pathName = cursor + 1;
    return !_stricmp(pathName, expected);
}

#include "CampaignPauseDetail.h"
#include "TacticalVisor.h"
#include "WristRadar.h"
#include "CampaignSubtitles.h"

static void SetCampaignHudClip(void* player, const char* path, bool shown)
{
    PauseFlashValue visible = {};
    visible.type = 2;
    visible.number = shown ? 1 : 0;
    const bool changed = g_detailVariable(player, path, &visible);
    static const bool trace = strstr(GetCommandLineA(), "-vr-interface-trace") != NULL;
    if (trace)
    {
        char line[180];
        const int n = sprintf(line, "VR HUD clip %.85s shown=%d accepted=%d\n", path, shown, changed);
        AppendTextFile("vr_interface_native.txt", line, n);
    }
}

static void UpdateCampaignZoomUi(void* player)
{
    static void* movie;
    static bool hidden;
    if (!g_interfaceEnabled || !g_detailVariable) return;
    const LONG64 tick = GetTickCount64();
    const bool own = InterfaceSignalFresh(ReadInterfaceSignal(&g_interfaceState->zoomShown), tick, 450);
    if ((!hidden && !own) || (player == movie && hidden == own)) return;
    if (!CampaignHudMovie(player, "allinone_hud_3d.gfx")) return;
    PauseFlashValue visible = {};
    visible.type = 2;
    visible.number = own ? 0 : 1;
    if (g_detailVariable(player, "Root_Binoculars.ZoomBar._visible", &visible))
    {
        movie = player;
        hidden = own;
    }
}

static void SetCompactMenuViewport(void* player, int x, int y, int width, int height, float aspect)
{
    const int menu = CampaignMenuMovie(player);
    if (menu >= 0 && (menu != 0 || CampaignHasPlayer()) && width >= 960 && height >= 600)
    {
        // The upgrade list packs more text into its movie than the pause menu.
        const int compactWidth = width * (menu == 0 ? 37 : 72) / 100;
        const int compactHeight = height * (menu == 0 ? 26 : 60) / 100;
        if (InterlockedCompareExchange(g_compactMenuLogged + menu, 1, 0) == 0)
        {
            char line[140];
            const int length = sprintf(line, "%s movie viewport: (%d,%d) %dx%d -> %dx%d\n",
                menu == 0 ? "Pause" : "Suit", x, y, width, height, compactWidth, compactHeight);
            AppendTextFile("compact_menu.txt", line, (unsigned long)length);
        }
        x += (width - compactWidth) / 2;
        y += (height - compactHeight) / 2;
        width = compactWidth;
        height = compactHeight;
    }
    g_flashViewportOriginal(player, x, y, width, height, aspect);
}


static void UpdateCampaignEquipmentUi(void* player)
{
    if (!g_interfaceEnabled || !g_detailVariable) return;
    struct EquipmentMovie { void* player; unsigned int hidden; };
    static EquipmentMovie movies[2];
    const LONG64 now = GetTickCount64();
    const LONG64 claim = ReadInterfaceSignal(&g_interfaceState->equipmentShown);
    const unsigned int wanted = InterfaceSignalFresh(claim >> 2, now, 450) ? (unsigned int)(claim & 3) : 0;
    if (!wanted && !movies[0].hidden && !movies[1].hidden) return;
    for (int i = 0; i < 2; ++i)
    {
        EquipmentMovie& movie = movies[i];
        if (!CampaignHudMovie(player, i == 0 ? "allinone_hud_2d.gfx" : "allinone_hud_3d.gfx")) continue;
        const unsigned int old = movie.player == player ? movie.hidden : 0;
        if ((old ^ wanted) & 1)
            SetCampaignHudClip(player, "Root_Ammo.AmmoDisplay._visible", !(wanted & 1));
        if ((old ^ wanted) & 2)
        {
            SetCampaignHudClip(player, "Root_Ammo.Energy_Bar._visible", !(wanted & 2));

        }
        movie.player = player;
        movie.hidden = wanted;
        return;
    }
}

static void RenderCampaignFlash(void* player, bool renderToTexture)
{
    if (g_pauseBridge && CampaignMenuMovie(player) == 0)
    {
        const LONG64 now = (LONG64)GetTickCount64();
        const LONG64 requested = InterlockedCompareExchange64(&g_pauseBridge->panelTick, 0, 0);
        if (requested > 0 && requested <= now && now - requested <= 250)
        {
            InterlockedExchange64(&g_pauseBridge->hiddenTick, now);
            return;
        }
        InterlockedExchange64(&g_pauseBridge->hiddenTick, 0);
    }
    UpdateCampaignZoomUi(player);
    UpdateCampaignEquipmentUi(player);
    g_flashRenderOriginal(player, renderToTexture);
}

// A confirmed campaign exit can leave the title movie running with an empty
// screen stack. Recover only that transition, never startup or ordinary loads.
static ULONGLONG g_returnHomeUntil, g_homeEmptySince;
static bool RecoverCampaignHome(void* frontend, int screen, ULONGLONG now)
{
    if (!g_returnHomeUntil) return false;
    if (now >= g_returnHomeUntil) { g_returnHomeUntil = 0; return false; }
    if (CampaignHasPlayer() || CampaignVideoPlaying())
    {
        g_homeEmptySince = 0;
        return false;
    }
    if (screen || g_detailSplash || g_detailRows)
    {
        g_returnHomeUntil = 0;
        return false;
    }
    if (!g_homeEmptySince) g_homeEmptySince = now;
    if (now - g_homeEmptySince < 650) return false;
    g_returnHomeUntil = 0;
    g_pauseExecute(frontend, 0x04, "main");
    static const char note[] = "Return to menu: requested main after empty frontend.\n";
    AppendTextFile("pause_routes.txt", note, sizeof(note)-1);
    return true;
}

static void UpdateCampaignPause(void* frontend, float delta)
{
    g_pauseUpdateOriginal(frontend, delta);
    ObserveCampaignFrontendFilm(frontend);
    if (!g_pauseBridge) return;

    const int screen = ActivePauseScreen((const unsigned char*)frontend);
    InterlockedExchange64(&g_pauseBridge->screen, screen);
    PublishPauseDetail(frontend, screen);
    const ULONGLONG weaponMenu = (ULONGLONG)InterlockedExchange64(&g_questWeaponMenuTick, 0);
    const ULONGLONG now = GetTickCount64();
    if (RecoverCampaignHome(frontend, screen, now)) return;
    if (g_pauseDisplayDeadline && now >= g_pauseDisplayDeadline)
        FinishPauseDisplay(frontend, false);
    if (weaponMenu && weaponMenu <= now && now - weaponMenu <= 250 && g_detailAction &&
        (!screen || WeaponSetupIsOpen()))
    {
        DWORD owner = 0;
        ULONG_PTR game, actions;
        GetWindowThreadProcessId(GetForegroundWindow(), &owner);
        if (owner == GetCurrentProcessId() &&
            SafePeek(g_detailGame + 0xA18BB0, &game) && game &&
            SafePeek((void*)(game + 0x160), &actions) && actions)
        {
            const PauseMenuInput press = {2, 1, "", 0x20A, GetTickCount(), 0, 1.0f, NULL};
            g_detailAction((unsigned char*)frontend + 0x58, (void*)(actions + 0x688), 1, 1.0f, &press);
        }
    }
    const LONG64 request = InterlockedCompareExchange64(&g_pauseBridge->request, 0, 0);
    if (!request || InterlockedCompareExchange64(&g_pauseBridge->handled, 0, 0) == request) return;

    const LONG64 queued = request >> 24;

    const unsigned int choice = (unsigned int)(request & 0xFF);
    const unsigned int requestScreen = (unsigned int)((request >> 8) & (choice==25 ? 0xFF : 0xFFFF));
    if (queued > now || now - queued > 750 || requestScreen != (unsigned int)screen) return;
    const LONG64 hidden = InterlockedCompareExchange64(&g_pauseBridge->hiddenTick, 0, 0);
    const LONG64 panel = InterlockedCompareExchange64(&g_pauseBridge->panelTick, 0, 0);
    const bool enteringTitle = choice == 15 && g_detailSplash && !CampaignHasPlayer();
    if (!enteringTitle && (hidden <= 0 || panel <= 0 || hidden > now || panel > now ||
        now - hidden > 250 || now - panel > 250)) return;

    DWORD owner = 0;
    GetWindowThreadProcessId(GetForegroundWindow(), &owner);
    if (owner != GetCurrentProcessId()) return;

    // These controls use the engine's pause commands and named option screens.

    static const char* const screens[] =
    {
        "changedifficulty", "options", "options_game", "options_sound",
        "options_graphics", "options_graphics_adv", "gamma_setup", "options_controls"
    };
    if (choice >= 1 && choice <= sizeof(screens) / sizeof(screens[0]))
        g_pauseExecute(frontend, 0x02, screens[choice - 1]);
    else if (choice == 9)
        g_pauseExecute(frontend, 0x30, "");
    else if (choice == 10)
        g_pauseExecute(frontend, 0x06, "");
    else if (choice == 11)
        g_pauseExecute(frontend, 0x0E, "");
    else if (choice == 12)
    {
        if (!PreviewPauseDisplay(frontend, now)) return;
    }
    else if (choice == 13)
    {
        g_homeEmptySince = 0;
        g_returnHomeUntil = now + 30000;
        g_pauseExecute(frontend, 0x0F, "");
    }
    else if (choice == 14)
    {
        if (!SubmitPauseBinding(frontend,VK_ESCAPE)) return;
    }
    else if (choice == 15)
    {
        if (!enteringTitle) return;
        g_pauseExecute(frontend, 0x15, "");
    }
    else if (choice == 16)
    {
        if (screen != 4 || CampaignHasPlayer()) return;
        g_pauseExecute(frontend, 0x26, "");
    }
    else if (choice == 17)
    {
        if (!RunConsoleCommand("quit")) return;
    }
    else if (choice >= 18 && choice <= 21 && !CampaignHasPlayer())
    {
        static const unsigned char startCode[] = {0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x74,0x24,0x10,0x57};
        if (!g_detailGame) return;
        const unsigned char* start = g_detailGame + 0x3DEF00;
        static const char* const difficulties[] = {"easy","medium","hard","delta"};
        bool offered = false;
        for (int i=0; i<g_detailRows && i<kPauseEditableRows; ++i)
            if (!strcmp(g_editable[i].verb,"select_difficulty") &&
                !strcmp(g_editable[i].parameter,difficulties[choice-18])) offered = true;
        if (!offered) return;
        // This is the same difficulty entry point used by the frontend's accepted warning.
        if (memcmp(start,startCode,sizeof(startCode))) return;
        ((void (*)(void*, int))start)(frontend,choice-17);
    }
    else if (choice == 22 && !CampaignHasPlayer())
        g_pauseExecute(frontend, 0x04, "main");
    else if (choice == 23 || choice == 24)
    {
        if (!FinishPauseDisplay(frontend, choice == 23)) return;
    }
    else if (choice == 25)
    {
        if (!SubmitPauseBinding(frontend,(unsigned int)((request >> 16) & 0xFF))) return;
    }
    else if (choice == 26)
    {
        if (screen != 2 || CampaignHasPlayer() || !ApplyInitialBrightness(frontend)) return;
    }
    else if (!StepPauseDetail(frontend, choice, request))
        return;

    InterlockedExchange64(&g_pauseBridge->handled, request);
    char line[130];
    const int length = sprintf(line, "Pause routed choice=%u screen=%d tick=%I64u\n", choice, screen, now);
    AppendTextFile("pause_routes.txt", line, length);
}

static void StartCampaignPauseActions()
{
    unsigned char* game = (unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    if (!game) return;
    PVOID volatile* update = (PVOID volatile*)(game + 0x85A110);
    ULONG_PTR entry;
    if (!SafePeek((const void*)update, &entry) || entry != (ULONG_PTR)(game + 0x3F56C0)) return;
    static const unsigned char executeCode[] = {0x48,0x8B,0xC4,0x4C,0x89,0x40,0x18,0x55,0x56,0x57};
    if (memcmp(game + 0x3F03D0, executeCode, sizeof(executeCode))) return;

    g_pauseExecute = (PauseExecuteFn)(game + 0x3F03D0);
    g_pauseUpdateOriginal = (PauseUpdateFn)entry;
    if (SetCameraProbeSlot(update, (PVOID)entry, (PVOID)UpdateCampaignPause))
        g_pauseUpdateSlot = update;
}

static void StartCampaignPause(unsigned char* system)
{
    // Both renderer routes use the same CFlashPlayer method on this SDK build.
    PVOID volatile* render = (PVOID volatile*)(system + 0x461858);
    PVOID volatile* alternate = (PVOID volatile*)(system + 0x461868);
    static const unsigned char renderCode[] = {0x48,0x89,0x74,0x24,0x10,0x57,0x48,0x83,0xEC,0x20};
    if (*render != system + 0x131640 || *alternate != *render ||
        memcmp(system + 0x131640, renderCode, sizeof(renderCode))) return;

    g_pauseMapping = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0,
        sizeof(CampaignPauseBridge), "Local\\Crysis2-XR-Pause-v2");
    if (!g_pauseMapping) return;
    g_pauseBridge = (CampaignPauseBridge*)MapViewOfFile(g_pauseMapping, FILE_MAP_ALL_ACCESS, 0, 0,
        sizeof(CampaignPauseBridge));
    if (!g_pauseBridge) { CloseHandle(g_pauseMapping); g_pauseMapping = NULL; return; }
    InterlockedExchange64(&g_pauseBridge->hiddenTick, 0);
    InterlockedExchange64(&g_pauseBridge->request, 0);
    InterlockedExchange64(&g_pauseBridge->handled, 0);
    InterlockedExchange64(&g_pauseBridge->screen, 0);
    g_flashRenderOriginal = (FlashRenderFn)*render;
    if (SetCameraProbeSlot(render, *render, (PVOID)RenderCampaignFlash))
    {
        if (SetCameraProbeSlot(alternate, *alternate, (PVOID)RenderCampaignFlash))
        {
            g_flashRenderSlot = render;
            g_flashRenderAlternate = alternate;
            StartCampaignPauseActions();
            if (g_pauseUpdateSlot) StartPauseDetail(system);
            return;
        }
        SetCameraProbeSlot(render, (PVOID)RenderCampaignFlash, (PVOID)g_flashRenderOriginal);
    }
    UnmapViewOfFile(g_pauseBridge);
    CloseHandle(g_pauseMapping);
    g_pauseBridge = NULL;
    g_pauseMapping = NULL;
}

static void StartCompactCampaignMenu()
{
    unsigned char* module = (unsigned char*)GetModuleHandleA("CrySystem.dll");
    if (!module) return;
    const IMAGE_DOS_HEADER* dos = (const IMAGE_DOS_HEADER*)module;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    const IMAGE_NT_HEADERS64* pe = (const IMAGE_NT_HEADERS64*)(module + dos->e_lfanew);
    if (pe->Signature != IMAGE_NT_SIGNATURE || pe->OptionalHeader.SizeOfImage <= 0x461998 + sizeof(void*)) return;
    static const unsigned char pathCode[] = {0x48,0x8B,0x81,0xD8,0,0,0,0x48,0x8B,0,0xC3};
    static const unsigned char viewportCode[] = {0x48,0x89,0x5C,0x24,0x10,0x48,0x89,0x6C,0x24,0x18};
    if (memcmp(module + 0x138300, pathCode, sizeof(pathCode)) ||
        memcmp(module + 0x12F510, viewportCode, sizeof(viewportCode))) return;
    PVOID volatile* slot = (PVOID volatile*)(module + 0x461810);
    if (*slot != module + 0x12F510 || *(PVOID*)(module + 0x461998) != module + 0x138300) return;
    if (*(PVOID*)(module+0x461918)==module+0x134450)
        g_radarRead=(RadarGetVariable)(module+0x134450);
    g_flashViewportOriginal = (FlashViewportFn)*slot;
    g_flashMoviePath = (FlashMoviePathFn)(module + 0x138300);
    if (SetCameraProbeSlot(slot, *slot, (PVOID)SetCompactMenuViewport))
    {
        g_flashViewportSlot = slot;
        StartCampaignPause(module);
        StartRadar(module);
        StartTacticalVisor();
        StartCampaignSubtitles();
    }
}

static void StopCompactCampaignMenu()
{
    StopRadar();
    StopCampaignSubtitles();
    StopTacticalVisor();
    StopPauseDetail();
    if (g_pauseUpdateSlot)
    {
        SetCameraProbeSlot(g_pauseUpdateSlot, (PVOID)UpdateCampaignPause, (PVOID)g_pauseUpdateOriginal);
        g_pauseUpdateSlot = NULL;
    }
    if (g_flashRenderSlot)
    {
        SetCameraProbeSlot(g_flashRenderAlternate, (PVOID)RenderCampaignFlash, (PVOID)g_flashRenderOriginal);
        SetCameraProbeSlot(g_flashRenderSlot, (PVOID)RenderCampaignFlash, (PVOID)g_flashRenderOriginal);
        g_flashRenderSlot = g_flashRenderAlternate = NULL;
    }
    if (g_pauseBridge)
    {
        InterlockedExchange64(&g_pauseBridge->hiddenTick, 0);
        UnmapViewOfFile(g_pauseBridge);
        CloseHandle(g_pauseMapping);
        g_pauseBridge = NULL;
        g_pauseMapping = NULL;
    }
    if (!g_flashViewportSlot) return;
    SetCameraProbeSlot(g_flashViewportSlot, (PVOID)SetCompactMenuViewport, (PVOID)g_flashViewportOriginal);
    g_flashViewportSlot = NULL;
}

