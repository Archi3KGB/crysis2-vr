// Visor visuals use the native range and the interest-point renderer's own tag states.
struct TacticalVisorState
{
    volatile LONG64 range, request, hidden;
};
C_ASSERT(sizeof(TacticalVisorState) == 24);

typedef void (*VisorHudUpdate)(void*, float);
typedef int (*VisorTextureID)(void*);
static HANDLE g_tacticalVisorMapping;
static TacticalVisorState* g_tacticalVisor;
static VisorHudUpdate g_stockVisorHud, g_stockVisorTargets;
static PVOID volatile* g_visorHudSlot;
static PVOID volatile* g_visorTargetsSlot;
static unsigned char* g_visorGame;
static unsigned char* g_visorTextureThunk;
static void* g_visitingTargets;
enum VisorIcon
{
    VisorItem, VisorEnemy, VisorAmmo, VisorWeapon,
    VisorItemTagged, VisorEnemyTagged, VisorAmmoTagged, VisorWeaponTagged,
    VisorWaypoint, VisorRouteAvailable, VisorRouteTagged, VisorArrow, VisorIconCount
};
static void* g_visorMarkerTexture[VisorIconCount];
static int g_visorMarkerId[VisorIconCount];
static bool g_visorTexturesAttempted;
static void* g_hiddenVisorClip;
static const unsigned char kStockMarkerTextureCall[] = {0x48,0x8B,0x45,0x00,0x48,0x8B,0xCD,0xFF,0x50,0x40};

static bool TacticalVisorActive(LONG64 now)
{
    if (!g_interfaceEnabled) return false;
    const LONG64 state = ReadInterfaceSignal(&g_interfaceState->visor);
    return (state & 1) && InterfaceSignalFresh(state >> 1, now, 350);
}

static void UpdateTacticalVisorHud(void* hud, float delta)
{
    g_stockVisorHud(hud, delta);
    const LONG64 now = GetTickCount64();
    const unsigned char* data = (const unsigned char*)hud;
    const bool active = g_tacticalVisor && TacticalVisorActive(now) && data[0x283];
    void* clip = *(void* const*)(data + 0x210);
    const int stockMetres = *(const int*)(data + 0x26C);
    const int metres = stockMetres >= 0 && stockMetres <= 9999 ? stockMetres : -1;
    const bool usable = active && clip;
    const bool ownsClip = usable && InterfaceSignalFresh(ReadInterfaceSignal(&g_tacticalVisor->request), now, 250);
    if (clip && active && (ownsClip || g_hiddenVisorClip == clip))
    {
        // The 2D Visor clip holds the center brackets, range and its infinity indicator.
        typedef void (*SetVisible)(void*, bool);
        ((SetVisible)(*(void***)clip)[0x100 / 8])(clip, !ownsClip);
    }
    g_hiddenVisorClip = ownsClip ? clip : NULL;
    if (g_tacticalVisor)
    {
        const LONG64 sample = usable ? (now << 16) | (unsigned short)(metres + 1) : 0;
        InterlockedExchange64(&g_tacticalVisor->range, sample);
        const LONG64 previous = InterlockedExchange64(&g_tacticalVisor->hidden, ownsClip ? now : 0);
        if (ownsClip != (previous != 0))
        {
            const char* line = ownsClip ? "Sharp visor owns the center clip.\n" : "Stock visor owns the center clip.\n";
            AppendTextFile("vr_visor_native.txt", line, (unsigned long)strlen(line));
        }
    }
}

static void LoadTacticalVisorTextures();

typedef void (*VisorBatch)(void*);
typedef void (*VisorDrawImage)(void*, int, float, float, float, float, float, const float*,
    float, float, float, float, float, int, int, int, int);

struct VisorMarker
{
    int icon;
    float x, y, width, height, angle, alpha, distance;
};
C_ASSERT(sizeof(VisorMarker) == 32);

struct VisorMarkerFrame
{
    volatile LONG64 revision, tick, acknowledged;
    int count, reserved;
    VisorMarker markers[128];
};
C_ASSERT(sizeof(VisorMarkerFrame) == 4128);

