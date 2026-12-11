#include <windows.h>
#include <strsafe.h>

static int ShowLaunchError(const wchar_t* message)
{
    MessageBoxW(NULL, message, L"Crysis 2 VR", MB_OK | MB_ICONERROR);
    return 1;
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, wchar_t* arguments, int)
{
    wchar_t folder[MAX_PATH * 4];
    DWORD length = GetModuleFileNameW(NULL, folder, ARRAYSIZE(folder));
    if (length == 0 || length >= ARRAYSIZE(folder))
        return ShowLaunchError(L"Could not locate the Crysis 2 VR installation.");

    wchar_t* tail = folder + length;
    while (tail != folder && tail[-1] != L'\\')
        --tail;
    if (tail == folder)
        return ShowLaunchError(L"Could not locate the Crysis 2 VR installation.");
    tail[-1] = L'\0';

    wchar_t runtime[ARRAYSIZE(folder) + MAX_PATH];
    wchar_t host[ARRAYSIZE(runtime) + MAX_PATH];
    wchar_t command[ARRAYSIZE(runtime) * 3];
    if (FAILED(StringCchPrintfW(runtime, ARRAYSIZE(runtime), L"%s\\runtime", folder)) ||
        FAILED(StringCchPrintfW(host, ARRAYSIZE(host), L"%s\\dotnet.exe", runtime)) ||
        FAILED(StringCchPrintfW(command, ARRAYSIZE(command),
            L"\"%s\" \"%s\\Play-Crysis2VR.dll\" %s", host, folder, arguments)))
        return ShowLaunchError(L"The Crysis 2 VR installation path or launch options are too long.");

    if (!SetEnvironmentVariableW(L"DOTNET_ROOT_X64", runtime) ||
        !SetEnvironmentVariableW(L"DOTNET_ROOT", runtime))
        return ShowLaunchError(L"Could not configure the bundled .NET runtime.");

    STARTUPINFOW startup = {};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child = {};
    if (!CreateProcessW(host, command, NULL, NULL, FALSE, 0, NULL, folder, &startup, &child))
        return ShowLaunchError(L"Could not start the bundled runtime. Reinstall Crysis 2 VR and try again.");

    CloseHandle(child.hThread);
    DWORD exitCode = 1;
    if (WaitForSingleObject(child.hProcess, INFINITE) == WAIT_OBJECT_0)
        GetExitCodeProcess(child.hProcess, &exitCode);
    CloseHandle(child.hProcess);
    return static_cast<int>(exitCode);
}
