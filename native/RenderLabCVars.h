struct RenderLabCVar
{
    const char* name;
    float minimum, maximum;
};

static const RenderLabCVar kRenderLabCVars[] =
{
    {"e_CoverageBuffer", 0, 1},
    {"e_CoverageBufferReproj", 0, 2},
    {"e_CoverageBufferTerrain", 0, 1},
    {"e_CoverageBufferTerrainExpand", 0, 2},
    {"e_TerrainOcclusionCulling", 0, 1},
    {"e_StatObjBufferRenderTasks", 0, 1},
    {"r_DeferredShadingScissor", 0, 1},
    {"r_DeferredDecals", 0, 3},
    {"g_radialBlur", 0, 1},
    {"r_DepthOfField", 0, 2},
    {"r_HDRRendering", 0, 1},
    {"r_HUDHitEffect", 0, 4},
    {"r_HDRGrainAmount", 0, 1},
    {"r_SSAO", 0, 3},
    {"r_ssdo", 0, 2},
    {"r_PostProcessEffects", 0, 1},
    {"e_Particles", 0, 1},
    {"e_ParticlesLights", 0, 1},
    {"e_DynamicLightsFrameIdVisTest", 0, 1},
    {"r_DeferredShadingLightVolumes", 0, 1},
    {"r_DeferredShadingDepthBoundsTest", 0, 1},
    {"e_DynamicLights", 0, 1},
    {"e_DynamicLightsForceDeferred", 0, 1},
    {"r_HDRBloomMul", 0, 4},
    {"r_sunshafts", 0, 2},
    {"r_Flares", 0, 1},
    {"e_Shadows", 0, 1},
    {"e_ShadowsCastViewDistRatioLights", 0, 2}
};
static bool g_renderLabEnabled;
static ULONGLONG g_renderLabNext;
static FILETIME g_renderLabSettingsTime;

static void PollRenderLabCVars()
{
    if (!g_renderLabEnabled) return;
    const ULONGLONG now = GetTickCount64();
    if (now < g_renderLabNext) return;
    g_renderLabNext = now + 350;
    WIN32_FILE_ATTRIBUTE_DATA info;
    if (!GetFileAttributesExA("render-lab.engine.txt", GetFileExInfoStandard, &info) ||
        CompareFileTime(&g_renderLabSettingsTime, &info.ftLastWriteTime) == 0 ||
        info.nFileSizeHigh || info.nFileSizeLow > 4096) return;
    FILE* settings = fopen("render-lab.engine.txt", "r");
    if (!settings) return;
    bool retry = false;
    char line[160];
    while (fgets(line, sizeof(line), settings))
    {
        char name[65], excess[4];
        float requested;
        char argument[32];
        if (sscanf(line, " %64s %31s %3s", name, argument, excess) != 2) continue;
        const bool query = strcmp(argument, "?") == 0;
        if (!query && sscanf(argument, "%f%3s", &requested, excess) != 1) continue;
        if (!query && (!_stricmp(name, "same_camera") || !_stricmp(name, "reverse_draw_order")) &&
            (requested == 0.0f || requested == 1.0f))
        {
            bool& option = _stricmp(name, "same_camera") ? g_dualRightFirst :
                g_sharedSceneActive ? g_sharedSceneSameCamera : g_dualSameCamera;
            const int before = option ? 1 : 0;
            option = requested == 1.0f;
            char report[190];
            const int count = sprintf(report, "%I64u %s previous=%d requested=%.0f active=%d\n",
                now, name, before, requested, option ? 1 : 0);
            AppendTextFile("render-lab.engine.log", report, (unsigned long)count);
            continue;
        }
        for (unsigned int i = 0; i < _countof(kRenderLabCVars); ++i)
        {
            const RenderLabCVar& setting = kRenderLabCVars[i];
            const bool fractional = !_stricmp(setting.name, "r_HDRGrainAmount") || !_stricmp(setting.name, "r_HDRBloomMul") ||
                !_stricmp(setting.name, "e_ShadowsCastViewDistRatioLights") ||
                !_stricmp(setting.name, "e_CoverageBufferTerrainExpand");
            if (_stricmp(name, setting.name) || (!query && (!(requested >= setting.minimum && requested <= setting.maximum) ||
                (!fractional && requested != floor(requested))))) continue;
            void* variable = CampaignRenderVariable(setting.name);
            if (!variable) { retry = true; break; }
            typedef float (*ReadFloat)(void*);
            typedef void (*WriteFloat)(void*, float);
            void** methods = *(void***)variable;
            const ReadFloat read = (ReadFloat)methods[3];
            const WriteFloat write = (WriteFloat)methods[6];
            const float before = read(variable);
            if (query) requested = before;
            else if (before != requested) write(variable, requested);
            char report[190];
            const int count = sprintf(report, "%I64u %s previous=%.9g requested=%.9g active=%.9g\n",
                now, setting.name, before, requested, read(variable));
            AppendTextFile("render-lab.engine.log", report, (unsigned long)count);
            break;
        }
    }
    fclose(settings);
    if (!retry) g_renderLabSettingsTime = info.ftLastWriteTime;
}
