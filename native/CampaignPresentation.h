// The campaign launcher switches between flat media and stereo engine scenes.
static volatile LONG g_campaignStereo;
static bool g_dualCameraActive;
static volatile LONG g_campaignScriptedCamera;
static volatile LONG g_campaignScriptedInputLock;
static HANDLE g_campaignMovieMap;
static const volatile LONG64* g_campaignMovieState;
static volatile LONG64 g_nativeCampaignFilm;
static void* CampaignRenderVariable(const char* name);
static bool CampaignHasPlayer();
static bool CampaignStealthGrabActive();
static bool CampaignVideoPlaying();
static void SetCampaignStereoMode(LONG wantStereo);

static bool CampaignPresentationEnabled()
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-campaign-launch") != NULL;
    return enabled;
}

static bool CampaignPresentationIsFlat()
{
    // The loading movie can present while the engine's gameplay camera is idle.
    return CampaignPresentationEnabled() &&
        (!InterlockedCompareExchange(&g_campaignStereo, 0, 0) ||
         (g_dualCameraActive && CampaignVideoPlaying()));
}

static bool CampaignScriptedCamera()
{
    return InterlockedCompareExchange(&g_campaignScriptedCamera, 0, 0) != 0;
}

static void StartCampaignPresentation()
{
    if (!CampaignPresentationEnabled()) return;
    g_campaignMovieMap = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(LONG64),
        "Local\\Crysis2-XR-CampaignState-v3");
    if (g_campaignMovieMap)
        g_campaignMovieState = (const volatile LONG64*)MapViewOfFile(g_campaignMovieMap, FILE_MAP_READ, 0, 0, sizeof(LONG64));
}

static void StopCampaignPresentation()
{
    if (g_campaignMovieState) UnmapViewOfFile((const void*)g_campaignMovieState);
    if (g_campaignMovieMap) CloseHandle(g_campaignMovieMap);
}

static void ObserveCampaignFrontendFilm(const void* frontend)
{
    if (!CampaignPresentationEnabled()) return;
    // The validated frontend update tests this pointer before advancing its fullscreen movie.
    const unsigned char* game = (const unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    static const unsigned char movieField[] = {0x48,0x83,0xBE,0x10,0x08,0x00,0x00,0x00};
    if (!game || memcmp(game + 0x3F5D69, movieField, sizeof(movieField))) return;
    ULONG_PTR player;
    if (!SafePeek((const unsigned char*)frontend + 0x810, &player)) return;

    const LONG64 sample = ((LONG64)GetTickCount64() << 1) | (player ? 1 : 0);
    const LONG64 previous = InterlockedExchange64(&g_nativeCampaignFilm, sample);
    if ((sample ^ previous) & 1)
    {
        char line[115];
        const int count = sprintf(line, "Fullscreen player tick=%I64u active=%d.\n", GetTickCount64(), player != 0);
        AppendTextFile("campaign_presentation.txt", line, count);
    }
    // Fullscreen playback also advances while the gameplay camera is idle.
    if (player || CampaignVideoPlaying()) SetCampaignStereoMode(0);
}

static bool IsPlayingCampaignFilm(LONG64 sample, ULONGLONG now)
{
    const ULONGLONG tick = (ULONGLONG)(sample >> 1);
    return (sample & 1) && tick <= now && now - tick <= 500;
}

static unsigned int CampaignBridgeState()
{
    const ULONGLONG now = GetTickCount64();
    const LONG64 sample = g_campaignMovieState ? *g_campaignMovieState : 0;
    const ULONGLONG tick = (ULONGLONG)((sample & ~(31LL<<58)) >> 4);
    return tick && tick <= now && now - tick <= 500 ? (unsigned int)(sample & 15) : 0;
}

static bool CampaignUsesSequenceCamera()
{
    // Gould's suit call uses the HUD's cutscene state with an ordinary player view.
    return CampaignScriptedCamera() && !(CampaignBridgeState() & 8);
}

static bool CampaignTrackedSequencesEnabled()
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-tracked-sequences") != NULL;
    return enabled;
}

static bool CampaignKeepsTrackedSequencePose()
{
    return CampaignTrackedSequencesEnabled() && !CampaignPresentationIsFlat() &&
        !(CampaignBridgeState() & 4) && (CampaignScriptedCamera() || (CampaignBridgeState() & 8) ||
        CampaignStealthGrabActive() ||
        InterlockedCompareExchange(&g_campaignScriptedInputLock, 0, 0) != 0);
}

