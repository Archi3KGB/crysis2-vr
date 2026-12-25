// Keep the original settings model and expose the rows it sends to the pause movie.
struct PauseFlashValue
{
    unsigned int type, padding;
    union { int number; float scalar; const char* text; const wchar_t* wide; };
};
typedef bool (*PauseFlashInvoke)(void*, const char*, const PauseFlashValue*, unsigned int, void*);
typedef bool (*PauseFlashArray)(void*, int, const char*, unsigned int, const void*, unsigned int);
typedef bool (*PauseFlashVariable)(void*, const char*, const PauseFlashValue*);

static PauseFlashInvoke g_detailInvoke;
static PVOID volatile* g_detailSlot;
static PauseFlashArray g_detailArray;
static PVOID volatile* g_detailArraySlot;
static PauseFlashVariable g_detailVariable;
static PVOID volatile* g_detailVariableSlot;
static void* g_detailMovie;
static int g_detailRows;
static bool g_detailDirty;
static unsigned char* g_detailGame;
typedef bool (*PauseNativeAction)(void*, const void*, int, float, const void*);
static PauseNativeAction g_detailAction;
typedef void (*PauseSetOption)(void*, const char*, const char*, bool);
static PauseSetOption g_detailSet;
struct PauseChoice
{
    char label[84], value[48], extraName[48], extraValue[48];
};
struct PauseEditable
{
    char verb[32], parameter[256];
    char id[48], displayed[48], keyBinding[96];
    float lower, upper, step;
    PauseChoice choices[32];
    unsigned int count;
    bool slider;
};
enum { kPauseEditableRows = 74 };
static PauseEditable* g_editable;
static unsigned int g_detailKeyCount;
static bool g_detailKeyboard;
static bool g_detailPlayerControls;
static bool g_detailKeyCapture;
static bool g_detailSaves, g_detailStats;
static bool g_detailApplyNoCommand;
static bool g_detailChangeDifficulty;
static int g_detailDifficultyLevel;

struct PauseDisplaySize
{
    UINT width, height;
};

static PauseDisplaySize g_pauseOriginalSize;

static PauseDisplaySize ReadPauseDisplaySize()
{
    typedef float (*ReadCVar)(void*);
    void* width=CampaignRenderVariable("r_Width");
    void* height=CampaignRenderVariable("r_Height");
    if (!width || !height) return PauseDisplaySize();
    PauseDisplaySize result={
        (UINT)((ReadCVar)(*(void***)width)[3])(width),
        (UINT)((ReadCVar)(*(void***)height)[3])(height)
    };
    return result;
}

static void CaptureDesktopResolutions(PauseEditable& row)
{
    const PauseDisplaySize active=ReadPauseDisplaySize();
    if (active.width<320 || active.height<240 || active.width>8192 || active.height>8192) return;
    sprintf(row.displayed,"%ux%u",active.width,active.height);
    for (DWORD mode=0; mode<256 && row.count<_countof(row.choices); ++mode)
    {
        DEVMODEA display={};
        display.dmSize=sizeof(display);
        UINT width=active.width,height=active.height;
        if (mode)
        {
            if (!EnumDisplaySettingsA(NULL,mode-1,&display)) break;
            width=display.dmPelsWidth;
            height=display.dmPelsHeight;
            if (width<800 || height<540 || width>3840 || height>2160 || display.dmBitsPerPel<24) continue;
        }
        char value[32];
        sprintf(value,"%ux%u",width,height);
        bool seen=false;
        for (unsigned int i=0;i<row.count;++i)
            if (!strcmp(value,row.choices[i].value)) seen=true;
        if (seen) continue;
        PauseChoice& choice=row.choices[row.count++];
        strcpy(choice.value,value);
        sprintf(choice.label,"%u x %u",width,height);
    }
}

// Initial per-eye dimensions come from the VR performance profile.
// A desktop resolution selected from this screen applies for the current session.
static PauseDisplaySize SelectedPauseDisplaySize()
{
    PauseDisplaySize size={};
    for (int i=0;i<g_detailRows && i<kPauseEditableRows;++i)
    {
        const PauseEditable& row=g_editable[i];
        if (strcmp(row.id,"Resolution")) continue;
        for (unsigned int j=0;j<row.count;++j)
            if (!strcmp(row.choices[j].value,row.displayed))
            {
                sscanf(row.displayed,"%ux%u",&size.width,&size.height);
                return size;
            }
        break;
    }
    return size;
}

static void ApplyPauseDisplaySize(PauseDisplaySize saved)
{
    typedef void (*SetCVar)(void*,int);
    const PauseDisplaySize active=ReadPauseDisplaySize();
    if (!active.width || !saved.width || !saved.height) return;
    if (active.width!=saved.width)
    {
        void* width=CampaignRenderVariable("r_Width");
        if (width) ((SetCVar)(*(void***)width)[5])(width,saved.width);
    }
    if (active.height!=saved.height)
    {
        void* height=CampaignRenderVariable("r_Height");
        if (height) ((SetCVar)(*(void***)height)[5])(height,saved.height);
    }
}

static const char* PauseString(const PauseFlashValue* args, unsigned int count, unsigned int index)
{
    return args && index < count && args[index].type == 7 && args[index].text ? args[index].text : "";
}

