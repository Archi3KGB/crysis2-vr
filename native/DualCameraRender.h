// Independent eye draws for the version-checked retail 1.9 DX11 engine.
typedef void (*SystemRenderFn)(void*);
typedef void (*SystemRenderEndFn)(void*, bool);
typedef void (STDMETHODCALLTYPE* CopyEyeRegion)(void*, void*, UINT, UINT, UINT, UINT, void*, UINT, const void*);

static SystemRenderFn g_dualRender;
static SystemRenderFn g_dualBegin;
static SystemRenderEndFn g_dualEnd;
static PVOID volatile* g_dualRenderSlot;
static PVOID volatile* g_dualEndSlot;
static bool g_dualFinishedPair;
static bool g_dualRightFirst;
static bool g_dualSameCamera;
static bool g_dualEyeVisibility;
static float g_dualFirstCamera[kCampaignFrustumFloats];
static unsigned int g_dualSameCameraDraws;
static unsigned int g_dualSuppressedEnds;
static DWORD g_dualThread;
static int g_dualPass;
static bool g_dualSawFirst;
static bool g_dualFirstCopied;
static ULONGLONG g_dualTick;
static LONG64 g_dualKey;
static StereoForearm g_dualForearm;
static unsigned int g_dualPairs;
static unsigned int g_dualNoPresent;
static unsigned int g_dualCulledEyes[2];

#include "RenderVisibilityTrace.h"
#include "VisorSurface.inl"
#include "RenderLabCVars.h"

static bool g_benchmarkFrames;
static unsigned int g_benchmarkCount;
static struct BenchmarkFrame
{
    LONGLONG qpc;
    int mode;
    unsigned int pairs;
} g_benchmark[32768];

static void BenchmarkPresent(int mode)
{
    if (!g_benchmarkFrames || g_benchmarkCount >= _countof(g_benchmark)) return;
    LARGE_INTEGER now;
    QueryPerformanceCounter(&now);
    BenchmarkFrame& entry = g_benchmark[g_benchmarkCount++];
    entry.qpc = now.QuadPart;
    entry.mode = mode;
    entry.pairs = g_dualPairs;
}

static void FinishRenderBenchmark()
{
    if (!g_benchmarkCount) return;
    FILE* file = fopen("render-benchmark.csv", "w");
    if (!file) return;
    LARGE_INTEGER frequency;
    QueryPerformanceFrequency(&frequency);
    fprintf(file, "qpc,frequency,mode,dualPairs\n");
    for (unsigned int i = 0; i < g_benchmarkCount; ++i)
        fprintf(file, "%I64d,%I64d,%d,%u\n", g_benchmark[i].qpc, frequency.QuadPart,
            g_benchmark[i].mode, g_benchmark[i].pairs);
    fclose(file);
}

// Pack two completed backbuffers for the existing OpenXR bridge.
static bool CopyDualEye(void* chain, int pass)
{
    void* source = NULL;
    if (FAILED(((ChainGetBuffer)(*(void***)chain)[9])(chain, 0, kStereoTexture, &source)) || !source)
        return false;

    StereoTextureDesc desc;
    ((TextureGetDesc)(*(void***)source)[10])(source, &desc);
    if (!g_stereoFrameAttempted)
    {
        g_stereoFrameAttempted = true;
        StereoTextureDesc packed = desc;
        packed.width *= 2;
        if (!OpenStereoFrame(chain, packed)) CloseStereoFrame();
    }

    bool copied = false;
    StereoFrameInfo* frame = g_stereoFrameInfo;
    if (frame && desc.width * 2 == frame->width && desc.height == frame->height &&
        desc.format == frame->format && desc.samples == 1)
    {
        void** keyedMethods = *(void***)g_stereoFrameMutex;
        if (((AcquireStereoKey)keyedMethods[8])(g_stereoFrameMutex, 0, 0) == S_OK)
        {
            void** methods = *(void***)g_stereoFrameContext;
            CopyEyeRegion copy = (CopyEyeRegion)methods[46];
            // OpenXR's existing bridge reads the packed right eye first, then the left eye.
            const bool leftEye = pass != 0 && ((pass == 1) != g_dualRightFirst);
            const UINT x = leftEye ? desc.width : 0;
            void* presented=pass && visorCtx ? VisorCopy(source,leftEye,desc.width,desc.height,desc.format) : source;
            copy(g_stereoFrameContext, g_stereoFrameTexture, 0, x, 0, 0, presented, 0, NULL);
            if (pass == 0)
                copy(g_stereoFrameContext, g_stereoFrameTexture, 0, desc.width, 0, 0, source, 0, NULL);
            const bool publish = pass != 1;
            if (publish)
            {
                ((FlushStereoContext)methods[111])(g_stereoFrameContext);
                frame->eyeKey = pass == 0 ? kDuplicatedFlatBackbuffer : g_dualKey;
                frame->observedEyeTick = pass == 0 ? GetTickCount64() : g_dualTick;
                const StereoForearm none = {};
                frame->forearm = pass == 0 ? none : g_dualForearm;
                ++frame->serial;
                if (pass == 2 && g_eyeDepthCanLabel) g_eyeDepthSerial = frame->serial;
            }
            ((ReleaseStereoKey)keyedMethods[9])(g_stereoFrameMutex, publish ? 1 : 0);
            copied = true;
        }
    }
    ReleaseStereoObject(source);
    return copied;
}

