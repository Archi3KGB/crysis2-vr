// The two independent draws must use one luminance measurement for both eyes.
// Retail DX11 HDR calls the luminance reduction and then updates an eight-texture exposure ring.
typedef void (*HdrMeterFn)(void*);
static HdrMeterFn g_measureHdrLuminance;
static HdrMeterFn g_updateHdrExposure;
static unsigned char* g_hdrMeterSite;
static unsigned char* g_hdrMeterThunk;
static unsigned int g_hdrSharedPairs;
static unsigned int g_hdrLeftMeasurements;
static unsigned int g_hdrRightMeasurements;
typedef void (*PreparedSceneDraw)(void*, void*, int);
static PreparedSceneDraw g_hdrPreparedDraw;
static unsigned char* g_hdrPreparedSites[2];
static unsigned char* g_hdrPreparedThunk;
static bool g_hdrSharePreparedExposure;
static __declspec(thread) int g_hdrPreparedEye;
static __declspec(thread) bool g_hdrPreparedLeftMeasured;
#include "StereoDecalLists.h"

static const unsigned char kPreparedHdrDraws[2][5] = {
    {0xE8, 0x7C, 0xD9, 0xFD, 0xFF},
    {0xE8, 0xD1, 0xD7, 0xFD, 0xFF}
};

static const unsigned char kDeferredLightCalls[2][5] = {
    {0xE8,0x23,0xB8,0xFF,0xFF},
    {0xE8,0x99,0xAD,0xFF,0xFF}
};
typedef void (*DeferredLightDraw)(void*, const unsigned char*, bool);
static DeferredLightDraw g_preparedDeferredDraw;
static unsigned char* g_preparedDeferredSites[2];
static unsigned char* g_preparedDeferredThunk;
static FILE* g_preparedLightLog;
static bool g_preparedLightsFinished;
static struct PreparedLightStats
{
    unsigned int lights, shadows;
    unsigned __int64 hash, sum;
} g_preparedLightStats[2];

static void LabelPreparedDeferredLights(ULONGLONG serial)
{
    if (!g_preparedLightLog || !g_preparedLightsFinished) return;
    const PreparedLightStats& left = g_preparedLightStats[0];
    const PreparedLightStats& right = g_preparedLightStats[1];
    fprintf(g_preparedLightLog, "%I64u,%u,%u,%u,%u,%016I64X,%016I64X,%016I64X,%016I64X\n",
        serial, left.lights, right.lights, left.shadows, right.shadows,
        left.hash, right.hash, left.sum, right.sum);
    g_preparedLightsFinished = false;
}

static void ObservePreparedDeferredLight(void* deferred, const unsigned char* light, bool castShadow)
{
    if (g_hdrPreparedEye && light)
    {
        PreparedLightStats& stats = g_preparedLightStats[g_hdrPreparedEye - 1];
        ++stats.lights;
        if (castShadow) ++stats.shadows;
        // Color and position/radius fields read by the validated DX11 light pass.
        unsigned __int64 hash = 14695981039346656037ULL;
        static const unsigned int offsets[] = {0x110,0x114,0x118,0x130,0x134,0x138,0x148,0x14C,0x190};
        for (int i = 0; i < _countof(offsets); ++i)
        {
            unsigned int field;
            memcpy(&field, light + offsets[i], sizeof(field));
            hash = (hash ^ field) * 1099511628211ULL;
        }
        stats.hash ^= hash;
        stats.sum += hash;
    }
    g_preparedDeferredDraw(deferred, light, castShadow);
}

static const unsigned char kOriginalHdrMeter[] = {
    0x48, 0x8B, 0xCE, 0xE8, 0x8A, 0xD5, 0xFF, 0xFF,
    0x48, 0x8B, 0xCE, 0xE8, 0x32, 0xDF, 0xFF, 0xFF
};

