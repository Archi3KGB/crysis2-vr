struct SceneGpuStatistics
{
    ULONGLONG vertices, primitives, vertexInvocations, geometryInvocations, geometryPrimitives;
    ULONGLONG clipInvocations, clipPrimitives, pixelInvocations, hullInvocations, domainInvocations, computeInvocations;
};
C_ASSERT(sizeof(SceneGpuStatistics) == 88);

struct SceneGpuQuery
{
    void* query[2];
    bool ended[2], ready[2];
    bool inUse;
    ULONGLONG serial;
    SceneGpuStatistics values[2];
};

struct SceneGpuPair
{
    ULONGLONG serial;
    SceneGpuStatistics values[2];
};

static SceneGpuQuery g_sceneGpuSlots[64];
static SceneGpuPair g_sceneGpuPairs[2048];
static unsigned int g_sceneGpuPairCount, g_sceneGpuMiss, g_sceneGpuCreateFailures;
static SceneGpuQuery* g_sceneGpuActive;
static bool g_sceneGpuTried, g_sceneGpuEnabled, g_sceneGpuActiveBegun[2];

typedef void (STDMETHODCALLTYPE* SceneGpuDevice)(void*, void**);
typedef HRESULT (STDMETHODCALLTYPE* SceneGpuCreate)(void*, const UINT*, void**);
typedef void (STDMETHODCALLTYPE* SceneGpuMarker)(void*, void*);

static void PollSceneGpu()
{
    if (!g_sceneGpuEnabled || !g_visibilityContext) return;
    for (unsigned int i = 0; i < _countof(g_sceneGpuSlots); ++i)
    {
        SceneGpuQuery& slot = g_sceneGpuSlots[i];
        if (!slot.inUse || &slot == g_sceneGpuActive) continue;
        bool pending = false;
        for (int eye = 0; eye < 2; ++eye)
        {
            if (!slot.ended[eye] || slot.ready[eye]) continue;
            const HRESULT result = g_visibilityQueryData(g_visibilityContext, slot.query[eye],
                &slot.values[eye], sizeof(SceneGpuStatistics), 1); // DONOTFLUSH
            if (result == S_OK) slot.ready[eye] = true;
            else if (result == S_FALSE) pending = true;
            else ++g_sceneGpuMiss;
        }
        if (pending) continue;
        if (slot.serial && slot.ready[0] && slot.ready[1] && g_sceneGpuPairCount < _countof(g_sceneGpuPairs))
        {
            SceneGpuPair& row = g_sceneGpuPairs[g_sceneGpuPairCount++];
            row.serial = slot.serial;
            memcpy(row.values, slot.values, sizeof(row.values));
        }
        slot.inUse = false;
    }
}

static void OpenSceneGpuQueries()
{
    if (g_sceneGpuTried || !g_sceneGpuEnabled || !g_visibilityContext) return;
    g_sceneGpuTried = true;
    void* device = NULL;
    ((SceneGpuDevice)(*(void***)g_visibilityContext)[3])(g_visibilityContext, &device);
    if (!device) return;
    const SceneGpuCreate create = (SceneGpuCreate)(*(void***)device)[24];
    const UINT desc[] = {4, 0}; // D3D11_QUERY_PIPELINE_STATISTICS
    for (unsigned int i = 0; i < _countof(g_sceneGpuSlots); ++i)
    {
        SceneGpuQuery& slot = g_sceneGpuSlots[i];
        for (int eye = 0; eye < 2; ++eye)
            if (FAILED(create(device, desc, &slot.query[eye])) || !slot.query[eye]) ++g_sceneGpuCreateFailures;
    }
    ReleaseStereoObject(device);
}

static void BeginSceneGpu(int eye)
{
    if (!g_sceneGpuEnabled || !g_scenePairActive || !g_visibilityContext) return;
    if (eye == 0)
    {
        OpenSceneGpuQueries();
        PollSceneGpu();
        for (unsigned int i = 0; i < _countof(g_sceneGpuSlots); ++i)
        {
            SceneGpuQuery& slot = g_sceneGpuSlots[i];
            if (!slot.inUse && slot.query[0] && slot.query[1])
            {
                slot.inUse = true; slot.serial = 0;
                memset(slot.ready, 0, sizeof(slot.ready));
                memset(slot.ended, 0, sizeof(slot.ended));
                g_sceneGpuActive = &slot;
                break;
            }
        }
        memset(g_sceneGpuActiveBegun, 0, sizeof(g_sceneGpuActiveBegun));
        if (!g_sceneGpuActive) ++g_sceneGpuMiss;
    }
    if (!g_sceneGpuActive) return;
    ((SceneGpuMarker)(*(void***)g_visibilityContext)[27])(g_visibilityContext, g_sceneGpuActive->query[eye]);
    g_sceneGpuActiveBegun[eye] = true;
}

static void EndSceneGpu(int eye)
{
    if (!g_sceneGpuActive || !g_sceneGpuActiveBegun[eye] || g_sceneGpuActive->ended[eye]) return;
    ((SceneGpuMarker)(*(void***)g_visibilityContext)[28])(g_visibilityContext, g_sceneGpuActive->query[eye]);
    g_sceneGpuActive->ended[eye] = true;
}

static void MarkSceneGpuPair(bool copied)
{
    if (!g_sceneGpuActive) return;
    EndSceneGpu(0);
    EndSceneGpu(1);
    if (copied && g_stereoFrameInfo) g_sceneGpuActive->serial = g_stereoFrameInfo->serial;
    g_sceneGpuActive = NULL;
}

static void FinishSceneGpu()
{
    if (!g_sceneGpuEnabled) return;
    MarkSceneGpuPair(false);
    PollSceneGpu();
    for (unsigned int i = 0; i < _countof(g_sceneGpuSlots); ++i)
        for (int eye = 0; eye < 2; ++eye)
            ReleaseStereoObject(g_sceneGpuSlots[i].query[eye]);
    FILE* file = fopen("scene-gpu.csv", "w");
    if (file)
    {
        fprintf(file, "serial,order,vertices,primitives,vertexInvocations,clipInvocations,clipPrimitives,pixelInvocations\n");
        for (unsigned int i = 0; i < g_sceneGpuPairCount; ++i)
        {
            const SceneGpuPair& pair = g_sceneGpuPairs[i];
            for (int eye = 0; eye < 2; ++eye)
            {
                const SceneGpuStatistics& s = pair.values[eye];
                fprintf(file, "%I64u,%s,%I64u,%I64u,%I64u,%I64u,%I64u,%I64u\n", pair.serial, eye ? "second" : "first",
                    s.vertices, s.primitives, s.vertexInvocations, s.clipInvocations, s.clipPrimitives, s.pixelInvocations);
            }
        }
        fclose(file);
    }
    char note[154];
    const int count = sprintf(note, "GPU pipeline queries: %u resolved pairs, %u missing, %u create failures.\n",
        g_sceneGpuPairCount, g_sceneGpuMiss, g_sceneGpuCreateFailures);
    AppendTextFile("visibility-trace.txt", note, (unsigned long)count);
}