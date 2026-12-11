#include "StereoFrameShare.h"
typedef HRESULT (STDMETHODCALLTYPE* StereoPresentFn)(void*, UINT, UINT);
static StereoPresentFn g_stereoPresentOriginal;
static PVOID volatile* g_stereoPresentSlot;
static unsigned char* g_stereoPresentModule;
static void* g_stereoPresentChain;
static void* g_stereoPresentRenderer;
static volatile LONG g_presentPairs;
static ULONGLONG g_lastPresentProbe;
static volatile LONG g_firstPresentLogged;

#include "PreparedSceneRender.h"

static bool ObserveDualCameraPresent(void* chain);
static void PollRenderLabCVars();
static void BenchmarkPresent(int mode);

static HRESULT STDMETHODCALLTYPE ObserveStereoPresent(void* swapChain, UINT interval, UINT flags)
{
    ULONG_PTR caller = (ULONG_PTR)_ReturnAddress() - (ULONG_PTR)g_stereoPresentModule;
    const ULONGLONG stamp = g_completedEyeTick;
    if (InterlockedCompareExchange(&g_firstPresentLogged, 1, 0) == 0)
    {
        char report[180];
        const int length = sprintf(report, "Present caller=%p sameChain=%d flags=0x%X thread=%lu\n",
            (void*)caller, swapChain == g_stereoPresentChain, flags, GetCurrentThreadId());
        AppendTextFile("renderer_present_probe.txt", report, (unsigned long)length);
    }
    if (swapChain == g_stereoPresentChain && !(flags & 1))
    {
        DWORD thread = GetCurrentThreadId();
        if (stamp)
        {
            InterlockedIncrement(&g_presentPairs);
            ULONGLONG now = GetTickCount64();
            if (now >= g_lastPresentProbe)
            {
                g_lastPresentProbe = now + 500;
                const int slot = RendererCommandSlot(g_stereoPresentRenderer);
                const ULONGLONG slotTick = slot < 0 ? 0 : InterlockedCompareExchange64(g_eyeSlotTick + slot, 0, 0);
                char report[220];
                int length = sprintf(report, "Present sees eye tick=%I64u, thread=%lu, eye thread=%lu, age=%I64u ms, render slot=%d slot eye tick=%I64u\n",
                    stamp, thread, g_completedEyeThread, now - stamp, slot, slotTick);
                AppendTextFile("renderer_present_probe.txt", report, (unsigned long)length);
            }
        }
        if (caller == 0x120586)
        {
            if (g_dualCameraActive)
            {
                if (ObserveDualCameraPresent(swapChain)) return S_OK;
                return g_stereoPresentOriginal(swapChain, interval, flags);
            }
            BenchmarkPresent(CampaignPresentationIsFlat() ? 0 : 1);
            if (FloorDistanceAuditMono() && g_floorAudit)
            {
                const StereoForearm none = {};
                CopyStereoFrame(swapChain, GetTickCount64(), 0, none);
                SampleMonoFloorDepth();
            }
        }
        if (g_sharedSceneActive && caller == 0x120586)
        {
            const int slot = RendererCommandSlot(g_stereoPresentRenderer);
            const LONG64 eyeKey = slot < 0 ? 0 : InterlockedExchange64(g_eyeSlotKey + slot, 0);
            const bool frameUsedStereo = slot >= 0 && InterlockedExchange(g_eyeSlotStereo + slot, 0) != 0;
            const bool film = CampaignVideoPlaying();
            const bool flat = CampaignPresentationIsFlat() || film;
            if (flat)
            {
                const StereoForearm none = {};
                // The shared surface duplicates the backbuffer. If that backbuffer still contains
                // two eyes at the movie handoff, use just one of the original eyes for the panel.
                const LONG64 layout = film && frameUsedStereo ? kDuplicatedSideBySideMovie : kDuplicatedFlatBackbuffer;
                PublishSharedSceneFrame(swapChain, false, layout, GetTickCount64(), none);
            }
            else if (eyeKey)
            {
                PollRenderLabCVars();
                PublishSharedSceneFrame(swapChain, true, eyeKey,
                    InterlockedCompareExchange64(g_eyeSlotTick + slot, 0, 0), g_eyeForearm[slot]);
            }
            g_completedEyeTick = 0;
            return g_stereoPresentOriginal(swapChain, interval, flags);
        }
        if (g_stereoFrameCopy && caller == 0x120586)
        {
            const int slot = RendererCommandSlot(g_stereoPresentRenderer);
            const LONG64 eyeKey = slot < 0 ? 0 : InterlockedExchange64(g_eyeSlotKey + slot, 0);
            const bool frameUsedStereo = slot >= 0 && InterlockedExchange(g_eyeSlotStereo + slot, 0) != 0;
            const bool flat = CampaignPresentationIsFlat();
            const bool film = CampaignPresentationEnabled() && CampaignVideoPlaying();
            if (film)
            {
                // Fullscreen movie playback can stop updating the scene camera while the backbuffer is still packed.
                const StereoForearm none = {};
                CopyStereoFrame(swapChain, GetTickCount64(), flat && !frameUsedStereo ? 0 : kPackedFlatFrame, none);
            }
            else if (eyeKey && !flat)
            {
                const ULONGLONG tick = InterlockedCompareExchange64(g_eyeSlotTick + slot, 0, 0);
                CopyStereoFrame(swapChain, tick, eyeKey, g_eyeForearm[slot]);
            }
            else if (!eyeKey && flat && !frameUsedStereo)
            {
                const StereoForearm none = {};
                CopyStereoFrame(swapChain, GetTickCount64(), 0, none);
            }
        }
        g_completedEyeTick = 0;
    }
    return g_stereoPresentOriginal(swapChain, interval, flags);
}

