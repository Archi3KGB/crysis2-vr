// The weapon setup and suit modules share an in-fiction HUD state and VR panel.
static UpgradeSnapshot g_weaponSnapshot;
static char g_weaponTitleId[80];
static PVOID volatile* g_weaponMenuTable;
static UpgradeMenuFn g_weaponFrame, g_weaponExit, g_weaponPushData;
static UpgradeMenuCommand g_weaponCommand;
static void* g_weaponMenu, *g_weaponCapture, *g_weaponRows, *g_weaponInfo;
static ULONGLONG g_weaponSerial;
static bool g_weaponHidden, g_weaponCycleOnClose, g_weaponOverflow;
static const DWORD kWeaponDefault = 8;
static const char kCycleFireMode[] = "CycleFireMode";

static bool WeaponSetupIsOpen() { return g_weaponMenu != NULL; }

static DWORD WeaponChoiceKey(const char* id)
{
    DWORD hash = 2166136261u;
    for (const unsigned char* c = (const unsigned char*)id; *c; ++c)
        hash = (hash ^ *c) * 16777619u;
    return hash ? hash : 1;
}

static int WeaponPanelSlot(const char* slot)
{
    if (!strcmp(slot, "scope")) return 0;
    if (!strcmp(slot, "bottom")) return 2;
    if (!strcmp(slot, "barrel") || !strcmp(slot, "side") || !strcmp(slot, "muzzle")) return 1;
    return -1;
}

static void CaptureWeaponFlash(void* object, const char* method, const UpgradeFlashValue* args, unsigned int count)
{
    if (!method) return;
    // Stats arrive before setWeapon, sometimes on a second Flash object.
    if (args && count==3 && !strcmp(method,"setWeaponInfoStat") && args[0].type==7 && args[0].text && args[1].type==3 && args[2].type==3)
    {
        static const char* keys[]={"stat_damage","stat_accuracy","stat_range","stat_rate_of_fire","stat_mobility"};
        for(int i=0;i<5;i++) if(!strcmp(args[0].text,keys[i]))
        {
            if(object!=g_readoutOwner){ g_readoutOwner=object; memset(&g_readout,0,sizeof(g_readout)); }
            int value=args[2].number;
            if(value>=0 && value<=10 && (!(g_readout.present&(1u<<i)) || value!=g_readout.values[i])){
                g_readout.values[i]=value; g_readout.present|=1u<<i; ++g_weaponSnapshot.revision;
            }
            break;
        }
        return;
    }
    if(args && count==2 && !strcmp(method,"setWeapon") && args[0].type==7 && args[1].type==7 &&
       args[0].text && args[1].text && !strncmp(args[0].text,"@mp_e",5))
    {
        if(object!=g_readoutOwner){g_readoutOwner=object;memset(&g_readout,0,sizeof(g_readout));}
        if(!g_readout.name[0] || strcmp(g_weaponTitleId,args[0].text)){
            memset(g_readout.name,0,sizeof(g_readout.name));memset(g_readout.description,0,sizeof(g_readout.description));
            CopyUpgradeText(g_weaponTitleId,sizeof(g_weaponTitleId),args[0].text);
            typedef const wchar_t* (*LocalTitle)(const char*,const char*,const char*,const char*,const char*);
            const wchar_t* title=((LocalTitle)(g_upgradeGame+0x5DE670))(args[0].text,NULL,NULL,NULL,NULL);
            if(!title || !*title || *title==L'@' || !_wcsnicmp(title,L"mp_e",4) || !WideCharToMultiByte(CP_UTF8,0,title,-1,g_readout.name,sizeof(g_readout.name),NULL,NULL))
                CopyUpgradeText(g_readout.name,sizeof(g_readout.name),args[0].text+5);
            if(g_upgradeGame && !strncmp(args[1].text,"@hud_tac_",9)){
                typedef const wchar_t* (*FormatLabel)(const char*,const char*,const char*,const char*,const char*);
                const wchar_t* s=((FormatLabel)(g_upgradeGame+0x5DE670))(args[1].text,NULL,NULL,NULL,NULL);
                if(s && *s && *s!=L'@' && wcsncmp(s,L"hud_tac_",8))
                    WideCharToMultiByte(CP_UTF8,0,s,-1,g_readout.description,sizeof(g_readout.description),NULL,NULL);
                g_readout.description[511]=0;
            }
            ++g_weaponSnapshot.revision;
        }
        return;
    }
    if (!strcmp(method, "clearAttachments_new"))
    {
        g_weaponCapture = object;
        g_weaponSnapshot.count = 0;
        g_weaponOverflow = false;
        ++g_weaponSnapshot.revision;
        return;
    }
    if (object != g_weaponCapture || !args) return;
    const bool basic = !strcmp(method, "addDefaultAttachment_new") && count == 3;
    const bool optional = !strcmp(method, "addAttachment_new") && count == 4 && args[3].type == 2;
    const bool mounted = !strcmp(method, "mountedAttachment_new") && count == 2;
    if ((!basic && !optional && !mounted) || args[0].type != 7 || args[1].type != 7 ||
        !args[0].text || !args[1].text) return;
    const int slot = WeaponPanelSlot(args[0].text);
    if (slot < 0) { g_weaponOverflow = true; return; }
    UpgradeRow* match = NULL;
    for (DWORD i = 0; i < g_weaponSnapshot.count; ++i)
    {
        UpgradeRow& row = g_weaponSnapshot.rows[i];
        if (row.slot == slot && !strcmp(row.id, args[1].text)) { match = &row; break; }
    }
    if (mounted)
    {
        if (match) match->flags |= kUpgradeEquipped;
        return;
    }
    if (match || args[2].type != 7) return;
    if (g_weaponSnapshot.count == kUpgradeRows) { g_weaponOverflow = true; return; }
    UpgradeRow& row = g_weaponSnapshot.rows[g_weaponSnapshot.count];
    memset(&row, 0, sizeof(row));
    if (!CopyUpgradeText(row.id, sizeof(row.id), args[1].text) ||
        !CopyUpgradeText(row.label, sizeof(row.label), args[2].text)) { g_weaponOverflow = true; return; }
    row.slot = slot;
    row.flags = (basic || args[3].truth ? kUpgradeOwned | kUpgradeUnlocked : 0) | (basic ? kWeaponDefault : 0);
    ++g_weaponSnapshot.count;

    if (basic && !strcmp(row.id, "SemiAutomaticFire") && g_weaponSnapshot.count < kUpgradeRows)
    {
        UpgradeRow& mode = g_weaponSnapshot.rows[g_weaponSnapshot.count++];
        memset(&mode, 0, sizeof(mode));
        mode.slot = 3;
        mode.flags = kUpgradeOwned | kUpgradeUnlocked | (g_weaponCycleOnClose ? kUpgradeEquipped : 0);
        strcpy(mode.id, kCycleFireMode);
        strcpy(mode.label, "Switch fire mode");
    }
}