static void UpdateSharedHdrMeter(void* hdr)
{
    if ((g_dualPass == 2 && g_dualThread == GetCurrentThreadId()) ||
        (g_hdrSharePreparedExposure && g_hdrPreparedEye == 2 && g_hdrPreparedLeftMeasured))
    {
        ++g_hdrSharedPairs;
        return;
    }
    g_measureHdrLuminance(hdr);
    g_updateHdrExposure(hdr);
    if (g_hdrPreparedEye == 1)
    {
        g_hdrPreparedLeftMeasured = true;
        ++g_hdrLeftMeasurements;
    }
    else if (g_hdrPreparedEye == 2) ++g_hdrRightMeasurements;
    else if (g_dualPass == 1 && g_dualThread == GetCurrentThreadId()) ++g_hdrLeftMeasurements;
}

extern "C" void AABegin(void*,int); extern "C" void AAEnd();
// Same render-thread IConsole access as the native VR near-geometry control.
// q_ShaderPostProcess=1 merges blur at half size. At 3 the object vector
// and standalone blur passes are available independently of the user's spec.
extern "C" bool AAConfigurePost(bool temporal,float* seen){
    static bool owned=false;
    static float saved=0;
    void* quality=CampaignRenderVariable("q_ShaderPostProcess");
    void* motion=CampaignRenderVariable("r_MotionBlur");
    void* shutter=CampaignRenderVariable("r_MotionBlurShutterSpeed");
    if(!quality || !motion || !shutter)return false;
    auto read=[](void* v){return ((float (*)(void*))(*(void***)v)[3])(v);};
    auto set=[&](void* v,float x){
        if(read(v)!=x)((void (*)(void*,float))(*(void***)v)[6])(v,x);
        return read(v)==x;
    };
    float q=read(quality);seen[0]=q;
    if(owned && q!=3.f)owned=false; // graphics profile or level reset
    bool ok=true;
    if(temporal && q!=3.f){
        saved=q;owned=set(quality,3.f);ok=owned;
    }
    if(temporal && ok){
        ok=set(shutter,2.f) && set(motion,2.f);
    }
    if(!temporal || !ok){
        bool noBlur=set(motion,0.f);
        bool noShutter=set(shutter,0.f);
        if(owned && read(quality)==3.f && set(quality,saved))owned=false;
        ok=ok && noBlur && noShutter;
    }
    seen[1]=read(quality);seen[2]=read(motion);seen[3]=read(shutter);
    return ok;
}
static void ObservePreparedHdrDraw(void* renderer, void* state, int flags)
{
    const int eye = _ReturnAddress() == g_hdrPreparedSites[0] + 5 ? 1 : 2;
    const int previous = g_hdrPreparedEye;
    g_hdrPreparedEye = CampaignPresentationIsFlat() ? 0 : eye;
    if (eye == 1) g_hdrPreparedLeftMeasured = false;
    if(g_hdrPreparedEye==1) SynchronizeNativeTargets(renderer);
    if (g_preparedLightLog && eye == 1)
    {
        memset(g_preparedLightStats, 0, sizeof(g_preparedLightStats));
        g_preparedLightsFinished = false;
    }
    CapturePreparedHdrExposure(g_hdrPreparedEye, true);
    AABegin(g_stereoFrameContext,g_hdrPreparedEye);
    g_stereoDecalPair.visit(g_rendererProbeModule,renderer,g_hdrPreparedEye,false);
    g_hdrPreparedDraw(renderer, state, flags);
    g_stereoDecalPair.visit(g_rendererProbeModule,renderer,g_hdrPreparedEye,true);
    AAEnd();
    if (g_hdrPreparedEye && sight124::key && g_stereoFrameContext &&
        (sight124::eyes & (1<<(eye-1))) && g_stereoPresentModule)
    {
        ULONG_PTR tex=0,wrap=0,res=0;
        if(SafePeek(g_stereoPresentModule+0x3D7770,&tex) && tex &&
           SafePeek((unsigned char*)tex+0x28,&wrap) && wrap &&
           SafePeek((const void*)wrap,&res) && res &&
           SightDepth124(g_stereoFrameContext,(void*)res,eye-1,&sight124::pair[eye-1]))
            sight124::ready|=1<<(eye-1);
    }
    CapturePreparedHdrExposure(g_hdrPreparedEye, false);
    if (g_preparedLightLog && g_hdrPreparedEye == 2) g_preparedLightsFinished = true;
    g_hdrPreparedEye = previous;
}

