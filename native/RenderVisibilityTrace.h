struct VisibilityStage
{
    unsigned int indexed, indices, draws, maps, readMaps, floatDepthMaps;
    unsigned int queryPolls, queryReady, queryHidden, predicateSets, cameraSets;
    DWORD viewHash, frustumHash, depthHash;
};

struct VisibilityPair
{
    ULONGLONG serial, tick;
    LONG64 key;
    VisibilityStage stages[3];
};

struct VisibilityReadTarget
{
    UINT width, height, format, mapType, stage;
    ULONG_PTR caller;
    unsigned int count;
};

static VisibilityPair g_visibilityPairs[16384], g_visibilityPair;
static VisibilityReadTarget g_visibilityTargets[64];
static unsigned int g_visibilityCount, g_visibilityTargetCount;
static int g_visibilityStage = -1;
static void* g_visibilityContext;
static bool g_visibilityAttempted, g_visibilityEnabled, g_visibilityCvarsLogged;
static const char* g_visibilityOverrideVariable; static bool g_visibilityOverrideApplied;

typedef void (STDMETHODCALLTYPE* VisibilityDrawIndexed)(void*, UINT, UINT, INT);
typedef void (STDMETHODCALLTYPE* VisibilityDraw)(void*, UINT, UINT);
typedef HRESULT (STDMETHODCALLTYPE* VisibilityMap)(void*, void*, UINT, UINT, UINT, void*);
typedef HRESULT (STDMETHODCALLTYPE* VisibilityQueryData)(void*, void*, void*, UINT, UINT);
typedef void (STDMETHODCALLTYPE* VisibilityPredication)(void*, void*, BOOL);

static VisibilityDrawIndexed g_visibilityDrawIndexed;
static VisibilityDraw g_visibilityDraw;
static VisibilityMap g_visibilityMap;
static VisibilityQueryData g_visibilityQueryData;
static VisibilityPredication g_visibilityPredication;
#include "SceneDrawTrace.h"
#include "SceneGpuTrace.h"
static const GUID kVisibilityQuery = {0xd6c00747,0x87b7,0x425e,{0xb8,0x4d,0x44,0xd1,0x08,0x56,0x0a,0xfd}};

static VisibilityStage* CurrentVisibilityStage(void* context)
{
    return context == g_visibilityContext && g_visibilityStage >= 0 && GetCurrentThreadId() == g_dualThread
        ? &g_visibilityPair.stages[g_visibilityStage] : NULL;
}

static void STDMETHODCALLTYPE ObserveVisibilityDrawIndexed(void* context, UINT count, UINT start, INT base)
{
    if (VisibilityStage* stage = CurrentVisibilityStage(context))
    {
        ++stage->indexed;
        stage->indices += count;
    }
    TraceSceneDraw(context, 1, count, start, base, 1, 0, NULL);
    g_visibilityDrawIndexed(context, count, start, base);
}

static void STDMETHODCALLTYPE ObserveVisibilityDraw(void* context, UINT count, UINT start)
{
    if (VisibilityStage* stage = CurrentVisibilityStage(context)) ++stage->draws;
    TraceSceneDraw(context, 2, count, start, 0, 1, 0, NULL);
    g_visibilityDraw(context, count, start);
}

