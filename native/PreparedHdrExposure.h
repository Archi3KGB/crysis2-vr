// Sample the adapted luminance texture bound by the DX11 tone mapper.
static void* g_preparedExposureStages[2];
static StereoTextureDesc g_preparedExposureDesc;
static FILE* g_preparedExposureLog;
static ULONGLONG g_preparedExposureSerial;
static bool g_preparedExposureFirst, g_preparedExposurePending, g_preparedExposureFresh;

struct PreparedHdrStage
{
    const char* name;
    SIZE_T offset;
    StereoTextureDesc desc;
    void* readback[2];
    bool first, ready;
};
static PreparedHdrStage g_preparedHdrStages[] = {{"downsample", 0x3D7708}, {"bloom", 0x3D76A8}};
static FILE* g_preparedHdrStagesLog;

static void LabelPreparedHdrExposure(ULONGLONG serial)
{
    if (g_preparedExposureFresh) g_preparedExposureSerial = serial;
    g_preparedExposureFresh = false;
}

static bool CopyPreparedHdrExposure(int eye)
{
    ULONG_PTR texture, deviceTexture, resource;
    if (!g_stereoFrameContext ||
        !SafePeek(g_stereoPresentModule + 0x3D7648, &texture) || !texture ||
        !SafePeek((unsigned char*)texture + 0x28, &deviceTexture) || !deviceTexture ||
        !SafePeek((const void*)deviceTexture, &resource) || !resource) return false;

    void* source = NULL;
    if (FAILED(((IUnknown*)resource)->QueryInterface(kStereoTexture, &source))) return false;
    StereoTextureDesc desc;
    ((TextureGetDesc)(*(void***)source)[10])(source, &desc);
    if (!g_preparedExposureStages[0] && !g_preparedExposureStages[1] &&
        desc.width == 1 && desc.height == 1 && desc.samples == 1 &&
        desc.arraySize == 1 && desc.mips == 1)
    {
        void* device = NULL;
        if (SUCCEEDED(((ChainGetDevice)(*(void***)g_stereoPresentChain)[7])(
            g_stereoPresentChain, kStereoDevice, &device)) && device)
        {
            g_preparedExposureDesc = desc;
            desc.usage = 3; desc.bind = 0; desc.cpu = 0x20000; desc.misc = 0;
            const DeviceCreateTexture create = (DeviceCreateTexture)(*(void***)device)[5];
            for (int i = 0; i < 2; ++i) create(device, &desc, NULL, &g_preparedExposureStages[i]);
            ReleaseStereoObject(device);
        }
    }
    const bool available = g_preparedExposureStages[0] && g_preparedExposureStages[1] &&
        desc.width == 1 && desc.height == 1 && desc.format == g_preparedExposureDesc.format && desc.samples == 1;
    if (available)
    {
        void** context = *(void***)g_stereoFrameContext;
        ((CopyStereoResource)context[47])(g_stereoFrameContext, g_preparedExposureStages[eye], source);
    }
    ReleaseStereoObject(source);
    return available;
}

static void PollPreparedHdrExposure()
{
    if (!g_preparedExposurePending) return;
    struct MappedTexture { const unsigned char* data; UINT stride, slice; };
    typedef HRESULT (STDMETHODCALLTYPE* MapTexture)(void*,void*,UINT,UINT,UINT,MappedTexture*);
    typedef void (STDMETHODCALLTYPE* UnmapTexture)(void*,void*,UINT);
    void** context = *(void***)g_stereoFrameContext;
    const MapTexture map = (MapTexture)context[14];
    const UnmapTexture unmap = (UnmapTexture)context[15];
    MappedTexture pixels[2];
    if (map(g_stereoFrameContext, g_preparedExposureStages[0], 0, 1, 0x100000, &pixels[0]) != S_OK) return;
    if (map(g_stereoFrameContext, g_preparedExposureStages[1], 0, 1, 0x100000, &pixels[1]) == S_OK)
    {
        if (g_preparedExposureSerial && pixels[0].stride >= 4 && pixels[1].stride >= 4)
        {
            UINT left, right;
            memcpy(&left, pixels[0].data, sizeof(left));
            memcpy(&right, pixels[1].data, sizeof(right));
            fprintf(g_preparedExposureLog, "%I64u,%u,%08X,%08X\n",
                g_preparedExposureSerial, g_preparedExposureDesc.format, left, right);
        }
        unmap(g_stereoFrameContext, g_preparedExposureStages[1], 0);
        g_preparedExposurePending = false;
        g_preparedExposureSerial = 0;
    }
    unmap(g_stereoFrameContext, g_preparedExposureStages[0], 0);
}