static void RememberPauseControl(const char* method, const PauseFlashValue* args, unsigned int count, bool row)
{
    if (row)
    {
        if (g_detailRows >= kPauseEditableRows) return;
        PauseEditable& value = g_editable[g_detailRows];
        memset(&value, 0, sizeof(value));
        if (!strcmp(method, "addButton") || !strcmp(method, "addAssetButton") || !strcmp(method, "addQuitButton"))
        {
            const unsigned int verb = !strcmp(method, "addAssetButton") ? 3 : 2;
            _snprintf(value.verb, sizeof(value.verb)-1, "%s", PauseString(args,count,verb));
            _snprintf(value.parameter, sizeof(value.parameter)-1, "%s", PauseString(args,count,verb+1));
            return;
        }
        if (!strcmp(method, "addKeyBinding")) return;
        _snprintf(value.id, sizeof(value.id)-1, "%s", PauseString(args,count,2));
        value.slider = !strcmp(method, "addSlider") && count >= 9;
        if (value.slider && args[3].type == 6 && args[4].type == 6 && args[5].type == 6)
        {
            value.lower = args[3].scalar;
            value.upper = args[4].scalar;
            value.step = args[5].scalar;
        }
        _snprintf(value.displayed, sizeof(value.displayed)-1, "%s", PauseString(args,count,value.slider ? 7 : 4));
        return;
    }
    const bool option = !strcmp(method, "addSwitchOption") || !strcmp(method, "addDropdownOption");
    const bool action = !strcmp(method, "addSwitchAction");
    if (!option && !action) return;
    const char* id = PauseString(args,count,0);
    for (int i = g_detailRows - 1; i >= 0; --i)
    {
        if (i >= kPauseEditableRows) continue;
        PauseEditable& value = g_editable[i];
        if (!id[0] || strcmp(value.id, id)) continue;
        if (option && value.count < sizeof(value.choices)/sizeof(value.choices[0]))
        {
            PauseChoice& next = value.choices[value.count++];
            _snprintf(next.label,sizeof(next.label)-1,"%s",PauseString(args,count,1));
            _snprintf(next.value,sizeof(next.value)-1,"%s",PauseString(args,count,2));
        }
        if (action)
            for (unsigned int j = 0; j < value.count; ++j)
                if (!strcmp(value.choices[j].label, PauseString(args,count,1)))
                {
                    _snprintf(value.choices[j].extraName,sizeof(value.choices[j].extraName)-1,"%s",PauseString(args,count,2));
                    _snprintf(value.choices[j].extraValue,sizeof(value.choices[j].extraValue)-1,"%s",PauseString(args,count,3));
                }
        break;
    }
}
static int g_detailScreen;
static bool g_detailSplash;

static void WriteDetailEvent(const char* label, const PauseFlashValue* args, unsigned int count,
    const char* file = "pause_details.txt")
{
    char line[1820];
    unsigned int at = (unsigned int)sprintf(line, "%s", label);
    for (unsigned int i = 0; i < count && i < 9; ++i)
    {
        if (at > sizeof(line) - 165) break;
        line[at++] = '\t';
        const PauseFlashValue& value = args[i];
        char text[144] = {};
        if (value.type == 7 && value.text)
            _snprintf(text, sizeof(text) - 1, "%.142s", value.text);
        else if (value.type == 8 && value.wide)
        {
            const int chars = (int)min(wcslen(value.wide), 46);
            const int written = WideCharToMultiByte(CP_UTF8, 0, value.wide, chars, text, sizeof(text) - 1, NULL, NULL);
            if (written > 0) text[written] = 0;
        }
        else if (value.type == 6)
            sprintf(text, "%.6f", value.scalar);
        else if (value.type == 3)
            sprintf(text, "%d", value.number);
        for (const char* item = text; *item; ++item)
            line[at++] = *item == '\r' || *item == '\n' || *item == '\t' ? ' ' : *item;
    }
    line[at++] = '\n';
    AppendTextFile(file, line, at);
}

