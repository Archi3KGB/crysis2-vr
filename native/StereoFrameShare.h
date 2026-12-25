// D3D11/DXGI methods used by the version-checked TestPad Present hook.
struct StereoTextureDesc
{
    UINT width, height, mips, arraySize, format, samples, quality, usage, bind, cpu, misc;
};

struct StereoFrameInfo
{
    volatile LONG64 token;
    ULONGLONG observedEyeTick;
    ULONGLONG serial;
    UINT width, height, format, ownerPid;
    LONG64 eyeKey;
    StereoForearm forearm;
    LONG64 menuDepthToken;
    MenuEyeDepth menuDepth[2];
};
C_ASSERT(sizeof(StereoFrameInfo) == 392);
C_ASSERT(FIELD_OFFSET(StereoFrameInfo, eyeKey) == 40);
C_ASSERT(FIELD_OFFSET(StereoFrameInfo, forearm) == 48);
C_ASSERT(FIELD_OFFSET(StereoForearm, radius) == 36);
C_ASSERT(FIELD_OFFSET(StereoForearm, menuHand) == 40);
C_ASSERT(FIELD_OFFSET(StereoForearm, menuHandScale) == 292);
C_ASSERT(FIELD_OFFSET(StereoFrameInfo, menuDepthToken) == 360);
C_ASSERT(FIELD_OFFSET(StereoFrameInfo, menuDepth) == 368);

static const LONG64 kPackedFlatFrame = (-9223372036854775807LL - 1);
static const LONG64 kDuplicatedSideBySideMovie = kPackedFlatFrame + 1;
static const LONG64 kDuplicatedFlatBackbuffer = kPackedFlatFrame + 2;

static const GUID kStereoTexture = {0x6f15aaf2,0xd208,0x4e89,{0x9a,0xb4,0x48,0x95,0x35,0xd3,0x4f,0x9c}};
static const GUID kStereoDevice = {0xdb6f6ddb,0xac77,0x4e88,{0x82,0x53,0x81,0x9d,0xf9,0xbb,0xf1,0x40}};
static const GUID kStereoResource = {0x035f3ab4,0x482e,0x4e50,{0xb4,0x1f,0x8a,0x7f,0x8b,0xd8,0x96,0x0b}};
static const GUID kStereoKeyed = {0x9d8e1289,0xd7b3,0x465f,{0x81,0x26,0x25,0x0e,0x34,0x9a,0xf8,0x5d}};

typedef HRESULT (STDMETHODCALLTYPE* ChainGetBuffer)(void*, UINT, REFIID, void**);
typedef HRESULT (STDMETHODCALLTYPE* ChainGetDevice)(void*, REFIID, void**);
typedef void (STDMETHODCALLTYPE* TextureGetDesc)(void*, StereoTextureDesc*);
typedef HRESULT (STDMETHODCALLTYPE* DeviceCreateTexture)(void*, const StereoTextureDesc*, const void*, void**);
typedef void (STDMETHODCALLTYPE* DeviceGetContext)(void*, void**);
typedef HRESULT (STDMETHODCALLTYPE* GetSharedToken)(void*, HANDLE*);
typedef HRESULT (STDMETHODCALLTYPE* AcquireStereoKey)(void*, ULONGLONG, DWORD);
typedef HRESULT (STDMETHODCALLTYPE* ReleaseStereoKey)(void*, ULONGLONG);
typedef void (STDMETHODCALLTYPE* CopyStereoResource)(void*, void*, void*);
typedef void (STDMETHODCALLTYPE* FlushStereoContext)(void*);

static HANDLE g_stereoFrameMapping;
static StereoFrameInfo* g_stereoFrameInfo;
static void* g_stereoFrameTexture;
static void* g_stereoFrameMutex;
static void* g_stereoFrameContext;
static bool g_stereoFrameCopy;
static bool g_stereoFrameAttempted;

static void ReleaseStereoObject(void*& object)
{
    if (object) ((IUnknown*)object)->Release();
    object = NULL;
}

static void CloseStereoFrame()
{
    if (g_stereoFrameInfo)
    {
        InterlockedExchange64(&g_stereoFrameInfo->token, 0);
        UnmapViewOfFile(g_stereoFrameInfo);
        g_stereoFrameInfo = NULL;
    }
    if (g_stereoFrameMapping) CloseHandle(g_stereoFrameMapping);
    g_stereoFrameMapping = NULL;
    ReleaseStereoObject(g_stereoFrameMutex);
    ReleaseStereoObject(g_stereoFrameTexture);
    ReleaseStereoObject(g_stereoFrameContext);
}

