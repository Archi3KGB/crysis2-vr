// CrySystem 2011 SDK camera layout, verified against the camera setter and runtime snapshots.
static HANDLE g_cullEyeMap;
static HANDLE g_cullEyeMutex;
static const void* g_cullEyeData;
static ULONGLONG g_nextCullOpen;
static ULONGLONG g_nextCullLog;
// World-stable gunner reference for head steering. Never modify driver views.
static bool IsGarageTurret();
static volatile LONG64 garageAim;
static bool GarageBase(float* base,ULONGLONG sample)
{
    static ULONGLONG entered,last;
    static float home[12];
    if(!IsGarageTurret()){entered=last=0;InterlockedExchange64(&garageAim,0);return false;}
    if(!last || sample<last || sample-last>250)entered=sample;
    last=sample;
    // Let the stock entry camera blend finish. Keep the turret from turning the user's head twice.
    if(sample-entered<850){memcpy(home,base,sizeof(home));return false;}
    for(int i=0;i<12;++i)if(i%4!=3)base[i]=home[i];
    return true;
}
static void GarageFollow(const float* camera,const float* eye,ULONGLONG tick)
{
    float yaw=(float)atan2(eye[1]*camera[5]-eye[5]*camera[1],eye[1]*camera[1]+eye[5]*camera[5]);
    float pitch=(float)(asin(max(-1.f,min(1.f,eye[9])))-asin(max(-1.f,min(1.f,camera[9]))));
    auto axis=[](float error)->SHORT {
        if(!(fabs(error)>.012f))return 0;
        return (SHORT)((error>0?1:-1)*32767.f*min(.98f,.36f+fabs(error)*5.4f));
    };
    SHORT x=axis(yaw),y=axis(pitch);
    InterlockedExchange64(&garageAim,((LONG64)(DWORD)tick<<32)|((DWORD)(WORD)y<<16)|(WORD)x);
    static ULONGLONG next;
    if(tick>=next){
        char msg[160];AppendTextFile("quest_movement.txt",msg,sprintf(msg,"Garage tick=%I64u yaw=%.3f pitch=%.3f axes=%d,%d\n",tick,yaw,pitch,x,y));
        next=tick+180;
    }
}


static bool QuestZoomRecentlyHeld();
static void ApplyCampaignFiringHeading(float* camera);
static bool GetCampaignScopeCamera(float* camera, float& zoomScale, float apertureTangent = 0.0f);
static bool CampaignHasMagnifiedOptic(ULONGLONG now);
static bool CampaignScopeViewRequested(ULONGLONG now);
static bool QuestVisorActive(ULONGLONG now);
static float g_campaignNeutralTan;
static bool g_sightAuditMagnify;

static bool CampaignLensEnabled()
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-scope-lens") != NULL;
    return enabled;
}

static bool CampaignScopeCropEnabled()
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-scope-crop") != NULL;
    return enabled;
}

static bool CampaignScopeFadeEnabled()
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-scope-fade") != NULL;
    return enabled;
}

static unsigned int PublishedScopeFrameBudget(ULONGLONG now);

static unsigned int WeaponLensRate(unsigned int renderRate)
{
    const unsigned int worldFrameBudget = 50;
    const unsigned int baselineLensRate = 20;
    const unsigned int maximumLensRate = 30;
    if (renderRate <= worldFrameBudget + baselineLensRate) return baselineLensRate;
    return min(maximumLensRate, renderRate - worldFrameBudget);
}

static LONGLONG WeaponLensClockFrequency()
{
    LARGE_INTEGER frequency;
    return QueryPerformanceFrequency(&frequency) ? frequency.QuadPart : 0;
}

