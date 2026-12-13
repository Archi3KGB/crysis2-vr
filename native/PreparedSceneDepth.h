// Sample CryEngine's opaque depth target after each completed eye draw.
typedef void (*PreparedEyeEnd)(void*, int);
static PreparedEyeEnd g_depthEyeEnd;
static PVOID volatile* g_depthEyeSlot;
static void* g_eyeDepthStage[2];
static StereoTextureDesc g_eyeDepthDesc;
static ULONGLONG g_nextEyeDepth, g_eyeDepthTick, g_eyeDepthSerial;
static bool g_eyeDepthFirst, g_eyeDepthReady, g_eyeDepthProbed, g_eyeDepthCanLabel, g_eyeDepthSameCamera;
static FILE* g_eyeDepthLog;
static void* g_menuDepthEyes[2];
static void* g_menuDepthShared;
static HANDLE g_menuDepthHandle;
static StereoTextureDesc g_menuDepthDesc;
static LONG64 g_menuDepthKey[2];

static void CloseMenuDepth()
{
    ReleaseStereoObject(g_menuDepthEyes[0]);
    ReleaseStereoObject(g_menuDepthEyes[1]);
    ReleaseStereoObject(g_menuDepthShared);
    g_menuDepthHandle = NULL;
    g_menuDepthKey[0] = g_menuDepthKey[1] = 0;
}

static bool OpenMenuDepth(const StereoTextureDesc& source)
{
    CloseMenuDepth();
    g_menuDepthDesc = source;
    void* device = NULL;
    if (FAILED(((ChainGetDevice)(*(void***)g_stereoPresentChain)[7])(
        g_stereoPresentChain, kStereoDevice, &device)) || !device) return false;
    const DeviceCreateTexture create = (DeviceCreateTexture)(*(void***)device)[5];
    StereoTextureDesc target = source;
    target.format = 41; target.usage = 0; target.bind = 8; target.cpu = 0; target.misc = 0;
    HRESULT result = create(device, &target, NULL, &g_menuDepthEyes[0]);
    if (SUCCEEDED(result)) result = create(device, &target, NULL, &g_menuDepthEyes[1]);
    target.width *= 2;
    // Access to this resource is serialized by the color frame's keyed mutex.
    target.misc = 2;
    if (SUCCEEDED(result)) result = create(device, &target, NULL, &g_menuDepthShared);
    ReleaseStereoObject(device);
    void* resource = NULL;
    if (SUCCEEDED(result))
        result = ((IUnknown*)g_menuDepthShared)->QueryInterface(kStereoResource, &resource);
    if (SUCCEEDED(result)) result = ((GetSharedToken)(*(void***)resource)[8])(resource, &g_menuDepthHandle);
    ReleaseStereoObject(resource);
    if (FAILED(result) || !g_menuDepthHandle) CloseMenuDepth();
    char line[160];
    int count = sprintf(line, "Weapon Setup depth %ux%u format=%u share=0x%08lX ready=%d.\n",
        source.width, source.height, source.format, result, g_menuDepthHandle != NULL);
    AppendTextFile("prepared-scene.txt", line, count);
    return g_menuDepthHandle != NULL;
}

static void CaptureMenuDepth(int eye, int slot, void* source, const StereoTextureDesc& desc)
{
    g_menuDepthKey[eye] = 0;
    if (!g_stereoFrameContext || slot < 0 || !g_renderPair.key ||
        g_menuEyeDepth[slot][eye].farClip < 1.0f || (desc.format != 41 && desc.format != 39) ||
        desc.samples != 1 || desc.arraySize != 1 || desc.mips != 1) return;
    if (desc.width != g_menuDepthDesc.width || desc.height != g_menuDepthDesc.height ||
        desc.format != g_menuDepthDesc.format) OpenMenuDepth(desc);
    if (!g_menuDepthHandle) return;
    ((CopyStereoResource)(*(void***)g_stereoFrameContext)[47])(
        g_stereoFrameContext, g_menuDepthEyes[eye], source);
    g_menuDepthKey[eye] = g_renderPair.key;
}