struct CampaignSequenceView
{
    void* actor;
    float level[12], eyeOffset[3];
    ULONGLONG tick;
    bool active;
};

static SRWLOCK g_campaignSequenceViewLock = SRWLOCK_INIT;
static CampaignSequenceView g_campaignSequenceView;

static volatile LONG64 lastTraversalCue;
static void UpdateCampaignSequencePlayerView(void* actor, const float* root, const float* view, bool active, const float* eye)
{
    if (!root) return;
    const ULONGLONG now = GetTickCount64();
    AcquireSRWLockExclusive(&g_campaignSequenceViewLock);
    CampaignSequenceView& sample = g_campaignSequenceView;
    if (sample.actor != actor || !sample.tick || now - sample.tick > 600)
    {
        sample.actor = actor;
        memcpy(sample.level, view, sizeof(sample.level));
        sample.eyeOffset[0] = sample.eyeOffset[1] = 0.0f;
        sample.eyeOffset[2] = 1.65f;
    }
    if (!active)
    {
        memcpy(sample.level, view, sizeof(sample.level));
        const float dx = view[3] - root[3], dy = view[7] - root[7], dz = view[11] - root[11];
        if (dx*dx + dy*dy <= 0.36f && dz >= 0.65f && dz <= 1.75f)
        {
            sample.eyeOffset[0] = dx;
            sample.eyeOffset[1] = dy;
            sample.eyeOffset[2] = dz;
        }
    }
    else
    {
        const int translation[] = {3, 7, 11};
        for (int axis = 0; axis < 3; ++axis)
                        sample.level[translation[axis]] = eye ? eye[axis]+sample.level[axis*4+1]*.07f : root[translation[axis]] + sample.eyeOffset[axis];
        static ULONGLONG nextReport;
        if(now>=nextReport){
            nextReport=now+500;
            char line[170]; int len=sprintf(line,"Sequence anchor bone=%d tick=%I64u xyz=%.3f,%.3f,%.3f\n",eye?1:0,now,sample.level[3],sample.level[7],sample.level[11]);
            AppendTextFile("campaign_presentation.txt",line,len);
        }
    }
    if(!active)InterlockedExchange64(&lastTraversalCue,0);
    sample.active = active;
    sample.tick = now;
    ReleaseSRWLockExclusive(&g_campaignSequenceViewLock);
}

static bool ReadCampaignTrackedSequenceView(float* view)
{
    if (!CampaignKeepsTrackedSequencePose() && !((CampaignBridgeState() & 4) && CampaignScriptedCamera())) return false;
    const ULONGLONG now = GetTickCount64();
    AcquireSRWLockShared(&g_campaignSequenceViewLock);
    const CampaignSequenceView& sample = g_campaignSequenceView;
    const LONG64 cue=InterlockedCompareExchange64(&lastTraversalCue,0,0);
    const bool traversal=cue && now-(ULONGLONG)cue<15000;
    const bool fresh = !traversal && sample.active && sample.tick && now >= sample.tick && now - sample.tick <= 180;
    if (fresh) memcpy(view, sample.level, sizeof(sample.level));
    ReleaseSRWLockShared(&g_campaignSequenceViewLock);
    return fresh;
}

static bool CampaignVideoPlaying()
{
    const ULONGLONG now = GetTickCount64();
    return IsPlayingCampaignFilm(InterlockedCompareExchange64(&g_nativeCampaignFilm, 0, 0), now) ||
        (CampaignBridgeState() & 1) != 0;
}