static bool UseWeaponLensFrame(ULONGLONG now, LONGLONG frameKey, bool magnifying)
{
    if (!CampaignLensEnabled()) return magnifying;
    static ULONGLONG lensTick;
    static LONGLONG decisionFrame;
    static bool drawLens;
    static LONGLONG lastSample, nextSample, interval;
    if (!magnifying)
    {
        lensTick = 0;
        decisionFrame = 0;
        drawLens = false;
        lastSample = nextSample = interval = 0;
        return false;
    }
    if (frameKey && frameKey == decisionFrame) return drawLens;
    decisionFrame = frameKey;
    drawLens = false;

    static const LONGLONG frequency = WeaponLensClockFrequency();
    LARGE_INTEGER timestamp;
    if (!frequency || !QueryPerformanceCounter(&timestamp))
    {
        if (lensTick && now - lensTick < 50) return false;
        lensTick = now;
        drawLens = true;
        return true;
    }

    const LONGLONG clock = timestamp.QuadPart;
    const LONGLONG targetInterval = frequency / WeaponLensRate(PublishedScopeFrameBudget(now));
    if (interval != targetInterval)
    {
        interval = targetInterval;
        nextSample = lastSample ? lastSample + interval : clock;
    }
    if (clock < nextSample) return false;

    lensTick = now;
    lastSample = clock;
    drawLens = true;
    // Keep a steady average on the game frame grid and drop missed deadlines during stalls.
    nextSample += interval;
    if (nextSample <= clock) nextSample = clock + interval;
    return true;
}

static void TraceCampaignVisibility(const char* reason, const float* camera)
{
    static const bool trace = strstr(GetCommandLineA(), "-vr-view-visibility-trace") != NULL;
    if (!trace) return;
    static ULONGLONG next;
    const ULONGLONG now = GetTickCount64();
    if (now < next) return;
    next = now + 250;
    char line[250];
    const int size = sprintf(line, "%I64u %s position=(%.3f,%.3f,%.3f) fov=%.5f clip=(%.5f,%.5f,%.3f)\n",
        now, reason, camera ? camera[3] : 0, camera ? camera[7] : 0, camera ? camera[11] : 0,
        camera ? camera[12] : 0, camera ? camera[18] : 0, camera ? camera[21] : 0, camera ? camera[24] : 0);
    AppendTextFile("campaign_visibility_trace.txt", line, size);
}

struct CampaignCameraSample
{
    ULONGLONG tick;
    float original[12];
    float tracked[12];
    float zoomScale;
    bool scope;
    bool vehicle;
    bool scripted;
};

static SRWLOCK g_campaignCameraLock = SRWLOCK_INIT;
static CampaignCameraSample g_campaignCameraSamples[16];
static unsigned int g_nextCampaignCamera;
static volatile LONG g_loggedCampaignRendererBase;

static bool RestoreCampaignRendererBase(float* camera, float& zoomScale, bool& scope, bool& vehicle, bool& scripted)
{
    const ULONGLONG now = GetTickCount64();
    bool found = false;
    AcquireSRWLockShared(&g_campaignCameraLock);
    for (unsigned int i = 0; i < 16; ++i)
    {
        const CampaignCameraSample& saved = g_campaignCameraSamples[(g_nextCampaignCamera - 1 - i) % 16];
        if (!saved.tick || now < saved.tick || now - saved.tick > 500) break;
        bool match = true;
        for (int field = 0; field < 12; ++field)
            if (!(fabs(camera[field] - saved.tracked[field]) <= 0.001)) { match = false; break; }
        if (!match) continue;
        memcpy(camera, saved.original, sizeof(saved.original));
        zoomScale = saved.zoomScale;
        scope = saved.scope;
        vehicle = saved.vehicle;
        scripted = saved.scripted;
        found = true;
        break;
    }
    if (!found && scripted && g_nextCampaignCamera)
    {
        // The render thread can lead the view callback during a cut.
        const CampaignCameraSample& recent = g_campaignCameraSamples[(g_nextCampaignCamera - 1) % 16];
        const float x = camera[3] - recent.tracked[3];
        const float y = camera[7] - recent.tracked[7];
        const float z = camera[11] - recent.tracked[11];
        if (recent.scripted && recent.tick && now - recent.tick <= 120 && x*x + y*y + z*z < 1.0f)
        {
            memcpy(camera, recent.original, sizeof(recent.original));
            zoomScale = recent.zoomScale;
            scope = recent.scope;
            vehicle = recent.vehicle;
            found = true;
        }
    }
    ReleaseSRWLockShared(&g_campaignCameraLock);
    if (found && InterlockedCompareExchange(&g_loggedCampaignRendererBase, 1, 0) == 0)
    {
        const char line[] = "Tracked visibility camera matched and re-based for stereo rendering.\n";
        AppendTextFile("campaign_visibility_probe.txt", line, sizeof(line) - 1);
    }
    return found;
}