static void CopyPreparedHdrStage(PreparedHdrStage& stage, int eye)
{
    ULONG_PTR texture, wrapper, resource;
    if (!SafePeek(g_stereoPresentModule + stage.offset, &texture) || !texture ||
        !SafePeek((unsigned char*)texture + 0x28, &wrapper) || !wrapper ||
        !SafePeek((const void*)wrapper, &resource) || !resource) return;
    void* source = NULL;
    if (FAILED(((IUnknown*)resource)->QueryInterface(kStereoTexture, &source))) return;
    StereoTextureDesc desc;
    ((TextureGetDesc)(*(void***)source)[10])(source, &desc);
    if (!stage.readback[0] && !stage.readback[1] &&
        desc.width && desc.width <= 512 && desc.height && desc.height <= 512 &&
        desc.samples == 1 && desc.arraySize == 1 && desc.mips == 1 &&
        (desc.format == 10 || desc.format == 26 || desc.format == 28))
    {
        void* device = NULL;
        if (SUCCEEDED(((ChainGetDevice)(*(void***)g_stereoPresentChain)[7])(
            g_stereoPresentChain, kStereoDevice, &device)) && device)
        {
            stage.desc = desc;
            desc.usage = 3; desc.bind = 0; desc.cpu = 0x20000; desc.misc = 0;
            const DeviceCreateTexture create = (DeviceCreateTexture)(*(void***)device)[5];
            for (int i = 0; i < 2; ++i)
                create(device, &desc, NULL, &stage.readback[i]);
            ReleaseStereoObject(device);
        }
    }
    if (stage.readback[eye] && desc.width == stage.desc.width && desc.height == stage.desc.height &&
        desc.samples == 1 && desc.format == stage.desc.format)
    {
        void** context = *(void***)g_stereoFrameContext;
        ((CopyStereoResource)context[47])(g_stereoFrameContext, stage.readback[eye], source);
        if (eye == 0) stage.first = true;
        if (eye == 1) stage.ready = true;
    }
    ReleaseStereoObject(source);
}

static float ReadHdrUnsigned(unsigned int bits, unsigned int mantissaBits)
{
    const unsigned int exponent = bits >> mantissaBits;
    const unsigned int mantissa = bits & ((1 << mantissaBits) - 1);
    if (exponent == 31) return 0;
    return (float)ldexp((float)(exponent ? mantissa + (1 << mantissaBits) : mantissa),
        (int)(exponent ? exponent : 1) - 15 - (int)mantissaBits);
}

static float HdrSampleBrightness(const unsigned char* pixel, UINT format)
{
    if (format == 10)
    {
        const unsigned short* channels = (const unsigned short*)pixel;
        return .2126f * ReadHdrUnsigned(channels[0] & 0x7FFF, 10) +
            .7152f * ReadHdrUnsigned(channels[1] & 0x7FFF, 10) +
            .0722f * ReadHdrUnsigned(channels[2] & 0x7FFF, 10);
    }
    if (format == 26)
    {
        const unsigned int channels = *(const unsigned int*)pixel;
        return .2126f * ReadHdrUnsigned(channels & 0x7FF, 6) +
            .7152f * ReadHdrUnsigned((channels >> 11) & 0x7FF, 6) +
            .0722f * ReadHdrUnsigned(channels >> 22, 5);
    }
    return (.2126f * pixel[0] + .7152f * pixel[1] + .0722f * pixel[2]) / 255.0f;
}

