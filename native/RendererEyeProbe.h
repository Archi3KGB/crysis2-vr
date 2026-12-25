extern "C" void AAProject(float*,int); extern "C" void AAStop();
#include <math.h>
extern "C" void* _ReturnAddress(void);
#pragma intrinsic(_ReturnAddress)

typedef void (*RendererCameraFn)(void*, const float*);
static bool RestoreCampaignRendererBase(float* camera, float& zoomScale, bool& scope, bool& vehicle, bool& scripted);
static bool CampaignVehicleCameraActive();
static void ApplyCampaignHeadClearance(float* camera, int eye);
static RendererCameraFn g_rendererCameraOriginal;
static PVOID volatile* g_rendererCameraSlot;
static unsigned char* g_rendererProbeModule;
static volatile LONG g_rendererEyeSeen[2];
static bool g_applyQuestFrustum;
static bool g_sharedSceneActive;
static bool g_sharedSceneSameCamera;
static unsigned int g_sharedSceneEyes[2];
static float g_sharedSceneFirstCamera[30];
static bool g_rendererCampaignTest;
static bool g_symmetricEyes;

struct RendererEyePacket
{
    ULONGLONG tick;
    LONG64 key;
    float eyes[2][16];
    float roomTurnYaw;
    DWORD hasRoomTurnYaw;
};

C_ASSERT(sizeof(RendererEyePacket) == 152);

static bool g_rendererUseLiveEyes;
static bool g_rendererPaced;
static HANDLE g_rendererFrameRequest;
static LONG64 g_lastRenderRequest;
static unsigned int g_renderRequests, g_renderWaits, g_renderTimeouts;
static HANDLE g_rendererEyeMutex;
static HANDLE g_rendererEyeMap;
static const void* g_rendererEyeData;
static ULONGLONG g_nextRendererEyeOpen;
static RendererEyePacket g_renderPair;
#include "StereoPoseGate.h"
static StereoPoseGate g_poseGate;
static float g_eyePairZoomScale = 1.0f;
static bool g_eyePairScope;
static ULONGLONG g_completedEyeTick;
static DWORD g_completedEyeThread;
static ULONGLONG g_nextRendererEyeLog[2];

static volatile LONG64 g_eyeSlotTick[2];
static volatile LONG64 g_eyeSlotKey[2];
static volatile LONG g_eyeSlotStereo[2];

// These poses use the same left-eye camera as the shared stereo frame.
static const int kMenuHandPoints = 21;
struct StereoForearm
{
    float wrist[3], elbow[3], dorsal[3], radius;
    float menuHand[kMenuHandPoints][3], menuHandScale;
    float mapPose[4]; // horizontal camera position and facing in level space
};
C_ASSERT(sizeof(StereoForearm) == 312);
static StereoForearm g_eyeForearm[2];
struct MenuEyeDepth
{
    float horizontal, vertical, farClip;
};

static void CaptureCampaignForearm(const float* camera, StereoForearm& sample, bool menuOnly = false);
static int RendererCommandSlot(void* renderer)
{
    ULONG_PTR renderThread;
    if (!SafePeek((unsigned char*)renderer + 0xBE0, &renderThread) || !renderThread) return -1;
    const unsigned char* state = (const unsigned char*)renderThread;
    const DWORD submissionThread = *(const DWORD*)(state + 0x34);
    const DWORD renderingThread = *(const DWORD*)(state + 0x3C);
    const DWORD current = GetCurrentThreadId();
    if (current != submissionThread && current != renderingThread) return -1;
    const int slot = *(const int*)(state + (current == submissionThread ? 0x28 : 0x2C));
    return slot >= 0 && slot <= 1 ? slot : -1;
}
static void ReadRendererEyePacket()
{
    if (!g_rendererEyeData || !g_rendererEyeMutex) return;
    DWORD held = WaitForSingleObject(g_rendererEyeMutex, 0);
    if (held == WAIT_OBJECT_0)
        memcpy(&g_renderPair, g_rendererEyeData, sizeof(g_renderPair));
    if (held == WAIT_OBJECT_0 || held == WAIT_ABANDONED)
        ReleaseMutex(g_rendererEyeMutex);
}