static bool CaptureDetailFlash(void* movie, const char* name, const PauseFlashValue* args,
    unsigned int count, void* result)
{
    if (g_interfaceEnabled && name && !strcmp(name, "newObjectiveAlarm") && args && count == 1 &&
        args[0].type == 8 && CampaignHudMovie(movie, "allinone_hud_3d.gfx") &&
        PublishCampaignNotice(args[0].wide, GetTickCount64()))
        return true;
    const bool original = g_detailInvoke(movie, name, args, count, result);
    if (!name) return original;
    const int menu = CampaignMenuMovie(movie);
    static const bool audit = strstr(GetCommandLineA(), "-vr-menu-audit") != NULL;
    if (audit && g_flashMoviePath && (menu == 0 || strstr(name,"Dialog") || strstr(name,"dialog") ||
        strstr(name,"Confirm") || strstr(name,"Popup") || strstr(name,"PopUp")))
    {
        const char* path = g_flashMoviePath(movie);
        char label[256];
        _snprintf(label, sizeof(label)-1, "%.130s :: %.110s", path ? path : "?", name);
        static unsigned int auditLines;
        if (auditLines < 6000) { ++auditLines; WriteDetailEvent(label,args,count,"menu-audit.txt"); }
    }
    if (menu != 0) return original;
    if (!strcmp(name, "clearButtons"))
    {
        g_detailMovie = movie;
        g_detailRows = 0;
        g_detailKeyCount = 0;
        g_detailKeyboard = false;
        g_detailPlayerControls = false;
        g_detailKeyCapture = false;
        g_detailSaves = g_detailStats = false;
        g_detailApplyNoCommand = false;
        g_detailSplash = false;
        g_detailChangeDifficulty = false;
        g_detailDifficultyLevel = 0;
        g_detailDirty = true;
        WriteDetailEvent("reset", NULL, 0);
    }
    else if (movie == g_detailMovie)
    {
        if (!strcmp(name, "addSubScreen"))
        {
            const char* path = PauseString(args, count, 0);
            const char* filename = path;
            for (const char* cursor = path; *cursor; ++cursor)
                if (*cursor == '/' || *cursor == '\\') filename = cursor + 1;
            g_detailSplash = !_stricmp(filename, "SplashScreen.gfx");
        }
        if (!strcmp(name, "addScreen"))
        {
            g_detailKeyboard = !strcmp(PauseString(args, count, 4), "@menu_header_keybindings");
            g_detailPlayerControls = !strcmp(PauseString(args, count, 4), "@menu_player_controls");
            g_detailSaves = !strcmp(PauseString(args,count,4),"@menu_header_loadmenu");
            g_detailStats = !strcmp(PauseString(args,count,4),"@menu_heading_operativestatus");
        }
        const bool applyNoCommand = !strcmp(name, "addApplyNoCmdButton");
        if (applyNoCommand) g_detailApplyNoCommand = true;
        const bool row = !strcmp(name, "addButton") || !strcmp(name, "addAssetButton") ||
            !strcmp(name, "addQuitButton") || !strcmp(name, "addSlider") ||
            !strcmp(name, "addSwitch") || !strcmp(name, "addDropdownBox") || !strcmp(name, "addKeyBinding");
        if (row || applyNoCommand || !strcmp(name,"fadeMenuOut") || !strcmp(name,"fadeMenuIn") ||
            !strcmp(name, "addScreen") || !strcmp(name, "addSubScreen") || !strcmp(name, "addApplyButton") ||
            !strcmp(name, "addBackButton") || !strcmp(name, "addSwitchOption") ||
            !strcmp(name, "addDropdownOption") || !strcmp(name, "addSwitchAction") || !strcmp(name, "setButtonValue") ||
            !strcmp(name, "setSliderValue") || !strcmp(name, "setSwitchValue") ||
            !strcmp(name, "setDropdownValue") || strstr(name, ".setLayout") ||
            strstr(name, "UpdateStatsGroup"))
        {
            RememberPauseControl(name, args, count, row);
            if (row)
            {
                ++g_detailRows;
                if (!strcmp(name, "addButton") && !strcmp(PauseString(args, count, 2), "change_difficulty"))
                    g_detailChangeDifficulty = true;
            }
            g_detailDirty = true;
            WriteDetailEvent(name, args, count);
            if (row && g_detailRows<=kPauseEditableRows && g_detailRows>0 &&
                !strcmp(g_editable[g_detailRows-1].id,"Resolution"))
            {
                PauseEditable& resolution=g_editable[g_detailRows-1];
                CaptureDesktopResolutions(resolution);
                PauseFlashValue options[3]={};
                options[0].type=options[1].type=options[2].type=7;
                options[0].text=resolution.id;
                for (unsigned int i=0;i<resolution.count;++i)
                {
                    options[1].text=resolution.choices[i].label;
                    options[2].text=resolution.choices[i].value;
                    WriteDetailEvent("addSwitchOption",options,3);
                }
                options[1].text=resolution.displayed;
                WriteDetailEvent("setButtonValue",options,2);
            }
        }
    }
    return original;
}