static HRESULT STDMETHODCALLTYPE ObserveVisibilityMap(void* context, void* resource, UINT subresource, UINT type, UINT flags, void* mapped)
{
    const HRESULT result = g_visibilityMap(context, resource, subresource, type, flags, mapped);
    if ((type != 1 && type != 3) || FAILED(result) || !resource) return result;
    VisibilityStage* stage = CurrentVisibilityStage(context);
    if (!stage) return result;
    ++stage->readMaps;
    void* texture = NULL;
    if (FAILED(((IUnknown*)resource)->QueryInterface(kStereoTexture, &texture))) return result;
    StereoTextureDesc desc;
    ((TextureGetDesc)(*(void***)texture)[10])(texture, &desc);
    ReleaseStereoObject(texture);
    if (desc.format == 41) ++stage->floatDepthMaps; // DXGI_FORMAT_R32_FLOAT.
    if (desc.format == 41 && desc.width == 256 && desc.height == 128 && mapped)
    {
        struct MappedDepth { const unsigned char* bytes; UINT pitch, depthPitch; };
        const MappedDepth& depth = *(const MappedDepth*)mapped;
        if (depth.bytes && depth.pitch >= 256 * sizeof(float))
        {
            DWORD hash = 2166136261u;
            for (UINT y = 0; y < 128; ++y)
            {
                const DWORD* row = (const DWORD*)(depth.bytes + y * depth.pitch);
                for (UINT x = 0; x < 256; ++x)
                    hash = (hash ^ row[x]) * 16777619u;
            }
            stage->depthHash = hash;
        }
    }
    const ULONG_PTR caller = (ULONG_PTR)_ReturnAddress() - (ULONG_PTR)g_rendererProbeModule;
    for (unsigned int i = 0; i < g_visibilityTargetCount; ++i)
    {
        VisibilityReadTarget& row = g_visibilityTargets[i];
        if (row.width == desc.width && row.height == desc.height && row.format == desc.format &&
            row.mapType == type && row.stage == (UINT)g_visibilityStage && row.caller == caller)
        {
            ++row.count;
            return result;
        }
    }
    if (g_visibilityTargetCount < _countof(g_visibilityTargets))
    {
        VisibilityReadTarget& row = g_visibilityTargets[g_visibilityTargetCount++];
        row.width = desc.width; row.height = desc.height; row.format = desc.format;
        row.mapType = type; row.stage = (UINT)g_visibilityStage; row.caller = caller; row.count = 1;
    }
    return result;
}

static HRESULT STDMETHODCALLTYPE ObserveVisibilityQuery(void* context, void* async, void* data, UINT bytes, UINT flags)
{
    const HRESULT result = g_visibilityQueryData(context, async, data, bytes, flags);
    VisibilityStage* stage = CurrentVisibilityStage(context);
    if (!stage || !async || (bytes != 4 && bytes != 8)) return result;
    void* query = NULL;
    if (FAILED(((IUnknown*)async)->QueryInterface(kVisibilityQuery, &query))) return result;
    UINT desc[2];
    typedef void (STDMETHODCALLTYPE* GetQueryDesc)(void*, UINT*);
    ((GetQueryDesc)(*(void***)query)[8])(query, desc);
    ReleaseStereoObject(query);
    if (desc[0] != 1 && desc[0] != 5) return result; // Occlusion count or occlusion predicate.
    ++stage->queryPolls;
    if (result == S_OK && data)
    {
        ++stage->queryReady;
        const bool hidden = desc[0] == 1 ? *(const ULONGLONG*)data == 0 : *(const BOOL*)data == FALSE;
        if (hidden) ++stage->queryHidden;
    }
    return result;
}

static void STDMETHODCALLTYPE ObserveVisibilityPredication(void* context, void* predicate, BOOL value)
{
    if (VisibilityStage* stage = CurrentVisibilityStage(context))
        if (predicate) ++stage->predicateSets;
    g_visibilityPredication(context, predicate, value);
}

struct VisibilityHook
{
    int slot;
    void* hook;
    void* original;
};

static VisibilityHook g_visibilityHooks[] =
{
    {12, (void*)ObserveVisibilityDrawIndexed, NULL},
    {13, (void*)ObserveVisibilityDraw, NULL},
    {14, (void*)ObserveVisibilityMap, NULL},
    {29, (void*)ObserveVisibilityQuery, NULL},
    {30, (void*)ObserveVisibilityPredication, NULL},
    {18, (void*)ObserveSceneVertex, NULL},
    {19, (void*)ObserveSceneIndex, NULL},
    {20, (void*)ObserveSceneIndexedInstances, NULL},
    {21, (void*)ObserveSceneInstances, NULL},
    {33, (void*)ObserveSceneTargets, NULL},
    {34, (void*)ObserveSceneTargetsUav, NULL},
    {38, (void*)ObserveSceneAuto, NULL},
    {39, (void*)ObserveSceneIndexedIndirect, NULL},
    {40, (void*)ObserveSceneIndirect, NULL},
    {58, (void*)ObserveSceneCommandList, NULL}
};