static void AcceptRendererFrameRequest()
{
    if (!g_rendererEyeData) return;
    if (!g_rendererFrameRequest)
        g_rendererFrameRequest = OpenEventA(SYNCHRONIZE, FALSE, "Local\\Crysis2VR-RenderRequest-v1");
    if (!g_rendererFrameRequest) return;
    if (g_renderPair.key <= g_lastRenderRequest)
    {
        ++g_renderWaits;
        // Keep the desktop renderer responsive if tracking pauses or the bridge exits.
        const ULONGLONG deadline = GetTickCount64() + 8;
        while (g_renderPair.key <= g_lastRenderRequest)
        {
            const ULONGLONG now = GetTickCount64();
            if (now >= deadline || WaitForSingleObject(g_rendererFrameRequest, (DWORD)(deadline - now)) != WAIT_OBJECT_0)
                break;
            ReadRendererEyePacket();
        }
        // The producer commits under the mutex, then signals the auto-reset
        // event. Close the deadline race without increasing the 8 ms budget.
        if (g_renderPair.key <= g_lastRenderRequest) ReadRendererEyePacket();
    }

    if (g_renderPair.key <= g_lastRenderRequest)
    {
        // The desktop may still use the last camera, but Present must not publish it as a new XR pair.
        g_renderPair.key = 0;
        ++g_renderTimeouts;
        return;
    }
    g_lastRenderRequest = g_renderPair.key;
    ++g_renderRequests;
}

// Move the existing paced wait ahead of the hand read. Reuse this exact
// packet at pass zero, even when a newer request arrives mid-update.
static RendererEyePacket stagedEyes;
static ULONGLONG stagedAt;
static void StageHandEyes(){
    if(!g_rendererPaced || !g_rendererUseLiveEyes || !g_rendererEyeData ||
        !g_rendererEyeMutex || !g_sharedSceneActive || CampaignPresentationIsFlat()){
        stagedAt=0;return;
    }
    if(stagedAt && GetTickCount64()-stagedAt<8)return;
    RendererEyePacket previous=g_renderPair;
    g_renderPair.tick=0;
    ReadRendererEyePacket();
    AcceptRendererFrameRequest();
    stagedEyes=g_renderPair;
    stagedAt=GetTickCount64();
    g_renderPair=previous;
}
static const float* ReadRendererEye(int pass, bool firstIsLeft = false)
{
    const ULONGLONG now = GetTickCount64();
    if(pass==0 && firstIsLeft && stagedAt && now-stagedAt<40){
        g_renderPair=stagedEyes;
        stagedAt=0;
    }else if(pass==0){
        stagedAt=0;
        g_renderPair.tick = 0;
        if (!g_rendererEyeData && now >= g_nextRendererEyeOpen)
        {
            g_nextRendererEyeOpen = now + 250;
            g_rendererEyeMap = OpenFileMappingA(FILE_MAP_READ, FALSE, "Local\\Crysis2-CombinedQA-Eyes-v3");
            if (g_rendererEyeMap)
            {
                g_rendererEyeData = MapViewOfFile(g_rendererEyeMap, FILE_MAP_READ, 0, 0, sizeof(RendererEyePacket));
                if (!g_rendererEyeData) { CloseHandle(g_rendererEyeMap); g_rendererEyeMap = NULL; }
            }
        }
        ReadRendererEyePacket();
        if (g_rendererPaced && firstIsLeft) AcceptRendererFrameRequest();
    }
    ULONGLONG sampled = GetTickCount64();
    if(firstIsLeft)return g_poseGate.get(g_renderPair,pass,sampled,GetCurrentThreadId(),g_rendererPaced);
    if (!g_renderPair.tick || g_renderPair.tick > sampled || sampled - g_renderPair.tick > 250) return NULL;
    const float* data = g_renderPair.eyes[firstIsLeft ? pass : 1 - pass];
    for (int i = 0; i < 16; ++i)
        if (!(data[i] >= -1.5f && data[i] <= 1.5f)) return NULL;
    if (!(data[12] < data[13] && data[14] < data[15])) return NULL;
    return data;
}

static void ApplyRendererEye(float* camera, const float* data)
{
    float base[12];
    memcpy(base, camera, sizeof(base));
    for (int row = 0; row < 12; row += 4)
    {
        for (int column = 0; column < 4; ++column)
            camera[row + column] = base[row] * data[column] +
                                   base[row + 1] * data[4 + column] +
                                   base[row + 2] * data[8 + column];
        camera[row + 3] += base[row + 3];
    }
}

