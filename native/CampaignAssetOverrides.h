// Create loose overrides from the player's own assets before the campaign loads.
struct CampaignAssetReader
{
    typedef FILE* (*Open)(void*, const char*, const char*, unsigned);
    typedef size_t (*Read)(void*, void*, size_t, size_t, FILE*);
    typedef int (*Close)(void*, FILE*);

    void* pak;
    const ULONG_PTR* table;

    bool Attach(const unsigned char* game)
    {
        const unsigned char* system = (const unsigned char*)GetModuleHandleA("CrySystem.dll");
        if (!game || !system) return false;
        void* env = *(void**)(game + GENV_RVA_IN_GAMEREAL);
        pak = env ? *(void**)((unsigned char*)env + PCRYPAK_OFF) : NULL;
        if (!pak) return false;
        table = *(const ULONG_PTR**)pak;
        const ULONG_PTR low = (ULONG_PTR)system, high = low + 0x41A000;
        return table[31] >= low && table[31] < high && table[33] >= low && table[33] < high &&
            table[49] >= low && table[49] < high;
    }

    size_t ReadText(const char* path, char* data, size_t capacity) const
    {
        FILE* file = ((Open)table[31])(pak, path, "rb", 0);
        if (!file) return 0;
        const size_t size = ((Read)table[33])(pak, data, 1, capacity, file);
        ((Close)table[49])(pak, file);
        if (size >= capacity) return 0;
        data[size] = 0;
        return size;
    }
};

static bool WriteNewCampaignAsset(const char* path, const void* bytes, size_t size)
{
    if (GetFileAttributesA(path) != INVALID_FILE_ATTRIBUTES) return true;
    char folder[MAX_PATH];
    _snprintf(folder, sizeof(folder) - 1, "%s", path);
    for (char* separator = strchr(folder, '/'); separator; separator = strchr(separator + 1, '/'))
    {
        *separator = 0;
        if (!CreateDirectoryA(folder, NULL) && GetLastError() != ERROR_ALREADY_EXISTS) return false;
        *separator = '/';
    }

    char pending[MAX_PATH];
    const int length = _snprintf(pending, sizeof(pending), "%s.c2vr-pending", path);
    if (length < 0 || length >= sizeof(pending)) return false;
    FILE* output = fopen(pending, "wb");
    if (!output) return false;
    const bool written = fwrite(bytes, 1, size, output) == size;
    const bool closed = fclose(output) == 0;
    const bool moved = written && closed && MoveFileA(pending, path);
    if (!moved) DeleteFileA(pending);
    return moved;
}

static bool ReplaceCampaignMaterialAttribute(char* data, size_t capacity, const char* attribute,
    const char* value)
{
    char* crosshair = strstr(data, "<Material Name=\"crosshair\"");
    if (!crosshair) return false;
    char* end = strstr(crosshair, "</Material>");
    char* start = strstr(crosshair, attribute);
    if (!end || !start || start >= end) return false;
    start += strlen(attribute);
    char* tail = strchr(start, '"');
    if (!tail || tail >= end) return false;
    const size_t replacement = strlen(value), remaining = strlen(tail) + 1;
    if ((size_t)(start - data) + replacement + remaining > capacity) return false;
    memmove(start + replacement, tail, remaining);
    memcpy(start, value, replacement);
    return true;
}

static void PrepareLocalCampaignAssets(const unsigned char* game)
{
    CampaignAssetReader reader;
    if (!reader.Attach(game)) return;

    static const char blank[] = "textures/c2vr/blank_optic_reticle.dds";
    unsigned long texture[48] = {
        0x20534444, 124, 0x100f, 4, 4, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        32, 0x41, 0, 32, 0x00ff0000, 0x0000ff00, 0x000000ff, 0xff000000, 0x1000
    };
    if (!WriteNewCampaignAsset("gamecrysis2/textures/c2vr/blank_optic_reticle.dds", texture, sizeof(texture)))
        return;

    static const char* const materials[] = {
        "objects/weapons/attachments/eotech/eotech.mtl",
        "objects/weapons/attachments/scope_sniper/scope_sniper_zoom.mtl",
        "objects/weapons/attachments/scope_assault/assault_scope.mtl"
    };
    const size_t capacity = 65536;
    char* data = (char*)malloc(capacity);
    if (!data) return;
    for (int i = 0; i < _countof(materials); ++i)
    {
        char destination[MAX_PATH];
        sprintf(destination, "gamecrysis2/%s", materials[i]);
        if (GetFileAttributesA(destination) != INVALID_FILE_ATTRIBUTES) continue;
        const bool created = reader.ReadText(materials[i], data, capacity) &&
            ReplaceCampaignMaterialAttribute(data, capacity, "<Texture Map=\"Diffuse\" File=\"", blank) &&
            ReplaceCampaignMaterialAttribute(data, capacity, "ScopeColorMultiplier=\"", "0") &&
            WriteNewCampaignAsset(destination, data, strlen(data));
        char line[256];
        AppendTextFile("vr_assets.txt", line, sprintf(line, "%s %s\n", created ? "Created" : "Could not create", destination));
    }
    free(data);
}
