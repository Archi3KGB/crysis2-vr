// Read the equipped weapon's stock magazine attachment and its original geometry.
struct ScarabMagazineAttachment
{
    void* object;
    const ULONG_PTR* methods;
};

static ScarabMagazineAttachment ReadScarabMagazineAttachment(void* entity, const char* name = "magazine")
{
    ScarabMagazineAttachment result = {};
    const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
    if (!entity || !animation || *(const void**)entity != g_rifleEntities + 0xC9680) return result;
    ULONG_PTR info[16] = {};
    const ULONG_PTR* entityMethods = *(const ULONG_PTR**)entity;
    if (!((bool (*)(void*, int, void*))entityMethods[0x240 / 8])(entity, 0, info) || !info[6]) return result;
    ULONG_PTR characterTable;
    if (!SafePeek((void*)info[6], &characterTable) || characterTable != animation + 0x1871A0) return result;

    // These entries are from CCharInstance and CAttachmentManager in the SDK build.
    void* manager = ((RifleGetObject)(animation + 0x1C1B0))((void*)info[6]);
    ULONG_PTR managerTable;
    if (!manager || !SafePeek(manager, &managerTable) || managerTable != animation + 0x187B10) return result;
    typedef void* (*FindAttachment)(void*, const char*);
    void* attachment = ((FindAttachment)(animation + 0xCB00))(manager, name);
    ULONG_PTR table;
    if (!attachment || !SafePeek(attachment, &table) || table != animation + 0x186CA0) return result;
    const ULONG_PTR* methods = (const ULONG_PTR*)table;
    // A magazine helper without bound geometry is not a removable magazine.
    if (!((RifleGetObject)methods[24])(attachment)) return result;
    result.object = attachment;
    result.methods = methods;
    return result;
}

static void* ReadCampaignMagazineMesh(void* item)
{
    ULONG_PTR entity = 0;
    if (!item || !SafePeek((unsigned char*)item + 0x18, &entity)) return NULL;
    const ScarabMagazineAttachment magazine = ReadScarabMagazineAttachment((void*)entity);
    if (!magazine.object) return NULL;
    void* binding = ((RifleGetObject)magazine.methods[24])(magazine.object);
    if (!binding) return NULL;
    const ULONG_PTR* methods = *(const ULONG_PTR**)binding;
    return ((RifleGetObject)methods[0x58 / 8])(binding);
}

static void AuditCampaignMagazineMesh(void* item, const char* name)
{
    if (!CampaignWeaponAuditEnabled() || !item) return;
    static void* previous;
    if (previous == item) return;
    previous = item;
    const ULONG_PTR animation = (ULONG_PTR)GetModuleHandleA("CryAnimation.dll");
    ULONG_PTR entity = 0, characterTable;
    if (!animation || !SafePeek((unsigned char*)item + 0x18, &entity) || !entity) return;
    const ULONG_PTR* entityMethods = *(const ULONG_PTR**)entity;
    for (int slot = 0; slot < 2; ++slot)
    {
        ULONG_PTR info[16] = {};
        if (!((bool (*)(void*, int, void*))entityMethods[0x240 / 8])((void*)entity, slot, info)) continue;
        if (!info[6] || !SafePeek((void*)info[6], &characterTable) || characterTable != animation + 0x1871A0) continue;
        void* manager = ((RifleGetObject)(animation + 0x1C1B0))((void*)info[6]);
        if (!manager || *(const ULONG_PTR*)manager != animation + 0x187B10) continue;
        const ULONG_PTR* methods = *(const ULONG_PTR**)manager;
        const int attachments = ((int (*)(void*))methods[8])(manager);
        char line[200];
        AppendTextFile("weapon-audit.log", line, sprintf(line,
            "Weapon %.34s slot=%d attachments=%d\n", name, slot, attachments));
        for (int i = 0; i < min(attachments, 48); ++i)
        {
            void* attachment = ((void* (*)(void*, int))methods[7])(manager, i);
            if (!attachment) continue;
            const ULONG_PTR* table = *(const ULONG_PTR**)attachment;
            const char* key = ((const char* (*)(void*))table[1])(attachment);
            const bool bone = (ULONG_PTR)table == animation + 0x186CA0;
            void* binding = bone ? ((RifleGetObject)table[24])(attachment) : NULL;
            AppendTextFile("weapon-audit.log", line, sprintf(line,
                "Weapon %.26s attachment %.45s slot=%d bone=%d bound=%d\n",
                name, key ? key : "", slot, bone, binding != NULL));
        }
    }
}

static const DWORD g_scarabMagazineHideFlags = 0x70000u;
static const char* g_scarabMagazineNames[] = { "magazine", "sep_magazine" };
static DWORD g_scarabHiddenItem;
static struct HiddenMagazineAttachment
{
    void* object;
    DWORD previousFlags;
} g_scarabHiddenAttachments[ARRAYSIZE(g_scarabMagazineNames)];
typedef DWORD (*ScarabAttachmentFlags)(void*);
typedef void (*SetScarabAttachmentFlags)(void*, DWORD);

static void RestoreScarabMagazine()
{
    if (!g_scarabHiddenItem) return;
    void* item = CampaignItemById(g_scarabHiddenItem);
    ULONG_PTR entity = 0;
    if (item) SafePeek((unsigned char*)item + 0x18, &entity);
    for (int i = 0; i < ARRAYSIZE(g_scarabHiddenAttachments); ++i)
    {
        HiddenMagazineAttachment& hidden = g_scarabHiddenAttachments[i];
        if (!hidden.object) continue;
        const ScarabMagazineAttachment magazine = ReadScarabMagazineAttachment((void*)entity, g_scarabMagazineNames[i]);
        if (magazine.object == hidden.object)
        {
            const DWORD flags = ((ScarabAttachmentFlags)magazine.methods[5])(magazine.object);
            ((SetScarabAttachmentFlags)magazine.methods[6])(magazine.object,
                (flags & ~g_scarabMagazineHideFlags) | hidden.previousFlags);
        }
        hidden.object = NULL;
    }
    g_scarabHiddenItem = 0;
}

struct ScarabMagazineFrame
{
    bool active;
    ScarabMagazineFrame() : active(false) {}
    ~ScarabMagazineFrame() { if (!active) RestoreScarabMagazine(); }

    void Hide(DWORD id, void* entity)
    {
        if (id != g_scarabHiddenItem) RestoreScarabMagazine();
        for (int i = 0; i < ARRAYSIZE(g_scarabHiddenAttachments); ++i)
        {
            const ScarabMagazineAttachment magazine = ReadScarabMagazineAttachment(entity, g_scarabMagazineNames[i]);
            if (!magazine.object) continue;
            HiddenMagazineAttachment& hidden = g_scarabHiddenAttachments[i];
            const DWORD flags = ((ScarabAttachmentFlags)magazine.methods[5])(magazine.object);
            if (hidden.object != magazine.object)
            {
                hidden.object = magazine.object;
                hidden.previousFlags = flags & g_scarabMagazineHideFlags;
                char line[128];
                AppendTextFile("campaign_rifle.txt", line, sprintf(line,
                    "Manual reload hid weapon attachment %s for item %u.\n", g_scarabMagazineNames[i], id));
            }
            if ((flags & g_scarabMagazineHideFlags) != g_scarabMagazineHideFlags)
                ((SetScarabAttachmentFlags)magazine.methods[6])(magazine.object, flags | g_scarabMagazineHideFlags);
            g_scarabHiddenItem = id;
            active = true;
        }
    }
};
