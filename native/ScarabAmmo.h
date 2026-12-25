struct ScarabReloadState
{
    void* item;
    DWORD id;
    bool magazineOut;
    bool boltOpen;
    // An ephemeral receipt. The original transfer has already credited
    // reserve. Only a matching held-item return may debit this exact amount.
    DWORD returnToken;
    void* returnInventory;
    int returnedUnits;

    DWORD Flags() const
    {
        return (magazineOut ? g_scarabMagazineOut : 0u) | (boltOpen ? g_scarabBoltOpen : 0u);
    }
};

// The campaign carries at most a handful of items. Match both the id and item
// instance so a level transition cannot reuse an old ejection on a new rifle.
static ScarabReloadState g_scarabReloadStates[16];

typedef void (*SetManualAmmo)(void*, void*, int);
typedef int (*ReadManualAmmo)(void*, void*);

struct ManualReloadReserve
{
    void* ammoClass;
    int credit, engineRounds;
};

static void* g_manualReloadInventory;
static ManualReloadReserve g_manualReloadReserves[8];

static ManualReloadReserve* FindManualReloadReserve(void* inventory, void* ammoClass, bool allocate)
{
    if (inventory != g_manualReloadInventory)
    {
        g_manualReloadInventory = inventory;
        memset(g_manualReloadReserves, 0, sizeof(g_manualReloadReserves));
    }
    ManualReloadReserve* spare = NULL;
    for (int i = 0; i < ARRAYSIZE(g_manualReloadReserves); ++i)
    {
        ManualReloadReserve& entry = g_manualReloadReserves[i];
        if (entry.credit && entry.ammoClass == ammoClass) return &entry;
        if (!entry.credit && !spare) spare = &entry;
    }
    if (allocate && spare)
    {
        spare->ammoClass = ammoClass;
        return spare;
    }
    return NULL;
}

static int ReadManualReloadReserve(void* inventory, void* mode, int reserve)
{
    if (reserve < 0) return reserve;
    void* ammoClass = ((RifleGetObject)(*(const ULONG_PTR**)mode)[52])(mode);
    ManualReloadReserve* entry = FindManualReloadReserve(inventory, ammoClass, false);
    if (!entry) return reserve;
    if (reserve < entry->engineRounds)
    {
        // Make the ejected rounds available to stock reloads if native space opens up.
        const ULONG_PTR* methods = *(const ULONG_PTR**)inventory;
        const int total = reserve + entry->credit;
        ((SetManualAmmo)methods[0x220 / 8])(inventory, ammoClass, total);
        const int accepted = ((ReadManualAmmo)methods[0x228 / 8])(inventory, ammoClass);
        if (accepted >= reserve && accepted <= total)
        {
            entry->credit = total - accepted;
            reserve = accepted;
        }
    }
    entry->engineRounds = reserve;
    return reserve + entry->credit;
}

static bool TransferScarabAmmo(void* weapon, void* inventory, void* mode, int& magazine, int& reserve, int toReserve)
{
    if (!toReserve) return true;
    const ULONG_PTR* modeTable = *(const ULONG_PTR**)mode;
    const ULONG_PTR* weaponTable = *(const ULONG_PTR**)weapon;
    const ULONG_PTR* inventoryTable = *(const ULONG_PTR**)inventory;
    void* ammoClass = ((RifleGetObject)modeTable[52])(mode);
    if (!ammoClass || toReserve > magazine || -toReserve > reserve || reserve > INT_MAX - max(0, toReserve))
        return false;
    const SetManualAmmo setMagazine = (SetManualAmmo)weaponTable[0xC8 / 8];
    const SetManualAmmo setReserve = (SetManualAmmo)inventoryTable[0x220 / 8];
    const ReadManualAmmo readReserve = (ReadManualAmmo)inventoryTable[0x228 / 8];
    typedef int (*ReadMagazine)(void*);
    const ReadMagazine readMagazine = (ReadMagazine)modeTable[0x60 / 8];
    const int oldNative = readReserve(inventory, ammoClass);
    const int newMagazine = magazine - toReserve, newReserve = reserve + toReserve;
    ManualReloadReserve* entry = FindManualReloadReserve(inventory, ammoClass, toReserve > 0);
    const int oldCredit = entry ? entry->credit : 0;
    if (oldNative < 0 || oldNative + oldCredit != reserve) return false;

    // Debit the loaded magazine first on ejection. For seating consume any
    // previously ejected excess before taking space from the native reserve.
    const int nativeTarget = toReserve > 0 ? newReserve : min(oldNative, newReserve);
    int accepted = oldNative;
    bool succeeded = false;
    if (toReserve > 0)
    {
        setMagazine(weapon, ammoClass, newMagazine);
        if (readMagazine(mode) == newMagazine)
        {
            setReserve(inventory, ammoClass, nativeTarget);
            accepted = readReserve(inventory, ammoClass);
            succeeded = accepted >= oldNative && accepted <= nativeTarget && (accepted == nativeTarget || entry);
        }
    }
    else
    {
        if (nativeTarget != oldNative) setReserve(inventory, ammoClass, nativeTarget);
        accepted = readReserve(inventory, ammoClass);
        if (accepted == nativeTarget)
        {
            setMagazine(weapon, ammoClass, newMagazine);
            succeeded = readMagazine(mode) == newMagazine;
        }
    }
    if (!succeeded)
    {
        if (readMagazine(mode) != magazine) setMagazine(weapon, ammoClass, magazine);
        if (accepted != oldNative) setReserve(inventory, ammoClass, oldNative);
        magazine = readMagazine(mode);
        reserve = readReserve(inventory, ammoClass) + oldCredit;
        return false;
    }
    if (entry)
    {
        entry->credit = newReserve - accepted;
        entry->engineRounds = accepted;
    }
    magazine = newMagazine;
    reserve = newReserve;
    return true;
}