static HANDLE g_visorMarksMapping;
static VisorMarkerFrame* g_visorMarks;
static DWORD g_visorMarksThread;
static VisorMarker g_visorMarksPending[128];
static int g_visorMarksCount;
static const unsigned char kVisorMarkerDrawCall[] = {0xE8,0xF6,0xEA,0x28,0x00};
static unsigned char* g_visorMarksThunk;

static void PublishVisorMarkFrame()
{
    if (!g_visorMarks) return;
    InterlockedIncrement64(&g_visorMarks->revision);
    g_visorMarks->count = g_visorMarksCount;
    if (g_visorMarksCount)
        memcpy(g_visorMarks->markers, g_visorMarksPending, g_visorMarksCount * sizeof(VisorMarker));
    InterlockedExchange64(&g_visorMarks->tick, GetTickCount64());
    InterlockedIncrement64(&g_visorMarks->revision);
}

static void RouteVisorImage(void* painter, int texture, float x, float y, float width, float height,
    float angle, const float* colour, float u0, float v0, float u1, float v1, float depth,
    int a, int b, int c, int d)
{
    if (g_visorMarks && g_visitingTargets && g_visorMarksThread == GetCurrentThreadId() &&
        colour && g_visorMarksCount < _countof(g_visorMarksPending))
    {
        for (int icon = 0; icon < VisorIconCount; ++icon)
        {
            if (texture <= 0 || g_visorMarkerId[icon] != texture) continue;
            const float alpha = colour[3];
            const VisorMarker marker = {icon, min(x, x + width), min(y, y + height),
                (float)fabs(width), (float)fabs(height), angle, alpha, -1.0f};
            if (marker.x > -100 && marker.x < 900 && marker.y > -100 && marker.y < 700 &&
                marker.width > 0 && marker.width < 220 && marker.height > 0 && marker.height < 220 &&
                angle >= -360 && angle <= 360 && alpha >= 0 && alpha <= 1)
            {
                g_visorMarksPending[g_visorMarksCount++] = marker;
                if (InterfaceSignalFresh(ReadInterfaceSignal(&g_visorMarks->acknowledged), GetTickCount64(), 250))
                    return;
            }
            break;
        }
    }
    ((VisorDrawImage)(g_visorGame + 0x5C9560))(painter, texture, x, y, width, height, angle,
        colour, u0, v0, u1, v1, depth, a, b, c, d);
}

static void StartVisorMarks()
{
    if (!strstr(GetCommandLineA(), "-vr-dual-camera")) return;
    unsigned char* site = g_visorGame + 0x33AA65;
    if (memcmp(site, kVisorMarkerDrawCall, sizeof(kVisorMarkerDrawCall))) return;
    unsigned char* thunk = AllocCaveNear(site);
    if (!thunk) return;
    const unsigned char jump[] = {0xFF,0x25,0,0,0,0};
    memcpy(thunk, jump, sizeof(jump));
    const ULONG_PTR handler = (ULONG_PTR)RouteVisorImage;
    memcpy(thunk + sizeof(jump), &handler, sizeof(handler));
    FlushInstructionCache(GetCurrentProcess(), thunk, sizeof(jump) + sizeof(handler));

    g_visorMarksMapping = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0,
        sizeof(VisorMarkerFrame), "Local\\Crysis2-XR-VisorMarks-v2");
    if (g_visorMarksMapping)
        g_visorMarks = (VisorMarkerFrame*)MapViewOfFile(g_visorMarksMapping, FILE_MAP_ALL_ACCESS, 0, 0,
            sizeof(VisorMarkerFrame));
    if (!g_visorMarks)
    {
        if (g_visorMarksMapping) CloseHandle(g_visorMarksMapping);
        g_visorMarksMapping = NULL;
        VirtualFree(thunk, 0, MEM_RELEASE);
        return;
    }
    memset(g_visorMarks, 0, sizeof(VisorMarkerFrame));
    unsigned char call[] = {0xE8,0,0,0,0};
    const LONG relative = (LONG)(thunk - (site + 5));
    memcpy(call + 1, &relative, sizeof(relative));
    if (WriteBytes(site, call, sizeof(call))) g_visorMarksThunk = thunk;
    else
    {
        UnmapViewOfFile(g_visorMarks);
        CloseHandle(g_visorMarksMapping);
        g_visorMarks = NULL;
        g_visorMarksMapping = NULL;
        VirtualFree(thunk, 0, MEM_RELEASE);
    }
}

