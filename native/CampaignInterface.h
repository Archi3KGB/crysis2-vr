// Display state for the optional OpenXR campaign HUD.
struct WristRadarFrame
{
    int count;
    float scale;
    int threat,clear;
    struct Point { float x,y,heading; int flags; } points[32];
};
C_ASSERT(sizeof(WristRadarFrame)==528);
struct CampaignInterfaceState
{
    volatile LONG64 heartbeat;
    volatile LONG64 prompt;
    volatile LONG64 promptShown;
    volatile LONG64 visor;
    volatile LONG64 zoom;
    volatile LONG64 zoomShown;
    volatile LONG64 noticeVersion;
    volatile LONG64 noticeTick;
    char notice[192];
    volatile LONG64 ammunition, suitEnergy, equipmentShown, modes, ammoNoticeTick;
    volatile LONG64 radarRevision, radarTick;
    WristRadarFrame radar;
};
C_ASSERT(sizeof(CampaignInterfaceState) == 840);

enum CampaignInterfacePrompt
{
    InterfaceNone, InterfaceUse, InterfacePickup, InterfaceSwap,
    InterfaceGrab, InterfacePowerKick, InterfaceDetachGun, InterfaceLeaveGun,
    InterfaceTag, InterfaceCloseVisor, InterfaceLook, InterfaceCrouch, InterfaceJump, InterfaceHoldDoor, InterfacePadlock, InterfaceOpenDoor,
    InterfaceOpenVisor, InterfaceZoomVisor, InterfaceArmor, InterfaceCloak, InterfaceNanovision, InterfaceFire,
    InterfaceWeaponSetup, InterfaceExplosives, InterfaceFindAmmo, InterfaceSlide, InterfaceLedge, InterfaceLeanLeft,
    InterfaceLeanRight, InterfaceLeanOver, InterfaceLookAt, InterfaceSpecial, InterfaceThrowObject, InterfaceReloadCheckpoint,
    InterfaceOpenGate, InterfaceSuitModules, InterfaceVehiclePrimary, InterfaceVehicleSecondary, InterfaceEnterVehicle, InterfaceReleaseGrab, InterfacePullLeft, InterfacePullRight, InterfaceHang, InterfaceHaul, InterfaceCrawlForward, InterfaceRise, InterfaceDoorbell, InterfaceRevive, InterfaceAdvance, InterfaceInject, InterfaceSceneThrow, InterfaceStrike, InterfaceExitDamaged, InterfaceSteady, InterfaceVisionOff, InterfaceCatalystInfo, InterfaceWeakSpot, InterfaceCoverInfo, InterfaceReleaseSwarmer
};

static HANDLE g_interfaceMap;
static CampaignInterfaceState* g_interfaceState;
static bool g_interfaceEnabled;

static LONG64 ReadInterfaceSignal(volatile LONG64* value)
{
    return InterlockedCompareExchange64(value, 0, 0);
}

static bool InterfaceSignalFresh(LONG64 tick, LONG64 now, LONG64 duration)
{
    return tick > 0 && tick <= now && now - tick <= duration;
}

static void StartCampaignInterface()
{
    const char* command = GetCommandLineA();
    const char* option = command;
    while ((option = strstr(option, "-vr-interface")) != NULL)
    {
        if ((option == command || option[-1] == ' ') && (!option[13] || option[13] == ' ')) break;
        ++option;
    }
    if (!option || (option[13] && option[13] != ' ') || g_interfaceMap) return;
    // The audit launcher uses a distinct flag and never claims stock elements.
    g_interfaceMap = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0,
        sizeof(CampaignInterfaceState), "Local\\Crysis2-XR-Interface-v7");
    if (g_interfaceMap)
        g_interfaceState = (CampaignInterfaceState*)MapViewOfFile(g_interfaceMap, FILE_MAP_ALL_ACCESS,
            0, 0, sizeof(CampaignInterfaceState));
    g_interfaceEnabled = g_interfaceState != NULL;
    if (g_interfaceEnabled)
    {
        static const char line[] = "VR interface mapping ready.\n";
        AppendTextFile("vr_interface_native.txt", line, sizeof(line)-1);
    }
}