static void PublishMenuDepth(bool world, LONG64 key, int slot)
{
    g_stereoFrameInfo->menuDepthToken = 0;
    if (!world || slot < 0 || !g_menuDepthHandle || key <= 0 ||
        g_menuDepthKey[0] != key || g_menuDepthKey[1] != key ||
        g_menuDepthDesc.width * 2 != g_stereoFrameInfo->width ||
        g_menuDepthDesc.height != g_stereoFrameInfo->height) return;
    typedef void (STDMETHODCALLTYPE* CopyRegion)(void*,void*,UINT,UINT,UINT,UINT,void*,UINT,const void*);
    const CopyRegion copy = (CopyRegion)(*(void***)g_stereoFrameContext)[46];
    for (int eye = 0; eye < 2; ++eye)
    {
        copy(g_stereoFrameContext, g_menuDepthShared, 0, (1-eye)*g_menuDepthDesc.width, 0, 0,
            g_menuDepthEyes[eye], 0, NULL);
        g_stereoFrameInfo->menuDepth[eye] = g_menuEyeDepth[slot][eye];
    }
    g_stereoFrameInfo->menuDepthToken = (LONG64)g_menuDepthHandle;
    g_menuDepthKey[0] = g_menuDepthKey[1] = 0;
}

static void PollEyeDepth()
{
    if (!g_eyeDepthReady || !g_stereoFrameContext) return;
    struct MappedTexture { const unsigned char* data; UINT stride, slice; };
    typedef HRESULT (STDMETHODCALLTYPE* MapTexture)(void*,void*,UINT,UINT,UINT,MappedTexture*);
    typedef void (STDMETHODCALLTYPE* UnmapTexture)(void*,void*,UINT);
    void** context = *(void***)g_stereoFrameContext;
    const MapTexture map = (MapTexture)context[14];
    const UnmapTexture unmap = (UnmapTexture)context[15];
    MappedTexture first, second;
    HRESULT status = map(g_stereoFrameContext, g_eyeDepthStage[0], 0, 1, 0x100000, &first);
    if (status != S_OK) return;
    if (FloorDistanceAuditMono())
    {
        SaveFloorDepth(0, g_eyeDepthTick, g_eyeDepthSerial, first.data, first.stride,
            g_eyeDepthDesc.width, g_eyeDepthDesc.height);
        g_eyeDepthReady = false;
        unmap(g_stereoFrameContext, g_eyeDepthStage[0], 0);
        return;
    }
    status = map(g_stereoFrameContext, g_eyeDepthStage[1], 0, 1, 0x100000, &second);
    if (status == S_OK)
    {
        if (g_floorAudit)
        {
            SaveFloorDepth(0, g_eyeDepthTick, g_eyeDepthSerial, first.data, first.stride,
                g_eyeDepthDesc.width, g_eyeDepthDesc.height);
            SaveFloorDepth(1, g_eyeDepthTick, g_eyeDepthSerial, second.data, second.stride,
                g_eyeDepthDesc.width, g_eyeDepthDesc.height);
        }
        const UINT cols = 400, rows = 224;
        unsigned int changed = 0, strong = 0, finite = 0;
        unsigned int lowerSamples = 0, lowerFar[2] = {};
        float minimum = 1e30f, maximum = -1e30f, maxDelta = 0;
        for (UINT y = 0; y < rows; ++y)
        {
            const UINT atY = y * g_eyeDepthDesc.height / (rows * 2);
            const float* a = (const float*)(first.data + atY * (SIZE_T)first.stride);
            const float* b = (const float*)(second.data + atY * (SIZE_T)second.stride);
            for (UINT x = 0; x < cols; ++x)
            {
                const UINT atX = x * g_eyeDepthDesc.width / cols;
                if (!(fabs(a[atX]) <= 1e30f && fabs(b[atX]) <= 1e30f)) continue;
                ++finite;
                minimum = min(minimum, a[atX]);
                maximum = max(maximum, a[atX]);
                const float delta = (float)fabs(a[atX] - b[atX]);
                if (delta > 0) ++changed;
                if (delta > max(0.000001f, (float)fabs(a[atX]) * 0.001f)) ++strong;
                maxDelta = max(maxDelta, delta);
            }
        }
        // With the test camera aimed down, this part of each eye should contain opaque ground.
        for (UINT y = 11; y < 18; ++y)
        {
            const SIZE_T atY = y * g_eyeDepthDesc.height / 20;
            const float* a = (const float*)(first.data + atY * first.stride);
            const float* b = (const float*)(second.data + atY * second.stride);
            for (UINT x = 4; x < 16; ++x)
            {
                const UINT atX = x * g_eyeDepthDesc.width / 20;
                lowerFar[0] += a[atX] >= 1.5f;
                lowerFar[1] += b[atX] >= 1.5f;
                ++lowerSamples;
            }
        }
        unmap(g_stereoFrameContext, g_eyeDepthStage[1], 0);
        static const bool terrainDepth = strstr(GetCommandLineA(), "-vr-terrain-depth-audit") != NULL;
        if (g_eyeDepthLog && (g_eyeDepthSerial || terrainDepth))
        {
            fprintf(g_eyeDepthLog, "%I64u,%I64u,%d,%u,%u,%u,%.9g,%.9g,%.9g,%u,%u,%u\n",
                g_eyeDepthTick, g_eyeDepthSerial, g_eyeDepthSameCamera ? 1 : 0, finite, changed, strong,
                minimum, maximum, maxDelta, lowerSamples, lowerFar[0], lowerFar[1]);
        }
        g_eyeDepthReady = false;
        g_eyeDepthSerial = 0;
    }
    unmap(g_stereoFrameContext, g_eyeDepthStage[0], 0);
}