static void UpdateTacticalVisorTargets(void* hud, float delta)
{
    g_visitingTargets = TacticalVisorActive(GetTickCount64()) ? hud : NULL;
    g_visorMarksCount = 0;
    g_visorMarksThread = GetCurrentThreadId();
    if (g_visitingTargets) LoadTacticalVisorTextures();
    g_stockVisorTargets(hud, delta);
    PublishVisorMarkFrame();
    g_visitingTargets = NULL;
}

static int TacticalTextureID(void* texture)
{
    return ((VisorTextureID)(*(void***)texture)[0x40 / 8])(texture);
}

static void LoadTacticalVisorTextures()
{
    if (g_visorTexturesAttempted) return;
    g_visorTexturesAttempted = true;
    const unsigned char* environment = *(const unsigned char* const*)(g_visorGame + 0xA0E8C0);
    if (!environment) return;
    void* renderer = *(void* const*)(environment + 0xF0);
    if (!renderer) return;
    typedef void* (*LoadTexture)(void*, const char*, unsigned int);
    const LoadTexture load = (LoadTexture)(*(void***)renderer)[0x458 / 8];
    const char* names[] = {
        "Textures/VR/TacticalVisorItemAvailable.dds", "Textures/VR/TacticalVisorEnemyAvailable.dds",
        "Textures/VR/TacticalVisorAmmoAvailable.dds", "Textures/VR/TacticalVisorWeaponAvailable.dds",
        "Textures/VR/TacticalVisorItemTagged.dds", "Textures/VR/TacticalVisorEnemyTagged.dds",
        "Textures/VR/TacticalVisorAmmoTagged.dds", "Textures/VR/TacticalVisorWeaponTagged.dds",
        "Textures/VR/TacticalVisorWaypoint.dds", "Textures/VR/TacticalVisorRouteAvailable.dds",
        "Textures/VR/TacticalVisorRouteTagged.dds", "Textures/VR/TacticalVisorArrow.dds"
    };
    C_ASSERT(sizeof(names) / sizeof(names[0]) == VisorIconCount);
    for (int i = 0; i < VisorIconCount; ++i)
    {
        char path[MAX_PATH];
        sprintf(path, "gamecrysis2/%s", names[i]);
        const DWORD attributes = GetFileAttributesA(path);
        if (attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY))
        {
            g_visorMarkerTexture[i] = load(renderer, names[i], 0x44000);
            if (g_visorMarkerTexture[i]) g_visorMarkerId[i] = TacticalTextureID(g_visorMarkerTexture[i]);
        }
        char line[140];
        const int length = sprintf(line, "Visor texture %d id=%d: %s\n", i, g_visorMarkerId[i], names[i]);
        AppendTextFile("vr_visor_native.txt", line, length);
    }
}

static int SelectTacticalVisorTexture(void* stock)
{
    if (!g_visitingTargets) return TacticalTextureID(stock);
    // Each stock table has usable item, enemy, ammo, then the weapon silhouettes.
    const void* const* icons = (const void* const*)((const unsigned char*)g_visitingTargets + 0x250);
    for (int i = 0; i < 48; ++i)
    {
        if (icons[i] != stock) continue;
        const int category = min(i % 24, (int)VisorWeapon);
        const int icon = category + (i >= 24 ? 4 : 0);
        if (g_visorMarkerId[icon] > 0)
        {
            static bool observed[VisorIconCount];
            if (!observed[icon])
            {
                observed[icon] = true;
                char line[96];
                const int length = sprintf(line, "Visor category rendered: %d, stock slot=%d\n", icon, i);
                AppendTextFile("vr_visor_native.txt", line, length);
            }
            return g_visorMarkerId[icon];
        }
        break;
    }
    return TacticalTextureID(stock);
}

static unsigned char* g_visorNavigationThunk;
static float g_visorSafeWidth = 1.0f, g_visorSafeHeight = 1.0f;
static const unsigned char kStockNavigationTail[] = {0x66,0x89,0xB3,0xC8,0,0,0};

