// Record the rendered camera and a sparse linear-depth image in the isolated floor audit.
static const unsigned int kFloorGridWidth = 96, kFloorGridHeight = 72;
static float g_floorCurrentCamera[2][26], g_floorSampleCamera[2][26];
static FILE* g_floorAudit;

static bool FloorDistanceAuditEnabled()
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-floor-distance-audit") != NULL;
    return enabled;
}

static bool FloorDistanceAuditMono()
{
    static const bool mono = FloorDistanceAuditEnabled() && strstr(GetCommandLineA(), "-vr-floor-mono") != NULL;
    return mono;
}

static void ObserveFloorCamera(const float* camera, int eye)
{
    if (camera && camera[3] > 950 && camera[3] < 1100 && camera[7] > 950 && camera[7] < 1100 &&
        camera[18] > 0.01f && camera[18] < 2 && camera[24] > 256)
        memcpy(g_floorCurrentCamera[eye], camera, sizeof(g_floorCurrentCamera[eye]));
    else
        g_floorCurrentCamera[eye][24] = 0;
}

static void CaptureFloorCamera(int eye)
{
    memcpy(g_floorSampleCamera[eye], g_floorCurrentCamera[eye], sizeof(g_floorSampleCamera[eye]));
}

static void SaveFloorDepth(int eye, ULONGLONG tick, ULONGLONG serial, const unsigned char* data,
    unsigned int stride, unsigned int width, unsigned int height)
{
    if (!g_floorAudit || !g_floorSampleCamera[eye][24]) return;
    float depth[kFloorGridWidth * kFloorGridHeight];
    for (unsigned int y = 0; y < kFloorGridHeight; ++y)
    {
        const unsigned int pixelY = (2*y + 1) * height / (2*kFloorGridHeight);
        const float* row = (const float*)(data + (SIZE_T)pixelY * stride);
        for (unsigned int x = 0; x < kFloorGridWidth; ++x)
        {
            const unsigned int pixelX = (2*x + 1) * width / (2*kFloorGridWidth);
            depth[y*kFloorGridWidth + x] = row[pixelX];
        }
    }
    fwrite(&tick, sizeof(tick), 1, g_floorAudit);
    fwrite(&serial, sizeof(serial), 1, g_floorAudit);
    fwrite(&eye, sizeof(eye), 1, g_floorAudit);
    fwrite(g_floorSampleCamera[eye], sizeof(float), _countof(g_floorSampleCamera[eye]), g_floorAudit);
    fwrite(depth, sizeof(float), _countof(depth), g_floorAudit);
}

static void OpenFloorAudit()
{
    if (FloorDistanceAuditEnabled()) g_floorAudit = fopen("floor-distance.bin", "wb");
}
