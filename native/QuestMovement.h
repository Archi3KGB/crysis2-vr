// XInput 1.3 layouts used by the version-checked campaign input module.
struct MovementGamepad { WORD buttons; BYTE leftTrigger, rightTrigger; SHORT leftX, leftY, rightX, rightY; };
struct MovementState { DWORD packet; MovementGamepad pad; };
struct MovementCaps { BYTE type, subtype; WORD flags; MovementGamepad pad; WORD leftMotor, rightMotor; };
struct QuestMovementPacket { ULONGLONG tick; float x, y, turn; DWORD buttons; float pitch; DWORD seat; };
C_ASSERT(sizeof(QuestMovementPacket) == 32);

#include "CampaignVehiclePad.h"
#include "CampaignInterface.h"

static bool CampaignVehicleCameraActive()
{
    return CurrentCampaignVehicleSeat(GetTickCount64()) != CampaignOnFoot;
}
typedef DWORD (WINAPI *MovementGetState)(DWORD, MovementState*);
typedef DWORD (WINAPI *MovementGetCaps)(DWORD, DWORD, MovementCaps*);

static MovementGetState g_originalMovementState;
static MovementGetCaps g_originalMovementCaps;
static PVOID volatile* g_movementStateSlot;
static PVOID volatile* g_movementCapsSlot;
static SRWLOCK g_movementLock = SRWLOCK_INIT;
static HANDLE g_movementMap, g_movementMutex;
static const QuestMovementPacket* g_movementData;
static QuestMovementPacket g_lastMovementPacket;
static ULONGLONG g_nextMovementOpen;
static bool g_questPadConnected;
static DWORD g_questPacketNumber;
static MovementGamepad g_previousGamepad;
static bool g_previousStickActive, g_previousTurnActive;
static DWORD g_previousButtons;
static const WORD g_questButtonMask = 0xF3FF;
static const DWORD g_questFireMask = 0x10000;
static const DWORD g_questZoomMask = 0x20000;
static const DWORD g_questWeaponMenuMask = 0x40000;
static const DWORD g_questGrenadeMask = 0x80000;
static const DWORD g_questFreeGripMask = 0x100000;
static const DWORD g_questGrabThrowMask = 0x200000;
static bool CampaignCanThrowHeldGrab(ULONGLONG now);
static volatile LONG64 g_lastQuestZoomTick;
static volatile LONG64 g_questWeaponMenuTick;
static volatile LONG64 g_questFireModeDue;
static volatile LONG64 g_questMeleeTick;
static volatile LONG64 g_questVisorTick;
static volatile LONG64 g_questGrenadeTick;
static volatile LONG g_questBeltGrenadeActive;
static volatile LONG64 g_questScarabBoltBlocked;
static bool g_questTriggerHeld, g_questTriggerForVisor, g_questTriggerBlocked;
static bool g_questVisorBeforeToggle;
static ULONGLONG g_questVisorToggleUntil;

typedef void (*InteractionHudUpdate)(void*, float);
typedef const unsigned char* (*InteractionHudActive)(void*);
typedef void (*InteractionHudEvent)(void*, const unsigned char*);
static InteractionHudUpdate g_originalInteractionHudUpdate;
static InteractionHudActive g_interactionHudActive;
static PVOID volatile* g_interactionHudUpdateSlot;
static void (*g_setStockPromptVisible)(void*, bool);
static InteractionHudEvent g_originalInteractionHudEvent;
static PVOID volatile* g_interactionHudEventSlot;
static const unsigned char* g_questRequestRecord;
static CampaignInterfacePrompt g_questRequestPrompt;
static DWORD g_sceneRequestId;
static volatile LONG64 g_sceneHudTarget;

static CampaignInterfacePrompt QuestPromptForRequest(DWORD action, DWORD target, const char* key)
{
    enum { PickUpItem = 1, ExchangeItem = 2, UseEntity = 4 };
    if (!target) return InterfaceNone;
    // Pickups and exchanges select itemPickup in the stock dispatcher. The request
    // can still carry a key from the last Use target, so classify these by action.
    if (action == PickUpItem) return InterfacePickup;
    if (action == ExchangeItem) return InterfaceSwap;
    if (action != UseEntity) return InterfaceNone;
    __try
    {
        // The stock Use branch shows the generic Use prompt when there is no custom key.
        if (!key || !*key) return InterfaceUse;
        if (!_stricmp(key, "@ui_interaction_resupply_ammo") || !_stricmp(key, "@ui_interaction_resupply_grenades")) return InterfacePickup;
        return CampaignAuthoredUsePrompt(key);
    }
    __except (EXCEPTION_EXECUTE_HANDLER) {}
    return InterfaceNone;
}

