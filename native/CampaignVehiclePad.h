enum CampaignVehicleSeat { CampaignOnFoot, CampaignDriver, CampaignGunner, CampaignPassenger, CampaignStationaryGun, CampaignArmedDriver };
static volatile LONG64 g_campaignSeatSample;
static volatile LONG64 g_campaignVehicleEntryTick;

static bool CampaignSeatCanFire(CampaignVehicleSeat seat)
{
    return seat == CampaignArmedDriver || seat == CampaignGunner;
}

static CampaignVehicleSeat CurrentCampaignVehicleSeat(ULONGLONG now)
{
    const ULONGLONG sample = (ULONGLONG)InterlockedCompareExchange64(&g_campaignSeatSample, 0, 0);
    const ULONGLONG tick = sample >> 3;
    return tick && tick <= now && now - tick <= 160 ? (CampaignVehicleSeat)(sample & 7) : CampaignOnFoot;
}

static void RouteCampaignVehiclePad(MovementGamepad& pad, CampaignVehicleSeat seat, SHORT x, SHORT y,
    SHORT yaw, SHORT pitch, DWORD buttons)
{
    const bool driver = seat == CampaignDriver || seat == CampaignArmedDriver;
    pad.leftX = driver ? x : 0;
    pad.leftY = 0;
    pad.rightX = yaw;
    pad.rightY = pitch;
    if (driver)
    {
        pad.rightTrigger = y > 0 ? (BYTE)((y * 255 + 16383) / 32767) : 0;
        pad.leftTrigger = y < 0 ? (BYTE)((-y * 255 + 16383) / 32767) : 0;
        if (CampaignSeatCanFire(seat))
        {
            if (buttons & 0x10000) pad.buttons |= 0x0200; // native driver primary
            if (buttons & 0x20000) pad.buttons |= 0x0100; // native driver secondary
        }
    }
    else if (seat == CampaignGunner || seat == CampaignStationaryGun)
    {
        pad.rightTrigger = buttons & 0x10000 ? 255 : 0;
        pad.leftTrigger = buttons & 0x20000 ? 255 : 0;
    }
    pad.buttons |= (WORD)(buttons & 0xF3FF);
}