static void LevelCampaignCamera(float* camera, bool keepPitch = false)
{
    // CryEngine camera columns are right, forward, and up. Keep position and heading.
    float x = camera[1], y = camera[5];
    float lengthSquared = x * x + y * y;
    if (!(lengthSquared > 0.000001f))
    {
        // When the game looks straight up or down, its right axis still defines a heading.
        x = -camera[4];
        y = camera[0];
        lengthSquared = x * x + y * y;
        if (!(lengthSquared > 0.000001f)) return;
    }
    const float inverseLength = 1.0f / (float)sqrt(lengthSquared);
    x *= inverseLength;
    y *= inverseLength;
    const float z = keepPitch ? max(-1.0f, min(camera[9], 1.0f)) : 0.0f;
    const float horizontal = (float)sqrt(1.0f - z * z);
    camera[0] = y;  camera[1] = x * horizontal; camera[2] = -x * z;
    camera[4] = -x; camera[5] = y * horizontal; camera[6] = -y * z;
    camera[8] = 0;  camera[9] = z;              camera[10] = horizontal;
}


static bool g_rendererDiagnosticFixedYaw;

static bool ApplyRoomTurnBasis(float* matrix, float yaw)
{
    if (!(yaw >= -3.142f && yaw <= 3.142f)) return false;
    const float raw = yaw - (float)atan2(matrix[1], matrix[5]);
    const float angle = (float)atan2(sin(raw), cos(raw));
    if (!(fabs(angle) <= (g_rendererDiagnosticFixedYaw ? 3.142f : 0.80f))) return false;
    const float s = (float)sin(angle), c = (float)cos(angle);
    for (int i = 0; i < 3; ++i)
    {
        const float x = matrix[i], y = matrix[i + 4];
        matrix[i] = c*x + s*y;
        matrix[i + 4] = c*y - s*x;
    }
    return true;
}

static bool CampaignLensEnabled();
static void SightCamera124(const float*,int,LONG64,bool,bool);

static void SetEyeLens(float* camera, float horizontal, float vertical)
{
    camera[12] = (float)atan(vertical) * 2.0f;
    camera[15] = horizontal / vertical;
    for (int group = 0; group < 3; group++)
    {
        float* edge = camera + 17 + group * 3;
        edge[0] = -horizontal * edge[1];
        edge[2] = vertical * edge[1];
    }
    memset(camera + 26, 0, 4 * sizeof(float));
}

static void SetRendererEyeLens(float* camera, float left, float right, float down, float up,
    float zoom, bool scope)
{
    if (scope && CampaignLensEnabled())
    {
        // The bridge samples the central square of the eye texture. Match
        // the field of that square to the angular size of the actual lens.
        const float aspect = camera[15] >= 0.5f && camera[15] <= 2.0f ? camera[15] : 1.0f;
        SetEyeLens(camera, zoom * max(1.0f, aspect), zoom * max(1.0f, 1.0f / aspect));
        return;
    }
    SetEyeLens(camera, (float)tan(max(-left, right)) * zoom, (float)tan(max(-down, up)) * zoom);
}

static void SetCampaignNearPlane(float* camera, bool scope)
{
    // A magnified view is a world camera at the muzzle. Clip the small region
    // in front of it where the cosmetic tube and attachments can extend.
    camera[18] = scope ? max(camera[18], min(0.23f, camera[21] * 0.75f)) : min(camera[18], 0.05f);
}