static bool PromptTextContains(const wchar_t* text, const wchar_t* phrase)
{
    const int length = (int)wcslen(phrase);
    for (const wchar_t* at = text; *at; ++at)
    {
        const wchar_t* end = at;
        while (*end && end - at < length) ++end;
        if (end - at < length) break;
        if (CompareStringOrdinal(at, length, phrase, length, TRUE) == CSTR_EQUAL) return true;
    }
    return false;
}

static void ReadFormattedCampaignPrompt(const unsigned char* record, size_t offset, wchar_t (&text)[128])
{
    ULONG_PTR source = 0;
    if (!SafePeek(record + offset, &source) || !source) return;
    __try
    {
        const wchar_t* wide = (const wchar_t*)source;
        for (unsigned int i = 0; i < 127; ++i)
            if (!(text[i] = wide[i])) break;
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { text[0] = 0; }
}

static CampaignInterfacePrompt ReadFormattedPromptKind(const unsigned char* record, LONG64 now)
{
    // Pickup and exchange can format a localized weapon name and control directly into the active record.
    wchar_t text[128] = {};
    ReadFormattedCampaignPrompt(record, 0x178, text);
    if (!text[0]) ReadFormattedCampaignPrompt(record, 0x290, text);
    if (!text[0]) return InterfaceNone;

    CampaignInterfacePrompt kind = InterfaceNone;
    if (PromptTextContains(text, L"open the gate") ||
        PromptTextContains(text, L"\u043e\u0442\u043a\u0440\u044b\u0442\u044c \u0432\u043e\u0440\u043e\u0442\u0430"))
        kind = InterfaceOpenGate;
    else if (PromptTextContains(text, L"open the door") || PromptTextContains(text, L"open the hatch") ||
        PromptTextContains(text, L"\u043e\u0442\u043a\u0440\u044b\u0442\u044c \u0434\u0432\u0435\u0440\u044c"))
        kind = InterfaceOpenDoor;
    else if (PromptTextContains(text, L"padlock") ||
        PromptTextContains(text, L"\u0443\u0434\u0430\u0440\u044c\u0442\u0435 \u043f\u043e \u0437\u0430\u043c\u043a\u0443"))
        kind = InterfacePadlock;
    else if (PromptTextContains(text, L"throw object") ||
        PromptTextContains(text, L"\u043c\u0435\u0442\u043d\u0443\u0442\u044c \u043f\u0440\u0435\u0434\u043c\u0435\u0442"))
        kind = InterfaceThrowObject;
    else if (PromptTextContains(text, L"look around") ||
        PromptTextContains(text, L"\u043e\u0433\u043b\u044f\u0434\u0435\u0442\u044c\u0441\u044f"))
        kind = InterfaceLookAt;
    else if (PromptTextContains(text, L"use laptop") || PromptTextContains(text, L"power switch") ||
        PromptTextContains(text, L"flip the switch") || PromptTextContains(text, L"toggle the switch") ||
        PromptTextContains(text, L"\u0440\u0443\u0431\u0438\u043b\u044c\u043d\u0438\u043a") ||
        PromptTextContains(text, L"\u0438\u0441\u043f\u043e\u043b\u044c\u0437\u043e\u0432\u0430\u0442\u044c"))
        kind = InterfaceUse;
    else if (PromptTextContains(text, L"\u0443\u0445\u0432\u0430\u0442\u0438\u0442\u044c\u0441\u044f") &&
        !PromptTextContains(text, L"\u0443\u0441\u0442\u0443\u043f"))
        kind = InterfaceGrab;
    // Weapon prompts may arrive before Scaleform substitutes the stock control and tap/hold labels.
    const wchar_t* item = wcsstr(text, L"[key] ([act]): ");
    if (kind == InterfaceNone && item && item[14])
        kind = wcsstr(item, L" -> ") ? InterfaceSwap : InterfacePickup;
    if (kind == InterfaceNone && (PromptTextContains(text, L"swap") || PromptTextContains(text, L"exchange") ||
        PromptTextContains(text, L"\u0441\u043c\u0435\u043d\u0438\u0442\u044c") ||
        PromptTextContains(text, L"\u0437\u0430\u043c\u0435\u043d\u0438\u0442\u044c") ||
        PromptTextContains(text, L"\u043e\u0431\u043c\u0435\u043d\u044f\u0442\u044c")))
        kind = InterfaceSwap;
    else if (kind == InterfaceNone && (PromptTextContains(text, L"pick up") || PromptTextContains(text, L"pick-up") ||
        PromptTextContains(text, L"\u043f\u043e\u0434\u043e\u0431\u0440\u0430\u0442\u044c") ||
        PromptTextContains(text, L"\u043f\u043e\u0434\u043d\u044f\u0442\u044c") ||
        PromptTextContains(text, L"\u0432\u0437\u044f\u0442\u044c")))
        kind = InterfacePickup;

    static const bool trace = strstr(GetCommandLineA(), "-vr-interface-trace") != NULL;
    static wchar_t previous[128];
    if (trace && wcscmp(previous, text))
    {
        wcscpy(previous, text);
        char utf8[392] = {}, line[470];
        if (WideCharToMultiByte(CP_UTF8, 0, text, -1, utf8, sizeof(utf8), NULL, NULL) > 1)
        {
            const int count = sprintf(line, "VR formatted prompt tick=%I64d id=%u text=%.391s\n", now, kind, utf8);
            AppendTextFile("vr_interface_native.txt", line, count);
        }
    }
    return kind;
}

static CampaignInterfacePrompt CampaignAuthoredUsePrompt(const char* label)
{
    if (!_stricmp(label, "@ui_interaction_opendoor_hold")) return InterfaceHoldDoor;
    if (!_stricmp(label, "@ui_interaction_opengate")) return InterfaceOpenGate;
    // These authored objects share the stock Use action even when their HUD text is specialized.
    static const char* const useLabels[] = {
        "@ui_interaction_use", "@ui_interaction_powerswitch", "@ui_interaction_elevatorswitch", "@ui_interaction_light_fuse",
        "@ui_interaction_examinepod", "@ui_interaction_laptop", "@ui_interaction_monitor",
        "@ui_interaction_aliensample", "@ui_interaction_helium_valve",
        "@ui_interaction_manipulate_aircon", "@ui_interaction_override_aircon"
    };
    for (size_t i = 0; i < sizeof(useLabels) / sizeof(useLabels[0]); ++i)
        if (!_stricmp(label, useLabels[i])) return InterfaceUse;
    return InterfaceNone;
}

static CampaignInterfacePrompt CampaignPromptKind(const unsigned char* record, WORD type, LONG64 now)
{
    if (type == 6 && !record) return InterfacePowerKick;
    if (!record) return InterfaceNone;
    ULONG_PTR name = 0;
    SafePeek(record + 0x120, &name);
    char label[56] = {};
    __try
    {
        const char* key = (const char*)name;
        if (key)
            for (unsigned int i = 0; i < sizeof(label) - 1; ++i)
                if (!(label[i] = key[i])) break;
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { label[0] = 0; }
    size_t length = strlen(label);
    while (length && strchr(" \t\r\n\v\f", label[length - 1])) label[--length] = 0;
    static const bool trace = strstr(GetCommandLineA(), "-vr-interface-trace") != NULL;
    if (trace)
    {
        static char last[56];
        if (strcmp(last, label))
        {
            strcpy(last, label);
            char line[117];
            const int size = sprintf(line, "VR prompt key=%.55s type=%u\n", label, (unsigned int)type);
            AppendTextFile("vr_interface_native.txt", line, size);
        }
    }
    if(type==6 && _stricmp(label,"@ui_interaction_kick"))return InterfacePowerKick;
    if(!_stricmp(label,"@ui_interaction_defib"))return InterfaceRevive;
    if(!_stricmp(label,"@ui_interaction_moveforward"))return InterfaceAdvance;
    if(!_stricmp(label,"@ui_interaction_inject_catalyst"))return InterfaceInject;
    if(!_stricmp(label,"@ui_interaction_throw"))return InterfaceSceneThrow;
    if(!_stricmp(label,"@ui_interaction_kick"))return InterfaceStrike;
    if(!_stricmp(label,"@ui_interaction_exit_vehicle_damaged"))return InterfaceExitDamaged;
    if(!_stricmp(label,"@ui_interaction_stabilizegun"))return InterfaceSteady;
    if(!_stricmp(label,"@ui_interaction_deactivatenanovision"))return InterfaceVisionOff;
    if(!_stricmp(label,"@ui_interaction_openweaponcustomPC"))return InterfaceWeaponSetup;
    if(!_stricmp(label,"@ui_hint_visor2"))return InterfaceOpenVisor;
    if(!_stricmp(label,"@ui_hint_collect_catalyst"))return InterfaceCatalystInfo;
    if(!_stricmp(label,"@ui_hint_pinger_weakspot"))return InterfaceWeakSpot;
    if(!_stricmp(label,"@ui_hint_takecover3"))return InterfaceCoverInfo;
    if(!_stricmp(label,"Press %1 to slide"))return InterfaceSlide;
    if(!_stricmp(label,"Hint : Press 'Use' to open the gate"))return InterfaceOpenGate;
    if(!_stricmp(label,"@ui_interaction_crawl")||!_stricmp(label,"@ui_interaction_grab_ledge")){
    ULONG_PTR addr=0;SafePeek(record+0x20,&addr);
    __try{if(addr>0x10000){
        const char* action=(const char*)addr;
        if(!_stricmp(action,"attack2_xi")||!_stricmp(action,"zoom"))return InterfacePullLeft;
        if(!_stricmp(action,"attack1_xi")||!_stricmp(action,"attack1"))return InterfacePullRight;
    }}__except(EXCEPTION_EXECUTE_HANDLER){}
}
if(!_stricmp(label,"@ui_interaction_grab2"))return InterfaceHang;
if(!_stricmp(label,"@ui_interaction_climb"))return InterfaceHaul;
if(!_stricmp(label,"@ui_interaction_crawl2"))return InterfaceCrawlForward;
if(!_stricmp(label,"@ui_interaction_get_up"))return InterfaceRise;
const CampaignInterfacePrompt use = CampaignAuthoredUsePrompt(label);
    if (use != InterfaceNone) return use;
    if (!_stricmp(label, "@ui_interaction_pickup")) return InterfacePickup;
    if (!_stricmp(label, "@ui_interaction_exchange")) return InterfaceSwap;
    if (!_stricmp(label, "@ui_interaction_grab")) return InterfaceGrab;
    if (!_stricmp(label, "@ui_interaction_ripoff")) return InterfaceDetachGun;
    if (!_stricmp(label, "@ui_interaction_stopusing") && CurrentCampaignVehicleSeat(GetTickCount64()) == CampaignStationaryGun)
        return InterfaceLeaveGun;
    if (!_stricmp(label, "@ui_interaction_visor_tag")) return InterfaceTag;
    if (!_stricmp(label, "@ui_interaction_visor_close")) return InterfaceCloseVisor;
    if (!_stricmp(label, "@ui_interaction_lookaround")) return InterfaceLook;
    if (!_stricmp(label, "@ui_interaction_crouch") || !_stricmp(label, "@ui_interaction_crouchunderdoor")) return InterfaceCrouch;
    if (!_stricmp(label, "Press %1 to jump") || !_stricmp(label, "@ui_interaction_jump")) return InterfaceJump;
    if (!_stricmp(label, "@ui_interaction_meleepadlock")) return InterfacePadlock;
    static const struct { const char* key; CampaignInterfacePrompt prompt; } tutorials[] = {
        {"@ui_interaction_openvisor", InterfaceOpenVisor},
        {"@ui_interaction_zoomvisor", InterfaceZoomVisor},
        {"@ui_interaction_scanbiomass2", InterfaceTag},
        {"@ui_interaction_activatearmor", InterfaceArmor},
        {"@ui_interaction_activatecloak", InterfaceCloak},
        {"@ui_interaction_activatenanovision", InterfaceNanovision},
        {"@ui_interaction_fireweapon", InterfaceFire},
        {"@ui_interaction_fireprimaryweapon", InterfaceVehiclePrimary},
        {"@ui_interaction_firesecondaryweapon", InterfaceVehicleSecondary},
        {"@ui_interaction_loadlastsavegame", InterfaceReloadCheckpoint},
        {"@ui_interaction_openweaponcustom", InterfaceWeaponSetup},
        {"@ui_interaction_opensuitcustom", InterfaceSuitModules},
        {"@ui_hint_equip_grenades", InterfaceExplosives},
        {"@ui_hint_find_ammo", InterfaceFindAmmo},
        {"@ui_interaction_powerslide", InterfaceSlide},
        {"@ui_interaction_powerjump", InterfaceJump},
        {"@ui_interaction_ledgegrab2", InterfaceLedge},
        {"@ui_interaction_leanleft", InterfaceLeanLeft},
        {"@ui_interaction_leanright", InterfaceLeanRight},
        {"@ui_interaction_leanover", InterfaceLeanOver},
        {"@ui_interaction_lookAt", InterfaceLookAt},
        {"@ui_interaction_stealthkill2", InterfaceSpecial}
    };
    for (size_t i = 0; i < sizeof(tutorials) / sizeof(tutorials[0]); ++i)
        if (!_stricmp(label, tutorials[i].key)) return tutorials[i].prompt;
    return ReadFormattedPromptKind(record, now);
}

static bool CampaignKeypadAvailable(LONG64 now);
static DWORD CampaignHeldGrab(ULONGLONG now);

static volatile LONG64 s_swarmerSeen;
static bool PublishCampaignPrompt(const unsigned char* record, WORD type, LONG64 now, CampaignInterfacePrompt requested)
{
    if (!g_interfaceEnabled) return false;
    const CampaignInterfacePrompt stock = requested != InterfaceNone ? requested : CampaignPromptKind(record, type, now);
    const CampaignVehicleSeat seat = CurrentCampaignVehicleSeat(now);
    const bool vehicleFireHint = stock == InterfaceVehiclePrimary || stock == InterfaceVehicleSecondary;
    const bool staleFireHint = vehicleFireHint && !CampaignSeatCanFire(seat);
    const bool canEnterVehicle = seat == CampaignOnFoot &&
        InterfaceSignalFresh(ReadInterfaceSignal(&g_campaignVehicleEntryTick), now, 160);
    CampaignInterfacePrompt prompt = staleFireHint ? InterfaceNone : stock;
    const LONG64 lastSwarmer=ReadInterfaceSignal(&s_swarmerSeen);
    if(lastSwarmer && InterfaceSignalFresh(lastSwarmer,now,160) && seat==CampaignOnFoot &&
        (stock==InterfaceNone || stock==InterfaceSwap || stock==InterfacePickup || stock==InterfaceUse))
        prompt=InterfaceReleaseSwarmer;
    if ((stock == InterfaceThrowObject || stock == InterfaceNone) && CampaignHeldGrab(now))
        prompt = InterfaceReleaseGrab;
    if (canEnterVehicle && (staleFireHint || stock == InterfaceUse || stock == InterfaceNone))
        prompt = InterfaceEnterVehicle;
    const bool keypad = prompt == InterfaceNone && !staleFireHint && CampaignKeypadAvailable(now);
    if (keypad) prompt = InterfaceUse;
    // A prop under a scripted cue may publish after the lesson in the same
    // frame. Don't refresh the old timestamp here or it can never expire.
    if(prompt==InterfaceGrab || prompt==InterfacePickup || prompt==InterfaceSwap ||
       prompt==InterfaceUse || prompt==InterfaceReleaseGrab){
        const LONG64 last=ReadInterfaceSignal(&g_interfaceState->prompt);
        if((last&255)>=InterfaceRevive && (last&255)<=InterfaceStrike &&
           InterfaceSignalFresh(last>>8,now,165))return false;
    }
    if(prompt==InterfaceNone){
        LONG64 last=ReadInterfaceSignal(&g_interfaceState->prompt);
        if((last&255)>=InterfacePullLeft && (last&255)<=InterfaceStrike && InterfaceSignalFresh(last>>8,now,165))return false;
    }
    if(prompt>=InterfacePullLeft && prompt<=InterfaceRise)InterlockedExchange64(&lastTraversalCue,now);
    const LONG64 signal = (now << 8) | prompt;
    const LONG64 previous = InterlockedExchange64(&g_interfaceState->prompt, signal);
    static const bool trace = strstr(GetCommandLineA(), "-vr-interface-trace") != NULL;
    if (trace && (previous & 0xFF) != prompt)
    {
        char line[102];
        const int count = sprintf(line, "VR interface prompt id=%u stock-type=%u tick=%I64d\n",
            (unsigned int)prompt, (unsigned int)type, now);
        AppendTextFile("vr_interface_native.txt", line, count);
    }
    if (staleFireHint) return true;
    const LONG64 shown = ReadInterfaceSignal(&g_interfaceState->promptShown);
    return (stock != InterfaceNone || keypad || prompt == InterfaceReleaseSwarmer || prompt == InterfaceReleaseGrab) && (shown & 0xFF) == prompt &&
        InterfaceSignalFresh(shown >> 8, now, 450);
}

static CampaignInterfacePrompt CurrentCampaignPrompt(ULONGLONG now)
{
    if (!g_interfaceEnabled) return InterfaceNone;
    const LONG64 prompt = ReadInterfaceSignal(&g_interfaceState->prompt);
    return InterfaceSignalFresh(prompt >> 8, now, 450)
        ? (CampaignInterfacePrompt)(prompt & 0xFF) : InterfaceNone;
}

static bool CampaignPadlockPromptActive(ULONGLONG now)
{
    return CurrentCampaignPrompt(now) == InterfacePadlock;
}

static void PublishCampaignVisor(bool active, LONG64 now)
{
    if (g_interfaceEnabled)
        InterlockedExchange64(&g_interfaceState->visor, (now << 1) | (active ? 1 : 0));
}

static bool PublishCampaignNotice(const wchar_t* title, LONG64 now)
{
    if (!g_interfaceEnabled || !title ||
        !InterfaceSignalFresh(ReadInterfaceSignal(&g_interfaceState->heartbeat), now, 450)) return false;
    char text[sizeof(g_interfaceState->notice)] = {};
    const int count = WideCharToMultiByte(CP_UTF8, 0, title, -1, text, sizeof(text), NULL, NULL);
    if (count < 2) return false;
    InterlockedIncrement64(&g_interfaceState->noticeVersion);
    memcpy(g_interfaceState->notice, text, sizeof(text));
    InterlockedExchange64(&g_interfaceState->noticeTick, now);
    InterlockedIncrement64(&g_interfaceState->noticeVersion);
    return true;
}

static bool PublishCampaignAmmoNotice(LONG64 now)
{
    if (!g_interfaceEnabled ||
        !InterfaceSignalFresh(ReadInterfaceSignal(&g_interfaceState->heartbeat), now, 450)) return false;
    InterlockedExchange64(&g_interfaceState->ammoNoticeTick, now);
    if (strstr(GetCommandLineA(), "-vr-interface-trace"))
    {
        const char line[] = "VR ammo pickup notification routed.\n";
        AppendTextFile("vr_interface_native.txt", line, sizeof(line) - 1);
    }
    return true;
}

static void PublishCampaignZoom(const char* value)
{
    if (!g_interfaceEnabled || !value) return;
    char* tail;
    const double power = strtod(value, &tail);
    if (tail == value || (tail[0] != 'x' && tail[0] != 'X') || tail[1] ||
        !(power >= 1.0 && power <= 20.0)) return;
    InterlockedExchange64(&g_interfaceState->zoom, (LONG64)(power * 100.0 + 0.5));
}

