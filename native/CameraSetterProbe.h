#include <math.h>
// Opt-in camera checks for the local TestPad build.
typedef void (*SetViewCameraFn)(void* system, const float* camera);

static SetViewCameraFn g_originalSetViewCamera;
static PVOID volatile* g_cameraSetterSlot;
static volatile LONG g_cameraCalls;
static volatile LONG g_testPadCameraLogged;
static bool g_testPadApplyOffset;

static bool g_livePoseEnabled;
static bool g_frustumProbe;
static bool g_campaignCameraProbe;
static void UpdateCampaignVisibility(float* camera);
static void StopCampaignVisibility();
static void TraceCampaignVisibility(const char* reason, const float* camera);
static const void* g_poseMemory;
static HANDLE g_poseMap;
static HANDLE g_poseMutex;
static ULONGLONG g_nextPoseOpen;
static ULONGLONG g_nextPoseLog;

struct TestPadPose
{
    ULONGLONG tick;
    float transform[12];
};

static void ApplyTestPadPose(float* camera)
{
    const ULONGLONG now = GetTickCount64();
    if (!g_poseMemory && now >= g_nextPoseOpen)
    {
        g_nextPoseOpen = now + 500;
        g_poseMap = OpenFileMappingA(FILE_MAP_READ, FALSE, "Local\\Crysis2-TestPad-Pose-v1");
        if (g_poseMap)
        {
            g_poseMemory = MapViewOfFile(g_poseMap, FILE_MAP_READ, 0, 0, sizeof(TestPadPose));
            if (!g_poseMemory) { CloseHandle(g_poseMap); g_poseMap = NULL; }
        }
    }
    if (!g_poseMemory || !g_poseMutex) return;
    const DWORD locked = WaitForSingleObject(g_poseMutex, 0);
    if (locked != WAIT_OBJECT_0 && locked != WAIT_ABANDONED) return;
    TestPadPose pose;
    memcpy(&pose, g_poseMemory, sizeof(pose));
    ReleaseMutex(g_poseMutex);
    if (locked == WAIT_ABANDONED || !pose.tick || pose.tick > now || now - pose.tick > 250)
        return;
    for (int i = 0; i < 12; ++i)
        if (!(pose.transform[i] >= -1.0f && pose.transform[i] <= 1.0f)) return;

    float base[12];
    memcpy(base, camera, sizeof(base));
    for (int row = 0; row < 12; row += 4)
    {
        for (int column = 0; column < 4; ++column)
            camera[row + column] = base[row] * pose.transform[column] +
                                   base[row + 1] * pose.transform[4 + column] +
                                   base[row + 2] * pose.transform[8 + column];
        camera[row + 3] += base[row + 3];
    }
    if (now >= g_nextPoseLog)
    {
        g_nextPoseLog = now + 500;
        char line[180];
        int length = sprintf(line, "Tracked camera offset=(%.3f, %.3f, %.3f) right=(%.3f, %.3f, %.3f)\n",
            camera[3] - base[3], camera[7] - base[7], camera[11] - base[11], camera[0], camera[4], camera[8]);
        AppendTextFile("camera_setter_probe.txt", line, (unsigned long)length);
    }
}

#ifdef SUNLAB
extern "C" void LabPosition136(float*);
#endif
static void ObserveViewCamera(void* system, const float* camera)
{
    g_originalSetViewCamera(system, camera);
    if (FloorDistanceAuditMono()) ObserveFloorCamera(camera, 0);
    InterlockedIncrement(&g_cameraCalls);
    UpdateCampaignPresentation();
    if (CampaignPresentationIsFlat())
    {
        if (g_campaignCameraProbe) TraceCampaignVisibility("flat presentation", camera);
        return;
    }
    const bool eligibleCamera = camera && (g_campaignCameraProbe ?
        (fabs(camera[3]) < 32768.0 && fabs(camera[7]) < 32768.0 && fabs(camera[11]) < 32768.0 &&
         camera[18] > 0.01f && camera[18] < 2.0f && fabs(camera[3]) + fabs(camera[7]) > 1.0) :
        (camera[3] > 1010.0f && camera[3] < 1038.0f && camera[7] > 1010.0f && camera[7] < 1038.0f));
    if (!eligibleCamera)
    {
        if (g_campaignCameraProbe) TraceCampaignVisibility("ineligible source camera", camera);
        return;
    }

    float* systemCamera = (float*)((unsigned char*)system + 0x4B0);
#ifdef SUNLAB
    LabPosition136(systemCamera);
#endif
    if (g_campaignCameraProbe && !g_frustumProbe) UpdateCampaignVisibility(systemCamera);
    if (g_livePoseEnabled)
        ApplyTestPadPose(systemCamera);
    else if (g_testPadApplyOffset)
        systemCamera[3] = camera[3] + 0.75f;

    if (InterlockedCompareExchange(&g_testPadCameraLogged, 1, 0) == 0)
    {
        char line[160];
        int length = sprintf(line, "TestPad camera setter: %.3f %.3f %.3f, resulting x %.3f\n",
                             camera[3], camera[7], camera[11], systemCamera[3]);
        AppendTextFile("camera_setter_probe.txt", line, (unsigned long)length);
        if (g_frustumProbe)
        {
            // Snapshot the first camera fields without modifying the projection.
            for (int field = g_campaignCameraProbe ? 0 : 12; field < (g_campaignCameraProbe ? 142 : 32); ++field)
            {
                unsigned long bits;
                memcpy(&bits, systemCamera + field, sizeof(bits));
                int size = sprintf(line, "field +0x%02X: %08lX %.8g\n", field * 4, bits, systemCamera[field]);
                AppendTextFile("camera_frustum_probe.txt", line, (unsigned long)size);
            }
            static const char end[] = "-- camera sample --\n";
            AppendTextFile("camera_frustum_probe.txt", end, sizeof(end) - 1);
        }
    }
}

