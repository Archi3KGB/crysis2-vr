// Only the stock subtitle display's text and draw event are intercepted.
struct CampaignSubtitleFrame
{
    volatile LONG64 version, drawn, acknowledged;
    wchar_t text[1024];
};
C_ASSERT(sizeof(CampaignSubtitleFrame) == 2072);

typedef void (*SubtitleEvent)(void*, const int*);
typedef bool (*SubtitleSetText)(void*, const char*, const PauseFlashValue*);
static HANDLE g_subtitleMap;
static unsigned char* g_subtitleGame;
static CampaignSubtitleFrame* g_subtitleFrame;
static SubtitleEvent g_stockSubtitleEvent;
static PVOID volatile* g_subtitleEventSlot;
static unsigned char* g_subtitleTextPatch;
static unsigned char* g_subtitleTextThunk;
static const unsigned char kSubtitleTextCall[] = {
    0x4C,0x8D,0x44,0x24,0x20, 0x48,0x8D,0x15,0x21,0xDE,0x4D,0x00, 0xFF,0x50,0x40
};

static bool PublishSubtitleText(void* field, const char* name, const PauseFlashValue* text)
{
    const bool result = ((SubtitleSetText)(*(void***)field)[0x40 / 8])(field, name, text);
    if (g_subtitleFrame && text && text->type == 8 && text->wide)
    {
        InterlockedIncrement64(&g_subtitleFrame->version);
        const size_t length = wcsnlen(text->wide, _countof(g_subtitleFrame->text) - 1);
        memcpy(g_subtitleFrame->text, text->wide, length * sizeof(wchar_t));
        g_subtitleFrame->text[length] = 0;
        InterlockedIncrement64(&g_subtitleFrame->version);
    }
    return result;
}

static void RouteSubtitleEvent(void* display, const int* event)
{
    if (g_subtitleFrame && event && *event == 9 &&
        *((const unsigned char*)display + 0x78) &&
        g_subtitleFrame->text[0])
    {
        const LONG64 now = GetTickCount64();
        // The component may request a draw even when the player's subtitle option is off.
        ULONG_PTR game = 0, options = 0, ui = 0, blocked = 0;
        if (SafePeek(g_subtitleGame + 0xA18BB0, &game) && game &&
            SafePeek((const void*)(game + 0x1B8), &options) && options &&
            SafePeek((const void*)(game + 0xC8), &ui) && ui &&
            SafePeek((const void*)(ui + 0xA20), &blocked) && !blocked)
        {
            const bool enabled = *(const int*)(options + 0xB88) ||
                *((const unsigned char*)display + 0x79);
            if (enabled)
            {
                InterlockedExchange64(&g_subtitleFrame->drawn, now);
                const LONG64 ack = ReadInterfaceSignal(&g_subtitleFrame->acknowledged);
                if (InterfaceSignalFresh(ack, now, 250)) return;
            }
        }
    }
    g_stockSubtitleEvent(display, event);
}

static void StopCampaignSubtitles()
{
    if (g_subtitleEventSlot)
        SetCameraProbeSlot(g_subtitleEventSlot, (PVOID)RouteSubtitleEvent, (PVOID)g_stockSubtitleEvent);
    if (g_subtitleTextPatch && WriteBytes(g_subtitleTextPatch, kSubtitleTextCall, sizeof(kSubtitleTextCall)))
        VirtualFree(g_subtitleTextThunk, 0, MEM_RELEASE);
    if (g_subtitleFrame) UnmapViewOfFile(g_subtitleFrame);
    if (g_subtitleMap) CloseHandle(g_subtitleMap);
}

static void StartCampaignSubtitles()
{
    const char* command = GetCommandLineA();
    if (!strstr(command, "-vr-dual-camera") && !strstr(command, "-vr-prepared-scene")) return;
    unsigned char* game = (unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    if (!game) return;
    g_subtitleGame = game;
    unsigned char* site = game + 0x35DE03;
    PVOID volatile* slot = (PVOID volatile*)(game + 0x83BB60);
    ULONG_PTR entry = 0;
    if (!SafePeek((const void*)slot, &entry) || entry != (ULONG_PTR)(game + 0x35DE70) ||
        memcmp(site, kSubtitleTextCall, sizeof(kSubtitleTextCall))) return;

    g_subtitleMap = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0,
        sizeof(CampaignSubtitleFrame), "Local\\Crysis2-XR-Subtitles-v1");
    if (!g_subtitleMap) return;
    g_subtitleFrame = (CampaignSubtitleFrame*)MapViewOfFile(g_subtitleMap, FILE_MAP_ALL_ACCESS, 0, 0,
        sizeof(CampaignSubtitleFrame));
    if (!g_subtitleFrame) { CloseHandle(g_subtitleMap); g_subtitleMap = NULL; return; }
    memset(g_subtitleFrame, 0, sizeof(CampaignSubtitleFrame));
    unsigned char* thunk = AllocCaveNear(site);
    if (!thunk) return;
    // The replaced call passed the host field, variable name, and the final wide string.
    const unsigned char prologue[] = {0x4C,0x8D,0x44,0x24,0x28, 0x48,0xBA};
    memcpy(thunk, prologue, sizeof(prologue));
    const ULONG_PTR name = (ULONG_PTR)(game + 0x83BC30);
    memcpy(thunk + sizeof(prologue), &name, sizeof(name));
    const unsigned char transfer[] = {0x48,0xB8};
    const size_t tail = sizeof(prologue) + sizeof(name);
    memcpy(thunk + tail, transfer, sizeof(transfer));
    const ULONG_PTR handler = (ULONG_PTR)PublishSubtitleText;
    memcpy(thunk + tail + sizeof(transfer), &handler, sizeof(handler));
    const size_t end = tail + sizeof(transfer) + sizeof(handler);
    thunk[end] = 0xFF; thunk[end + 1] = 0xE0;
    FlushInstructionCache(GetCurrentProcess(), thunk, end + 2);
    unsigned char replacement[sizeof(kSubtitleTextCall)];
    memset(replacement, 0x90, sizeof(replacement));
    replacement[0] = 0xE8;
    const LONG distance = (LONG)(thunk - (site + 5));
    memcpy(replacement + 1, &distance, sizeof(distance));
    if (!WriteBytes(site, replacement, sizeof(replacement)))
    {
        VirtualFree(thunk, 0, MEM_RELEASE);
        return;
    }
    g_subtitleTextPatch = site;
    g_subtitleTextThunk = thunk;
    g_stockSubtitleEvent = (SubtitleEvent)entry;
    if (SetCameraProbeSlot(slot, (PVOID)entry, (PVOID)RouteSubtitleEvent))
    {
        g_subtitleEventSlot = slot;
        const char line[] = "Stereo subtitle bridge ready.\n";
        AppendTextFile("vr_subtitles.txt", line, sizeof(line) - 1);
    }
}