static bool CampaignControlsLockedBySequence()
{
    // IsPlaying and Update identify this retail DLL's collection and sequence flag accessor.
    const unsigned char* module = (const unsigned char*)GetModuleHandleA("CryMovie.dll");
    const unsigned char* game = (const unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    static const unsigned char collection[] = {0x48,0x8B,0x41,0x50,0x4C,0x8B,0x41,0x58};
    static const unsigned char flagRead[] = {0x8B,0x81,0x80,0,0,0,0xC3};
    if (!module || !game || memcmp(module + 0xCDE0, collection, sizeof(collection)) ||
        memcmp(module + 0x1110, flagRead, sizeof(flagRead))) return true;
    ULONG_PTR environment, movie, begin, end;
    if (!SafePeek(game + GENV_RVA_IN_GAMEREAL, &environment) || !environment ||
        !SafePeek((const void*)(environment + PMOVIE_OFF), &movie) || !movie ||
        !SafePeek((const void*)(movie + 0x50), &begin) || !SafePeek((const void*)(movie + 0x58), &end) ||
        end < begin || end - begin > 256 * 32 || (end - begin) % 32) return true;

    ULONG_PTR activeFlags = 0;
    for (ULONG_PTR entry = begin; entry < end; entry += 32)
    {
        ULONG_PTR sequence, table, getter, flags;
        if (!SafePeek((const void*)entry, &sequence) || !sequence ||
            !SafePeek((const void*)sequence, &table) || !table ||
            !SafePeek((const void*)(table + 0x80), &getter) ||
            getter != (ULONG_PTR)module + 0x1110 ||
            !SafePeek((const void*)(sequence + 0x80), &flags)) return true;
        activeFlags |= flags;
    }

    const bool tracked = CampaignTrackedSequencesEnabled();
    if (tracked)
    {
        static ULONG_PTR previousFlags;
        if (previousFlags != activeFlags)
        {
            previousFlags = activeFlags;
            char line[155];
            const int count = sprintf(line, "Campaign sequence flags tick=%I64u flags=0x%08lX playing=%lu\n",
                GetTickCount64(), (unsigned long)activeFlags, (unsigned long)((end - begin) / 32));
            AppendTextFile("campaign_presentation.txt", line, count);
        }
    }
    // CryMovie marks cutscenes with 0x08 and can also suppress player input with 0x20.
    return (activeFlags & (tracked ? 0x28u : 0x08u)) != 0;
}

static void* FindCampaignActionFilter(const char* name)
{
    const unsigned char* game = (const unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    const unsigned char* action = (const unsigned char*)GetModuleHandleA("CryAction.dll");
    // Retail EnableActionFilter script binding: framework, action manager, then LookupFilter(name).
    static const unsigned char lookup[] = {0x48,0x8B,0x01,0xFF,0x50,0x70,0x48,0x8B,0xC8};
    if (!game || !action || memcmp(game + 0x6BC10, lookup, sizeof(lookup))) return NULL;
    ULONG_PTR object;
    if (!SafePeek(game + 0xA18BB0, &object) || !object) return NULL;
    const ULONG_PTR* table = *(const ULONG_PTR**)object;
    typedef void* (*GetObject)(void*);
    void* framework = ((GetObject)table[0x70 / 8])((void*)object);
    if (!framework) return NULL;
    table = *(const ULONG_PTR**)framework;
    void* manager = ((GetObject)table[0xE0 / 8])(framework);
    if (!manager) return NULL;
    table = *(const ULONG_PTR**)manager;
    if (table[0x98 / 8] < (ULONG_PTR)action || table[0x98 / 8] - (ULONG_PTR)action > 0x4E0000) return NULL;
    return ((void* (*)(void*, const char*))table[0x98 / 8])(manager, name);
}

static bool CampaignActionFilterEnabled(const char* name)
{
    const void* filter = FindCampaignActionFilter(name);
    if (!filter) return false;
    const unsigned char* action = (const unsigned char*)GetModuleHandleA("CryAction.dll");
    const ULONG_PTR* table = *(const ULONG_PTR**)filter;
    // IActionFilter::Enabled reads its own validated flag without changing the filter.
    static const unsigned char readEnabled[] = {0x8A,0x41,0x08,0xC3};
    if (!action || table[7] != (ULONG_PTR)(action + 0x15D60) ||
        memcmp(action + 0x15D60, readEnabled, sizeof(readEnabled))) return false;
    return ((bool (*)(const void*))table[7])(filter);
}

static void UpdateCampaignScriptedInputLock(bool player, bool film)
{
    if (!CampaignTrackedSequencesEnabled()) return;
    // Flow Graph scenes such as the quarantine gate can take movement through
    // the action-map filter while leaving the movie sequence's cutscene flag clear.
    const bool locked = player && !film &&
        (CampaignActionFilterEnabled("cutscene") || CampaignActionFilterEnabled("no_move"));
    const LONG previous = InterlockedExchange(&g_campaignScriptedInputLock, locked ? 1 : 0);
    if (previous != (locked ? 1 : 0))
    {
        char line[130];
        const int count = sprintf(line, "Campaign scripted input lock tick=%I64u active=%d\n", GetTickCount64(), locked);
        AppendTextFile("campaign_presentation.txt", line, count);
    }
}

// Use the campaign heartbeat's high flag. A stale or lost observer restores
// the previous HUD setting. Never retain engine CVar pointers across levels.
static void DowntownWarmup(bool requested){
    static bool owned=false;
    static float previous=0;
    if(requested==owned)return;
    void* var=CampaignRenderVariable("r_ShadersWarmup");
    if(!var)return;
    void** ops=*(void***)var;
    auto read=(float(*)(void*))ops[3];
    auto write=(void(*)(void*,float))ops[6];
    if(requested)previous=read(var);
    if(previous!=0 && (requested || read(var)==0))write(var,requested?0.f:previous);
    owned=requested;
    char line[160];
    int size=sprintf(line,"Downtown warmup tick=%llu deferred=%d original=%.1f active=%.1f\n",GetTickCount64(),requested,previous,read(var));
    AppendTextFile("campaign_presentation.txt",line,size);
}
static void StartSurface(bool); static bool visorEnabled; static void UpdateVisorHud(){
    static bool owned=false;
    static float previous=0;
    LONG64 sample=g_campaignMovieState?*g_campaignMovieState:0;
    ULONGLONG tick=(sample & ~(31LL<<58))>>4,now=GetTickCount64();
    DowntownWarmup((sample&(1LL<<59)) && tick<=now && now-tick<10000);
    bool on=(sample&(1LL<<62)) && tick<=now && now-tick<500 && !CampaignPresentationIsFlat();
    StartSurface(on); if(on==owned)return;
    void* var=CampaignRenderVariable("r_PostProcessHUD3D");
    if(!var)return;
    void** ops=*(void***)var;
    auto read=(float(*)(void*))ops[3];
    auto write=(void(*)(void*,float))ops[6];
    if(on)previous=read(var);
    if(on || read(var)==1.f)write(var,on?1.f:previous);
    owned=on;visorEnabled=on;
    char line[140];
    int size=sprintf(line,"Visor HUD tick=%llu requested=%d active=%.1f\n",now,on,read(var));
    AppendTextFile("campaign_presentation.txt",line,size);
}

static void UpdateCampaignPresentation()
{
    if (!CampaignPresentationEnabled()) return;
    UpdateVisorHud();
    const bool player = CampaignHasPlayer();
    const bool film = CampaignVideoPlaying();
    UpdateCampaignScriptedInputLock(player, film);
    const bool cutscene = player && ((CampaignBridgeState() & 2) != 0 || CampaignControlsLockedBySequence());
    InterlockedExchange(&g_campaignScriptedCamera, cutscene ? 1 : 0);
    const LONG wantStereo = player && !film ? 1 : 0;
    static const bool trace = strstr(GetCommandLineA(), "-vr-interface-trace") != NULL;
    if (trace)
    {
        static int previous = -1;
        const int state = (player ? 1 : 0) | (film ? 2 : 0) | (cutscene ? 4 : 0);
        if (previous != state)
        {
            previous = state;
            char line[148];
            const int count = sprintf(line, "Campaign presentation tick=%I64u actor=%d video=%d cutscene=%d.\n",
                GetTickCount64(), player, film, cutscene);
            AppendTextFile("campaign_presentation.txt", line, count);
        }
    }
    SetCampaignStereoMode(wantStereo);
}

static void SetCampaignStereoMode(LONG wantStereo)
{
    if (wantStereo == InterlockedCompareExchange(&g_campaignStereo, 0, 0)) return;
    void* variable = CampaignRenderVariable("r_StereoMode");
    if (!variable) return;
    const ULONG_PTR* table = *(const ULONG_PTR**)variable;
    ((void (*)(void*, float))table[0x30 / 8])(variable, (float)(g_dualCameraActive ? 0 : wantStereo));
    if (((float (*)(void*))table[0x18 / 8])(variable) != (float)(g_dualCameraActive ? 0 : wantStereo)) return;
    InterlockedExchange(&g_campaignStereo, wantStereo);
    const char* line = wantStereo ? (g_dualCameraActive ? "Campaign presentation: independent eye cameras.\n" : "Campaign presentation: stereo engine scene.\n") :
        "Campaign presentation: flat menu or video.\n";
    AppendTextFile("campaign_presentation.txt", line, (DWORD)strlen(line));
}


