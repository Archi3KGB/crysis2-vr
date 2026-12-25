static bool PredictCampaignSurface(ArmVector& startPoint, ArmVector& endPoint, bool& found);
static float g_campaignScopeApertureTangent;
static ULONGLONG g_campaignScopeApertureTick;

// Positions are the centers of the reticle mesh subsets in the stock optic
// models. The rifle's attachment helper supplies the mount location.
static void PublishCampaignScopePlacement(const float* base, float scale, ULONGLONG now)
{
    if (!CampaignLensEnabled() || !g_rifleData || (g_riflePose.handFlags & 8)) return;

    static ULONGLONG nextCheck;
    static DWORD lastItem;
    if (lastItem != g_rifleSlot.id || now >= nextCheck)
    {
        lastItem = g_rifleSlot.id;
        nextCheck = now + 100;
        void* item = g_rifleSlot.item;
        g_rifleSlot.magnifier = FindCampaignOpticAccessory(item, "SniperScope") ? 2
            : FindCampaignOpticAccessory(item, "AssaultScope") ? 1
            : FindCampaignOpticAccessory(item, "Reflex") ? 3 : 0;
    }
    const DWORD optic = g_rifleSlot.magnifier;
    if (!optic || (optic != 3 && !QuestZoomRecentlyHeld() && !g_sightAuditMagnify)) return;
    const char* helper = optic == 2 ? "attachment_sniper" : "attachment_top";
    float mount[3] = {};
    ((RifleHelperPos)(g_rifleGame + 0x2415A0))(g_rifleSlot.item, mount, 0, helper, false, false);
    const ArmVector attachment(mount[0], mount[1], mount[2]);
    if (!(attachment.Dot(attachment) >= 0.0004f && attachment.Dot(attachment) <= 0.49f)) return;

    const ArmVector glass = optic == 2 ? ArmVector(0, -0.02550f, 0.02858f)
        : optic == 1 ? ArmVector(0.00005f, -0.01734f, 0.03027f)
        : ArmVector(-0.00006f, 0.01832f, 0.02777f);
    const float diameter = (optic == 2 ? 0.03604f : optic == 1 ? 0.02890f : 0.03308f) * scale;
    const float* aim = g_riflePose.matrix;
    const float* world = g_rifleSlot.world;
    const ArmVector palm = ArmWorldPoint(base, ArmVector(aim[3], aim[7], aim[11]));
    const ArmVector toLens = ArmWorldPoint(world, (attachment + glass) * scale) - palm;
    const ArmVector offset(
        toLens.Dot(ArmVector(world[0], world[4], world[8])),
        toLens.Dot(ArmVector(world[2], world[6], world[10])),
        -toLens.Dot(ArmVector(world[1], world[5], world[9])));
    if (!(offset.Dot(offset) <= 0.25f)) return;

    ArmVector target;
    if (optic == 3)
    {
        // Query once for both eyes, outside the shared pose lock. A clear ray ends
        // at the game query limit. An invalid sample never reuses a previous hit.
        ArmVector start, point;
        bool found = false;
        if (PredictCampaignSurface(start, point, found))
        {
            const ArmVector delta = point - (palm + toLens);
            target = ArmVector(delta.Dot(ArmVector(world[0],world[4],world[8])),
                               delta.Dot(ArmVector(world[2],world[6],world[10])),
                              -delta.Dot(ArmVector(world[1],world[5],world[9])));
            if (CampaignWeaponAuditEnabled())
            {
                char line[320];
                AppendTextFile("weapon-audit.log", line, sprintf(line,
                    "Reflex sample %I64u item=%u found=%d start=%.5f,%.5f,%.5f point=%.5f,%.5f,%.5f local=%.6f,%.6f,%.6f\n",
                    now, lastItem, found, start.x,start.y,start.z,point.x,point.y,point.z,target.x,target.y,target.z));
            }
        }
    }
    else
    {
        const ArmVector head = ArmWorldPoint(base, ArmVector(g_riflePose.head[0], g_riflePose.head[1], g_riflePose.head[2]));
        const ArmVector eyeToGlass = palm + toLens - head;
        const float distance = eyeToGlass.Dot(ArmVector(world[1], world[5], world[9]));
        // Bound the projection for very close or temporarily invalid tracking.
        const float relief = distance >= 0.10f && distance <= 0.75f ? distance : 0.25f;
        g_campaignScopeApertureTangent = diameter * 0.5f / relief;
        g_campaignScopeApertureTick = now;
    }

    if (!g_rifleMutex || WaitForSingleObject(g_rifleMutex, 0) != WAIT_OBJECT_0) return;
    g_rifleData->opticTick = now;
    g_rifleData->opticKind = optic;
    const float viewScale = optic==3 && g_eyePairZoomScale>0 && g_eyePairZoomScale<=1 ? g_eyePairZoomScale : 1.f;
    memcpy(&g_rifleData->reflexReserved,&viewScale,sizeof(viewScale));
    memcpy(g_rifleData->reflexTarget, &target, sizeof(g_rifleData->reflexTarget));
    g_rifleData->opticDiameter = diameter;
    memcpy(g_rifleData->opticOffset, &offset, sizeof(g_rifleData->opticOffset));
    ReleaseMutex(g_rifleMutex);

    if (CampaignWeaponAuditEnabled())
    {
        static DWORD loggedWeapon, loggedOptic;
        if (loggedWeapon != lastItem || loggedOptic != optic)
        {
            loggedWeapon = lastItem;
            loggedOptic = optic;
            char line[200];
            AppendTextFile("weapon-audit.log", line, sprintf(line,
                "Mounted scope id=%u optic=%u helper=(%.4f,%.4f,%.4f) lens=(%.4f,%.4f,%.4f) diameter=%.4f\n",
                lastItem, optic, mount[0], mount[1], mount[2], offset.x, offset.y, offset.z, diameter));
        }
    }
}
