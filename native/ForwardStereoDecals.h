typedef void (*CopyDecalEyeFn)(void*, int);
typedef void (*DrawEyeDecalsFn)(void*, int, int, int, int, void*, bool);

static const unsigned char kCopyDecalEyePrologue[] = {0x48, 0x8b, 0xc4, 0x48, 0x89, 0x58, 0x08};
static const unsigned char kDrawEyeDecalsCall[] = {0xe8, 0x9c, 0xa5, 0xff, 0xff};
static unsigned char* g_forwardStereoModule;
static CopyDecalEyeFn g_copyDecalEye;
static DrawEyeDecalsFn g_drawEyeDecals;
static DWORD g_forwardStereoThread;
static bool g_fillNextRightDecalList;
static volatile LONG g_forwardStereoExpansions;

static void CopyStereoEyeAndTrackDecals(void* stereoRenderer, int eye)
{
    g_copyDecalEye(stereoRenderer, eye);
    // The engine copies eye 0 and then eye 1. After it copies eye 1, the next eye is 0.
    g_forwardStereoThread = GetCurrentThreadId();
    g_fillNextRightDecalList = eye == 1;
}

static void DrawFullRightEyeDecals(void* renderer, int first, int last, int list, int batch, void* flush, bool sort)
{
    const int s=*(const int*)((const unsigned char*)renderer+0x3008);
    static int limit;
    if(g_stereoDecalPair.audit && g_hdrPreparedEye && s>=0 && s<2 && list>=0 && list<18 && batch>=0 && batch<2 && limit<120)
    {
        const unsigned char* array = g_forwardStereoModule + 0x3cb850 + ((batch+s*2)*18+list)*16;
        char line[256];
        int n=sprintf(line,"eye=%d slot=%d stage=%d list=%d batch=%d sort=%d first=%d last=%d count=%d cap=%d flag=%d\n",
            g_hdrPreparedEye,s,*(const int*)(g_forwardStereoModule+0x3cb830+s*4),list,batch,(int)sort,first,last,
            *(const int*)(array+8),*(const int*)(array+12),(int)g_fillNextRightDecalList);
        ++limit;AppendTextFile("decal-audit.txt",line,n);
    }
    if (g_fillNextRightDecalList && GetCurrentThreadId() == g_forwardStereoThread &&
        list == 5 && batch == 1 && first == 0 && sort)
    {
        const int slot = *(const int*)((const unsigned char*)renderer + 0x3008);
        if (slot >= 0 && slot <= 1 && *(const int*)(g_forwardStereoModule + 0x3cb830 + slot * 4) == 1)
        {
            g_fillNextRightDecalList = false;
            // This call's end index was taken before the full forward-decal list was populated.
            const unsigned char* items = g_forwardStereoModule + 0x3cb850 + ((batch + slot * 2) * 18 + list) * 16;
            const int count = *(const int*)(items + 8);
            const int capacity = *(const int*)(items + 12);
            if (*(void* const*)items && last >= 0 && count > last && count <= capacity)
            {
                if (InterlockedIncrement(&g_forwardStereoExpansions) == 1)
                {
                    char line[110];
                    const int length = sprintf(line, "Right-eye forward decals expanded from %d to %d.\n", last, count);
                    AppendTextFile("forward_stereo_decals.txt", line, (unsigned long)length);
                }
                last = count;
            }
        }
    }
    g_drawEyeDecals(renderer, first, last, list, batch, flush, sort);
}

static void WriteDecalRelay(unsigned char* relay, ULONG_PTR target)
{
    unsigned char jump[] = {0x48, 0xb8, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xe0};
    memcpy(jump + 2, &target, sizeof(target));
    memcpy(relay, jump, sizeof(jump));
}

#include "ResizeLifetime.h"
static void StartForwardStereoDecals()
{
    unsigned char* module = (unsigned char*)GetModuleHandleA("CryRenderD3D11.dll");
    if (!module) return;
    const IMAGE_DOS_HEADER* dos = (const IMAGE_DOS_HEADER*)module;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    const IMAGE_NT_HEADERS64* pe = (const IMAGE_NT_HEADERS64*)(module + dos->e_lfanew);
    if (pe->Signature != IMAGE_NT_SIGNATURE || pe->FileHeader.TimeDateStamp != 0x4dfb2bf2 ||
        pe->OptionalHeader.SizeOfImage <= 0x3cbd00) return;

    unsigned char* copyEye = module + 0xecca0;
    unsigned char* drawCall = module + 0xd485f;
    if (memcmp(copyEye, kCopyDecalEyePrologue, sizeof(kCopyDecalEyePrologue)) != 0 ||
        memcmp(drawCall, kDrawEyeDecalsCall, sizeof(kDrawEyeDecalsCall)) != 0) return;

    g_stereoDecalPair.init(module);
    unsigned char* relay = AllocCaveNear(drawCall);
    if (!relay) return;
    WriteDecalRelay(relay, (ULONG_PTR)DrawFullRightEyeDecals);
    WriteDecalRelay(relay + 16, (ULONG_PTR)CopyStereoEyeAndTrackDecals);
    unsigned char* gateway = relay + 32;
    memcpy(gateway, kCopyDecalEyePrologue, sizeof(kCopyDecalEyePrologue));
    if (!WriteJump(gateway + sizeof(kCopyDecalEyePrologue), copyEye + sizeof(kCopyDecalEyePrologue), 5))
    {
        VirtualFree(relay, 0, MEM_RELEASE);
        return;
    }
    FlushInstructionCache(GetCurrentProcess(), relay, 48);

    g_forwardStereoModule = module;
    g_copyDecalEye = (CopyDecalEyeFn)gateway;
    g_drawEyeDecals = (DrawEyeDecalsFn)(module + 0xcee00);
    unsigned char call[] = {0xe8, 0, 0, 0, 0};
    const LONG displacement = (LONG)((ULONG_PTR)relay - (ULONG_PTR)(drawCall + sizeof(call)));
    memcpy(call + 1, &displacement, sizeof(displacement));
    if (!WriteJump(copyEye, relay + 16, sizeof(kCopyDecalEyePrologue)))
    {
        g_forwardStereoModule = NULL;
        VirtualFree(relay, 0, MEM_RELEASE);
        return;
    }
    if (!WriteBytes(drawCall, call, sizeof(call)))
    {
        WriteBytes(copyEye, kCopyDecalEyePrologue, sizeof(kCopyDecalEyePrologue));
        g_forwardStereoModule = NULL;
        VirtualFree(relay, 0, MEM_RELEASE);
        return;
    }

    resize12::start(module,relay+64);
    static const char active[] = "DX11 stereo forward decal fix active.\n";
    AppendTextFile("forward_stereo_decals.txt", active, sizeof(active) - 1);
}

static void StopForwardStereoDecals()
{
    resize12::stop();
    g_stereoDecalPair.finish();
    if (!g_forwardStereoModule) return;
    WriteBytes(g_forwardStereoModule + 0xd485f, kDrawEyeDecalsCall, sizeof(kDrawEyeDecalsCall));
    WriteBytes(g_forwardStereoModule + 0xecca0, kCopyDecalEyePrologue, sizeof(kCopyDecalEyePrologue));
    g_forwardStereoModule = NULL;
    // The launcher process owns the relay until shutdown.
}