struct VisorClipDisplay
{
    float positionAndTransform[9];
    float alpha;
    bool visible;
    unsigned short flags;
};
C_ASSERT(sizeof(VisorClipDisplay) == 44);

static void SetVisorClipAlpha(void* clip, float alpha)
{
    VisorClipDisplay display = {};
    display.alpha = alpha;
    display.flags = 0x200;
    typedef void (*SetDisplay)(void*, const VisorClipDisplay*);
    ((SetDisplay)(*(void***)clip)[0xC0 / 8])(clip, &display);
}

static void SetVisorDistance(void* clip, float metres)
{
    // Restore the same localized meter string the stock Flash element expects.
    const wchar_t* message = L"";
    char value[32];
    if (metres >= 0.0f && metres < 10000.0f)
    {
        sprintf(value, "%.1f", metres);
        typedef const wchar_t* (*FormatLabel)(const char*, const char*, const char*, const char*, const char*);
        const wchar_t* localized = ((FormatLabel)(g_visorGame + 0x5DE670))("@ui_distance_m", value, NULL, NULL, NULL);
        if (localized) message = localized;
    }
    PauseFlashValue text = {};
    text.type = 8;
    text.wide = message;
    typedef bool (*SetProperty)(void*, const char*, const PauseFlashValue*);
    ((SetProperty)(*(void***)clip)[0x40 / 8])(clip, "Distance", &text);
}
static void DrawVisorNavigation(void* hud, unsigned char* record, void* painter, void** slot, unsigned int offscreen)
{
    const unsigned char* data = (const unsigned char*)hud;
    const size_t offset = (size_t)((const unsigned char*)slot - (data + 0xE8));
    if (offset >= 8 * sizeof(void*) || (offset % sizeof(void*))) return;

    const int row = (int)(offset / sizeof(void*));
    void* const arrowClip = slot[0x40 / 8];
    void* const iconClip = slot[0x80 / 8];
    static void* hiddenIcon[8];
    static void* hiddenArrow[8];
    static void* hiddenDistance[8];
    static float previousDistance[8];
    const float nx = *(const float*)(record + 0xA4);
    const float ny = *(const float*)(record + 0xA8);
    const unsigned char type = record[0xCB];
    const int icon = offscreen ? VisorArrow : type == 1 ? VisorWaypoint :
        record[0xC0] ? VisorRouteTagged : VisorRouteAvailable;
    const bool redraw = g_visitingTargets == hud && painter && type != 0 &&
        nx >= 0 && nx <= 100 && ny >= 0 && ny <= 100 && g_visorMarkerId[icon] > 0 &&
        iconClip && (!offscreen || arrowClip);
    if (!redraw)
    {
        if (iconClip && hiddenIcon[row] == iconClip) SetVisorClipAlpha(iconClip, 100.0f);
        if (arrowClip && hiddenArrow[row] == arrowClip) SetVisorClipAlpha(arrowClip, 100.0f);
        hiddenIcon[row] = NULL;
        hiddenArrow[row] = NULL;
        if (*slot && hiddenDistance[row] == *slot) SetVisorDistance(*slot, previousDistance[row]);
        hiddenDistance[row] = NULL;
        return;
    }

    // The stock markers and arrows use the game's 800-by-600 HUD plane.
    const float x = 400.0f + (nx - 50.0f) * 8.0f * g_visorSafeWidth;
    const float y = 300.0f + (ny - 50.0f) * 6.0f * g_visorSafeHeight;
    const float width = 22.0f, height = 14.67f;
    const float angle = offscreen ? (float)(atan2(y - 300.0f, x - 400.0f) * (180.0 / 3.141592653589793)) : 0;
    const float white[] = {1.0f, 1.0f, 1.0f, 1.0f};
    ((VisorBatch)(g_visorGame + 0x5C8EF0))(painter);
    const int previousCount = g_visorMarksCount;
    RouteVisorImage(painter, g_visorMarkerId[icon],
        x - width * 0.5f, y + height * 0.5f, width, -height, angle,
        white, 0, 0, 1, 1, 0, 0, 0, 0, 0);
    ((VisorBatch)(g_visorGame + 0x5C8B00))(painter);

    const float distance = *(const float*)(record + 0xB0);
    void* const distanceClip = *slot;
    const bool hasDistance = g_visorMarksCount > previousCount && distanceClip &&
        distance > 0.0f && distance < 10000.0f;
    if (hasDistance) g_visorMarksPending[previousCount].distance = distance;
    const bool hideDistance = hasDistance &&
        InterfaceSignalFresh(ReadInterfaceSignal(&g_visorMarks->acknowledged), GetTickCount64(), 250);
    if (hideDistance)
    {
        SetVisorDistance(distanceClip, -1.0f);
        previousDistance[row] = distance;
    }
    else if (distanceClip && hiddenDistance[row] == distanceClip)
        SetVisorDistance(distanceClip, previousDistance[row]);
    hiddenDistance[row] = hideDistance ? distanceClip : NULL;
    SetVisorClipAlpha(iconClip, 0.0f);
    hiddenIcon[row] = iconClip;
    if (offscreen)
    {
        SetVisorClipAlpha(arrowClip, 0.0f);
        hiddenArrow[row] = arrowClip;
    }
    static bool observed[VisorIconCount];
    if (!observed[icon])
    {
        observed[icon] = true;
        char line[132];
        const int length = sprintf(line, "Sharp navigation texture=%d type=%u at (%.1f,%.1f) angle=%.1f\n",
            icon, (unsigned int)type, nx, ny, angle);
        AppendTextFile("vr_visor_native.txt", line, length);
    }
}