static void SetWeaponStockHidden(bool hide)
{
    if (!g_weaponRows || hide == g_weaponHidden) return;
    UpgradeFlashValue visible = {};
    visible.type = 2;
    visible.truth = hide ? 0 : 1;
    if (!g_upgradeSet(g_weaponRows, "_visible", &visible)) return;
    if (g_weaponInfo) g_upgradeSet(g_weaponInfo, "_visible", &visible);
    g_weaponHidden = hide;
}

static void SelectWeaponRow(void* menu, const UpgradeRow& row, ULONGLONG now)
{
    if (!(row.flags & kUpgradeOwned)) return;
    if (!strcmp(row.id, kCycleFireMode))
    {
        // The native fire-mode input is accepted once Weapon Setup has closed.
        // Mark the pending change and keep the panel open for further selections.
        g_weaponCycleOnClose = !g_weaponCycleOnClose;
        for (DWORD i = 0; i < g_weaponSnapshot.count; ++i)
        {
            UpgradeRow& mode = g_weaponSnapshot.rows[i];
            if (!strcmp(mode.id, kCycleFireMode)) mode.flags ^= kUpgradeEquipped;
        }
        ++g_weaponSnapshot.revision;
        const char* note = g_weaponCycleOnClose ? "Weapon setup queued a fire-mode change.\n" :
            "Weapon setup cleared the queued fire-mode change.\n";
        AppendTextFile("campaign_upgrades.txt", note, (DWORD)strlen(note));
        return;
    }
    char id[sizeof(row.id)];
    const char* command = "attach_primary";
    if (row.flags & kWeaponDefault)
    {
        const UpgradeRow* equipped = NULL;
        for (DWORD i = 0; i < g_weaponSnapshot.count; ++i)
        {
            const UpgradeRow& other = g_weaponSnapshot.rows[i];
            if (other.slot == row.slot && (other.flags & kUpgradeEquipped) && !(other.flags & kWeaponDefault))
                equipped = &other;
        }
        if (!equipped) return;
        memcpy(id, equipped->id, sizeof(id));
        command = "detach_primary";
    }
    else
    {
        if (row.flags & kUpgradeEquipped) return;
        memcpy(id, row.id, sizeof(id));
    }
    g_weaponCommand(menu, command, id);
    g_weaponPushData(menu);
    static const bool trace = strstr(GetCommandLineA(), "-vr-weapon-audit") != NULL;
    if (trace)
    {
        char line[155];
        AppendTextFile("weapon-audit.log", line, sprintf(line, "Weapon setup tick=%I64u %s %s\n", now, command, id));
    }
}