static DWORD UpdateScarabAmmo(void* item, void* weapon, void* inventory, void* mode, int capacity,
    bool tracked, int& magazine, int& reserve)
{
    static DWORD lastCommand;
    ScarabReloadState* state = NULL;
    ScarabReloadState* freeSlot = NULL;
    for (int i = 0; i < ARRAYSIZE(g_scarabReloadStates); ++i)
    {
        ScarabReloadState& slot = g_scarabReloadStates[i];
        if (!slot.item || CampaignItemById(slot.id) != slot.item)
        {
            if (!freeSlot) freeSlot = &slot;
        }
        else if (slot.item == item)
        {
            state = &slot;
            break;
        }
    }

    if (!tracked) return state ? state->Flags() : 0u;
    if (!(g_riflePose.handFlags & g_rifleScarabReload))
    {
        if (state) { state->item = NULL; state->returnToken = 0; }
        return 0;
    }

    const DWORD command = g_riflePose.scarabReloadCommand;
    const char* weaponName = CampaignItemClass(item);
    const DWORD id = g_riflePose.scarabReloadItem;
    const bool fresh = command && command != lastCommand && CampaignItemById(id) == item;
    if (fresh) lastCommand = command;
    const DWORD action = fresh ? command & 7u : 0;
    // A deliberate VR cycle is an inventory discard, never a transfer to reserve.
    // The command is edge-triggered even if the bridge repeats a pending sample.
    if (action == 4 && !IsNovaReloadItem(item) && (!state || !state->boltOpen) &&
        magazine > 0 && (state || freeSlot))
    {
        const ULONG_PTR* modeTable = *(const ULONG_PTR**)mode;
        void* ammoClass = ((RifleGetObject)modeTable[52])(mode);
        if (!ammoClass) return state ? state->Flags() : 0;
        const SetManualAmmo setCount = (SetManualAmmo)(*(const ULONG_PTR**)weapon)[0xC8 / 8];
        typedef int (*ReadCount)(void*);
        const ReadCount readCount = (ReadCount)modeTable[0x60 / 8];
        const int before = magazine;
        if (readCount(mode) != before) return state ? state->Flags() : 0;
        setCount(weapon, ammoClass, before - 1);
        magazine = readCount(mode);
        if (magazine != before - 1)
        {
            if (magazine != before) setCount(weapon, ammoClass, before);
            magazine = readCount(mode);
            return state ? state->Flags() : 0;
        }
        if (!magazine)
        {
            if (!state)
            {
                state = freeSlot;
                state->item = item;
                state->id = id;
                state->magazineOut = false;
            }
            state->boltOpen = true;
        }
        g_scarabSlideAck = command;
        StartScarabDiscardEffect(id);
        char line[145];
        AppendTextFile("campaign_rifle.txt", line, sprintf(line,
            "%.24s VR cycle item=%u command=%u total=%d->%d reserve=%d.\n", weaponName, id, command, before, magazine, reserve));
        return state ? state->Flags() : 0;
    }
    // A stock animation may start during the first empty frame, before
    // the manual state is stored below. Include that frame in the same guard.
    const bool firstEmptyFrame = !state && freeSlot && !magazine && !IsNovaReloadItem(item);
    if (state || firstEmptyFrame)
    {
        const ULONG_PTR* modeTable = *(const ULONG_PTR**)mode;
        const bool known = modeTable[18] == (ULONG_PTR)(g_rifleGame + 0x29EA60) &&
            modeTable[19] == (ULONG_PTR)(g_rifleGame + 0x29EC40);
        const bool animating = known && ((bool (*)(void*, bool))modeTable[18])(mode, true);
        if (animating) ((void (*)(void*))modeTable[19])(mode);
        if (firstEmptyFrame || animating)
        {
            static DWORD lastReport;
            const DWORD now = GetTickCount();
            if (firstEmptyFrame || now - lastReport >= 500)
            {
                lastReport = now;
                char line[144];
                AppendTextFile("campaign_rifle.txt", line, sprintf(line,
                    "Manual VR presentation tick=%lu firstEmpty=%d known=%d stockCancel=%d\n",
                    now, firstEmptyFrame, known, animating));
            }
        }
    }
    if (state)
    {
        if (state->magazineOut)
        {
            if (!magazine) state->boltOpen = true;
            const int chamber = state->boltOpen ? 0 : 1;
            if (magazine > chamber && !TransferScarabAmmo(weapon, inventory, mode, magazine, reserve, magazine - chamber))
                return state->Flags();
            const bool returning = action == 5 && !IsNovaReloadItem(item) && state->returnToken == command &&
                state->returnInventory == inventory && state->returnedUnits >= 0 &&
                state->returnedUnits <= capacity && state->returnedUnits <= reserve;
            const int debit = returning ? state->returnedUnits : min(capacity, reserve);
            if ((returning || (action == 2 && reserve > 0)) &&
                TransferScarabAmmo(weapon, inventory, mode, magazine, reserve, -debit))
            {
                state->magazineOut = false;
                state->returnToken = 0;
                state->returnInventory = NULL;
                state->returnedUnits = 0;
                if (returning)
                {
                    char receipt[120];
                    AppendTextFile("campaign_rifle.txt", receipt, sprintf(receipt,
                        "VR held item returned item=%u token=%u units=%d reserve=%d\n", id, command, debit, reserve));
                }
                char line[130];
                AppendTextFile("campaign_rifle.txt", line, sprintf(line,
                    "%s seated a magazine: total=%d chamber=%d reserve=%d boltOpen=%d.\n",
                    weaponName, magazine, chamber, reserve, state->boltOpen));
                MechanicalCue(weaponName,MagOn,chamber==0); if (!state->boltOpen) state->item = NULL;
            }
            return state->Flags();
        }
        if (action == 3 && state->boltOpen && magazine > 0)
        {
            g_scarabSlideAck = command;
            state->item = NULL;
            char line[104];
            AppendTextFile("campaign_rifle.txt", line, sprintf(line, "%s closed after manual release.\n",
                IsNovaReloadItem(item) ? "Nova slide" : "tracked inventory"));
            return 0;
        }
    }
    if (action == 1 && (state || freeSlot))
    {
        const int chamber = magazine > 0 && (!state || !state->boltOpen) ? 1 : 0;
        const int transferred = magazine - chamber;
        if (!TransferScarabAmmo(weapon, inventory, mode, magazine, reserve, transferred))
        {
            char line[104];
            AppendTextFile("campaign_rifle.txt", line, sprintf(line,
                "%s ejection rejected because the ammo transfer did not balance.\n", weaponName));
            return state ? state->Flags() : 0u;
        }
        ScarabReloadState& slot = state ? *state : *freeSlot;
        slot.item = item;
        slot.id = id;
        slot.magazineOut = true;
        slot.returnToken = IsNovaReloadItem(item) ? 0 : (command & ~7u) | 5u;
        slot.returnInventory = inventory;
        slot.returnedUnits = transferred;
        slot.boltOpen = chamber == 0; MechanicalCue(weaponName,MagOff,chamber==0);
        char line[150];
        AppendTextFile("campaign_rifle.txt", line, sprintf(line,
            "%s ejected magazine. item=%u chamber=%d reserve=%d boltOpen=%d\n", weaponName, id, chamber, reserve, slot.boltOpen));
        return slot.Flags();
    }
    // The last shot opens the bolt even before the player ejects its magazine.
    if (!magazine && !state && freeSlot)
    {
        freeSlot->item = item;
        freeSlot->id = *(const DWORD*)((const unsigned char*)item + 0x10);
        freeSlot->magazineOut = false;
        freeSlot->boltOpen = true;
        state = freeSlot;
    }
    return state ? state->Flags() : 0u;
}