static bool ObserveDualCameraPresent(void* chain)
{
    if (g_dualPass == 1 && g_dualThread == GetCurrentThreadId())
    {
        EndSceneGpu(0);
        g_dualSawFirst = true;
        g_dualFirstCopied = CopyDualEye(chain, 1);
        SampleSceneEyeDepth(0, g_dualSameCamera);
        return true;
    }
    if (g_dualPass == 2 && g_dualThread == GetCurrentThreadId())
    {
        EndSceneGpu(1);
        SampleSceneEyeDepth(1, g_dualSameCamera);
        const bool copied = g_dualFirstCopied && CopyDualEye(chain, 2);
        PublishVisibilityPair(copied);
        g_dualPass = 0;
        ++g_dualPairs;
        BenchmarkPresent(2);
    }
    else
    {
        if (CampaignPresentationIsFlat()) CopyDualEye(chain, 0);
        BenchmarkPresent(0);
    }
    return false;
}

static void DrawDualCameraEye(void* system, float* camera, const float* base, const float* eye,
    int index, float zoom, bool scope, bool scripted, bool vehicle)
{
    if (g_dualSameCamera && g_dualPass == 2)
    {
        // Replay the exact camera from pass one while keeping both engine draws independent.
        memcpy(camera, g_dualFirstCamera, (g_dualEyeVisibility ? kCampaignFrustumFloats : 30) * sizeof(float));
        if (++g_dualSameCameraDraws == 1)
        {
            const char message[] = "Same-camera diagnostic: second draw received the first draw's camera.\n";
            AppendTextFile("dual-camera.txt", message, sizeof(message) - 1);
        }
        BeginSceneGpu(1);
        CaptureVisibilityCamera(camera);
        g_dualRender(system);
        return;
    }
    memcpy(camera, base, 12 * sizeof(float));
    if (!scope)
    {
        ApplyRendererEye(camera, eye);
        if (!scripted && !vehicle) ApplyCampaignHeadClearance(camera, index == 0 ? 1 : 0);
    }
    if (!scripted && !vehicle) SetCampaignNearPlane(camera, scope);
    SetRendererEyeLens(camera, eye[12], eye[13], eye[14], eye[15], zoom, scope);
    if (g_dualEyeVisibility)
    {
        // This Render call will prepare its own scene. Give it the same camera
        // and symmetric lens that will be used to draw the backbuffer.
        const float nearPlane = camera[18];
        const float horizontal = -camera[17] / nearPlane;
        const float vertical = camera[19] / nearPlane;
        WriteCampaignVisibilityFrustum(camera, camera, horizontal, horizontal, vertical, vertical, nearPlane, 0);
        if (++g_dualCulledEyes[index] == 1)
        {
            char line[180];
            const int size = sprintf(line, "Eye %d prepared from xyz=(%.4f,%.4f,%.4f) slopes=(%.4f,%.4f) clip=(%.4f,%.2f).\n",
                index, camera[3], camera[7], camera[11], horizontal, vertical, nearPlane, camera[24]);
            AppendTextFile("dual-camera.txt", line, size);
        }
    }
    if (index == 0)
    {
        memset(&g_dualForearm, 0, sizeof(g_dualForearm));
        if (!scripted && !vehicle && !scope && fabs(zoom - 1.0f) < 0.01f)
            CaptureCampaignForearm(camera, g_dualForearm);
    }
    if (g_dualSameCamera)
        memcpy(g_dualFirstCamera, camera, (g_dualEyeVisibility ? kCampaignFrustumFloats : 30) * sizeof(float));
    BeginSceneGpu(g_dualPass - 1);
    CaptureVisibilityCamera(camera);
    g_dualRender(system);
}