static void RestoreVisibilityHooks()
{
    if (!g_visibilityContext) return;
    void** methods = *(void***)g_visibilityContext;
    for (unsigned int i = 0; i < _countof(g_visibilityHooks); ++i)
    {
        VisibilityHook& hook = g_visibilityHooks[i];
        if (hook.original)
            SetCameraProbeSlot((PVOID volatile*)(methods + hook.slot), hook.hook, hook.original);
    }
    ReleaseStereoObject(g_visibilityContext);
}

static void StartVisibilityHooks()
{
    if (g_visibilityAttempted || !g_visibilityEnabled) return;
    g_visibilityAttempted = true;
    void* device = NULL;
    if (!g_stereoPresentChain || FAILED(((ChainGetDevice)(*(void***)g_stereoPresentChain)[7])(g_stereoPresentChain, kStereoDevice, &device)) || !device)
        return;
    ((DeviceGetContext)(*(void***)device)[40])(device, &g_visibilityContext);
    ReleaseStereoObject(device);
    if (!g_visibilityContext) return;
    void** methods = *(void***)g_visibilityContext;
    g_visibilityDrawIndexed = (VisibilityDrawIndexed)methods[12];
    g_visibilityDraw = (VisibilityDraw)methods[13];
    g_visibilityMap = (VisibilityMap)methods[14];
    g_visibilityQueryData = (VisibilityQueryData)methods[29];
    g_visibilityPredication = (VisibilityPredication)methods[30];
    g_sceneSetVertex = (SceneSetVertex)methods[18];
    g_sceneSetIndex = (SceneSetIndex)methods[19];
    g_sceneIndexedInstances = (SceneIndexedInstances)methods[20];
    g_sceneInstances = (SceneInstances)methods[21];
    g_sceneSetTargets = (SceneSetTargets)methods[33];
    g_sceneSetTargetsUav = (SceneSetTargetsUav)methods[34];
    g_sceneAuto = (SceneDrawAuto)methods[38];
    g_sceneIndexedIndirect = (SceneDrawIndirect)methods[39];
    g_sceneIndirect = (SceneDrawIndirect)methods[40];
    g_sceneExecute = (SceneExecuteCommandList)methods[58];
    for (unsigned int i = 0; i < _countof(g_visibilityHooks); ++i)
    {
        VisibilityHook& hook = g_visibilityHooks[i];
        void* original = methods[hook.slot];
        if (!SetCameraProbeSlot((PVOID volatile*)(methods + hook.slot), original, hook.hook))
        {
            RestoreVisibilityHooks();
            return;
        }
        hook.original = original;
    }
    const char line[] = "Visibility trace attached to the game D3D11 immediate context.\n";
    AppendTextFile("visibility-trace.txt", line, sizeof(line) - 1);
}

static DWORD VisibilityHash(const void* memory, unsigned int bytes)
{
    const unsigned char* data = (const unsigned char*)memory;
    DWORD hash = 2166136261u;
    for (unsigned int i = 0; i < bytes; ++i)
        hash = (hash ^ data[i]) * 16777619u;
    return hash;
}

static void CaptureVisibilityCamera(const float* camera)
{
    if (!g_visibilityEnabled || g_visibilityStage < 0) return;
    VisibilityStage& stage = g_visibilityPair.stages[g_visibilityStage];
    stage.viewHash = VisibilityHash(camera, 30 * sizeof(float));
    stage.frustumHash = VisibilityHash((const unsigned char*)camera + 0x78, 0x1F8 - 0x78);
    stage.cameraSets = InterlockedCompareExchange(&g_cameraCalls, 0, 0);
}

static void BeginVisibilityPair()
{
    if (!g_visibilityEnabled) return;
    StartVisibilityHooks();
    memset(&g_visibilityPair, 0, sizeof(g_visibilityPair));
    g_visibilityStage = 0;
    BeginSceneDrawPair();
}

static void PublishVisibilityPair(bool copied)
{
    if (!g_visibilityEnabled) return;
    MarkSceneGpuPair(copied);
    PublishSceneDrawPair(copied);
    g_visibilityStage = -1;
    if (copied && g_stereoFrameInfo && g_visibilityCount < _countof(g_visibilityPairs))
    {
        g_visibilityPair.serial = g_stereoFrameInfo->serial;
        g_visibilityPair.tick = GetTickCount64();
        g_visibilityPair.key = g_dualKey;
        g_visibilityPairs[g_visibilityCount++] = g_visibilityPair;
    }
}