static void RestorePreparedCallPair(unsigned char** sites, unsigned char* thunk,
    const unsigned char (&original)[2][5])
{
    bool restored = true;
    for (int eye = 0; eye < 2; ++eye)
    {
        if (sites[eye] && !WriteBytes(sites[eye], original[eye], sizeof(original[eye])))
            restored = false;
    }
    if (restored && thunk) VirtualFree(thunk, 0, MEM_RELEASE);
}

static bool InstallPreparedCallPair(unsigned char* first, unsigned char* second,
    const unsigned char (&original)[2][5], ULONG_PTR target, unsigned char** installed, unsigned char*& thunk)
{
    unsigned char* sites[] = {first, second};
    if (memcmp(first, original[0], 5) || memcmp(second, original[1], 5)) return false;
    thunk = AllocCaveNear(first);
    if (!thunk) return false;
    unsigned char jump[] = {0x48, 0xB8, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xE0};
    memcpy(jump + 2, &target, sizeof(target));
    if (!WriteBytes(thunk, jump, sizeof(jump))) return false;
    for (int eye = 0; eye < 2; ++eye)
    {
        const LONGLONG displacement = (LONGLONG)(ULONG_PTR)thunk - (LONGLONG)(ULONG_PTR)(sites[eye] + 5);
        if (displacement < -2147483647LL - 1 || displacement > 2147483647LL) return false;
        unsigned char call[5] = {0xE8};
        const LONG relative = (LONG)displacement;
        memcpy(call + 1, &relative, sizeof(relative));
        if (!WriteBytes(sites[eye], call, sizeof(call))) return false;
        installed[eye] = sites[eye];
    }
    return true;
}

static void StopPreparedHdrDraws()
{
    StopPreparedHdrExposure();
    if (g_preparedLightLog) fclose(g_preparedLightLog);
    RestorePreparedCallPair(g_preparedDeferredSites, g_preparedDeferredThunk, kDeferredLightCalls);
    RestorePreparedCallPair(g_hdrPreparedSites, g_hdrPreparedThunk, kPreparedHdrDraws);
}

