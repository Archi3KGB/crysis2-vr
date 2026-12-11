struct SceneDraw
{
    ULONGLONG signature;
    UINT elements;
    UINT type;
};

struct SceneDrawPair
{
    ULONGLONG serial;
    unsigned int firstStart, firstCount, secondStart, secondCount;
};

static SceneDraw g_sceneDraws[4 * 1024 * 1024];
static SceneDrawPair g_sceneDrawPairs[2048];
static unsigned int g_sceneDrawCount, g_sceneDrawPairCount, g_sceneDrawOverflow;
static unsigned int g_scenePairStart, g_sceneSecondStart;
static bool g_sceneDrawEnabled, g_scenePairActive;
static ULONGLONG g_sceneEnd, g_sceneNextTrigger;
static void* g_sceneIndex;
static UINT g_sceneIndexFormat, g_sceneIndexOffset;
static void* g_sceneVertex;
static UINT g_sceneVertexStride, g_sceneVertexOffset;
static void* g_sceneDepth;
static UINT g_sceneDepthKind;
static bool g_sceneDepthChecked;

typedef void (STDMETHODCALLTYPE* SceneSetVertex)(void*, UINT, UINT, void* const*, const UINT*, const UINT*);
typedef void (STDMETHODCALLTYPE* SceneSetIndex)(void*, void*, UINT, UINT);
typedef void (STDMETHODCALLTYPE* SceneIndexedInstances)(void*, UINT, UINT, UINT, INT, UINT);
typedef void (STDMETHODCALLTYPE* SceneInstances)(void*, UINT, UINT, UINT, UINT);
typedef void (STDMETHODCALLTYPE* SceneSetTargets)(void*, UINT, void* const*, void*);
typedef void (STDMETHODCALLTYPE* SceneSetTargetsUav)(void*, UINT, void* const*, void*, UINT, UINT, void* const*, const UINT*);
typedef void (STDMETHODCALLTYPE* SceneDrawAuto)(void*);
typedef void (STDMETHODCALLTYPE* SceneDrawIndirect)(void*, void*, UINT);
typedef void (STDMETHODCALLTYPE* SceneExecuteCommandList)(void*, void*, BOOL);

static SceneSetVertex g_sceneSetVertex;
static SceneSetIndex g_sceneSetIndex;
static SceneIndexedInstances g_sceneIndexedInstances;
static SceneInstances g_sceneInstances;
static SceneSetTargets g_sceneSetTargets;
static SceneSetTargetsUav g_sceneSetTargetsUav;
static SceneDrawAuto g_sceneAuto;
static SceneDrawIndirect g_sceneIndexedIndirect, g_sceneIndirect;
static SceneExecuteCommandList g_sceneExecute;

static bool SceneContext(void* context)
{
    return g_sceneDrawEnabled && context == g_visibilityContext && GetCurrentThreadId() == g_dualThread;
}

static void SetSceneDepth(void* depth)
{
    if (g_sceneDepth == depth) return;
    g_sceneDepth = depth;
    g_sceneDepthChecked = false;
}

static UINT SceneDepthKind()
{
    if (g_sceneDepthChecked) return g_sceneDepthKind;
    g_sceneDepthChecked = true;
    g_sceneDepthKind = 0;
    if (!g_sceneDepth) return 0;
    typedef void (STDMETHODCALLTYPE* ViewGetResource)(void*, void**);
    void* resource = NULL;
    ((ViewGetResource)(*(void***)g_sceneDepth)[7])(g_sceneDepth, &resource);
    if (!resource) return 0;
    void* texture = NULL;
    if (SUCCEEDED(((IUnknown*)resource)->QueryInterface(kStereoTexture, &texture)) && texture)
    {
        StereoTextureDesc desc;
        ((TextureGetDesc)(*(void***)texture)[10])(texture, &desc);
        g_sceneDepthKind = desc.width >= 1120 && desc.width <= 1184 &&
            desc.height >= 1260 && desc.height <= 1312 ? 1 : 2;
        ReleaseStereoObject(texture);
    }
    ReleaseStereoObject(resource);
    return g_sceneDepthKind;
}

static void TraceSceneDraw(void* context, UINT type, UINT count, UINT start, INT base, UINT instances, UINT instanceStart, void* indirect)
{
    if (!g_scenePairActive || g_visibilityStage < 0 || g_visibilityStage == 1 || !SceneContext(context)) return;
    if (g_sceneDrawCount >= _countof(g_sceneDraws))
    {
        ++g_sceneDrawOverflow;
        return;
    }
    // The buffer slices and draw arguments identify a submitted mesh slice within this run.
    const ULONGLONG fields[] = { type, count, start, (UINT)base, instances, instanceStart,
        (ULONG_PTR)g_sceneIndex, g_sceneIndexFormat, g_sceneIndexOffset,
        (ULONG_PTR)g_sceneVertex, g_sceneVertexStride, g_sceneVertexOffset, (ULONG_PTR)indirect };
    ULONGLONG hash = 14695981039346656037ull;
    for (unsigned int i = 0; i < _countof(fields); ++i)
        hash = (hash ^ fields[i]) * 1099511628211ull;
    SceneDraw& draw = g_sceneDraws[g_sceneDrawCount++];
    draw.signature = hash;
    draw.elements = count;
    draw.type = type | (SceneDepthKind() << 8);
}