static bool CopyEyeDepth(int eye, int menuSlot = -1, bool diagnostic = true)
{
    ULONG_PTR texture, wrapper, resource;
    if (!SafePeek(g_stereoPresentModule + 0x3D7770, &texture) || !texture ||
        !SafePeek((unsigned char*)texture + 0x28, &wrapper) || !wrapper ||
        !SafePeek((const void*)wrapper, &resource) || !resource) return false;
    void* depth = NULL;
    if (FAILED(((IUnknown*)resource)->QueryInterface(kStereoTexture, &depth))) return false;
    StereoTextureDesc desc;
    ((TextureGetDesc)(*(void***)depth)[10])(depth, &desc);
    if (menuSlot >= 0) CaptureMenuDepth(eye, menuSlot, depth, desc);
    if (!diagnostic)
    {
        ReleaseStereoObject(depth);
        return false;
    }
    if (!g_eyeDepthProbed)
    {
        g_eyeDepthProbed = true;
        char message[140];
        const int count = sprintf(message, "Eye depth target %ux%u format=%u samples=%u.\n",
            desc.width, desc.height, desc.format, desc.samples);
        AppendTextFile("prepared-scene.txt", message, count);
        if ((desc.format == 41 || desc.format == 39) && desc.samples == 1 &&
            desc.arraySize == 1 && desc.mips == 1)
        {
            void* device = NULL;
            if (SUCCEEDED(((ChainGetDevice)(*(void***)g_stereoPresentChain)[7])(
                g_stereoPresentChain, kStereoDevice, &device)) && device)
            {
                g_eyeDepthDesc = desc;
                StereoTextureDesc staging = desc;
                staging.usage = 3; staging.bind = 0; staging.cpu = 0x20000; staging.misc = 0;
                const DeviceCreateTexture create = (DeviceCreateTexture)(*(void***)device)[5];
                for (int i = 0; i < 2; ++i)
                    create(device, &staging, NULL, &g_eyeDepthStage[i]);
                ReleaseStereoObject(device);
            }
        }
    }
    const bool stagesReady = g_eyeDepthStage[eye] && (FloorDistanceAuditMono() || (g_eyeDepthStage[0] && g_eyeDepthStage[1]));
    const bool ready = stagesReady &&
        desc.width == g_eyeDepthDesc.width && desc.height == g_eyeDepthDesc.height &&
        desc.format == g_eyeDepthDesc.format && desc.samples == 1;
    if (ready)
    {
        void** context = *(void***)g_stereoFrameContext;
        ((CopyStereoResource)context[47])(g_stereoFrameContext, g_eyeDepthStage[eye], depth);
    }
    ReleaseStereoObject(depth);
    return ready;
}