static void RenderDualCameras(void* system)
{
    g_dualFinishedPair = false;
    g_dualPass = 0;
    if (CampaignPresentationIsFlat() || g_dualNoPresent || RendererCommandSlot(g_stereoPresentRenderer) < 0)
    {
        g_dualRender(system);
        return;
    }
    // Pass zero reads a single pose packet for the pair.
    const float* left = ReadRendererEye(0, true);
    const float* right = left ? ReadRendererEye(1, true) : NULL;
    if (!right || (g_rendererPaced && !g_renderPair.key))
    {
        g_dualRender(system);
        return;
    }

    float* camera = (float*)((unsigned char*)system + 0x4B0);
    float saved[kCampaignFrustumFloats], base[12];
    const size_t savedBytes = (g_dualEyeVisibility ? kCampaignFrustumFloats : 30) * sizeof(float);
    memcpy(saved, camera, savedBytes);
    bool scripted = CampaignUsesSequenceCamera() || CampaignKeepsTrackedSequencePose();
    bool vehicle = !scripted && CampaignVehicleCameraActive();
    bool scope = false;
    float zoom = 1.0f;
    if (!RestoreCampaignRendererBase(camera, zoom, scope, vehicle, scripted))
    {
        memcpy(camera, saved, savedBytes);
        g_dualRender(system);
        return;
    }
        float adjusted[2][16];
    if(scripted && !scope && !vehicle){
        memcpy(adjusted[0],left,16*sizeof(float));memcpy(adjusted[1],right,16*sizeof(float));
        for(int k=3;k<12;k+=4){
            float mid=(left[k]+right[k])*.5f;
            adjusted[0][k]-=mid;adjusted[1][k]-=mid;
        }
        left=adjusted[0];right=adjusted[1];
    }
    memcpy(base, camera, sizeof(base));
    if (!scope && !scripted)
    {
        LevelCampaignCamera(base, vehicle);
        if (!vehicle && g_renderPair.hasRoomTurnYaw == 1)
            ApplyRoomTurnBasis(base, g_renderPair.roomTurnYaw);
    }

    g_dualThread = GetCurrentThreadId();
    g_dualTick = g_renderPair.tick;
    g_dualKey = scope ? -g_renderPair.key : g_renderPair.key;
    g_dualPass = 1;
    g_dualSawFirst = false;
    g_dualFirstCopied = false;
    PollRenderLabCVars();
    CheckVisibilityVariables();
    BeginVisibilityPair(); StartSurface(visorEnabled);
    // In same-camera QA the left pose stays fixed when reversing the output order.
    const bool useRightCamera = g_dualRightFirst && !g_dualSameCamera;
    DrawDualCameraEye(system, camera, base, useRightCamera ? right : left, useRightCamera ? 1 : 0, zoom, scope, scripted, vehicle);
    g_dualEnd(system, false);
    memcpy(camera, saved, savedBytes);
    if (g_visibilityEnabled) g_visibilityStage = 1;
    CaptureVisibilityCamera(camera);
    g_dualBegin(system);

    if (!g_dualSawFirst)
    {
        g_dualPass = 0;
        ++g_dualNoPresent;
        PublishVisibilityPair(false);
        const char message[] = "Dual camera stopped: the first eye did not present synchronously.\n";
        AppendTextFile("dual-camera.txt", message, sizeof(message) - 1);
        g_dualRender(system);
        return;
    }

    g_dualPass = 2;
    if (g_visibilityEnabled) g_visibilityStage = 2;
    if (g_scenePairActive) g_sceneSecondStart = g_sceneDrawCount;
    DrawDualCameraEye(system, camera, base, g_dualRightFirst ? left : right, g_dualRightFirst ? 0 : 1, zoom, scope, scripted, vehicle);
    memcpy(camera, saved, savedBytes);
    if (g_dualEndSlot)
    {
        g_dualEnd(system, false);
        g_dualFinishedPair = true;
    }
    // With the regular path, the caller's RenderEnd completes the right eye.
}

static void ObserveDualRenderEnd(void* system, bool renderStats)
{
    if (g_dualFinishedPair && g_dualThread == GetCurrentThreadId())
    {
        g_dualFinishedPair = false;
        ++g_dualSuppressedEnds;
        return;
    }
    g_dualEnd(system, renderStats);
}

