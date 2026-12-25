// Temporary PC-only probe for the installed game's optic assets and attachment state.
static void* FindCampaignOpticAccessory(void* item, const char* name)
{
    const ULONG_PTR method = (*(const ULONG_PTR**)item)[0x478 / 8];
    if (method < (ULONG_PTR)g_rifleGame || method >= (ULONG_PTR)g_rifleGame + 0x7B4000) return NULL;
    void* pool = ((void* (*)())(g_rifleGame + 0x26B40))();
    if (!pool) return NULL;
    unsigned char* entry = ((unsigned char* (*)(void*, const char*))(g_rifleGame + 0x26FA0))(pool, name);
    if (!entry) return NULL;
    const char* interned = (const char*)entry + 0x10;
    ++*(int*)entry;
    void* accessory = ((void* (*)(void*, const char**))method)(item, &interned);
    if (--*(int*)entry <= 0)
    {
        ((void (*)(void*, const char**))(g_rifleGame + 0x26C60))(pool, &interned);
        ((void (*)(void*))(g_rifleGame + 0x3920))(entry);
    }
    return accessory;
}

static void InspectCampaignOptics(void* item, ULONGLONG now)
{
    static const bool enabled = strstr(GetCommandLineA(), "-vr-sight-audit") != NULL;
    if (!enabled || !item) return;
    static const char* const names[] = {
        "Reflex", "AssaultScope", "SniperScope", "SScope",
        "KVoltIronsight", "AY69Ironsight", "GrendelIronsight", "MK60Ironsight",
        "ScarabIronsight", "FelineIronsight", "Ironsight"
    };
    static ULONGLONG next;
    if (now < next) return;
    next = now + 500;
    static unsigned previousIds[sizeof(names) / sizeof(names[0])];
    static void* previousWeapon;
    unsigned ids[sizeof(names) / sizeof(names[0])] = {};
    for (unsigned i = 0; i < sizeof(names) / sizeof(names[0]); ++i)
    {
        void* accessory = FindCampaignOpticAccessory(item, names[i]);
        void* entity = accessory ? *(void**)((unsigned char*)accessory + 0x18) : NULL;
        if (entity && *(const void**)entity == g_rifleEntities + 0xC9680)
            ids[i] = *(unsigned*)((unsigned char*)entity + 8);
    }
    if (previousWeapon != item || memcmp(previousIds, ids, sizeof(ids)))
    {
        previousWeapon = item;
        memcpy(previousIds, ids, sizeof(ids));
        char line[240];
        int used = sprintf(line, "Optics %.32s:", CampaignItemClass(item));
        for (unsigned i = 0; i < sizeof(names) / sizeof(names[0]); ++i)
            if (ids[i]) used += sprintf(line + used, " %s=%u", names[i], ids[i]);
        line[used++] = '\n';
        AppendTextFile("optics-audit.log", line, used);
    }

    static bool dumped;
    if (dumped) return;
    dumped = true;
    const unsigned char* system = (const unsigned char*)GetModuleHandleA("CrySystem.dll");
    void* env = *(void**)(g_rifleGame + GENV_RVA_IN_GAMEREAL);
    void* pak = env ? *(void**)((unsigned char*)env + PCRYPAK_OFF) : NULL;
    if (!system || !pak) return;
    const ULONG_PTR* table = *(const ULONG_PTR**)pak;
    const ULONG_PTR low = (ULONG_PTR)system, high = low + 0x41A000;
    if (table[31] < low || table[31] >= high || table[33] < low || table[33] >= high ||
        table[49] < low || table[49] >= high) return;
    typedef FILE* (*PakOpen)(void*, const char*, const char*, unsigned);
    typedef size_t (*PakRead)(void*, void*, size_t, size_t, FILE*);
    typedef int (*PakClose)(void*, FILE*);
    static const char* const paths[] = {
        "Engine/Shaders/HWScripts/CryFX/Scopes.cfx",
        "Shaders/HWScripts/CryFX/Scopes.cfx",
        "Scripts/Entities/Items/Crysis2/Accessories/Reflex.xml",
        "Scripts/Entities/Items/Crysis2/Accessories/SniperScope.xml",
        "Scripts/Entities/Items/Crysis2/Accessories/AssaultScope.xml",
        "Scripts/Entities/Items/Crysis2/Weapons/Humans/DSG1.xml",
        "Scripts/Entities/Items/Crysis2/Weapons/Humans/Scar.xml",
        "Scripts/Entities/Items/Crysis2/Weapons/Humans/Feline.xml",
        "Objects/Weapons/Attachments/EoTech/EoTech.mtl",
        "Objects/Weapons/Attachments/Scope_Sniper/Scope_Sniper.mtl",
        "Objects/Weapons/Attachments/Scope_Sniper/Scope_Sniper_zoom.mtl",
        "Objects/Weapons/Attachments/Scope_Assault/A_Scope_zoom.mtl",
        "Scripts/Entities/Items/Crysis2/Weapons/Humans/Scarab.xml",
        "Objects/Weapons/Attachments/EoTech/EoTech.cgf",
        "Objects/Weapons/Attachments/Scope_Sniper/Scope_Sniper_zoom_fp.cgf",
        "Objects/Weapons/US/SCAR_v2/SCAR_fp.cdf",
        "Objects/Weapons/US/Scarab/Scarab_fp.cdf",
        "Objects/Weapons/US/Feline/Feline_fp.cdf",
        "Scripts/Entities/Items/Crysis2/Weapons/Humans/CellSCARAB.xml",
        "Scripts/Entities/Items/Crysis2/Weapons/Humans/CellFeline.xml",
        "Scripts/Entities/Items/Crysis2/Weapons/Humans/CellSCAR.xml",
        "Objects/Weapons/Attachments/Scope_Assault/A_Scope_zoom.cgf",
        "Objects/Weapons/Attachments/Scope_Assault/A_Scope_fp.cgf",
        "Objects/Weapons/Attachments/Scope_Assault/A_Scope.mtl",
        "Objects/Weapons/Attachments/Scope_Assault/Scope_Assault.mtl",
        "Objects/Weapons/US/SCAR_v2/SCAR_v2_fp.chr",
        "Objects/Weapons/US/Scarab/Scarab_fp.chr",
        "Objects/Weapons/US/Feline/Feline_fp.chr",
        "Objects/Weapons/Attachments/Scope_Assault/Assault_Scope.mtl",
        "Objects/Weapons/Attachments/Scope_Assault/A_Scope_fp.mtl",
        "Objects/Weapons/Attachments/Scope_Assault/Scope_Assault_zoom.mtl",
        "Objects/Weapons/Attachments/EoTech/RedDot.dds",
        "Objects/Weapons/Attachments/EoTech/RedDot.tif",
        "Objects/Weapons/Attachments/Scope_Sniper/Textures/crosshair_2.dds",
        "Objects/Weapons/Attachments/Scope_Assault/Textures/crosshair_2.dds",
        "Scripts/PerkInfo/PerkInfo.xml",
        "Scripts/Entities/Items/Crysis2/Weapons/Humans/Swarmer.xml",
        "Scripts/Entities/Items/Crysis2/ammo/humans/swarmermissile.xml"
    };
    const size_t capacity = 1024 * 1024;
    char* data = (char*)malloc(capacity);
    if (!data) return;
    for (unsigned i = 0; i < sizeof(paths) / sizeof(paths[0]); ++i)
    {
        FILE* in = ((PakOpen)table[31])(pak, paths[i], "rb", 0);
        if (!in) continue;
        const size_t size = ((PakRead)table[33])(pak, data, 1, capacity, in);
        ((PakClose)table[49])(pak, in);
        if (size && size <= capacity)
        {
            char output[80], line[180];
            sprintf(output, i>35?"swarm-audit-%02u.txt":"optic-asset-%02u.txt", i);
            FILE* file = fopen(output, "wb");
            if (file) { fwrite(data, 1, size, file); fclose(file); }
            AppendTextFile("optics-audit.log", line,
                sprintf(line, "Read %s as %s (%llu bytes)\n", paths[i], output, (unsigned long long)size));
        }
    }
    free(data);
}