static void SampleSceneEyeDepth(int eye, bool sameCamera)
{
    if (!g_eyeDepthLog || !g_stereoFrameContext) return;
    if (eye == 0)
    {
        g_eyeDepthCanLabel = false;
        PollEyeDepth();
        g_eyeDepthFirst = false;
        if (g_eyeDepthReady) return;
        const ULONGLONG tick = GetTickCount64();
        if (tick < g_nextEyeDepth) return;
        g_nextEyeDepth = tick + (g_floorAudit ? 24 : 60);
        g_eyeDepthTick = tick;
        g_eyeDepthSameCamera = sameCamera;
        g_eyeDepthFirst = CopyEyeDepth(0);
        if (g_floorAudit) CaptureFloorCamera(0);
    }
    else if (eye == 1 && g_eyeDepthFirst)
    {
        g_eyeDepthFirst = false;
        g_eyeDepthReady = CopyEyeDepth(1);
        if (g_floorAudit) CaptureFloorCamera(1);
        g_eyeDepthCanLabel = g_eyeDepthReady;
    }
}

static void SampleMonoFloorDepth()
{
    if (!g_floorAudit || !g_stereoFrameContext) return;
    PollEyeDepth();
    const ULONGLONG tick = GetTickCount64();
    if (g_eyeDepthReady || tick < g_nextEyeDepth || !g_floorCurrentCamera[0][24]) return;
    g_nextEyeDepth = tick + 24;
    g_eyeDepthTick = tick;
    g_eyeDepthSerial = g_stereoFrameInfo ? g_stereoFrameInfo->serial : 0;
    CaptureFloorCamera(0);
    g_eyeDepthReady = CopyEyeDepth(0);
}

static void ObserveEyeDepth(void* renderer, int eye)
{
    g_depthEyeEnd(renderer, eye);
    if (renderer != g_stereoPresentRenderer || CampaignPresentationIsFlat() || eye < 0 || eye > 1) return;
    const int slot = RendererCommandSlot(renderer);
    if (slot < 0) return;
    if (g_menuEyeDepth[slot][eye].farClip >= 1.0f) CopyEyeDepth(eye, slot, false);
    else g_menuDepthKey[eye] = 0;
    SampleSceneEyeDepth(eye, g_sharedSceneSameCamera);
}

static bool CanSampleEyeDepth(bool diagnostic = true)
{
    const unsigned char* module = g_stereoPresentModule;
    static const unsigned char depthTarget[] = {0x48,0x89,0x05,0xE7,0xEB,0x2D,0};
    return module && (!diagnostic || strstr(GetCommandLineA(), "-vr-probe-eye-depth")) &&
        memcmp(module + 0xF8B82, depthTarget, sizeof(depthTarget)) == 0;
}

static void OpenEyeDepthLog()
{
    g_eyeDepthLog = fopen("eye-depth.csv", "w");
    if (g_eyeDepthLog)
        fprintf(g_eyeDepthLog, "tick,serial,sameCamera,finite,changed,strong,minDepth,maxDepth,maxDelta,lowerSamples,lowerFar0,lowerFar1\n");
}

static void StartEyeDepth(void* renderer)
{
    if (!CanSampleEyeDepth(false)) return;
    const unsigned char* module = g_stereoPresentModule;
    PVOID volatile* slot = (PVOID volatile*)(*(void***)renderer + 0x9E8 / 8);
    PVOID original = (PVOID)(module + 0xC0180);
    g_depthEyeEnd = (PreparedEyeEnd)original;
    if (SetCameraProbeSlot(slot, original, (PVOID)ObserveEyeDepth))
    {
        g_depthEyeSlot = slot;
        if (CanSampleEyeDepth()) OpenEyeDepthLog();
    }
}

static void StopEyeDepth()
{
    CloseMenuDepth();
    if (g_depthEyeSlot)
    {
        SetCameraProbeSlot(g_depthEyeSlot, (PVOID)ObserveEyeDepth, (PVOID)g_depthEyeEnd);
        g_depthEyeSlot = NULL;
    }
    if (g_eyeDepthLog)
    {
        fclose(g_eyeDepthLog);
        g_eyeDepthLog = NULL;
    }
    if (g_floorAudit)
    {
        fclose(g_floorAudit);
        g_floorAudit = NULL;
    }
    for (int i = 0; i < 2; ++i) ReleaseStereoObject(g_eyeDepthStage[i]);
}