static bool CapturePauseArray(void* movie, int type, const char* path, unsigned int start,
    const void* values, unsigned int count)
{
    const bool written = g_detailArray(movie, type, path, start, values, count);
    static const bool audit = strstr(GetCommandLineA(), "-vr-menu-audit") != NULL;
    if (audit && written && movie == g_detailMovie && path)
    {
        char line[256];
        const int length = sprintf(line, "array %.160s type=%d start=%u count=%u\n", path,type,start,count);
        AppendTextFile("menu-audit.txt",line,length);
        if ((type == 3 || type == 4) && values)
            for (unsigned int i=0; i<count && i<80; ++i)
            {
                PauseFlashValue field = {};
                field.type = type == 3 ? 7 : 8;
                if (type == 3) field.text = ((const char* const*)values)[i]; else field.wide = ((const wchar_t* const*)values)[i];
                WriteDetailEvent("array-value",&field,1,"menu-audit.txt");
            }
    }
    if (written && g_detailStats && movie==g_detailMovie && path && values && (type==3 || type==4) &&
        !strcmp(path,"_root.Root.SubScreenCurrent.m_allValues"))
    {
        for (unsigned int i=0; i+1<count && i<148; i+=2)
        {
            PauseFlashValue fields[2] = {};
            for (unsigned int j=0;j<2;++j)
            {
                fields[j].type=type==3?7:8;
                if (type==3) fields[j].text=((const char* const*)values)[i+j];
                else fields[j].wide=((const wchar_t* const*)values)[i+j];
            }
            WriteDetailEvent("stat",fields,2);
        }
        g_detailDirty=true;
    }
    if (!written || !g_detailKeyboard || movie != g_detailMovie || !path || !values || (type != 3 && type != 4) ||
        start > 600 || count > 600 - start ||
        strcmp(path, "_root.Root.SubScreenCurrent.m_allValues")) return written;
    for (unsigned int i = 0; i < count; ++i)
    {
        PauseFlashValue entry[3] = {};
        entry[0].type = 3;
        entry[0].number = start + i;
        entry[1].type = type == 3 ? 7 : 8;
        if (type == 3) entry[1].text = ((const char* const*)values)[i];
        else entry[1].wide = ((const wchar_t* const*)values)[i];
        entry[2].type = 3;
        entry[2].number = -1;
        if (type == 3 && (start + i) % 3 == 2 && entry[1].text &&
            strchr(entry[1].text, '|') && strlen(entry[1].text) < sizeof(g_editable[0].keyBinding))
        {
            unsigned int key = 0;
            for (; key < g_detailKeyCount; ++key)
                if (!strcmp(g_editable[key].keyBinding, entry[1].text)) break;
            if (key < kPauseEditableRows)
            {
                if (key == g_detailKeyCount)
                {
                    strcpy(g_editable[key].keyBinding, entry[1].text);
                    ++g_detailKeyCount;
                }
                entry[2].number = (int)key;
            }
        }
        WriteDetailEvent("keyValue", entry, 3);
    }
    g_detailDirty = true;
    return written;
}

static bool CapturePauseVariable(void* movie, const char* name, const PauseFlashValue* value)
{
    if (g_interfaceEnabled && name && value && value->type == 7 && value->text &&
        !strcmp(name, "AmmoMessage") && !_stricmp(value->text, "@ui_ammoPickedUp") &&
        (CampaignHudMovie(movie, "allinone_hud_3d.gfx") || CampaignHudMovie(movie, "allinone_hud_2d.gfx")) &&
        PublishCampaignAmmoNotice(GetTickCount64()))
        return true;
    const bool written = g_detailVariable(movie, name, value);
    if (written && g_interfaceEnabled && name && value && value->type == 7 && !strcmp(name, "curZoomMode") &&
        CampaignHudMovie(movie, "allinone_hud_3d.gfx"))
        PublishCampaignZoom(value->text);
    if (!g_detailPlayerControls || movie != g_detailMovie || !name || !value ||
        value->type != 7 || !value->text || g_detailRows >= kPauseEditableRows) return written;
    const bool sticks = !strcmp(name, "stickLayoutName");
    if (!sticks && strcmp(name, "buttonLayoutName")) return written;
    const char* id = sticks ? "ControllerStickLayout" : "ControllerButtonLayout";
    const char* layout = strchr(value->text, '_');
    layout = layout ? layout + 1 : value->text;
    PauseFlashValue fields[5] = {};
    fields[0].type = fields[2].type = fields[4].type = 7;
    fields[0].text = sticks ? "@menu_vr_stick_layout" : "@menu_vr_button_layout";
    fields[2].text = id;
    fields[4].text = layout;
    for (int i = 0; i < g_detailRows; ++i)
    {
        if (strcmp(g_editable[i].id, id)) continue;
        _snprintf(g_editable[i].displayed, sizeof(g_editable[i].displayed) - 1, "%s", layout);
        PauseFlashValue update[2] = { fields[2], fields[4] };
        WriteDetailEvent("setButtonValue", update, 2);
        g_detailDirty = true;
        return written;
    }
    RememberPauseControl("addSwitch", fields, 5, true);
    WriteDetailEvent("addSwitch", fields, 5);
    ++g_detailRows;
    static const char* const names[][4] =
    {
        {"default", "alt", "lefty", "altlefty"}, {"default", "lefty", "legacy", "legacylefty"}
    };
    static const char* const labels[][4] =
    {
        {"@menu_vr_layout_default", "@menu_vr_layout_alt", "@menu_vr_layout_lefty", "@menu_vr_layout_altlefty"},
        {"@menu_vr_layout_default", "@menu_vr_layout_lefty", "@menu_vr_layout_legacy", "@menu_vr_layout_legacylefty"}
    };
    for (int i = 0; i < 4; ++i)
    {
        PauseFlashValue option[3] = {};
        option[0].type = option[1].type = option[2].type = 7;
        option[0].text = id;
        option[1].text = labels[sticks][i];
        option[2].text = names[sticks][i];
        RememberPauseControl("addSwitchOption", option, 3, false);
        WriteDetailEvent("addSwitchOption", option, 3);
    }
    g_detailDirty = true;
    return written;
}

struct PauseMenuInput
{
    unsigned int device, state;
    const char* name;
    unsigned int key, time, modifiers;
    float value;
    void* symbol;
};

