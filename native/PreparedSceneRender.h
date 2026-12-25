extern "C" void VisorPair(void*,UINT,UINT,UINT);
extern "C" bool AAReady(UINT,UINT); extern "C" void AADelivered();
#ifdef SUNLAB
extern "C" void Final136(void*,void*,void*);
#endif
extern "C" void AAFrameSent(LONG64,ULONGLONG,UINT,UINT);
extern "C" bool AAUpscaled(UINT*,UINT*); extern "C" bool AAPublish(void*,void*,void*);
#include "PreparedSceneDepth.h"
#include "PreparedHdrExposure.h"

static void LabelPreparedDeferredLights(ULONGLONG serial);

// CryEngine 3's DX11 dual-render branch uses one prepared scene for both eye passes.
static unsigned int g_sharedScenePairs, g_sharedSceneMisses, g_sharedSceneFlatFrames;

static bool ValidateSharedSceneRenderer(const unsigned char* module)
{
    // Verify the two calls from the stereo branch into the same scene draw, and
    // the stereo object's render target fields before reading any engine data.
    static const unsigned char firstDraw[] = {0xE8,0x7C,0xD9,0xFD,0xFF};
    static const unsigned char secondDraw[] = {0xE8,0xD1,0xD7,0xFD,0xFF};
    static const unsigned char stereoObject[] = {0x48,0x8B,0x89,0xD8,0x0B,0x01,0};
    static const unsigned char eyeTargets[] = {0x48,0x8B,0x49,0x28,0x33,0xD2};
    // CTexture::GetSurfaceView reads the device texture wrapper at +0x28.
    static const unsigned char deviceTexture[] = {0x48,0x8B,0x49,0x28};
    return memcmp(module + 0xEDD1F, firstDraw, sizeof(firstDraw)) == 0 &&
        memcmp(module + 0xEDECA, secondDraw, sizeof(secondDraw)) == 0 &&
        memcmp(module + 0xC0180, stereoObject, sizeof(stereoObject)) == 0 &&
        memcmp(module + 0xEC927, eyeTargets, sizeof(eyeTargets)) == 0 &&
        memcmp(module + 0xF785D, deviceTexture, sizeof(deviceTexture)) == 0;
}

static void* ReadNativeEyeTexture(void* renderer, SIZE_T field)
{
    ULONG_PTR stereo, eye, device, resource;
    if (!SafePeek((unsigned char*)renderer + 0x10BD8, &stereo) || !stereo ||
        !SafePeek((unsigned char*)stereo + field, &eye) || !eye ||
        !SafePeek((unsigned char*)eye + 0x28, &device) || !device ||
        !SafePeek((const void*)device, &resource) || !resource) return NULL;
    void* texture = NULL;
    ((IUnknown*)resource)->QueryInterface(kStereoTexture, &texture);
    return texture;
}

static bool CompatibleSharedEye(const StereoTextureDesc& source, const StereoTextureDesc& other)
{
    const UINT sourceFamily = source.format == 27 || source.format == 29 ? 28 :
        source.format == 90 || source.format == 91 ? 87 : source.format;
    const UINT otherFamily = other.format == 27 || other.format == 29 ? 28 :
        other.format == 90 || other.format == 91 ? 87 : other.format;
    return source.width == other.width && source.height == other.height &&
        sourceFamily == otherFamily && source.samples == 1 && other.samples == 1 &&
        source.arraySize == 1 && other.arraySize == 1;
}

static volatile LONG g_scopeSourceRate;
static volatile LONG64 g_scopeSourcePublishedAt;

static unsigned int PublishedScopeFrameBudget(ULONGLONG now)
{
    const ULONGLONG publishedAt = InterlockedCompareExchange64(&g_scopeSourcePublishedAt, 0, 0);
    if (!publishedAt || publishedAt > now || now - publishedAt > 100) return 0;
    return InterlockedCompareExchange(&g_scopeSourceRate, 0, 0);
}