static void ObserveRendererEye(void* renderer, const float* camera)
{
    const ULONG_PTR site = (ULONG_PTR)_ReturnAddress() - (ULONG_PTR)g_rendererProbeModule;
    const int eye = site == 0xEDD11 ? 0 : site == 0xEDEBC ? 1 : -1;
    const int commandSlot = eye >= 0 && g_rendererUseLiveEyes ? RendererCommandSlot(renderer) : -1;
    if (commandSlot >= 0 && CampaignPresentationEnabled())
        InterlockedExchange(g_eyeSlotStereo + commandSlot, 1);
    const bool eligibleCamera = eye >= 0 && camera && (g_rendererCampaignTest ?
        (fabs(camera[3]) < 32768.0 && fabs(camera[7]) < 32768.0 && fabs(camera[11]) < 32768.0 &&
         camera[18] > 0.01f && camera[18] < 2.0f) :
        (camera[3] > 1010.0f && camera[3] < 1038.0f && camera[7] > 1010.0f && camera[7] < 1038.0f));
    if (eye == 0 && commandSlot >= 0) InterlockedExchange64(g_eyeSlotKey + commandSlot, 0);
    if (!eligibleCamera || CampaignPresentationIsFlat())
    {
        if (eye == 0) g_renderPair.tick = 0;
        g_rendererCameraOriginal(renderer, camera);
        return;
    }

    // Both validated call sites pass a mutable stack-local eye camera.
    float* eyeCamera = const_cast<float*>(camera);
    float saved[4], originalMatrix[12], originalLens[14];
    memcpy(originalMatrix, camera, sizeof(originalMatrix));
    memcpy(saved, camera + 26, sizeof(saved));
    const float nearPlane = camera[18];
    const float baseFov = camera[12];
    const float baseY = nearPlane * (float)tan(baseFov * 0.5f);
    const float baseX = baseY * camera[15];
    const float* live = g_rendererUseLiveEyes ? ReadRendererEye(eye, g_sharedSceneActive) : NULL;
    if (live && g_sharedSceneActive)
    {
        ++g_sharedSceneEyes[eye];
        if (eye == 1 && g_sharedSceneSameCamera) live = g_renderPair.eyes[0];
    }
    const bool campaign = live && g_campaignCameraProbe && !g_frustumProbe;
    float zoomScale = 1.0f;
    bool scope = false;
    bool scripted = campaign && (CampaignUsesSequenceCamera() || CampaignKeepsTrackedSequencePose());
    bool vehicle = campaign && !scripted && CampaignVehicleCameraActive();
    const bool restored = campaign && RestoreCampaignRendererBase(eyeCamera, zoomScale, scope, vehicle, scripted);
    if (scripted && !restored && !ReadCampaignTrackedSequenceView(eyeCamera)) LevelCampaignCamera(eyeCamera);
    // Render both eyes with one native zoom factor and keep the headset projection unchanged.
    if (eye == 0)
    {
        g_eyePairZoomScale = zoomScale;
        g_eyePairScope = scope;
    }
    zoomScale = campaign ? g_eyePairZoomScale : 1.0f;
    if ((live || g_applyQuestFrustum) && nearPlane > 0.01f && nearPlane < 2.0f)
    {
        // Stereo pass 0 is on the camera's right, pass 1 on its left.
        const float left = live ? live[12] : (eye == 0 ? -0.698f : -0.942f);
        const float right = live ? live[13] : (eye == 0 ? 0.942f : 0.698f);
        const float down = live ? live[14] : -0.960f;
        const float up = live ? live[15] : 0.768f;
        if (g_symmetricEyes && live)
        {
            memcpy(originalLens, camera + 12, sizeof(originalLens));
            // The tracked rifle shares world depth with the scene. Bring the near edge in
            // so the stock and rear sight can stay visible close to either eye.
            static const bool trackedRifle = strstr(GetCommandLineA(), "-vr-rifle-test") != NULL;
            if (campaign && trackedRifle && !scripted && !vehicle)
                SetCampaignNearPlane(eyeCamera, scope);
            SetRendererEyeLens(eyeCamera, left, right, down, up, zoomScale, scope);
        }
        else
        {
            eyeCamera[26] = nearPlane * (float)tan(left) * zoomScale + baseX;
            eyeCamera[27] = nearPlane * (float)tan(right) * zoomScale - baseX;
            eyeCamera[28] = nearPlane * (float)tan(down) * zoomScale + baseY;
            eyeCamera[29] = nearPlane * (float)tan(up) * zoomScale - baseY;
        }
        if (live)
        {


            const float baseForwardZ = eyeCamera[9];
            const float baseYaw = (float)atan2(eyeCamera[1], eyeCamera[5]);
            if (!scope)
            {
                if (campaign && !scripted)
                {
                    LevelCampaignCamera(eyeCamera, vehicle);
                    if (!vehicle && restored && g_renderPair.hasRoomTurnYaw == 1)
                        ApplyRoomTurnBasis(eyeCamera, g_renderPair.roomTurnYaw);
                }
                ApplyRendererEye(eyeCamera, live);
                if (campaign && !scripted && !vehicle) ApplyCampaignHeadClearance(eyeCamera, g_sharedSceneActive ? 1 - (g_sharedSceneSameCamera ? 0 : eye) : eye);
            }
            const ULONGLONG now = GetTickCount64();
            static const bool traceEyePose = strstr(GetCommandLineA(),"-vr-room-turn-basis-check") || strstr(GetCommandLineA(),"-vr-log-eye-poses");
            if (traceEyePose && now >= g_nextRendererEyeLog[eye])
            {
                g_nextRendererEyeLog[eye] = now + 500;
                char report[400];
                const int length = sprintf(report,
                    "Live eye pass %d tick=%I64u: x %.5f -> %.5f; angles=(%.5f,%.5f,%.5f,%.5f); restored=%d baseForwardZ=%.5f baseYaw=%.5f eyeUpZ=%.5f preEyeFov=%.5f renderedFov=%.5f zoomScale=%.5f near=%.4f nativeNear=%.4f scope=%d vehicle=%d scripted=%d\n",
                    eye, g_renderPair.tick, originalMatrix[3], camera[3], live[12], live[13], live[14], live[15],
                    restored, baseForwardZ, baseYaw, camera[10], baseFov, camera[12], zoomScale, eyeCamera[18], nearPlane, scope, vehicle, scripted);
                AppendTextFile("renderer_eye_probe.txt", report, (unsigned long)length);
                static const bool traceRoomBasis = strstr(GetCommandLineA(), "-vr-room-turn-basis-check") != NULL;
                if (traceRoomBasis)
                {
                    const int count = sprintf(report, "Room basis tick=%I64u eye=%d restored=%d active=%u native=%.5f reference=%.5f rendered=%.5f\n",
                        now, eye, restored, g_renderPair.hasRoomTurnYaw, atan2(originalMatrix[1], originalMatrix[5]),
                        g_renderPair.roomTurnYaw, atan2(eyeCamera[1], eyeCamera[5]));
                    AppendTextFile("room_turn_basis.txt", report, (unsigned long)count);
                }
            }
        }
    }
    if (InterlockedCompareExchange(g_rendererEyeSeen + eye, 1, 0) == 0)
    {
        char report[240];
        const int length = sprintf(report, "Eye pass %d: xyz=(%.5f,%.5f,%.5f) effective angles=(%.5f,%.5f,%.5f,%.5f)\n",
            eye, camera[3], camera[7], camera[11],
            atan((camera[26] - baseX) / nearPlane), atan((camera[27] + baseX) / nearPlane),
            atan((camera[28] - baseY) / nearPlane), atan((camera[29] + baseY) / nearPlane));
        AppendTextFile("renderer_eye_probe.txt", report, (unsigned long)length);
    }
    if (eye == (g_sharedSceneActive ? 0 : 1) && commandSlot >= 0 && live)
    {
        StereoForearm& arm = g_eyeForearm[commandSlot];
        memset(&arm, 0, sizeof(arm));
        if (campaign && !vehicle && !scope && fabs(zoomScale - 1.0f) < 0.01f)
            CaptureCampaignForearm(eyeCamera, arm, scripted);
    }
    if (g_sharedSceneActive && g_sharedSceneSameCamera && live)
    {
        if (eye == 0) memcpy(g_sharedSceneFirstCamera, camera, sizeof(g_sharedSceneFirstCamera));
        else memcpy(eyeCamera, g_sharedSceneFirstCamera, sizeof(g_sharedSceneFirstCamera));
    }
    if (live && g_sharedSceneActive && g_symmetricEyes)
        SightCamera124(eyeCamera,eye,g_renderPair.key,campaign && !vehicle && !scripted && !scope,
            fabs(zoomScale-1.f)>.01f);
    if (live && g_sharedSceneActive && g_symmetricEyes) AAProject(eyeCamera,eye);
    if (FloorDistanceAuditEnabled() && !FloorDistanceAuditMono()) ObserveFloorCamera(camera, eye);
    g_rendererCameraOriginal(renderer, camera);
    if (live || g_applyQuestFrustum) memcpy(eyeCamera + 26, saved, sizeof(saved));
    if (live)
    {
        if (g_symmetricEyes && nearPlane > 0.01f && nearPlane < 2.0f)
            memcpy(eyeCamera + 12, originalLens, sizeof(originalLens));
        memcpy(eyeCamera, originalMatrix, sizeof(originalMatrix));
        if (eye == 1)
        {
            g_completedEyeThread = GetCurrentThreadId();
            g_completedEyeTick = g_renderPair.tick;
            if (commandSlot >= 0)
            {
                InterlockedExchange64(g_eyeSlotTick + commandSlot, (LONG64)g_renderPair.tick);
                // The sign marks a scope image while retaining the pose-match key.
                if (g_eyePairScope == scope)
                    InterlockedExchange64(g_eyeSlotKey + commandSlot, scope ? -g_renderPair.key : g_renderPair.key);
            }
        }
    }
}