static void UpdateWeaponMenu(void* menu)
{
    g_weaponFrame(menu);
    void* rows = *(void**)((unsigned char*)menu + 0x28);
    void* info = *(void**)((unsigned char*)menu + 0x30);
    if (!rows || rows != g_weaponCapture || *(PVOID volatile**)rows != g_upgradeObjectTable) return;
    if (info && *(PVOID volatile**)info != g_upgradeObjectTable) info = NULL;
    const ULONGLONG now = GetTickCount64();
    if (g_weaponMenu != menu)
    {
        g_weaponMenu = menu;
        g_weaponRows = rows;
        g_weaponInfo = info;
        g_weaponSerial = 0;
        g_weaponSnapshot.session = now;
        g_weaponSnapshot.progress = -1;
    }
    UpgradeRequest request = {};
    if (LockUpgrades())
    {
        request = g_upgradeBridge->host;
        ReleaseMutex(g_upgradeMutex);
    }
    const bool visible = !g_weaponOverflow && g_weaponSnapshot.count &&
        request.session == g_weaponSnapshot.session && request.visibleTick &&
        request.visibleTick <= now && now - request.visibleTick <= 300;
    SetWeaponStockHidden(visible);
    if (visible && g_weaponHidden && request.serial && request.serial != g_weaponSerial)
    {
        g_weaponSerial = request.serial;
        const bool recent = request.commandTick && request.commandTick <= now && now - request.commandTick <= 200 &&
            UpgradeGameFocused();
        if (recent && request.kind == 3)
            InterlockedExchange64(&g_questWeaponMenuTick, (LONG64)now);
        else if (recent && request.kind == 1)
        {
            const UpgradeRow* choice = NULL;
            if (request.reserved)
            {
                // Flash can rebuild its rows between the trigger press and the
                // next game frame. Resolve the intended attachment by its ID.
                for (DWORD i = 0; i < g_weaponSnapshot.count; ++i)
                    if (WeaponChoiceKey(g_weaponSnapshot.rows[i].id) == request.reserved)
                    {
                        if (choice) { choice = NULL; break; }
                        choice = &g_weaponSnapshot.rows[i];
                    }
            }
            else if (request.revision == g_weaponSnapshot.revision && request.row >= 0 &&
                (DWORD)request.row < g_weaponSnapshot.count)
                choice = &g_weaponSnapshot.rows[request.row];
            if (choice) SelectWeaponRow(menu, *choice, now);
        }
    }
    g_weaponSnapshot.tick = now;
    g_weaponSnapshot.hidden = g_weaponHidden ? 1 : 0;
    if (LockUpgrades())
    {
        g_upgradeBridge->native = g_weaponSnapshot;
        g_upgradeBridge->readout = g_weaponInfo && g_weaponInfo==g_readoutOwner ? g_readout : WeaponReadout{};
        ReleaseMutex(g_upgradeMutex);
    }
}

static void CloseWeaponMenu(void* menu)
{
    if (g_weaponMenu == menu)
    {
        SetWeaponStockHidden(false);
        g_weaponMenu = g_weaponRows = g_weaponInfo = g_weaponCapture = NULL;
        g_readoutOwner=NULL;
        memset(&g_readout,0,sizeof(g_readout));
        g_weaponHidden = false;
        memset(&g_weaponSnapshot, 0, sizeof(g_weaponSnapshot));
        if (g_weaponCycleOnClose)
            InterlockedExchange64(&g_questFireModeDue, (LONG64)GetTickCount64() + 160);
        g_weaponCycleOnClose = false;
        if (LockUpgrades())
        {
            g_upgradeBridge->native = g_weaponSnapshot;
            ReleaseMutex(g_upgradeMutex);
        }
    }
    g_weaponExit(menu);
}

static void StopCampaignWeaponMenu()
{
    if (!g_weaponMenuTable) return;
    SetCameraProbeSlot(g_weaponMenuTable + 4, (PVOID)UpdateWeaponMenu, (PVOID)g_weaponFrame);
    SetCameraProbeSlot(g_weaponMenuTable + 6, (PVOID)CloseWeaponMenu, (PVOID)g_weaponExit);
    g_weaponMenuTable = NULL;
}

static void StartCampaignWeaponMenu()
{
    const ULONG_PTR game = (ULONG_PTR)g_upgradeGame;
    PVOID volatile* menu = (PVOID volatile*)(game + 0x861248);
    ULONG_PTR frame, command, close;
    if (!SafePeek((const void*)(menu + 4), &frame) || frame != game + 0x427A20 ||
        !SafePeek((const void*)(menu + 5), &command) || command != game + 0x427600 ||
        !SafePeek((const void*)(menu + 6), &close) || close != game + 0x41FED0) return;
    static const unsigned char pushData[] = {0x40,0x53,0x55,0x56,0x57,0x41,0x54};
    if (memcmp((const void*)(game + 0x4258D0), pushData, sizeof(pushData))) return;
    g_weaponFrame = (UpgradeMenuFn)frame;
    g_weaponExit = (UpgradeMenuFn)close;
    g_weaponCommand = (UpgradeMenuCommand)command;
    g_weaponPushData = (UpgradeMenuFn)(game + 0x4258D0);
    g_weaponMenuTable = menu;
    if (!SetCameraProbeSlot(menu + 6, (PVOID)close, (PVOID)CloseWeaponMenu) ||
        !SetCameraProbeSlot(menu + 4, (PVOID)frame, (PVOID)UpdateWeaponMenu))
        StopCampaignWeaponMenu();
}

