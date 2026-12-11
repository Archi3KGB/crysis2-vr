typedef void (*LaserRay)(void*, void*, float*, float*);

static unsigned char* g_campaignLaserRelay;
static const unsigned char g_campaignLaserCall[] = {0xE8, 0x7D, 0xEE, 0xFF, 0xFF};
static volatile LONG g_campaignLaserObserved;

static void ReadCampaignLaserRay(void* laser, void* item, float* start, float* heading)
{
    ((LaserRay)(g_rifleGame + 0x2E55A0))(laser, item, start, heading);
    const ULONGLONG now = GetTickCount64();
    if (InterlockedCompareExchange(&g_campaignLaserObserved, 1, 0) == 0)
    {
        const char line[] = "Stock laser update reached the tracked-ray hook.\n";
        AppendTextFile("campaign_laser.txt", line, sizeof(line) - 1);
    }
    if (laser && item && item == g_rifleSlot.item && !g_rifleSlot.visualOnly &&
        *(void**)laser == g_rifleGame + 0x825BD8 &&
        g_rifleSlot.viewTick && g_rifleSlot.viewTick <= now && now - g_rifleSlot.viewTick <= 120 &&
        !(g_riflePose.handFlags & (8 | g_rifleHandsOnly)))
    {
        // Keep the attachment's own emitter. The stock beam heading can lag the tracked gun.
        const ArmVector position(start[0], start[1], start[2]);
        const float* world = g_rifleSlot.world;
        const ArmVector offset = position - ArmVector(world[3], world[7], world[11]);
        if (!(offset.Dot(offset) <= 1.44f)) return;
        const ArmVector direction(world[1], world[5], world[9]);
        memcpy(heading, &direction, 3 * sizeof(float));
        static const bool trace = strstr(GetCommandLineA(), "-vr-sight-audit") != NULL;
        if (trace)
        {
            static ULONGLONG nextLog;
            if (now >= nextLog)
            {
                nextLog = now + 500;
                char line[220];
                const int count = sprintf(line,
                    "Tracked laser tick=%I64u weapon=%u viewAge=%I64u origin=(%.4f,%.4f,%.4f) direction=(%.4f,%.4f,%.4f)\n",
                    now, g_rifleSlot.id, now - g_rifleSlot.viewTick, position.x, position.y, position.z,
                    direction.x, direction.y, direction.z);
                AppendTextFile("campaign_laser.txt", line, count);
            }
        }
    }
}

static void StartCampaignLaserSight()
{
    unsigned char* call = g_rifleGame + 0x2E671E;
    if (memcmp(call, g_campaignLaserCall, sizeof(g_campaignLaserCall))) return;
    unsigned char* relay = AllocCaveNear(call);
    if (!relay) return;
    const unsigned char jump[] = {0xFF, 0x25, 0, 0, 0, 0};
    const ULONG_PTR handler = (ULONG_PTR)ReadCampaignLaserRay;
    memcpy(relay, jump, sizeof(jump));
    memcpy(relay + sizeof(jump), &handler, sizeof(handler));
    FlushInstructionCache(GetCurrentProcess(), relay, sizeof(jump) + sizeof(handler));
    const LONG relative = (LONG)(relay - (call + 5));
    unsigned char redirect[] = {0xE8, 0, 0, 0, 0};
    memcpy(redirect + 1, &relative, sizeof(relative));
    if (WriteBytes(call, redirect, sizeof(redirect)))
    {
        g_campaignLaserRelay = relay;
        const char line[] = "Tracked laser ray hook installed.\n";
        AppendTextFile("campaign_laser.txt", line, sizeof(line) - 1);
    }
    else VirtualFree(relay, 0, MEM_RELEASE);
}

static void StopCampaignLaserSight()
{
    if (g_campaignLaserRelay && WriteBytes(g_rifleGame + 0x2E671E, g_campaignLaserCall, sizeof(g_campaignLaserCall)))
    {
        VirtualFree(g_campaignLaserRelay, 0, MEM_RELEASE);
        g_campaignLaserRelay = NULL;
    }
}