static bool SubmitPauseBinding(void* frontend, unsigned int virtualKey)
{
    if (!g_detailKeyboard || !g_detailKeyCapture) return false;
    const unsigned char* handler = g_detailGame + 0x3FB150;
    static const unsigned char prologue[] = {0x41,0x54,0x41,0x55,0x48,0x81,0xEC,0xB8};
    if (memcmp(handler, prologue, sizeof(prologue))) return false;
    typedef bool (*BindingInput)(void*, const PauseMenuInput*);
    static const struct { unsigned int vk, id; const char* name; } special[] = {
        {VK_ESCAPE,0,"escape"},{VK_TAB,14,"tab"},{VK_RETURN,27,"enter"},
        {VK_CONTROL,28,"lctrl"},{VK_SHIFT,41,"lshift"},{VK_MENU,55,"lalt"},
        {VK_SPACE,56,"space"},{VK_UP,97,"up"},{VK_LEFT,99,"left"},
        {VK_RIGHT,100,"right"},{VK_DOWN,102,"down"}
    };
    static const struct { const char* keys; unsigned int first; } groups[] = {
        {"1234567890",1},{"QWERTYUIOP",15},{"ASDFGHJKL",29},{"ZXCVBNM",43}
    };
    const char* name=NULL;
    unsigned int id=0;
    char letter[2]={};
    for (unsigned int i=0;i<_countof(special);++i)
        if (special[i].vk==virtualKey) {name=special[i].name; id=special[i].id; break;}
    if (!name && virtualKey>0 && virtualKey<128)
        for (unsigned int i=0;i<_countof(groups);++i)
        {
            const char* found=strchr(groups[i].keys,(int)virtualKey);
            if (!found) continue;
            letter[0]=(char)(virtualKey>='A' && virtualKey<='Z' ? virtualKey+('a'-'A') : virtualKey);
            name=letter;
            id=groups[i].first+(unsigned int)(found-groups[i].keys);
            break;
        }
    if (!name) return false;
    const PauseMenuInput event = {0, 1, name, id, GetTickCount(), 0, 1.0f, NULL};
    ((BindingInput)handler)((unsigned char*)frontend + 0x890, &event);
    return true;
}

static void CaptureCampaignSaves()
{
    WIN32_FIND_DATAA found[kPauseEditableRows], item;
    int count=0;
    HANDLE search=FindFirstFileA("USER\\SaveGames\\*.CSF",&item);
    if (search==INVALID_HANDLE_VALUE) return;
    do
    {
        if (item.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY ||
            strlen(item.cFileName)>210 ||
            strspn(item.cFileName,"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_.-")!=strlen(item.cFileName)) continue;
        int at=count;
        if (at==kPauseEditableRows)
        {
            if (CompareFileTime(&item.ftLastWriteTime,&found[at-1].ftLastWriteTime)<=0) continue;
            --at;
        }
        else ++count;
        while(at>0 && CompareFileTime(&item.ftLastWriteTime,&found[at-1].ftLastWriteTime)>0)
        {
            found[at]=found[at-1];
            --at;
        }
        found[at]=item;
    } while (FindNextFileA(search,&item));
    FindClose(search);
    for (int i=0;i<count;++i)
    {
        PauseEditable& row=g_editable[i];
        memset(&row,0,sizeof(row));
        strcpy(row.verb,"vr_load_checkpoint");
        strcpy(row.parameter,found[i].cFileName);
        FILETIME local;
        SYSTEMTIME timestamp;
        char date[34]={};
        if (FileTimeToLocalFileTime(&found[i].ftLastWriteTime,&local) && FileTimeToSystemTime(&local,&timestamp))
            sprintf(date,"%04u-%02u-%02u  %02u:%02u",timestamp.wYear,timestamp.wMonth,timestamp.wDay,timestamp.wHour,timestamp.wMinute);
        PauseFlashValue fields[2]={};
        fields[0].type=fields[1].type=7;
        fields[0].text=row.parameter; fields[1].text=date;
        WriteDetailEvent("saveRow",fields,2);
    }
    g_detailRows=count;
}

static void PublishPauseDetail(const void* frontend, int screen)
{
    ULONG_PTR waiting;
    if (g_detailKeyboard && SafePeek((const unsigned char*)frontend + 0x998, &waiting) &&
        g_detailKeyCapture != ((waiting & 0xFF) != 0))
    {
        g_detailKeyCapture = (waiting & 0xFF) != 0;
        PauseFlashValue capture = {};
        capture.type = 3;
        capture.number = g_detailKeyCapture;
        WriteDetailEvent("keyCapture", &capture, 1);
        g_detailDirty = true;
    }
    if (g_detailChangeDifficulty)
    {
        void* variable = CampaignRenderVariable("g_difficultyLevel");
        const int level = variable ? ((int (*)(void*))(*(void***)variable)[2])(variable) : 0;
        if (level != g_detailDifficultyLevel)
        {
            g_detailDifficultyLevel = level;
            PauseFlashValue selected = {};
            selected.type = 3;
            selected.number = level;
            WriteDetailEvent("difficultyLevel", &selected, 1);
            g_detailDirty = true;
        }
    }
    if (screen == g_detailScreen && !g_detailDirty) return;
    if (g_detailSaves && g_detailRows==0 && g_editable && screen>0) CaptureCampaignSaves();
    g_detailScreen = screen;
    g_detailDirty = false;
    char line[92];
    const int size = sprintf(line, "commit\t%d\t%I64u\n", screen, GetTickCount64());
    AppendTextFile("pause_details.txt", line, size);
}