static void UpdateQuestInteractionRequest(void* hud, const unsigned char* event)
{
    enum { ShowHint = 0x4F, HideHint = 0x50, WorldInteraction = 0x51 };
    ULONG_PTR id = 0, payload = 0;
    if (event && SafePeek(event, &id) &&
        ((DWORD)id == WorldInteraction || (DWORD)id == ShowHint || (DWORD)id == HideHint) &&
        SafePeek(event + 8, &payload) && payload)
    {
        const unsigned char* data = (const unsigned char*)payload;
        ULONG_PTR slot = 0;
        const unsigned char* record = (const unsigned char*)hud + 0x468;
        if ((DWORD)id == WorldInteraction && SafePeek(data + 0x20, &slot) && !(BYTE)slot)
        {
            // This event writes the first world-interaction record. An empty request also clears it.
            ULONG_PTR request = 0, target = 0, action = 0, key = 0;
            if (SafePeek(data + 0x10, &request) && request)
            {
                const unsigned char* info = (const unsigned char*)request;
                SafePeek(info + 0x98, &target);
                SafePeek(info + 0xA0, &action);
                SafePeek(info + 0x10, &key);
            }
            const CampaignInterfacePrompt prompt = QuestPromptForRequest((DWORD)action, (DWORD)target, (const char*)key);
            static const bool trace = strstr(GetCommandLineA(), "-vr-interface-trace") != NULL;
            static DWORD lastTarget, lastAction;
            if (trace && (action || lastAction) &&
                ((DWORD)target != lastTarget || (DWORD)action != lastAction || prompt != g_questRequestPrompt))
            {
                lastTarget = (DWORD)target;
                lastAction = (DWORD)action;
                char identifier[72] = {}, line[235];
                __try { if (key) strncpy(identifier, (const char*)key, sizeof(identifier) - 1); }
                __except (EXCEPTION_EXECUTE_HANDLER) { identifier[0] = 0; }
                const int count = sprintf(line, "VR world interaction request action=%u target=%08x key=%s resolved=%u tick=%I64u\n",
                    lastAction, lastTarget, identifier, (unsigned int)prompt, GetTickCount64());
                AppendTextFile("vr_interface_native.txt", line, count);
            }
            g_questRequestRecord = record;
            g_questRequestPrompt = prompt;
            g_sceneRequestId = (DWORD)target;
        }
        else if (((DWORD)id == ShowHint || (DWORD)id == HideHint) &&
            SafePeek(data + 0x10, &slot) && (DWORD)slot == 1 && g_questRequestRecord == record)
        {
            // An authored event can replace or dismiss the same stock record.
            g_questRequestRecord = NULL;
            g_sceneRequestId = 0;
            g_questRequestPrompt = InterfaceNone;
        }
    }
    g_originalInteractionHudEvent(hud, event);
}

static void UpdateQuestInteractionPrompt(void* hud, float frameTime)
{
    g_originalInteractionHudUpdate(hud, frameTime);
    // Use the stock HUD's active record so expired and overridden prompts are ignored.
    const unsigned char* record = g_interactionHudActive(hud);
    ULONG_PTR flags = 0;
    if (record) SafePeek(record + 0x3E0, &flags);
    const LONG64 now = GetTickCount64();
    const CampaignInterfacePrompt requested = record && record == g_questRequestRecord && !(WORD)flags
        ? g_questRequestPrompt : InterfaceNone;
    InterlockedExchange64(&g_sceneHudTarget,record && record==g_questRequestRecord && !(WORD)flags &&
        g_sceneRequestId ? ((LONG64)(DWORD)now<<32)|g_sceneRequestId : 0);
    ULONG_PTR visible = 0;
    if (PublishCampaignPrompt(record, (WORD)flags, now, requested) && g_setStockPromptVisible &&
        SafePeek((unsigned char*)hud + 0x1B54, &visible) && (BYTE)visible)
        g_setStockPromptVisible(hud, false);
}