static void StartVisorNavigation()
{
    const char* option = "+HUD_setCustomSafeArea ";
    const char* command = strstr(GetCommandLineA(), option);
    float width = 0, height = 0;
    if (command && sscanf(command + strlen(option), "%f %f", &width, &height) == 2 &&
        width > 0 && width <= 1 && height > 0 && height <= 1)
    {
        g_visorSafeWidth = width;
        g_visorSafeHeight = height;
    }
    unsigned char* site = g_visorGame + 0x33A81E;
    if (memcmp(site, kStockNavigationTail, sizeof(kStockNavigationTail))) return;
    unsigned char* thunk = AllocCaveNear(site);
    if (!thunk) return;
    // Pass the native HUD, record, painter, movie-clip slot and stock off-screen flag.
    const unsigned char entry[] = {
        0x66,0x89,0xB3,0xC8,0,0,0,  // original dirty-word write
        0x48,0x83,0xEC,0x38,       // align stack and reserve Win64 arguments
        0x49,0x8B,0xCD, 0x48,0x8B,0xD3, 0x4D,0x8B,0xC7, 0x4D,0x8B,0xCE,
        0x40,0x0F,0xB6,0xC7, 0x89,0x44,0x24,0x20,
        0x48,0xB8                  // mov rax, callback
    };
    memcpy(thunk, entry, sizeof(entry));
    const ULONG_PTR callback = (ULONG_PTR)DrawVisorNavigation;
    memcpy(thunk + sizeof(entry), &callback, sizeof(callback));
    const unsigned char leave[] = {0xFF,0xD0,0x48,0x83,0xC4,0x38,0xC3};
    memcpy(thunk + sizeof(entry) + sizeof(callback), leave, sizeof(leave));
    FlushInstructionCache(GetCurrentProcess(), thunk, sizeof(entry) + sizeof(callback) + sizeof(leave));
    const LONG offset = (LONG)(thunk - (site + 5));
    unsigned char patch[] = {0xE8,0,0,0,0,0x90,0x90};
    memcpy(patch + 1, &offset, sizeof(offset));
    if (WriteBytes(site, patch, sizeof(patch))) g_visorNavigationThunk = thunk;
    else VirtualFree(thunk, 0, MEM_RELEASE);
}
static void StartTacticalVisor()
{
    if (!strstr(GetCommandLineA(), "-vr-sharp-visor")) return;
    g_visorGame = (unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    if (!g_visorGame) return;
    PVOID volatile* hud = (PVOID volatile*)(g_visorGame + 0x83CBB0);
    PVOID volatile* targets = (PVOID volatile*)(g_visorGame + 0x836A80);
    ULONG_PTR value = 0;
    if (SafePeek((const void*)hud, &value) && value == (ULONG_PTR)(g_visorGame + 0x364E30))
    {
        g_tacticalVisorMapping = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0,
            sizeof(TacticalVisorState), "Local\\Crysis2-XR-TacticalVisor-v1");
        if (g_tacticalVisorMapping)
            g_tacticalVisor = (TacticalVisorState*)MapViewOfFile(g_tacticalVisorMapping,
                FILE_MAP_ALL_ACCESS, 0, 0, sizeof(TacticalVisorState));
        g_stockVisorHud = (VisorHudUpdate)value;
        if (g_tacticalVisor && SetCameraProbeSlot(hud, (PVOID)value, (PVOID)UpdateTacticalVisorHud))
            g_visorHudSlot = hud;
    }

    unsigned char* patch = g_visorGame + 0x33A9EF;
    if (!SafePeek((const void*)targets, &value) || value != (ULONG_PTR)(g_visorGame + 0x33D290) ||
        memcmp(patch, kStockMarkerTextureCall, sizeof(kStockMarkerTextureCall))) return;
    unsigned char* thunk = AllocCaveNear(patch);
    if (!thunk) return;
    const unsigned char jump[] = {0xFF,0x25,0,0,0,0};
    memcpy(thunk, jump, sizeof(jump));
    const ULONG_PTR handler = (ULONG_PTR)SelectTacticalVisorTexture;
    memcpy(thunk + sizeof(jump), &handler, sizeof(handler));
    FlushInstructionCache(GetCurrentProcess(), thunk, sizeof(jump) + sizeof(handler));
    const LONG relative = (LONG)(thunk - (patch + 8));
    unsigned char replacement[] = {0x48,0x8B,0xCD,0xE8,0,0,0,0,0x90,0x90};
    memcpy(replacement + 4, &relative, sizeof(relative));
    g_stockVisorTargets = (VisorHudUpdate)value;
    if (SetCameraProbeSlot(targets, (PVOID)value, (PVOID)UpdateTacticalVisorTargets))
    {
        g_visorTargetsSlot = targets;
        if (WriteBytes(patch, replacement, sizeof(replacement)))
        {
            g_visorTextureThunk = thunk;
            StartVisorNavigation();
            StartVisorMarks();
            return;
        }
        SetCameraProbeSlot(targets, (PVOID)UpdateTacticalVisorTargets, (PVOID)g_stockVisorTargets);
        g_visorTargetsSlot = NULL;
    }
    VirtualFree(thunk, 0, MEM_RELEASE);
}