static void* FindPauseOption(void* manager, const char* id)
{
    const unsigned char* bytes = (const unsigned char*)manager;
    ULONG_PTR begin, end;
    if (!SafePeek(bytes + 0x20, &begin) || !SafePeek(bytes + 0x28, &end) ||
        !begin || end <= begin || end - begin > 16384 || (end - begin) % sizeof(void*)) return NULL;
    for (ULONG_PTR offset = begin; offset < end; offset += sizeof(void*))
    {
        ULONG_PTR option, name;
        if (!SafePeek((void*)offset, &option) || !option || !SafePeek((void*)(option + 8), &name) || !name) continue;
        if (!strcmp((const char*)name, id)) return (void*)option;
    }
    return NULL;
}

static const char* ReadPauseOption(void* option)
{
    typedef const char* const* (*ReadOption)(void*);
    ULONG_PTR table, getter;
    if (!option || !SafePeek(option,&table) ||
        !SafePeek((void*)(table + 0x30), &getter) ||
        getter < (ULONG_PTR)g_detailGame + 0x1000 || getter >= (ULONG_PTR)g_detailGame + 0x780000)
        return NULL;
    const char* const* text = ((ReadOption)getter)(option);
    return text ? *text : NULL;
}

static void* PauseOptionsManager()
{
    ULONG_PTR game, manager;
    if (!g_detailGame || !SafePeek(g_detailGame + 0xA18BB0, &game) || !game ||
        !SafePeek((void*)(game + 0xD8), &manager) || !manager) return NULL;
    return (void*)manager;
}

static void PublishPauseDisplayDeadline()
{
    char line[80];
    const int size=sprintf(line,"displayConfirm\t%I64u\n",g_pauseDisplayDeadline);
    AppendTextFile("pause_details.txt",line,size);
    g_detailDirty=true;
}

// The initial gamma screen handles applynocmd itself and persists GammaSettingsViewed.
static bool ApplyInitialBrightness(void* frontend)
{
    if (!g_detailGame || !g_detailApplyNoCommand) return false;
    const unsigned char* findScreen = g_detailGame + 0x3DF1D0;
    const unsigned char* handleCommand = g_detailGame + 0x409940;
    static const unsigned char findCode[] = {0x40,0x53,0x48,0x83,0xEC,0x20,0x48,0x8D,0x99,0x90,0x00,0x00,0x00};
    static const unsigned char commandCode[] = {0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x6C,0x24,0x10,0x48,0x89,0x74};
    if (memcmp(findScreen,findCode,sizeof(findCode)) || memcmp(handleCommand,commandCode,sizeof(commandCode))) return false;
    void* initialGamma = ((void* (*)(void*, const char*))findScreen)(frontend, "initialgamma");
    if (!initialGamma) return false;
    ((void (*)(void*, const char*, const char*))handleCommand)(initialGamma, "applynocmd", "");
    return true;
}

static bool PreviewPauseDisplay(void* frontend, ULONGLONG now)
{
    void* manager=PauseOptionsManager();
    if (!manager || g_pauseDisplayDeadline) return false;
    static const unsigned char pending[]={0x48,0x8B,0x41,0x08,0x48,0x8B,0x51,0x10};
    static const unsigned char preview[]={0x40,0x57,0x41,0x55,0x41,0x56,0x48,0x83,0xEC,0x40};
    if (memcmp(g_detailGame+0x44CA10,pending,sizeof(pending)) ||
        memcmp(g_detailGame+0x44DE00,preview,sizeof(preview))) return false;
    const bool pendingMode=((bool (*)(void*))(g_detailGame+0x44CA10))(manager);
    const PauseDisplaySize active=ReadPauseDisplaySize(), selected=SelectedPauseDisplaySize();
    const bool resize=selected.width && selected.height &&
        (selected.width!=active.width || selected.height!=active.height);
    if (!pendingMode && !resize)
    {
        g_pauseExecute(frontend,0x2B,"");
        return true;
    }
    g_pauseOriginalSize=active;
    if (pendingMode) ((void (*)(void*))(g_detailGame+0x44DE00))(manager);
    if (resize) ApplyPauseDisplaySize(selected);
    g_pauseDisplayDeadline=now+15000;
    PublishPauseDisplayDeadline();
    return true;
}

static bool FinishPauseDisplay(void* frontend, bool keep)
{
    if (!g_pauseDisplayDeadline) return false;
    void* manager=PauseOptionsManager();
    if (!manager) return false;
    static const unsigned char revert[]={0x40,0x56,0x57,0x41,0x54,0x48,0x83,0xEC,0x30};
    if (!keep && memcmp(g_detailGame+0x44EC50,revert,sizeof(revert))) return false;
    g_pauseDisplayDeadline=0;
    if (keep) g_pauseExecute(frontend,0x2B,"");
    else
    {
        ((void (*)(void*))(g_detailGame+0x44EC50))(manager);
        ApplyPauseDisplaySize(g_pauseOriginalSize);
        for (int i=0;i<g_detailRows && i<kPauseEditableRows;++i)
        {
            PauseEditable& row=g_editable[i];
            if (strcmp(row.id,"Resolution")) continue;
            row.count=0;
            CaptureDesktopResolutions(row);
            PauseFlashValue values[2]={};
            values[0].type=values[1].type=7;
            values[0].text=row.id;
            values[1].text=row.displayed;
            WriteDetailEvent("setButtonValue",values,2);
            break;
        }
    }
    g_pauseOriginalSize=PauseDisplaySize();
    PublishPauseDisplayDeadline();
    return true;
}