static bool ReadCullEyePair(RendererEyePacket& packet)
{
    const ULONGLONG now = GetTickCount64();
    if (!g_cullEyeData && now >= g_nextCullOpen)
    {
        g_nextCullOpen = now + 250;
        if (!g_cullEyeMutex)
            g_cullEyeMutex = CreateMutexA(NULL, FALSE, "Local\\Crysis2-CombinedQA-EyesLock-v1");
        g_cullEyeMap = OpenFileMappingA(FILE_MAP_READ, FALSE, "Local\\Crysis2-CombinedQA-Eyes-v3");
        if (g_cullEyeMap)
        {
            g_cullEyeData = MapViewOfFile(g_cullEyeMap, FILE_MAP_READ, 0, 0, sizeof(packet));
            if (!g_cullEyeData) { CloseHandle(g_cullEyeMap); g_cullEyeMap = NULL; }
        }
    }
    if (!g_cullEyeData || !g_cullEyeMutex) return false;
    const DWORD result = WaitForSingleObject(g_cullEyeMutex, 0);
    if (result == WAIT_ABANDONED) ReleaseMutex(g_cullEyeMutex);
    if (result != WAIT_OBJECT_0) return false;
    memcpy(&packet, g_cullEyeData, sizeof(packet));
    ReleaseMutex(g_cullEyeMutex);
    const ULONGLONG sampled = GetTickCount64();
    if (!packet.tick || packet.tick > sampled || sampled - packet.tick > 250) return false;

    for (int eye = 0; eye < 2; ++eye)
    {
        const float* data = packet.eyes[eye];
        for (int field = 0; field < 12; ++field)
            if (!(fabs(data[field]) <= 1.5)) return false;
        if (!(data[12] >= -1.30f && data[12] < 0 && data[13] <= 1.30f && data[13] > 0 &&
              data[14] >= -1.30f && data[14] < 0 && data[15] <= 1.30f && data[15] > 0))
            return false;
    }
    return true;
}

static void StabilizeCampaignSequenceCamera(float* camera, bool scripted)
{
    if (scripted && ReadCampaignTrackedSequenceView(camera)) return;
    static bool active;
    
    static float yaw;
    static ULONGLONG regularSince, lastRegular;
    static float regularYaw;
    const ULONGLONG now = GetTickCount64();
    if (!scripted)
    {
        active = false;
        
        if (!lastRegular || now - lastRegular > 350) regularSince = now;
        lastRegular = now;
        regularYaw = (float)atan2(camera[1], camera[5]);
        return;
    }

    if (!active)
    {
        yaw = lastRegular && now - lastRegular < 200 && now - regularSince > 350 ?
            regularYaw : (float)atan2(camera[1], camera[5]);
        lastRegular = regularSince = 0;
        active = true;
    }
    const float sine = (float)sin(yaw), cosine = (float)cos(yaw);
    camera[0] = cosine; camera[1] = sine; camera[2] = 0;
    camera[4] = -sine; camera[5] = cosine; camera[6] = 0;
    camera[8] = 0; camera[9] = 0; camera[10] = 1;
}

// This is the part of the SDK camera changed by the lens and visibility updates.
static const unsigned int kCampaignFrustumFloats = 0x1F8 / sizeof(float);

static void WriteCampaignVisibilityFrustum(float* camera, const float* view,
    float left, float right, float bottom, float top, float frontOffset, float sideMargin)
{
    const float farPlane = camera[24];
    const float depth[] = { camera[21], camera[18], farPlane };
    for (int group = 0; group < 3; ++group)
    {
        float* corners = camera + 0x78 / sizeof(float) + group * 12;
        for (int corner = 0; corner < 4; ++corner)
        {
            const float horizontal = (corner & 1) ? right : -left;
            const float vertical = (corner & 2) ? -bottom : top;
            for (int axis = 0; axis < 3; ++axis)
            {
                const float* row = view + axis * 4;
                corners[corner * 3 + axis] = row[3] - camera[axis * 4 + 3] +
                    depth[group] * (row[0] * horizontal + row[1] + row[2] * vertical);
            }
        }
    }

    const float slopes[] = { 0, 0, right, left, top, bottom };
    const int axisColumn[] = { 1, 1, 0, 0, 2, 2 };
    const float axisSign[] = { -1, 1, 1, -1, 1, -1 };
    const float originOffset[] = { frontOffset, -farPlane, -sideMargin, -sideMargin, -sideMargin, -sideMargin };
    DWORD* indices = reinterpret_cast<DWORD*>(camera + 0x168 / sizeof(float));
    for (int side = 0; side < 6; ++side)
    {
        float* plane = camera + 0x108 / sizeof(float) + side * 4;
        float offset = originOffset[side];
        const float scale = 1.0f / (float)sqrt(1 + slopes[side] * slopes[side]);
        for (int axis = 0; axis < 3; ++axis)
        {
            const float* row = view + axis * 4;
            const float n = (axisSign[side] * row[axisColumn[side]] - slopes[side] * row[1]) * scale;
            plane[axis] = n;
            offset -= n * row[3];
            indices[axis * 6 + side] = axis + (n < 0 ? 3 : 0);
            indices[(axis + 3) * 6 + side] = axis + (n < 0 ? 0 : 3);
        }
        plane[3] = offset;
    }
}