static void StopTacticalVisor()
{
    if (g_visorMarksThunk &&
        WriteBytes(g_visorGame + 0x33AA65, kVisorMarkerDrawCall, sizeof(kVisorMarkerDrawCall)))
        VirtualFree(g_visorMarksThunk, 0, MEM_RELEASE);
    if (g_visorMarks) UnmapViewOfFile(g_visorMarks);
    if (g_visorMarksMapping) CloseHandle(g_visorMarksMapping);
    if (g_visorNavigationThunk &&
        WriteBytes(g_visorGame + 0x33A81E, kStockNavigationTail, sizeof(kStockNavigationTail)))
        VirtualFree(g_visorNavigationThunk, 0, MEM_RELEASE);
    if (g_visorTextureThunk &&
        WriteBytes(g_visorGame + 0x33A9EF, kStockMarkerTextureCall, sizeof(kStockMarkerTextureCall)))
        VirtualFree(g_visorTextureThunk, 0, MEM_RELEASE);
    if (g_visorTargetsSlot)
        SetCameraProbeSlot(g_visorTargetsSlot, (PVOID)UpdateTacticalVisorTargets, (PVOID)g_stockVisorTargets);
    if (g_visorHudSlot)
        SetCameraProbeSlot(g_visorHudSlot, (PVOID)UpdateTacticalVisorHud, (PVOID)g_stockVisorHud);
    for (int i = 0; i < VisorIconCount; ++i)
        if (g_visorMarkerTexture[i])
            ((int (*)(void*))(*(void***)g_visorMarkerTexture[i])[1])(g_visorMarkerTexture[i]);
    if (g_tacticalVisor) UnmapViewOfFile(g_tacticalVisor);
    if (g_tacticalVisorMapping) CloseHandle(g_tacticalVisorMapping);
}