static bool SetCameraProbeSlot(PVOID volatile* slot, PVOID expected, PVOID replacement)
{
    DWORD protection;
    if (!VirtualProtect((void*)slot, sizeof(*slot), PAGE_READWRITE, &protection))
        return false;
    PVOID observed = InterlockedCompareExchangePointer(slot, replacement, expected);
    DWORD ignored;
    VirtualProtect((void*)slot, sizeof(*slot), protection, &ignored);
    return observed == expected;
}

static void StartCameraSetterProbe(bool applyTestPadOffset, bool livePose, bool frustumProbe, bool campaignProbe)
{
    unsigned char* engine = (unsigned char*)GetModuleHandleA("CrySystem.dll");
    if (!engine) return;

    static const unsigned char setterBytes[] = {0x48, 0x81, 0xC1, 0xB0, 0x04, 0, 0};
    static const unsigned char getterBytes[] = {0x48, 0x8D, 0x81, 0xB0, 0x04, 0, 0, 0xC3};
    const IMAGE_DOS_HEADER* dos = (const IMAGE_DOS_HEADER*)engine;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    const IMAGE_NT_HEADERS64* pe = (const IMAGE_NT_HEADERS64*)(engine + dos->e_lfanew);
    if (pe->Signature != IMAGE_NT_SIGNATURE || pe->OptionalHeader.SizeOfImage <= 0x449ED8 + 8)
        return;

    if (campaignProbe && pe->FileHeader.TimeDateStamp != 0x4DFB2C8E) return;
    void* setter = engine + 0x5AE90;
    void* getter = engine + 0x5AEA0;
    PVOID volatile* slot = (PVOID volatile*)(engine + 0x449ED0);
    if (memcmp(setter, setterBytes, sizeof(setterBytes)) != 0 ||
        memcmp(getter, getterBytes, sizeof(getterBytes)) != 0 ||
        slot[0] != setter || slot[1] != getter)
    {
        static const char mismatch[] = "Camera probe skipped: SDK camera interface mismatch.\n";
        AppendTextFile("camera_setter_probe.txt", mismatch, sizeof(mismatch) - 1);
        return;
    }

    g_testPadApplyOffset = applyTestPadOffset;
    g_originalSetViewCamera = (SetViewCameraFn)setter;
    if (SetCameraProbeSlot(slot, setter, (PVOID)ObserveViewCamera))
    {
        g_cameraSetterSlot = slot;
        g_livePoseEnabled = livePose;
        g_frustumProbe = frustumProbe;
        g_campaignCameraProbe = campaignProbe;
        if (livePose)
            g_poseMutex = CreateMutexA(NULL, FALSE, "Local\\Crysis2-TestPad-PoseLock-v1");
        static const char active[] = "Camera setter observation active.\n";
        AppendTextFile("camera_setter_probe.txt", active, sizeof(active) - 1);
    }
}

static void StopCameraSetterProbe()
{
    if (!g_cameraSetterSlot) return;
    SetCameraProbeSlot(g_cameraSetterSlot, (PVOID)ObserveViewCamera, (PVOID)g_originalSetViewCamera);
    g_cameraSetterSlot = NULL;
    if (g_campaignCameraProbe) StopCampaignVisibility();
    if (g_poseMemory) UnmapViewOfFile(g_poseMemory);
    if (g_poseMap) CloseHandle(g_poseMap);
    if (g_poseMutex) CloseHandle(g_poseMutex);
    char line[100];
    int length = sprintf(line, "Camera setter calls: %ld\n", g_cameraCalls);
    AppendTextFile("camera_setter_probe.txt", line, (unsigned long)length);
}