static void StartSharedHdrMeter()
{
    const char* arguments = GetCommandLineA();
    const bool dual = g_dualCameraActive && strstr(arguments, "-vr-dual-share-hdr");
    g_hdrSharePreparedExposure = g_sharedSceneActive && strstr(arguments, "-vr-prepared-share-hdr");
    const bool prepared = g_hdrSharePreparedExposure ||
        (g_sharedSceneActive && strstr(arguments, "-vr-prepared-trace-hdr"));
    if ((!dual && !prepared) || !g_rendererProbeModule) return;
    unsigned char* module = g_rendererProbeModule;
    unsigned char* site = module + 0x56BFE;
    if (memcmp(site, kOriginalHdrMeter, sizeof(kOriginalHdrMeter))) return;
    unsigned char* thunk = AllocCaveNear(site);
    if (!thunk) return;

    // Keep the original register argument and dispatch through a nearby absolute jump.
    unsigned char jump[] = {0x48, 0xB8, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xE0};
    const ULONG_PTR hook = (ULONG_PTR)UpdateSharedHdrMeter;
    memcpy(jump + 2, &hook, sizeof(hook));
    const LONGLONG displacement = (LONGLONG)(ULONG_PTR)thunk - (LONGLONG)(ULONG_PTR)(site + 8);
    if (displacement < -2147483647LL - 1 || displacement > 2147483647LL ||
        !WriteBytes(thunk, jump, sizeof(jump)))
    {
        VirtualFree(thunk, 0, MEM_RELEASE);
        return;
    }
    unsigned char code[sizeof(kOriginalHdrMeter)];
    memset(code, 0x90, sizeof(code));
    memcpy(code, kOriginalHdrMeter, 4);
    const LONG relative = (LONG)displacement;
    memcpy(code + 4, &relative, sizeof(relative));
    g_measureHdrLuminance = (HdrMeterFn)(module + 0x54190);
    g_updateHdrExposure = (HdrMeterFn)(module + 0x54B40);
    g_hdrPreparedDraw = (PreparedSceneDraw)(module + 0xCB6A0);
    if ((prepared && !InstallPreparedCallPair(module + 0xEDD1F, module + 0xEDECA,
        kPreparedHdrDraws, (ULONG_PTR)ObservePreparedHdrDraw, g_hdrPreparedSites, g_hdrPreparedThunk)) ||
        !WriteBytes(site, code, sizeof(code)))
    {
        StopPreparedHdrDraws();
        VirtualFree(thunk, 0, MEM_RELEASE);
        return;
    }
    g_hdrMeterSite = site;
    g_hdrMeterThunk = thunk;
    if (prepared && strstr(arguments, "-vr-probe-deferred-lights"))
    {
        g_preparedDeferredDraw = (DeferredLightDraw)(module + 0x2EBE0);
        if (InstallPreparedCallPair(module + 0x333B8, module + 0x33E42, kDeferredLightCalls,
            (ULONG_PTR)ObservePreparedDeferredLight, g_preparedDeferredSites, g_preparedDeferredThunk))
        {
            g_preparedLightLog = fopen("eye-deferred-lights.csv", "w");
            if (g_preparedLightLog) fprintf(g_preparedLightLog,
                "serial,leftLights,rightLights,leftShadowed,rightShadowed,leftHash,rightHash,leftSum,rightSum\n");
        }
    }
    static const unsigned char adaptedLuminance[] = {0x48,0x89,0x3D,0x63,0x2A,0x38,0x00};
    if (prepared && strstr(arguments, "-vr-probe-hdr-exposure") &&
        memcmp(module + 0x54BDE, adaptedLuminance, sizeof(adaptedLuminance)) == 0)
    {
        g_preparedExposureLog = fopen("eye-exposure.csv", "w");
        if (g_preparedExposureLog) fprintf(g_preparedExposureLog, "serial,format,leftBits,rightBits\n");
        static const unsigned char scaledTarget[] = {0x48,0x8D,0x05,0xB5,0x4B,0x38,0x00};
        static const unsigned char bloomTarget[] = {0x48,0x8D,0x05,0xDB,0x49,0x38,0x00};
        if (g_preparedExposureLog && strstr(arguments, "-vr-probe-hdr-stages") &&
            memcmp(module + 0x52B4C, scaledTarget, sizeof(scaledTarget)) == 0 &&
            memcmp(module + 0x52CC6, bloomTarget, sizeof(bloomTarget)) == 0)
        {
            g_preparedHdrStagesLog = fopen("eye-hdr-stages.csv", "w");
            if (g_preparedHdrStagesLog) fprintf(g_preparedHdrStagesLog,
                "serial,stage,format,width,height,samples,strong,meanLeft,meanRight,maxDelta\n");
        }
    }
    const char* active = dual || g_hdrSharePreparedExposure ?
        "HDR luminance update shared across the two eye draws.\n" : "Tracing each eye's stock HDR luminance updates.\n";
    AppendTextFile("hdr-meter.txt", active, (DWORD)strlen(active));
}

static void StopSharedHdrMeter()
{
    if (!g_hdrMeterSite) return;
    if (WriteBytes(g_hdrMeterSite, kOriginalHdrMeter, sizeof(kOriginalHdrMeter)))
        VirtualFree(g_hdrMeterThunk, 0, MEM_RELEASE);
    StopPreparedHdrDraws();
    char message[170];
    const int length = sprintf(message, "HDR luminance measurements on left: %u. Right-eye draws reusing exposure: %u.\n",
        g_hdrLeftMeasurements, g_hdrSharedPairs);
    AppendTextFile("hdr-meter.txt", message, (unsigned long)length);
    const int measured = sprintf(message, "HDR luminance measurements on right: %u.\n", g_hdrRightMeasurements);
    AppendTextFile("hdr-meter.txt", message, (unsigned long)measured);
}