static bool PollPreparedHdrStage(PreparedHdrStage& stage)
{
    if (!stage.ready) return true;
    struct MappedTexture { const unsigned char* data; UINT stride, slice; };
    typedef HRESULT (STDMETHODCALLTYPE* MapTexture)(void*,void*,UINT,UINT,UINT,MappedTexture*);
    typedef void (STDMETHODCALLTYPE* UnmapTexture)(void*,void*,UINT);
    void** context = *(void***)g_stereoFrameContext;
    const MapTexture map = (MapTexture)context[14];
    const UnmapTexture unmap = (UnmapTexture)context[15];
    MappedTexture images[2];
    if (map(g_stereoFrameContext, stage.readback[0], 0, 1, 0x100000, &images[0]) != S_OK) return false;
    if (map(g_stereoFrameContext, stage.readback[1], 0, 1, 0x100000, &images[1]) != S_OK)
    {
        unmap(g_stereoFrameContext, stage.readback[0], 0);
        return false;
    }
    unsigned int strong = 0, samples = 0;
    float maxDelta = 0, sumLeft = 0, sumRight = 0;
    const UINT stride = stage.desc.format == 10 ? 8 : 4;
    for (UINT y = 0; y < stage.desc.height / 2; y += 2)
    {
        const unsigned char* leftRow = images[0].data + y * (SIZE_T)images[0].stride;
        const unsigned char* rightRow = images[1].data + y * (SIZE_T)images[1].stride;
        for (UINT x = 0; x < stage.desc.width; x += 2)
        {
            const float left = HdrSampleBrightness(leftRow + x * stride, stage.desc.format);
            const float right = HdrSampleBrightness(rightRow + x * stride, stage.desc.format);
            const float delta = (float)fabs(left - right);
            if (delta > max(.01f, .15f * max(left, right))) ++strong;
            maxDelta = max(maxDelta, delta);
            sumLeft += left; sumRight += right;
            ++samples;
        }
    }
    for (int i = 0; i < 2; ++i) unmap(g_stereoFrameContext, stage.readback[i], 0);
    stage.ready = false;
    if (g_preparedExposureSerial && samples)
        fprintf(g_preparedHdrStagesLog, "%I64u,%s,%u,%u,%u,%u,%u,%.7g,%.7g,%.7g\n",
            g_preparedExposureSerial, stage.name, stage.desc.format, stage.desc.width, stage.desc.height,
            samples, strong, sumLeft / samples, sumRight / samples, maxDelta);
    return true;
}

static void CapturePreparedHdrExposure(int eye, bool beforeDraw)
{
    if (!g_preparedExposureLog || !g_stereoFrameContext) return;
    if (eye == 1 && beforeDraw)
    {
        g_preparedExposureFresh = false;
        g_preparedExposureFirst = false;
        bool stagesReady = true;
        if (g_preparedHdrStagesLog)
            for (int i = 0; i < _countof(g_preparedHdrStages); ++i)
                stagesReady = PollPreparedHdrStage(g_preparedHdrStages[i]) && stagesReady;
        if (stagesReady) PollPreparedHdrExposure();
    }
    else if (eye == 1 && !g_preparedExposurePending)
    {
        g_preparedExposureFirst = CopyPreparedHdrExposure(0);
        if (g_preparedHdrStagesLog)
            for (int i = 0; i < _countof(g_preparedHdrStages); ++i)
            {
                g_preparedHdrStages[i].first = false;
                if (g_preparedExposureFirst) CopyPreparedHdrStage(g_preparedHdrStages[i], 0);
            }
    }
    else if (eye == 2 && !beforeDraw && g_preparedExposureFirst)
    {
        g_preparedExposureFirst = false;
        g_preparedExposurePending = CopyPreparedHdrExposure(1);
        g_preparedExposureFresh = g_preparedExposurePending;
        if (g_preparedHdrStagesLog && g_preparedExposurePending)
            for (int i = 0; i < _countof(g_preparedHdrStages); ++i)
                if (g_preparedHdrStages[i].first) CopyPreparedHdrStage(g_preparedHdrStages[i], 1);
    }
}

static void StopPreparedHdrExposure()
{
    if (g_preparedHdrStagesLog)
    {
        for (int i = 0; i < _countof(g_preparedHdrStages); ++i)
        {
            PollPreparedHdrStage(g_preparedHdrStages[i]);
            for (int eye = 0; eye < 2; ++eye) ReleaseStereoObject(g_preparedHdrStages[i].readback[eye]);
        }
        fclose(g_preparedHdrStagesLog);
    }
    if (g_preparedExposureLog)
    {
        PollPreparedHdrExposure();
        fclose(g_preparedExposureLog);
        for (int eye = 0; eye < 2; ++eye) ReleaseStereoObject(g_preparedExposureStages[eye]);
    }
}