static float ReadVisibilityVariable(const char* name)
{
    void* variable = CampaignRenderVariable(name);
    if (!variable) return -1.0f;
    typedef float (*ReadFloat)(void*);
    return ((ReadFloat)(*(void***)variable)[3])(variable);
}

static void CheckVisibilityVariables()
{
    if (!g_visibilityEnabled) return;
    if (g_visibilityOverrideVariable && !g_visibilityOverrideApplied && g_dualPairs >= 60)
    {
        void* variable = CampaignRenderVariable(g_visibilityOverrideVariable);
        if (variable)
        {
            typedef float (*ReadFloat)(void*);
            typedef void (*WriteFloat)(void*, float);
            void** methods = *(void***)variable;
            const ReadFloat read = (ReadFloat)methods[3];
            const WriteFloat write = (WriteFloat)methods[6];
            const float before = read(variable);
            write(variable, 0.0f);
            const float after = read(variable);
            char check[150];
            int count = sprintf(check, "%s diagnostic: %.0f -> %.0f.\n", g_visibilityOverrideVariable, before, after);
            AppendTextFile("visibility-trace.txt", check, (unsigned long)count);
            g_visibilityOverrideApplied = true;
        }
    }
    if (g_visibilityCvarsLogged || g_dualPairs < 120) return;
    g_visibilityCvarsLogged = true;
    char note[220];
    int length = sprintf(note, "Active CVars: e_CoverageBuffer=%.0f e_CoverageBufferReproj=%.0f e_HwOcclusionCullingObjects=%.0f r_ConditionalRendering=%.0f\n",
        ReadVisibilityVariable("e_CoverageBuffer"), ReadVisibilityVariable("e_CoverageBufferReproj"),
        ReadVisibilityVariable("e_HwOcclusionCullingObjects"), ReadVisibilityVariable("r_ConditionalRendering"));
    AppendTextFile("visibility-trace.txt", note, (unsigned long)length);
}

static void FinishVisibilityTrace()
{
    if (!g_visibilityEnabled) return;
    FinishSceneGpu();
    RestoreVisibilityHooks();
    FinishSceneDrawTrace();
    FILE* file = fopen("visibility-pairs.csv", "w");
    if (!file) return;
    fprintf(file, "serial,tick,eyeKey,stage,viewHash,frustumHash,cameraSets,drawIndexed,indices,draw,readMaps,r32FloatReadMaps,occlusionPolls,occlusionReady,occlusionZero,activePredicates,depthHash\n");
    for (unsigned int i = 0; i < g_visibilityCount; ++i)
    {
        const VisibilityPair& pair = g_visibilityPairs[i];
        for (int stage = 0; stage < 3; ++stage)
        {
            const VisibilityStage& s = pair.stages[stage];
            fprintf(file, "%I64u,%I64u,%I64d,%s,%08lX,%08lX,%u,%u,%u,%u,%u,%u,%u,%u,%u,%u,%08lX\n",
                pair.serial, pair.tick, pair.key, stage == 0 ? "first" : stage == 1 ? "between" : "second",
                s.viewHash, s.frustumHash, s.cameraSets, s.indexed, s.indices, s.draws,
                s.readMaps, s.floatDepthMaps, s.queryPolls, s.queryReady, s.queryHidden, s.predicateSets, s.depthHash);
        }
    }
    fclose(file);
    file = fopen("visibility-read-targets.csv", "w");
    if (!file) return;
    fprintf(file, "stage,width,height,dxgiFormat,mapType,callerRva,count\n");
    for (unsigned int i = 0; i < g_visibilityTargetCount; ++i)
    {
        const VisibilityReadTarget& row = g_visibilityTargets[i];
        fprintf(file, "%s,%u,%u,%u,%u,%p,%u\n", row.stage == 0 ? "first" : row.stage == 1 ? "between" : "second",
            row.width, row.height, row.format, row.mapType, (void*)row.caller, row.count);
    }
    fclose(file);
}