static void ApplyCampaignChaseCamera(float* camera);

static void UpdateCampaignVisibility(float* camera)
{
    const bool scripted = CampaignUsesSequenceCamera() || CampaignKeepsTrackedSequencePose();
    const bool vehicle = !scripted && CampaignVehicleCameraActive();
    float zoomScale = 1.0f;
    const float nativeFov = camera[12];
    if (!scripted && nativeFov > 0.05f && nativeFov < 2.5f)
    {
        const float nativeTan = (float)tan(nativeFov * 0.5f);
        // Retain the game's unzoomed lens through its zoom-out transition.
        if (vehicle || !QuestZoomRecentlyHeld() || !g_campaignNeutralTan)
            g_campaignNeutralTan = nativeTan;
        zoomScale = min(nativeTan / g_campaignNeutralTan, 1.0f);
    }

    RendererEyePacket packet;
    if (!ReadCullEyePair(packet))
    {
        TraceCampaignVisibility("no valid eye packet", camera);
        return;
    }

    const float nearPlane = camera[18];
    const float projectionDepth = camera[21];
    const float farPlane = camera[24];
    // The projection plane is set by the viewport and FOV. Telephoto lenses
    // can put it beyond the far clip plane while both clip planes remain valid.
    if (!(nearPlane > 0.0f && farPlane > nearPlane && farPlane < 100000.0f &&
          projectionDepth > 0.0f && projectionDepth < 100000.0f))
    {
        TraceCampaignVisibility("ineligible clip range", camera);
        return;
    }
    TraceCampaignVisibility("accepted", camera);

    float center[12], leftEye[12], rightEye[12], standingCamera[12];
    memcpy(standingCamera, camera, sizeof(standingCamera));
    StabilizeCampaignSequenceCamera(standingCamera, scripted);
    if (vehicle) ApplyCampaignChaseCamera(standingCamera);
    else if (!scripted) ApplyCampaignFiringHeading(standingCamera);
    // A mounted magnifier reaches a much smaller lens ratio than iron or reflex
    // sights. Wait until the zoom transition has reached that range.
    float scopeCamera[12];
    if (g_sightAuditMagnify) zoomScale = 0.30f;
    const ULONGLONG opticTick = GetTickCount64();
    const bool scopedGameplay = !scripted && !vehicle && g_symmetricEyes &&
        (QuestZoomRecentlyHeld() || g_sightAuditMagnify);
    const bool crop = CampaignScopeCropEnabled();
    const bool fadeScope = CampaignScopeFadeEnabled();
    const bool mountedOptic = (crop || fadeScope) && scopedGameplay &&
        !QuestVisorActive(opticTick) && CampaignHasMagnifiedOptic(opticTick);
    bool scope;
    bool magnifying;
    if (fadeScope)
    {
        static float settledZoom;
        const bool requested = mountedOptic && CampaignScopeViewRequested(opticTick);
        if (!requested) settledZoom = 0.0f;
        else if (zoomScale < 0.47f) settledZoom = zoomScale;
        if (requested && settledZoom) zoomScale = settledZoom;
        magnifying = false;
        if (requested && settledZoom)
        {
            // Half the mean visible eye width in projection space.
            const float aperture = 0.125f * (float)(
                tan(packet.eyes[0][13]) - tan(packet.eyes[0][12]) +
                tan(packet.eyes[1][13]) - tan(packet.eyes[1][12]));
            magnifying = GetCampaignScopeCamera(scopeCamera, zoomScale, aperture);
        }
        scope = magnifying;
    }
    else
    {
        magnifying = !crop && scopedGameplay && zoomScale < 0.47f &&
            GetCampaignScopeCamera(scopeCamera, zoomScale);
        scope = UseWeaponLensFrame(opticTick, packet.key, magnifying);
    }
    const bool garage=vehicle && !scope && GarageBase(standingCamera,packet.tick);
    if (scope) memcpy(standingCamera, scopeCamera, sizeof(standingCamera));
    else if (magnifying || mountedOptic) zoomScale = 1.0f;
    memcpy(leftEye, standingCamera, sizeof(leftEye));
    if (scope) memcpy(rightEye, leftEye, sizeof(rightEye));
    else
    {
        if (!scripted) LevelCampaignCamera(leftEye, vehicle);
        if (!scripted && !vehicle && packet.hasRoomTurnYaw == 1) ApplyRoomTurnBasis(leftEye, packet.roomTurnYaw);
        memcpy(rightEye, leftEye, sizeof(rightEye));
        ApplyRendererEye(leftEye, packet.eyes[0]);
        ApplyRendererEye(rightEye, packet.eyes[1]);
    }
    if(garage)GarageFollow(camera,leftEye,packet.tick);
    memcpy(center, leftEye, sizeof(center));
    for (int row = 0; row < 12; row += 4)
        center[row + 3] = (leftEye[row + 3] + rightEye[row + 3]) * 0.5f;

    // The Quest has parallel eye views. Enclose both projections with room for pose latency.
    const float margin = 0.12f;
    const float left = (float)tan(max(-packet.eyes[0][12], -packet.eyes[1][12]) + margin);
    const float right = (float)tan(max(packet.eyes[0][13], packet.eyes[1][13]) + margin);
    const float bottom = (float)tan(max(-packet.eyes[0][14], -packet.eyes[1][14]) + margin);
    const float top = (float)tan(max(packet.eyes[0][15], packet.eyes[1][15]) + margin);

    // Update the visibility caches without changing the gameplay matrix or the eye projection.
    WriteCampaignVisibilityFrustum(camera, center, left, right, bottom, top, 0, 0.06f);

    // Leave a copy of the untracked transform for the renderer's per-eye pose.
    const float originalForward[] = { camera[1], camera[5], camera[9] };
    AcquireSRWLockExclusive(&g_campaignCameraLock);
    CampaignCameraSample& cached = g_campaignCameraSamples[g_nextCampaignCamera++ % 16];
    cached.tick = GetTickCount64();
    cached.zoomScale = zoomScale;
    cached.scope = scope;
    cached.vehicle = vehicle;
    cached.scripted = scripted;
    memcpy(cached.original, standingCamera, sizeof(cached.original));
    for (int row = 0; row < 12; row += 4)
        memcpy(camera + row, center + row, sizeof(float) * 3);
    memcpy(cached.tracked, camera, sizeof(cached.tracked));
    ReleaseSRWLockExclusive(&g_campaignCameraLock);

    // Render paths that rebuild the camera see an envelope around the tracked direction.
    const float aspect = camera[15];
    if (aspect > 0.25f && aspect < 4.0f)
    {
        const float vertical = max(max(top, bottom), max(left, right) / aspect);
        const float horizontal = vertical * aspect;
        camera[12] = 2.0f * (float)atan(vertical);
        for (int group = 0; group < 3; ++group)
        {
            float* edge = camera + 17 + group * 3;
            edge[0] = -horizontal * edge[1];
            edge[2] = vertical * edge[1];
        }
    }

    const ULONGLONG now = GetTickCount64();
    if (now >= g_nextCullLog)
    {
        g_nextCullLog = now + 500;
        char report[192];
        const int size = sprintf(report, "Visibility tick=%I64u base forward=(%.3f,%.3f,%.3f) eye forward=(%.3f,%.3f,%.3f)\n",
            packet.tick, originalForward[0], originalForward[1], originalForward[2], center[1], center[5], center[9]);
        AppendTextFile("campaign_visibility_probe.txt", report, (unsigned long)size);
    }
}

static void StopCampaignVisibility()
{
    if (g_cullEyeData) UnmapViewOfFile(g_cullEyeData);
    if (g_cullEyeMap) CloseHandle(g_cullEyeMap);
    if (g_cullEyeMutex) CloseHandle(g_cullEyeMutex);
}