static void StartStereoPresentProbe(bool copyFrames)
{
    unsigned char* module = g_rendererProbeModule;
    if (!module || !g_rendererCameraSlot) return;
    static const unsigned char presentPath[] = {0x48,0x8B,0x8F,0x00,0x0C,0x01,0x00,0x48,0x8B,0x01,0xFF,0x50,0x40};
    if (memcmp(module + 0x120579, presentPath, sizeof(presentPath)) != 0) return;
    ULONG_PTR renderer, chain, vtable, original;
    if (!SafePeek(module + 0x3B7080, &renderer) || !renderer ||
        !SafePeek((void*)(renderer + 0x10C00), &chain) || !chain ||
        !SafePeek((void*)chain, &vtable) || !vtable ||
        !SafePeek((void*)(vtable + 0x40), &original) || !original) return;
    MEMORY_BASIC_INFORMATION memory;
    if (!VirtualQuery((void*)original, &memory, sizeof(memory)) ||
        memory.AllocationBase != GetModuleHandleA("dxgi.dll")) return;

    PVOID volatile* slot = (PVOID volatile*)(vtable + 0x40);
    g_stereoFrameCopy = copyFrames;
    g_stereoPresentModule = module;
    g_stereoPresentChain = (void*)chain;
    g_stereoPresentRenderer = (void*)renderer;
    g_stereoPresentOriginal = (StereoPresentFn)original;
    if (SetCameraProbeSlot(slot, (PVOID)original, (PVOID)ObserveStereoPresent))
    {
        g_stereoPresentSlot = slot;
        if (CanSampleEyeDepth()) OpenFloorAudit();
        if (strstr(GetCommandLineA(), "-vr-prepared-scene"))
        {
            g_sharedSceneActive = ValidateSharedSceneRenderer(module);
            if (g_sharedSceneActive) StartEyeDepth(g_stereoPresentRenderer);
            g_sharedSceneSameCamera = strstr(GetCommandLineA(), "-vr-prepared-same-camera") != NULL;
            const char* status = g_sharedSceneActive ? "Prepared scene renderer armed.\n" : "Prepared scene renderer validation failed.\n";
            AppendTextFile("prepared-scene.txt", status, (DWORD)strlen(status));
        }
        static const char active[] = "Stereo Present observation active.\n";
        AppendTextFile("renderer_present_probe.txt", active, sizeof(active) - 1);
    }
}

static void StopStereoPresentProbe()
{
    if (!g_stereoPresentSlot) return;
    StopEyeDepth();
    FinishSharedSceneTrace();
    SetCameraProbeSlot(g_stereoPresentSlot, (PVOID)ObserveStereoPresent, (PVOID)g_stereoPresentOriginal);
    g_stereoPresentSlot = NULL;
    CloseStereoFrame();
}