static bool EditPauseOption(unsigned int index, unsigned int action)
{
    if (!g_detailSet || index >= kPauseEditableRows || !action) return false;
    PauseEditable& control = g_editable[index];
    if (!control.id[0]) return false;
    void* options = PauseOptionsManager();
    if (!options) return false;
    void* option = FindPauseOption(options, control.id);
    if (!option) return false;
    const char* current = control.displayed[0] ? control.displayed : ReadPauseOption(option);
    if (!current) return false;

    char numeric[48] = {};
    const char* desired = numeric;
    const PauseChoice* chosen = NULL;
    const int direction = action == 1 ? -1 : 1;
    if (control.slider)
    {
        if (!(control.upper > control.lower && control.step > 0)) return false;
        char* end = NULL;
        const double value = strtod(current, &end);
        if (end == current || *end) return false;
        const double next = min(max(value + direction * control.step, control.lower), control.upper);
        sprintf(numeric,"%.5f",next);
    }
    else if (control.count)
    {
        int selected = -1;
        for (unsigned int i = 0; i < control.count; ++i)
            if (!strcmp(current, control.choices[i].value)) {selected = (int)i; break;}
        const int next = selected < 0 ? 0 : min(max(selected + direction, 0), (int)control.count-1);
        chosen = &control.choices[next];
        desired = chosen->value;
    }
    else return false;

    // The game normally expects a display-mode index, which its windowed VR mode does not populate.
    if (!strcmp(control.id,"Resolution") && !chosen) return false;
    if (strcmp(control.id,"Resolution")) g_detailSet(options, control.id, desired, true);
    if (chosen && chosen->extraName[0] && FindPauseOption(options,chosen->extraName))
        g_detailSet(options,chosen->extraName,chosen->extraValue,true);
    // The game keeps unapplied changes separately from the option's active value.
    // Track the displayed value for repeated pointer clicks until the screen rebuilds.
    _snprintf(control.displayed, sizeof(control.displayed)-1, "%s", desired);
    PauseFlashValue values[2] = {};
    values[0].type = values[1].type = 7;
    values[0].text = control.id;
    values[1].text = control.displayed;
    WriteDetailEvent("setButtonValue",values,2);
    g_detailDirty = true;
    return true;
}
static bool StepPauseDetail(void* frontend, unsigned int choice, LONG64 request)
{
    if (!g_detailInvoke || !g_detailAction || !g_detailMovie || !g_editable || !frontend || choice < 32) return false;
    const unsigned int index = (choice - 32) / 3;
    const unsigned int action = (choice - 32) % 3;
    if (g_detailKeyboard && index < g_detailKeyCount && action == 0)
    {
        // The original catch_keybind command expects the action map and action separated by a pipe.
        g_pauseExecute(frontend, 0x29, g_editable[index].keyBinding);
        return true;
    }
    if (g_detailChangeDifficulty && CampaignHasPlayer() && !action && index < 4 &&
        CampaignMenuMovie(g_detailMovie) == 0)
    {
        static const char* const levels[] = {"g_difficultyLevel 1", "g_difficultyLevel 2",
            "g_difficultyLevel 3", "g_difficultyLevel 4"};
        return RunConsoleCommand(levels[index]);
    }
    if (index >= (unsigned int)g_detailRows || CampaignMenuMovie(g_detailMovie) != 0) return false;
    if (!action && index < kPauseEditableRows && g_editable[index].verb[0])
    {
        if (g_detailSaves && !strcmp(g_editable[index].verb,"vr_load_checkpoint"))
        {
            const char* file=g_editable[index].parameter;
            char path[256], argument[256];
            sprintf(path,"USER\\SaveGames\\%s",file);
            if (GetFileAttributesA(path)==INVALID_FILE_ATTRIBUTES) return false;
            sprintf(argument,"Checkpoint\n%s",file);
            InterlockedExchange64(&g_pauseBridge->handled,request);
            g_pauseExecute(frontend,0x18,argument);
            return true;
        }
        static const struct { const char* name; int id; } verbs[] = {
            {"goto",0x02},{"gotoPageClearStack",0x04},{"exit",0x05},{"back",0x06},
            {"back_with_check",0x07},{"load",0x08},{"load_with_movie",0x09},
            {"resume",0x0C},{"restart",0x0D},{"back_to_mainmenu",0x0E},{"switch_game",0x11},
            {"load_game",0x17},{"load_savegame",0x18},{"select_difficulty",0x1B},{"difficulty_screen",0x1C},
            {"gotoimagegallery",0x2E},{"goto_stereo",0x30},{"showroom_select",0x33}
        };
        for (unsigned int i=0; i<_countof(verbs); ++i)
            if (!strcmp(g_editable[index].verb,verbs[i].name))
            {
                g_pauseExecute(frontend,verbs[i].id,g_editable[index].parameter);
                return true;
            }
    }
    if (action && index < kPauseEditableRows && g_editable[index].id[0] && EditPauseOption(index, action))
        return true;
    PauseFlashValue highlight[2] = {};
    highlight[0].type = highlight[1].type = 3;
    highlight[0].number = -1;
    highlight[1].number = index;
    if (!g_detailInvoke(g_detailMovie, "highlightButton", highlight, 2, NULL)) return false;
    ULONG_PTR engine, actions;
    if (!SafePeek(g_detailGame + 0xA18BB0, &engine) || !engine ||
        !SafePeek((void*)(engine + 0x160), &actions) || !actions) return false;
    // Use the native ActionIds so the active slider or switch processes the input.
    static const unsigned int fields[] = {0x708, 0x6D8, 0x6E0};
    static const unsigned int keys[] = {0x20A, 0x202, 0x203};
    unsigned char* front = (unsigned char*)frontend;
    ULONG_PTR screens, end, screen, table, focus;
    const int active = *(const int*)(front + 0xA78);
    if (!SafePeek(front + 0x98, &screens) || !SafePeek(front + 0xA0, &end) ||
        !screens || active < 0 || end <= screens || (ULONG_PTR)active >= (end - screens) / sizeof(void*) ||
        !SafePeek((void*)(screens + active * sizeof(void*)), &screen) || !screen ||
        !SafePeek((void*)screen, &table) || !SafePeek((void*)(table + 0x48), &focus) ||
        focus != (ULONG_PTR)(g_detailGame + 0x405D30)) return false;
    typedef void (*MenuFocus)(void*, int);
    ((MenuFocus)focus)((void*)screen, index);
    PauseMenuInput event = {2, 1, "", keys[action], GetTickCount(), 0, 1.0f, NULL};
    return g_detailAction(front + 0x58, (void*)(actions + fields[action]), 1, 1.0f, &event);
}