static void StartRenderExperiment(void* system, bool enabled, bool timing)
{
    g_benchmarkFrames = timing;
    g_renderLabEnabled = strstr(GetCommandLineA(), "-vr-render-lab") != NULL;
    if (!enabled || !g_stereoPresentSlot || !g_cameraSetterSlot) return;
    unsigned char* module = (unsigned char*)GetModuleHandleA("CrySystem.dll");
    if (!module || !system) return;
    void** table = *(void***)system;
    if (table[0x38 / 8] != module + 0x7E3D0 ||
        table[0x40 / 8] != module + 0x7C3A0 ||
        table[0x48 / 8] != module + 0x7C5B0) return;
    g_dualRender = (SystemRenderFn)table[0x38 / 8];
    g_dualBegin = (SystemRenderFn)table[0x40 / 8];
    g_dualEnd = (SystemRenderEndFn)table[0x48 / 8];
    PVOID volatile* slot = (PVOID volatile*)(table + 0x38 / 8);
    if (!SetCameraProbeSlot(slot, (PVOID)g_dualRender, (PVOID)RenderDualCameras)) return;
    g_dualRenderSlot = slot;
    g_dualCameraActive = true;
    g_dualEyeVisibility = strstr(GetCommandLineA(), "-vr-dual-eye-visibility") != NULL;
    if (CanSampleEyeDepth()) OpenEyeDepthLog();
    g_visibilityEnabled = strstr(GetCommandLineA(), "-vr-visibility-trace") != NULL;
    g_sceneDrawEnabled = g_visibilityEnabled && strstr(GetCommandLineA(), "-vr-scene-draw-trace") != NULL;
    g_sceneGpuEnabled = g_sceneDrawEnabled && strstr(GetCommandLineA(), "-vr-scene-gpu-trace") != NULL;
    if (g_visibilityEnabled && strstr(GetCommandLineA(), "-vr-visibility-coverage-off"))
        g_visibilityOverrideVariable = "e_CoverageBuffer";
    else if (g_visibilityEnabled && strstr(GetCommandLineA(), "-vr-visibility-reproj-off"))
        g_visibilityOverrideVariable = "e_CoverageBufferReproj";
    g_dualRightFirst = strstr(GetCommandLineA(), "-vr-dual-right-first") != NULL;
    g_dualSameCamera = strstr(GetCommandLineA(), "-vr-dual-same-camera") != NULL;
    g_rendererDiagnosticFixedYaw = g_dualSameCamera && strstr(GetCommandLineA(), "-vr-dual-fixed-yaw") != NULL;
    if (g_rendererDiagnosticFixedYaw)
    {
        const char note[] = "Diagnostic camera yaw can be held at the simulator heading.\n";
        AppendTextFile("dual-camera.txt", note, sizeof(note) - 1);
    }
    if (strstr(GetCommandLineA(), "-vr-dual-symmetric-end"))
    {
        PVOID volatile* endSlot = (PVOID volatile*)(table + 0x48 / 8);
        if (SetCameraProbeSlot(endSlot, (PVOID)g_dualEnd, (PVOID)ObserveDualRenderEnd))
            g_dualEndSlot = endSlot;
    }
    if (g_dualSameCamera)
    {
        const char* order = g_dualRightFirst
            ? "Draw order: RIGHT -> LEFT. Both draws start from the left camera.\n"
            : "Draw order: LEFT -> RIGHT. Both draws start from the left camera.\n";
        AppendTextFile("dual-camera.txt", order, (unsigned long)strlen(order));
    }
    const char message[] = "Dual camera experiment armed: Render/Begin/End verified.\n";
    AppendTextFile("dual-camera.txt", message, sizeof(message) - 1);
}

static void StopRenderExperiment()
{
    if (g_dualRenderSlot)
    {
        SetCameraProbeSlot(g_dualRenderSlot, (PVOID)RenderDualCameras, (PVOID)g_dualRender);
        char message[120];
        const int length = sprintf(message, "Dual camera: %u completed pairs, %u first-eye failures, %u same-camera draws.\n",
            g_dualPairs, g_dualNoPresent, g_dualSameCameraDraws);
        AppendTextFile("dual-camera.txt", message, (unsigned long)length);
        if (g_dualEyeVisibility)
        {
            const int count = sprintf(message, "Independent visibility scene preparations: left=%u right=%u.\n",
                g_dualCulledEyes[0], g_dualCulledEyes[1]);
            AppendTextFile("dual-camera.txt", message, count);
        }
    }
    if (g_dualEndSlot)
    {
        SetCameraProbeSlot(g_dualEndSlot, (PVOID)ObserveDualRenderEnd, (PVOID)g_dualEnd);
        char message[120];
        const int length = sprintf(message, "Paired completions skipped %u caller RenderEnd calls.\n", g_dualSuppressedEnds);
        AppendTextFile("dual-camera.txt", message, (unsigned long)length);
    }
    EndSurface(); FinishVisibilityTrace();
    FinishRenderBenchmark();
}