static void RecordScopeFrameBudget()
{
    static ULONGLONG windowStart;
    static unsigned int frameCount;
    const ULONGLONG now = GetTickCount64();
    const ULONGLONG previous = InterlockedExchange64(&g_scopeSourcePublishedAt, now);
    if (!previous || now - previous > 100)
    {
        InterlockedExchange(&g_scopeSourceRate, 0);
        windowStart = now;
        frameCount = 0;
        return;
    }

    ++frameCount;
    const ULONGLONG elapsed = now - windowStart;
    if (elapsed < 500) return;
    InterlockedExchange(&g_scopeSourceRate, (LONG)(frameCount * 1000 / elapsed));
    windowStart = now;
    frameCount = 0;
}

static void PublishSharedSceneFrame(void* chain, bool world, LONG64 key, ULONGLONG tick, const StereoForearm& arm)
{
    void* backbuffer = NULL;
    if (FAILED(((ChainGetBuffer)(*(void***)chain)[9])(chain, 0, kStereoTexture, &backbuffer)) || !backbuffer)
        return;

    StereoTextureDesc desc;
    ((TextureGetDesc)(*(void***)backbuffer)[10])(backbuffer, &desc);
    if(world && g_stereoFrameContext && !AAReady(desc.width,desc.height)){ReleaseStereoObject(backbuffer);return;}
    const StereoTextureDesc nativeDesc=desc;
    const bool upscaled=world && desc.format==28 && AAUpscaled(&desc.width,&desc.height);
    if (g_stereoFrameInfo && (g_stereoFrameInfo->width != desc.width*2 ||
        g_stereoFrameInfo->height != desc.height || g_stereoFrameInfo->format != desc.format))
    {
        CloseStereoFrame();
        g_stereoFrameAttempted=false;
    }
    if (!g_stereoFrameAttempted)
    {
        g_stereoFrameAttempted = true;
        StereoTextureDesc packed = desc;
        packed.width *= 2;
        if (!OpenStereoFrame(chain, packed, true)) CloseStereoFrame();
    }

    // Open the channel for AAControl first, but never deliver an unevaluated bootstrap pair.
    extern bool AAOutputReady(UINT,UINT,bool);
    if(world && (!AAReady(nativeDesc.width,nativeDesc.height) || !AAOutputReady(desc.width,desc.height,upscaled))){
        ReleaseStereoObject(backbuffer);return;
    }
    void* left = world ? ReadNativeEyeTexture(g_stereoPresentRenderer, 0x28) : backbuffer;
    void* right = world ? ReadNativeEyeTexture(g_stereoPresentRenderer, 0x30) : backbuffer;
    bool copied = false;
    if (g_stereoFrameInfo && left && right &&
        desc.width * 2 == g_stereoFrameInfo->width && desc.height == g_stereoFrameInfo->height &&
        desc.format == g_stereoFrameInfo->format)
    {
        StereoTextureDesc leftDesc, rightDesc;
        ((TextureGetDesc)(*(void***)left)[10])(left, &leftDesc);
        ((TextureGetDesc)(*(void***)right)[10])(right, &rightDesc);
        if (world && !g_sharedScenePairs && !g_sharedSceneMisses)
        {
            char report[190];
            const int size = sprintf(report, "Native eye targets left=%ux%u:%u right=%ux%u:%u backbuffer=%ux%u:%u\n",
                leftDesc.width, leftDesc.height, leftDesc.format, rightDesc.width, rightDesc.height,
                rightDesc.format, desc.width, desc.height, desc.format);
            AppendTextFile("prepared-scene.txt", report, (DWORD)size);
        }

        void** mutex = *(void***)g_stereoFrameMutex;
#ifdef SUNLAB
        if(world) Final136(g_stereoFrameContext,left,right);
#endif
        if (CompatibleSharedEye(leftDesc, nativeDesc) && CompatibleSharedEye(rightDesc, nativeDesc) &&
            ((AcquireStereoKey)mutex[8])(g_stereoFrameMutex, 0, 0) == S_OK)
        {
            typedef void (STDMETHODCALLTYPE* CopyRegion)(void*,void*,UINT,UINT,UINT,UINT,void*,UINT,const void*);
            void** context = *(void***)g_stereoFrameContext;
            const CopyRegion copy = (CopyRegion)context[46];
            if (upscaled) {
                if (!AAPublish(g_stereoFrameTexture,left,right)){
                    ((ReleaseStereoKey)mutex[9])(g_stereoFrameMutex, 0);
                    ReleaseStereoObject(left);ReleaseStereoObject(right);ReleaseStereoObject(backbuffer);
                    return;
                }
            } else {
            copy(g_stereoFrameContext, g_stereoFrameTexture, 0, 0, 0, 0, right, 0, NULL);
            copy(g_stereoFrameContext, g_stereoFrameTexture, 0, desc.width, 0, 0, left, 0, NULL); }
            if(world)VisorPair(g_stereoFrameTexture,desc.width,desc.height,desc.format);
            if(world && sight124::audit){
                static DWORD due;
                if((LONG)(GetTickCount()-due)>=0){
                    due=GetTickCount()+400;
                    char msg[256];int n=sprintf(msg,"reticle key=%I64d camera=%I64d config=%x eyes=%u depth=%u item=%u target=(%.3f %.3f %.3f) uv=(%.5f %.5f)(%.5f %.5f)\n",
                        key,sight124::key,sight124::config,sight124::eyes,sight124::ready,g_rifleSlot.id,
                        sight124::hit[0],sight124::hit[1],sight124::hit[2],
                        sight124::pair[0].b[0],sight124::pair[0].b[1],sight124::pair[1].b[0],sight124::pair[1].b[1]);
                    AppendTextFile("campaign_laser.txt",msg,n);
                }
            }
            if(world && key && sight124::key==key && sight124::ready==3 && sight124::read()==sight124::config){
                const bool drawn=SightDraw124(g_stereoFrameContext,g_stereoFrameTexture,sight124::pair);
                static bool reported;
                if(drawn && !reported){
                    const char msg[]="EA reticle depth and stereo overlay submitted.\n";
                    AppendTextFile("campaign_laser.txt",msg,sizeof(msg)-1);reported=true;
                }
            }
            ((FlushStereoContext)context[111])(g_stereoFrameContext);
            g_stereoFrameInfo->observedEyeTick = tick;
            g_stereoFrameInfo->eyeKey = key;
            g_stereoFrameInfo->forearm = arm;
            ++g_stereoFrameInfo->serial;
            if (world && g_eyeDepthCanLabel) g_eyeDepthSerial = g_stereoFrameInfo->serial;
            if (world) LabelPreparedHdrExposure(g_stereoFrameInfo->serial);
            if (world) LabelPreparedDeferredLights(g_stereoFrameInfo->serial);
            ((ReleaseStereoKey)mutex[9])(g_stereoFrameMutex, 1);
            copied = true;
        }
    }

    if (world)
    {
        if (copied)
        {
            ++g_sharedScenePairs; AADelivered();
            AAFrameSent(key,g_stereoFrameInfo->serial,desc.width,desc.height);
            if (key && CampaignLensEnabled() && !CampaignScopeCropEnabled() && !CampaignScopeFadeEnabled()) RecordScopeFrameBudget();
        }
        else if (++g_sharedSceneMisses == 1 && (!left || !right))
        {
            static const char message[] = "A native eye texture was unavailable at Present.\n";
            AppendTextFile("prepared-scene.txt", message, sizeof(message) - 1);
        }
        ReleaseStereoObject(left);
        ReleaseStereoObject(right);
    }
    else if (copied) ++g_sharedSceneFlatFrames;
    ReleaseStereoObject(backbuffer);
}

static void FinishSharedSceneTrace()
{
    if (!g_sharedSceneActive) return;
    char report[170];
    const int size = sprintf(report, "Native scene pairs published=%u missed=%u flat=%u eye camera calls=%u/%u\n",
        g_sharedScenePairs, g_sharedSceneMisses, g_sharedSceneFlatFrames, g_sharedSceneEyes[0], g_sharedSceneEyes[1]);
    AppendTextFile("prepared-scene.txt", report, (DWORD)size);
}