static void StartPauseDetail(unsigned char* system)
{
    PVOID volatile* invoke = (PVOID volatile*)(system + 0x461940);
    ULONG_PTR current;
    if (!SafePeek((void*)invoke,&current) || current != (ULONG_PTR)(system + 0x136180)) return;
    g_detailGame = (unsigned char*)GetModuleHandleA("CryGameCrysis2.dll");
    ULONG_PTR action;
    if (!g_detailGame || !SafePeek(g_detailGame + 0x859FA8, &action) ||
        action != (ULONG_PTR)(g_detailGame + 0x3EF8D0)) return;
    static const unsigned char setter[] = {0x48,0x85,0xD2,0x0F,0x84};
    if (memcmp(g_detailGame + 0x44DC70,setter,sizeof(setter))) return;
    g_detailSet = (PauseSetOption)(g_detailGame + 0x44DC70);
    g_detailAction = (PauseNativeAction)action;
    g_detailInvoke = (PauseFlashInvoke)current;
    g_editable = (PauseEditable*)HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY,
        kPauseEditableRows * sizeof(PauseEditable));
    if (!g_editable) return;
    if (SetCameraProbeSlot(invoke, (PVOID)current, (PVOID)CaptureDetailFlash))
    {
        g_detailSlot = invoke;
        PVOID volatile* array = (PVOID volatile*)(system + 0x461928);
        ULONG_PTR setterAddress;
        if (SafePeek((void*)array, &setterAddress) && setterAddress == (ULONG_PTR)(system + 0x135380))
        {
            g_detailArray = (PauseFlashArray)setterAddress;
            if (SetCameraProbeSlot(array, (PVOID)setterAddress, (PVOID)CapturePauseArray))
                g_detailArraySlot = array;
        }
        PVOID volatile* variable = (PVOID volatile*)(system + 0x461908);
        if (SafePeek((void*)variable, &setterAddress) && setterAddress == (ULONG_PTR)(system + 0x133B30))
        {
            g_detailVariable = (PauseFlashVariable)setterAddress;
            if (SetCameraProbeSlot(variable, (PVOID)setterAddress, (PVOID)CapturePauseVariable))
                g_detailVariableSlot = variable;
        }
    }
    else
    {
        HeapFree(GetProcessHeap(), 0, g_editable);
        g_editable = NULL;
    }
}

static void StopPauseDetail()
{
    if (g_detailVariableSlot)
        SetCameraProbeSlot(g_detailVariableSlot, (PVOID)CapturePauseVariable, (PVOID)g_detailVariable);
    g_detailVariableSlot = NULL;
    if (g_detailArraySlot)
        SetCameraProbeSlot(g_detailArraySlot, (PVOID)CapturePauseArray, (PVOID)g_detailArray);
    g_detailArraySlot = NULL;
    if (g_detailSlot)
        SetCameraProbeSlot(g_detailSlot, (PVOID)CaptureDetailFlash, (PVOID)g_detailInvoke);
    g_detailSlot = NULL;
    g_detailMovie = NULL;
    g_detailSplash = false;
    if (g_editable)
    {
        HeapFree(GetProcessHeap(), 0, g_editable);
        g_editable = NULL;
    }
    g_detailRows = g_detailScreen = 0;
}