static void StartQuestInteractionPrompt()
{
    unsigned char* game = (unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    if (!game) return;
    const IMAGE_DOS_HEADER* dos = (const IMAGE_DOS_HEADER*)game;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    const IMAGE_NT_HEADERS64* pe = (const IMAGE_NT_HEADERS64*)(game + dos->e_lfanew);
    if (pe->Signature != IMAGE_NT_SIGNATURE || pe->FileHeader.TimeDateStamp != 0x4DFB2CA6 ||
        pe->OptionalHeader.SizeOfImage != 0xAFF000) return;

    const unsigned char activeLookup[] = {0x0F, 0x57, 0xC9, 0xF3, 0x0F, 0x10, 0x15, 0x49, 0x85, 0x48, 0x00};
    if (memcmp(game + 0x32F340, activeLookup, sizeof(activeLookup))) return;
    g_originalInteractionHudUpdate = (InteractionHudUpdate)(game + 0x335AC0);
    g_interactionHudActive = (InteractionHudActive)(game + 0x32F340);
    PVOID volatile* slot = (PVOID volatile*)(game + 0x835940);
    if (SetCameraProbeSlot(slot, (PVOID)g_originalInteractionHudUpdate, (PVOID)UpdateQuestInteractionPrompt))
    {
        g_interactionHudUpdateSlot = slot;
        static const unsigned char eventCode[] = {0x48,0x83,0xEC,0x58,0x8B,0x02,0x4C,0x8B,0xD1,0x83,0xC0,0xF0};
        if (!memcmp(game + 0x335D00, eventCode, sizeof(eventCode)))
        {
            PVOID volatile* eventSlot = (PVOID volatile*)(game + 0x835920);
            g_originalInteractionHudEvent = (InteractionHudEvent)(game + 0x335D00);
            if (SetCameraProbeSlot(eventSlot, (PVOID)g_originalInteractionHudEvent, (PVOID)UpdateQuestInteractionRequest))
                g_interactionHudEventSlot = eventSlot;
        }
        static const unsigned char showCode[] = {0x48,0x89,0x5C,0x24,0x08,0x57,0x48,0x83,0xEC,0x20};
        if (!memcmp(game + 0x32FAA0, showCode, sizeof(showCode)))
        {
            g_setStockPromptVisible = (void (*)(void*, bool))(game + 0x32FAA0);
            StartCampaignInterface();
        }
        const char line[] = "Quest interaction prompt tracking enabled.\n";
        AppendTextFile("quest_movement.txt", line, sizeof(line) - 1);
    }
}

static bool QuestVisorActive(ULONGLONG now)
{
    const ULONGLONG tick = (ULONGLONG)InterlockedCompareExchange64(&g_questVisorTick, 0, 0);
    return tick && tick <= now && now - tick <= 150;
}

static bool CampaignSuitModulesMenuActive(ULONGLONG now);

static DWORD CampaignSequencePromptButtons(CampaignInterfacePrompt prompt, bool visor)
{
    switch (prompt)
    {
        case InterfaceReleaseSwarmer: case InterfaceUse: case InterfacePickup: case InterfaceSwap: case InterfaceGrab:
        case InterfaceHoldDoor: case InterfaceOpenDoor: case InterfaceOpenGate:
        case InterfaceFindAmmo: case InterfaceReloadCheckpoint: case InterfaceEnterVehicle: return g_questFreeGripMask;
        case InterfacePowerKick: case InterfacePadlock: case InterfaceSpecial: return 0x0080u;
        case InterfaceDetachGun: return 0x0080u;
        case InterfaceLeaveGun: return 0x4000u;
        case InterfaceOpenVisor: return visor ? 0 : 0x0001u;
        case InterfaceCloseVisor: return visor ? 0x0001u : 0;
        case InterfaceTag: return visor ? g_questFireMask : 0;
        case InterfaceZoomVisor: return visor ? g_questZoomMask : 0;
        case InterfaceFire: case InterfaceThrowObject: return visor ? 0 : g_questFireMask;
        case InterfaceVehiclePrimary: return g_questFireMask;
        case InterfaceVehicleSecondary: return g_questZoomMask;
        case InterfaceCrouch: case InterfaceSlide: return 0x2000u;
        case InterfaceJump: case InterfaceLedge: return 0x1000u;
        case InterfaceArmor: return 0x0100u;
        case InterfaceCloak: return 0x0200u;
        case InterfaceSuitModules: return 0x0020u;
        case InterfaceVisionOff: case InterfaceNanovision: return 0x0002u;
        case InterfaceWeaponSetup: return g_questWeaponMenuMask;
        case InterfaceExplosives: return 0x0008u;
        default: return 0;
    }
}

static void RouteCampaignTrigger(DWORD buttons, MovementGamepad& pad, CampaignInterfacePrompt sequencePrompt)
{
    const ULONGLONG now = GetTickCount64();
    const bool visor = QuestVisorActive(now);
    if ((buttons & 1) && !(g_previousButtons & 1))
    {
        g_questVisorBeforeToggle = visor;
        g_questVisorToggleUntil = now + 900;
    }
    if (visor != g_questVisorBeforeToggle) g_questVisorToggleUntil = 0;
    const bool held = (buttons & g_questFireMask) != 0;
    if (!held || !g_questTriggerHeld)
    {
        g_questTriggerForVisor = visor;
        g_questTriggerBlocked = false;
    }
    else if (visor != g_questTriggerForVisor) g_questTriggerBlocked = true;
    if (held && (now < g_questVisorToggleUntil ||
        InterlockedCompareExchange(&g_questBeltGrenadeActive, 0, 0))) g_questTriggerBlocked = true;
    const ULONGLONG bolt = (ULONGLONG)InterlockedCompareExchange64(&g_questScarabBoltBlocked, 0, 0);
    if (held && !visor && bolt && now - bolt <= 180) g_questTriggerBlocked = true;
    const bool began = held && !g_questTriggerHeld;
    g_questTriggerHeld = held;
    if (!held || g_questTriggerBlocked) return;
    if (visor && sequencePrompt != InterfaceFire && sequencePrompt != InterfaceThrowObject)
    {
        pad.buttons |= 0x4000;
        if (began)
        {
            const char line[] = "Quest right trigger sent native visor tag input.\n";
            AppendTextFile("quest_movement.txt", line, sizeof(line) - 1);
        }
    }
    else if (!visor && sequencePrompt != InterfaceTag) pad.rightTrigger = 255;
}

static bool QuestZoomRecentlyHeld()
{
    const ULONGLONG tick = (ULONGLONG)InterlockedCompareExchange64(&g_lastQuestZoomTick, 0, 0);
    const ULONGLONG now = GetTickCount64();
    return tick && tick <= now && now - tick <= 650;
}
static volatile LONG g_movementStateLogged, g_movementCapsLogged, g_movementPacketLogged;

static volatile LONG swimElevation;
static volatile LONG64 s_uprightTick;
struct PitchRecovery {
    ULONGLONG since, last, start;
    bool active, expired;
    SHORT Update(bool allowed, float up, ULONGLONG now){
        if(!allowed || !last || now-last>160){since=start=0;active=expired=false;}
        last=now;
        if(!allowed)return 0;
        if(fabs(up)<.14f){since=start=0;active=expired=false;return 0;}
        if(expired)return 0;
        if(!active){
            if(fabs(up)<.94f){since=0;return 0;}
            if(!since)since=now;
            if(now-since<480)return 0;
            active=true;start=now;
        }
        if(now-start>3200){expired=true;active=false;return 0;}
        return (SHORT)((up>0?-1:1)*32767.f*min(.96f,.50f+.68f*fabs(up)));
    }
};
static void ReadQuestStick(SHORT& x, SHORT& y, SHORT& turn, DWORD& buttons, SHORT& pitch, DWORD& seat,
    CampaignInterfacePrompt& sequencePrompt)
{
    x = y = turn = pitch = 0;
    buttons = seat = 0;
    sequencePrompt = InterfaceNone;
    const ULONGLONG now = GetTickCount64();
    if (!g_movementData && now >= g_nextMovementOpen)
    {
        g_nextMovementOpen = now + 250;
        if (!g_movementMutex) g_movementMutex = CreateMutexA(NULL, FALSE, "Local\\Crysis2-CombinedQA-MovementLock-v5");
        g_movementMap = OpenFileMappingA(FILE_MAP_READ, FALSE, "Local\\Crysis2-CombinedQA-Movement-v5");
        if (g_movementMap)
        {
            g_movementData = (const QuestMovementPacket*)MapViewOfFile(g_movementMap, FILE_MAP_READ, 0, 0, sizeof(QuestMovementPacket));
            if (!g_movementData) { CloseHandle(g_movementMap); g_movementMap = NULL; }
        }
    }
    if (!g_movementData || !g_movementMutex) return;
    const DWORD lock = WaitForSingleObject(g_movementMutex, 0);
    if (lock == WAIT_OBJECT_0)
    {
        g_lastMovementPacket = *g_movementData;
        ReleaseMutex(g_movementMutex);
    }
    else if (lock == WAIT_ABANDONED)
    {
        memset(&g_lastMovementPacket, 0, sizeof(g_lastMovementPacket));
        ReleaseMutex(g_movementMutex);
    }
    // A publisher may be updating the packet. Keep the last complete sample until it expires.
    const QuestMovementPacket& packet = g_lastMovementPacket;
    const ULONGLONG sampled = GetTickCount64();
    if (!packet.tick || packet.tick > sampled || sampled - packet.tick > 180 ||
        !(fabs(packet.x) <= 1.0 && fabs(packet.y) <= 1.0 && fabs(packet.turn) <= 1.0 && fabs(packet.pitch) <= 1.0) ||
        (packet.seat & ~15u) != 0 || (packet.seat & 7u) > CampaignArmedDriver) return;
    x = (SHORT)(packet.x * 32767.0f);
    y = (SHORT)(packet.y * 32767.0f);
    turn = (SHORT)(packet.turn * 32767.0f);
    pitch = (SHORT)(packet.pitch * 32767.0f);
    seat = packet.seat;
    buttons = packet.buttons & (g_questButtonMask | g_questFireMask | g_questZoomMask | g_questWeaponMenuMask |
        g_questGrenadeMask | g_questFreeGripMask | g_questGrabThrowMask);
    if ((CampaignKeepsTrackedSequencePose() || (CurrentCampaignPrompt(sampled)>=InterfacePullLeft && CurrentCampaignPrompt(sampled)<=InterfaceStrike)) && (seat & 8u) == 0)
    {
        x = y = turn = pitch = 0;
        sequencePrompt = CurrentCampaignPrompt(sampled);
        const DWORD allowed = CampaignSuitModulesMenuActive(sampled)
            ? 0x0020u : CampaignSequencePromptButtons(sequencePrompt, QuestVisorActive(sampled));
        buttons &= 0x0010u | allowed;
        if(sequencePrompt>=InterfacePullLeft && sequencePrompt<=InterfaceRise && !CampaignSuitModulesMenuActive(sampled))
            buttons |= packet.buttons & 0x400000u;
        if(sequencePrompt>=InterfaceRevive && sequencePrompt<=InterfaceStrike &&
           (packet.buttons>>24)==(DWORD)sequencePrompt && !CampaignSuitModulesMenuActive(sampled))
            buttons |= packet.buttons & 0x400000u;
    }
    g_questPadConnected = true;
    if (InterlockedCompareExchange(&g_movementPacketLogged, 1, 0) == 0)
    {
        const char line[] = "Quest controller packet received.\n";
        AppendTextFile("quest_movement.txt", line, sizeof(line) - 1);
    }
}

static DWORD WINAPI ReadCampaignGamepad(DWORD user, MovementState* state)
{
    const DWORD result = g_originalMovementState(user, state);
    if (user == 0 && InterlockedCompareExchange(&g_movementStateLogged, 1, 0) == 0)
    {
        char line[100];
        const int size = sprintf(line, "XInput state poll for slot 0, driver result=%lu\n", result);
        AppendTextFile("quest_movement.txt", line, (unsigned long)size);
    }
    if (user != 0 || !state || (result != ERROR_SUCCESS && result != ERROR_DEVICE_NOT_CONNECTED)) return result;
    AcquireSRWLockExclusive(&g_movementLock);
    SHORT x, y, turn, pitch;
    DWORD buttons, seat;
    CampaignInterfacePrompt sequencePrompt;
    ReadQuestStick(x, y, turn, buttons, pitch, seat, sequencePrompt);
    const bool connected = g_questPadConnected;
    if (connected)
    {
        if (result == ERROR_DEVICE_NOT_CONNECTED) memset(state, 0, sizeof(*state));
        const CampaignVehicleSeat nativeSeat = CurrentCampaignVehicleSeat(GetTickCount64());
        if (nativeSeat != CampaignOnFoot || seat != CampaignOnFoot)
        {
            if (nativeSeat != CampaignOnFoot && (seat & 7) == (DWORD)nativeSeat)
            {
                if (seat & 8)
                {
                    state->pad.leftX = x;
                    state->pad.leftY = y;
                    state->pad.buttons |= (WORD)(buttons & g_questButtonMask);
                }
                else {
                    if(nativeSeat==CampaignGunner && IsGarageTurret()){
                        const ULONGLONG snap=InterlockedCompareExchange64(&garageAim,0,0);
                        const bool valid=snap && (DWORD)GetTickCount64()-(DWORD)(snap>>32)<130;
                        turn=valid?(SHORT)snap:0;pitch=valid?(SHORT)(snap>>16):0;
                    }
                    RouteCampaignVehiclePad(state->pad, nativeSeat, x, y, turn, pitch, buttons);
                }
            }
            // In a seat transition the last input for the old context is discarded.
            if (memcmp(&state->pad, &g_previousGamepad, sizeof(MovementGamepad)) != 0)
            {
                g_previousGamepad = state->pad;
                ++g_questPacketNumber;
            }
            state->packet = g_questPacketNumber;
            g_previousButtons = 0;
            ReleaseSRWLockExclusive(&g_movementLock);
            return ERROR_SUCCESS;
        }
        const bool active = x || y;
        if (active)
        {
            state->pad.leftX = x;
            state->pad.leftY = y;
        }
        const bool rotating = turn != 0;
        if (rotating) state->pad.rightX = turn;
        // Drive the stock swimmer using its own view pitch. Keep the VR eyes independent.
        static ULONGLONG settleUntil;
        ULONGLONG swimNow=GetTickCount64();
        const bool guidedPitch=pitch && !seat && (g_lastMovementPacket.buttons>>24)==0x80 &&
            !(buttons&0x10) && !CampaignKeepsTrackedSequencePose();
        if(guidedPitch)settleUntil=0;
        else if(pitch && active)settleUntil=swimNow+750;
        // High byte 0x80 is an eligibility hint, never a pad control or scene action.
        static PitchRecovery recovery={};
        const ULONGLONG poseTick=InterlockedCompareExchange64(&s_uprightTick,0,0);
        bool dry=poseTick && swimNow>=poseTick && swimNow-poseTick<120 && !seat && !pitch &&
            swimNow>=settleUntil && g_lastMovementPacket.tick && swimNow-g_lastMovementPacket.tick<150 &&
            (g_lastMovementPacket.buttons>>24)==0x80 && !(buttons&0x10) && !state->pad.rightY;
        float up=InterlockedCompareExchange(&swimElevation,0,0)*.0001f;
        bool wasActive=recovery.active;
        SHORT restore=recovery.Update(dry,up,swimNow);
        if(restore)state->pad.rightY=restore;
        if(wasActive!=recovery.active){
            char msg[120];AppendTextFile("quest_movement.txt",msg,sprintf(msg,"Body level tick=%I64u active=%d elevation=%.3f expired=%d\n",swimNow,(int)recovery.active,up,(int)recovery.expired));
        }
        if(guidedPitch && g_lastMovementPacket.tick && swimNow-g_lastMovementPacket.tick<150){
            // A stationary player can aim the Swarmer vertically without moving the eyes.
            const float diff=pitch/32767.f-up;
            if(fabs(diff)>.035f)state->pad.rightY=(SHORT)(32767.f*(diff<0?-1.f:1.f)*min(.96f,.48f+fabs(diff)*1.4f));
        } else if(swimNow<settleUntil && g_lastMovementPacket.tick && swimNow-g_lastMovementPacket.tick<180 && !CampaignKeepsTrackedSequencePose()){
            float diff=pitch/32767.f-InterlockedCompareExchange(&swimElevation,0,0)*.0001f;
            if(fabs(diff)>.055f)state->pad.rightY=(SHORT)(32767.f*(diff<0?-1.f:1.f)*min(.95f,.30f+fabs(diff)*1.15f));
        }
        if ((buttons & 0x0080) && !(g_previousButtons & 0x0080))
            InterlockedExchange64(&g_questMeleeTick, (LONG64)GetTickCount64());
        WORD questButtons = (WORD)(buttons & g_questButtonMask);
        if (buttons & g_questFreeGripMask) questButtons |= 0x4000;
        state->pad.buttons |= questButtons;
        const ULONGLONG inputTick = GetTickCount64();
        const bool holdingGrab = CampaignHeldGrab(inputTick) != 0;
        if (!holdingGrab && (buttons & g_questZoomMask))
        {
            state->pad.leftTrigger = 255;
            InterlockedExchange64(&g_lastQuestZoomTick, (LONG64)GetTickCount64());
        }
        RouteCampaignTrigger(holdingGrab ? buttons & ~g_questFireMask : buttons, state->pad, sequencePrompt);
        if ((buttons & g_questGrabThrowMask) && CampaignCanThrowHeldGrab(inputTick))
        {
            state->pad.rightTrigger = 255;
            if (!(g_previousButtons & g_questGrabThrowMask))
            {
                const char line[] = "Quest Left Grip release sent the native grab release.\n";
                AppendTextFile("quest_movement.txt", line, sizeof(line) - 1);
            }
        }
        if ((buttons & g_questWeaponMenuMask) && !(g_previousButtons & g_questWeaponMenuMask))
            InterlockedExchange64(&g_questWeaponMenuTick, (LONG64)GetTickCount64());
        if ((buttons & g_questGrenadeMask) && !(g_previousButtons & g_questGrenadeMask))
            InterlockedExchange64(&g_questGrenadeTick, (LONG64)GetTickCount64());
        const LONG64 fireModeDue = InterlockedCompareExchange64(&g_questFireModeDue, 0, 0);
        const LONG64 now = (LONG64)GetTickCount64();
        if (fireModeDue && now >= fireModeDue)
        {
            if (now - fireModeDue <= 130 && g_lastMovementPacket.tick &&
                g_lastMovementPacket.tick <= (ULONGLONG)now && (ULONGLONG)now - g_lastMovementPacket.tick <= 180)
            {
                if (!(g_previousGamepad.buttons & 0x0004))
                {
                    const char line[] = "Weapon menu sent the native fire-mode input.\n";
                    AppendTextFile("quest_movement.txt", line, sizeof(line) - 1);
                }
                state->pad.buttons |= 0x0004;
            }
            else
                InterlockedCompareExchange64(&g_questFireModeDue, 0, fireModeDue);
        }
        if(buttons & 0x400000u){
            switch(sequencePrompt){
                case InterfacePullLeft: state->pad.leftTrigger=255;break;
                case InterfacePullRight: state->pad.rightTrigger=255;break;
                case InterfaceHang: state->pad.buttons|=0x4000;break;
                case InterfaceHaul: case InterfaceCrawlForward: state->pad.leftY=32767;break;
                case InterfaceAdvance: state->pad.leftY=32767;break;
                case InterfaceSceneThrow: state->pad.rightTrigger=255;break;
                case InterfaceStrike: state->pad.buttons|=0x0080;break;
                case InterfaceInject: state->pad.buttons|=0x4000;break;
                case InterfaceRevive: case InterfaceRise: state->pad.buttons|=0x1000;break;
            }
        }
        if (memcmp(&state->pad, &g_previousGamepad, sizeof(MovementGamepad)) != 0)
        {
            g_previousGamepad = state->pad;
            ++g_questPacketNumber;
        }
        state->packet = g_questPacketNumber;
        if (active != g_previousStickActive || rotating != g_previousTurnActive || buttons != g_previousButtons)
        {
            char line[128];
            const int size = sprintf(line, "Quest movement tick=%I64u left=(%d,%d) turn=%d buttons=0x%04X\n", GetTickCount64(), x, y, turn, (unsigned int)buttons);
            AppendTextFile("quest_movement.txt", line, (unsigned long)size);
            g_previousStickActive = active;
            g_previousTurnActive = rotating;
            g_previousButtons = buttons;
        }
    }
    ReleaseSRWLockExclusive(&g_movementLock);
    return connected ? ERROR_SUCCESS : result;
}

static DWORD WINAPI ReadCampaignPadCaps(DWORD user, DWORD flags, MovementCaps* caps)
{
    const DWORD result = g_originalMovementCaps(user, flags, caps);
    if (user == 0 && InterlockedCompareExchange(&g_movementCapsLogged, 1, 0) == 0)
    {
        char line[100];
        const int size = sprintf(line, "XInput discovery for slot 0, driver result=%lu\n", result);
        AppendTextFile("quest_movement.txt", line, (unsigned long)size);
    }
    if (user != 0 || !caps || result != ERROR_DEVICE_NOT_CONNECTED) return result;
    AcquireSRWLockExclusive(&g_movementLock);
    SHORT x, y, turn, pitch;
    DWORD buttons, seat;
    CampaignInterfacePrompt sequencePrompt;
    ReadQuestStick(x, y, turn, buttons, pitch, seat, sequencePrompt);
    const bool connected = g_questPadConnected;
    ReleaseSRWLockExclusive(&g_movementLock);
    if (!connected) return result;
    memset(caps, 0, sizeof(*caps));
    caps->type = 1;
    caps->subtype = 1;
    caps->pad.buttons = g_questButtonMask;
    caps->pad.leftTrigger = caps->pad.rightTrigger = 255;
    caps->pad.leftX = caps->pad.leftY = caps->pad.rightX = caps->pad.rightY = 32767;
    return ERROR_SUCCESS;
}

static void StartQuestMovement()
{
    unsigned char* module = (unsigned char*)GetModuleHandleA("CryInput.dll");
    HMODULE xinput = GetModuleHandleA("xinput1_3.dll");
    if (!module || !xinput) return;
    const IMAGE_DOS_HEADER* dos = (const IMAGE_DOS_HEADER*)module;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    const IMAGE_NT_HEADERS64* pe = (const IMAGE_NT_HEADERS64*)(module + dos->e_lfanew);
    if (pe->Signature != IMAGE_NT_SIGNATURE || pe->FileHeader.TimeDateStamp != 0x4DFB2BB9 ||
        pe->OptionalHeader.SizeOfImage <= 0xF1C8) return;

    g_originalMovementState = (MovementGetState)GetProcAddress(xinput, "XInputGetState");
    g_originalMovementCaps = (MovementGetCaps)GetProcAddress(xinput, "XInputGetCapabilities");
    PVOID volatile* caps = (PVOID volatile*)(module + 0xF1B0);
    PVOID volatile* state = caps + 2;
    if (!g_originalMovementState || !g_originalMovementCaps ||
        *state != (PVOID)g_originalMovementState || *caps != (PVOID)g_originalMovementCaps) return;
    if (!SetCameraProbeSlot(caps, (PVOID)g_originalMovementCaps, (PVOID)ReadCampaignPadCaps)) return;
    if (!SetCameraProbeSlot(state, (PVOID)g_originalMovementState, (PVOID)ReadCampaignGamepad))
    {
        SetCameraProbeSlot(caps, (PVOID)ReadCampaignPadCaps, (PVOID)g_originalMovementCaps);
        return;
    }
    g_movementStateSlot = state;
    g_movementCapsSlot = caps;
    const char line[] = "Quest movement active in CryInput.\n";
    AppendTextFile("quest_movement.txt", line, sizeof(line) - 1);
    StartQuestInteractionPrompt();
}

static void StopQuestMovement()
{
    if (!g_movementStateSlot) return;
    if (g_interactionHudUpdateSlot)
    {
        SetCameraProbeSlot(g_interactionHudUpdateSlot, (PVOID)UpdateQuestInteractionPrompt, (PVOID)g_originalInteractionHudUpdate);
        g_interactionHudUpdateSlot = NULL;
    }
    if (g_interactionHudEventSlot)
    {
        SetCameraProbeSlot(g_interactionHudEventSlot, (PVOID)UpdateQuestInteractionRequest, (PVOID)g_originalInteractionHudEvent);
        g_interactionHudEventSlot = NULL;
        g_questRequestRecord = NULL;
        g_questRequestPrompt = InterfaceNone;
    }
    SetCameraProbeSlot(g_movementStateSlot, (PVOID)ReadCampaignGamepad, (PVOID)g_originalMovementState);
    SetCameraProbeSlot(g_movementCapsSlot, (PVOID)ReadCampaignPadCaps, (PVOID)g_originalMovementCaps);
    AcquireSRWLockExclusive(&g_movementLock);
    if (g_movementData) UnmapViewOfFile(g_movementData);
    if (g_movementMap) CloseHandle(g_movementMap);
    if (g_movementMutex) CloseHandle(g_movementMutex);
    g_movementData = NULL;
    g_movementMap = g_movementMutex = NULL;
    ReleaseSRWLockExclusive(&g_movementLock);
}