static bool OpenStereoFrame(void* chain, const StereoTextureDesc& source, bool composite=false)
{
    if (source.width < 2 || (source.width & 1) || !source.height ||
        source.samples != 1 || (source.format != 28 && source.format != 29 &&
        source.format != 87 && source.format != 91)) return false;

    void* device = NULL;
    HRESULT result = ((ChainGetDevice)(*(void***)chain)[7])(chain, kStereoDevice, &device);
    if (FAILED(result) || !device) return false;
    void** methods = *(void***)device;
    StereoTextureDesc target = source;
    target.usage = 0;
    target.bind = composite ? 40 : 8;
    target.cpu = 0;
    target.misc = 0x100;
    result = ((DeviceCreateTexture)methods[5])(device, &target, NULL, &g_stereoFrameTexture);
    if (SUCCEEDED(result)) ((DeviceGetContext)methods[40])(device, &g_stereoFrameContext);
    ReleaseStereoObject(device);
    if (FAILED(result) || !g_stereoFrameContext) return false;

    IUnknown* texture = (IUnknown*)g_stereoFrameTexture;
    void* resource = NULL;
    if (FAILED(texture->QueryInterface(kStereoResource, &resource))) return false;
    HANDLE token = NULL;
    result = ((GetSharedToken)(*(void***)resource)[8])(resource, &token);
    ReleaseStereoObject(resource);
    if (FAILED(result) || !token ||
        FAILED(texture->QueryInterface(kStereoKeyed, &g_stereoFrameMutex))) return false;

    g_stereoFrameMapping = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0,
        sizeof(StereoFrameInfo), "Local\\Crysis2-TestPad-Frame-AA132-Watch1");
    if (!g_stereoFrameMapping) return false;
    g_stereoFrameInfo = (StereoFrameInfo*)MapViewOfFile(g_stereoFrameMapping, FILE_MAP_WRITE, 0, 0, sizeof(StereoFrameInfo));
    if (!g_stereoFrameInfo) return false;
    g_stereoFrameInfo->ownerPid = GetCurrentProcessId();
    g_stereoFrameInfo->width = target.width;
    g_stereoFrameInfo->height = target.height;
    g_stereoFrameInfo->format = target.format;
    g_stereoFrameInfo->serial = 0;
    g_stereoFrameInfo->menuDepthToken = 0; // 132 only publishes hand pose, no shared GPU depth.
    InterlockedExchange64(&g_stereoFrameInfo->token, (LONG64)token);
    char report[160];
    const int length = sprintf(report, "Shared stereo texture: %ux%u format=%u\n", target.width, target.height, target.format);
    AppendTextFile("renderer_present_probe.txt", report, (unsigned long)length);
    return true;
}

static void CopyStereoFrame(void* chain, ULONGLONG eyeTick, LONG64 eyeKey, const StereoForearm& forearm)
{
    void* source = NULL;
    if (FAILED(((ChainGetBuffer)(*(void***)chain)[9])(chain, 0, kStereoTexture, &source)) || !source) return;
    StereoTextureDesc desc;
    ((TextureGetDesc)(*(void***)source)[10])(source, &desc);
    if (!g_stereoFrameAttempted)
    {
        g_stereoFrameAttempted = true;
        if (!OpenStereoFrame(chain, desc)) CloseStereoFrame();
    }
    StereoFrameInfo* frame = g_stereoFrameInfo;
    if (frame && desc.width == frame->width && desc.height == frame->height && desc.format == frame->format)
    {
        void* keyed = g_stereoFrameMutex;
        void** methods = *(void***)keyed;
        if (((AcquireStereoKey)methods[8])(keyed, 0, 0) == S_OK)
        {
            void** context = *(void***)g_stereoFrameContext;
            ((CopyStereoResource)context[47])(g_stereoFrameContext, g_stereoFrameTexture, source);
            ((FlushStereoContext)context[111])(g_stereoFrameContext);
            frame->observedEyeTick = eyeTick;
            frame->eyeKey = eyeKey;
            frame->forearm = forearm;
            frame->menuDepthToken = 0;
            ++frame->serial;
            ((ReleaseStereoKey)methods[9])(keyed, 1);
        }
    }
    ReleaseStereoObject(source);
}