static void StartRendererEyeProbe(bool applyQuestFrustum, bool useLiveEyes, bool campaignTest, bool symmetricEyes)
{
    unsigned char* module = (unsigned char*)GetModuleHandleA("CryRenderD3D11.dll");
    if (!module) return;
    const IMAGE_DOS_HEADER* dos = (const IMAGE_DOS_HEADER*)module;
    const IMAGE_NT_HEADERS64* pe = (const IMAGE_NT_HEADERS64*)(module + dos->e_lfanew);
    static const unsigned char call[] = {0xff,0x90,0x70,0x01,0,0};
    if (dos->e_magic != IMAGE_DOS_SIGNATURE || pe->Signature != IMAGE_NT_SIGNATURE ||
        pe->FileHeader.TimeDateStamp != 0x4DFB2BF2 || pe->OptionalHeader.SizeOfImage <= 0x3B7088 ||
        memcmp(module + 0xEDD0B, call, sizeof(call)) != 0 ||
        memcmp(module + 0xEDEB6, call, sizeof(call)) != 0) return;

    ULONG_PTR renderer, vtable, original;
    if (!SafePeek(module + 0x3B7080, &renderer) || !renderer ||
        !SafePeek((void*)renderer, &vtable) || !vtable ||
        !SafePeek((void*)(vtable + 0x170), &original) ||
        original < (ULONG_PTR)(module + 0x1000) || original >= (ULONG_PTR)(module + 0x2BF000)) return;

    PVOID volatile* slot = (PVOID volatile*)(vtable + 0x170);
    g_applyQuestFrustum = applyQuestFrustum;
    g_rendererCampaignTest = useLiveEyes && campaignTest;
    g_symmetricEyes = g_rendererCampaignTest && symmetricEyes;
    g_rendererPaced = strstr(GetCommandLineA(), "-vr-paced-render") != NULL;
    g_rendererProbeModule = module;
    g_rendererCameraOriginal = (RendererCameraFn)original;
    if (SetCameraProbeSlot(slot, (PVOID)original, (PVOID)ObserveRendererEye))
    {
        g_rendererCameraSlot = slot;
        if (useLiveEyes)
        {
            g_rendererEyeMutex = CreateMutexA(NULL, FALSE, "Local\\Crysis2-CombinedQA-EyesLock-v1");
            g_rendererUseLiveEyes = g_rendererEyeMutex != NULL;
        }
        char report[100];
        const int length = sprintf(report, "Eye probe active, renderer camera RVA %p\n", (void*)(original - (ULONG_PTR)module));
        AppendTextFile("renderer_eye_probe.txt", report, (unsigned long)length);
    }
}

static void StopRendererEyeProbe()
{
    if (!g_rendererCameraSlot) return;
    SetCameraProbeSlot(g_rendererCameraSlot, (PVOID)ObserveRendererEye, (PVOID)g_rendererCameraOriginal);
    g_rendererCameraSlot = NULL;
    if (g_rendererEyeData) UnmapViewOfFile(g_rendererEyeData);
    if (g_rendererEyeMap) CloseHandle(g_rendererEyeMap);
    if (g_rendererEyeMutex) CloseHandle(g_rendererEyeMutex);
    if (g_rendererFrameRequest) CloseHandle(g_rendererFrameRequest);
    if (g_rendererPaced)
    {
        char report[256];
        const int length = sprintf(report, "XR requests accepted=%u waits=%u without fresh request=%u expired between eyes=%u invalid poses=%u stale repeats skipped=%u expired fresh=%u\n",
            g_renderRequests, g_renderWaits, g_renderTimeouts,g_poseGate.expired,g_poseGate.invalid,g_poseGate.skipped,g_poseGate.expiredFresh);
        AppendTextFile("renderer_eye_probe.txt", report, (unsigned long)length);
    }
}