static void STDMETHODCALLTYPE ObserveSceneVertex(void* context, UINT start, UINT count, void* const* buffers, const UINT* strides, const UINT* offsets)
{
    if (start == 0 && count && SceneContext(context))
    {
        g_sceneVertex = buffers ? buffers[0] : NULL;
        g_sceneVertexStride = strides ? strides[0] : 0;
        g_sceneVertexOffset = offsets ? offsets[0] : 0;
    }
    g_sceneSetVertex(context, start, count, buffers, strides, offsets);
}

static void STDMETHODCALLTYPE ObserveSceneIndex(void* context, void* buffer, UINT format, UINT offset)
{
    if (SceneContext(context))
    {
        g_sceneIndex = buffer;
        g_sceneIndexFormat = format;
        g_sceneIndexOffset = offset;
    }
    g_sceneSetIndex(context, buffer, format, offset);
}

static void STDMETHODCALLTYPE ObserveSceneIndexedInstances(void* c, UINT count, UINT instances, UINT start, INT base, UINT firstInstance)
{
    TraceSceneDraw(c, 3, count, start, base, instances, firstInstance, NULL);
    g_sceneIndexedInstances(c, count, instances, start, base, firstInstance);
}

static void STDMETHODCALLTYPE ObserveSceneInstances(void* c, UINT count, UINT instances, UINT start, UINT firstInstance)
{
    TraceSceneDraw(c, 4, count, start, 0, instances, firstInstance, NULL);
    g_sceneInstances(c, count, instances, start, firstInstance);
}

static void STDMETHODCALLTYPE ObserveSceneTargets(void* c, UINT count, void* const* targets, void* depth)
{
    if (SceneContext(c)) SetSceneDepth(depth);
    g_sceneSetTargets(c, count, targets, depth);
}

static void STDMETHODCALLTYPE ObserveSceneTargetsUav(void* c, UINT count, void* const* targets, void* depth, UINT start, UINT uavs, void* const* views, const UINT* initial)
{
    if (count != 0xffffffff && SceneContext(c)) SetSceneDepth(depth);
    g_sceneSetTargetsUav(c, count, targets, depth, start, uavs, views, initial);
}

static void STDMETHODCALLTYPE ObserveSceneAuto(void* c)
{
    TraceSceneDraw(c, 5, 0, 0, 0, 0, 0, NULL);
    g_sceneAuto(c);
}

static void STDMETHODCALLTYPE ObserveSceneIndexedIndirect(void* c, void* buffer, UINT offset)
{
    TraceSceneDraw(c, 6, 0, offset, 0, 0, 0, buffer);
    g_sceneIndexedIndirect(c, buffer, offset);
}

static void STDMETHODCALLTYPE ObserveSceneIndirect(void* c, void* buffer, UINT offset)
{
    TraceSceneDraw(c, 7, 0, offset, 0, 0, 0, buffer);
    g_sceneIndirect(c, buffer, offset);
}

static void STDMETHODCALLTYPE ObserveSceneCommandList(void* c, void* list, BOOL restore)
{
    TraceSceneDraw(c, 8, 0, 0, 0, 0, 0, list);
    g_sceneExecute(c, list, restore);
}

static void BeginSceneDrawPair()
{
    if (!g_sceneDrawEnabled) return;
    if (g_scenePairActive) g_sceneDrawCount = g_scenePairStart;
    const ULONGLONG now = GetTickCount64();
    if (!g_sceneEnd && now >= g_sceneNextTrigger)
    {
        g_sceneNextTrigger = now + 100;
        if (GetFileAttributesA("geometry-trace.start") != INVALID_FILE_ATTRIBUTES)
        {
            g_sceneEnd = now + 27000;
            const char line[] = "Detailed scene draw window opened.\n";
            AppendTextFile("visibility-trace.txt", line, sizeof(line) - 1);
        }
    }
    g_scenePairActive = g_sceneEnd && now < g_sceneEnd && g_sceneDrawPairCount < _countof(g_sceneDrawPairs);
    g_scenePairStart = g_sceneSecondStart = g_sceneDrawCount;
}

static void PublishSceneDrawPair(bool copied)
{
    if (!g_scenePairActive) return;
    if (copied && g_stereoFrameInfo)
    {
        SceneDrawPair& pair = g_sceneDrawPairs[g_sceneDrawPairCount++];
        pair.serial = g_stereoFrameInfo->serial;
        pair.firstStart = g_scenePairStart;
        pair.firstCount = g_sceneSecondStart - g_scenePairStart;
        pair.secondStart = g_sceneSecondStart;
        pair.secondCount = g_sceneDrawCount - g_sceneSecondStart;
    }
    else g_sceneDrawCount = g_scenePairStart;
    g_scenePairActive = false;
}

static void FinishSceneDrawTrace()
{
    if (!g_sceneDrawEnabled) return;
    FILE* file = fopen("scene-draws.bin", "wb");
    if (file)
    {
        fwrite(&g_sceneDrawPairCount, sizeof(g_sceneDrawPairCount), 1, file);
        fwrite(&g_sceneDrawCount, sizeof(g_sceneDrawCount), 1, file);
        fwrite(g_sceneDrawPairs, sizeof(SceneDrawPair), g_sceneDrawPairCount, file);
        fwrite(g_sceneDraws, sizeof(SceneDraw), g_sceneDrawCount, file);
        fclose(file);
    }
    char note[160];
    const int count = sprintf(note, "Detailed scene draw trace saved %u pairs and %u draws. Overflow: %u.\n",
        g_sceneDrawPairCount, g_sceneDrawCount, g_sceneDrawOverflow);
    AppendTextFile("visibility-trace.txt", note, (unsigned long)count);
}