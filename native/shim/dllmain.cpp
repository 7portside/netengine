// shim.dll entry points.
//
// The DLL is loaded into a target process by ne-inject.exe. The injector then calls the exported
// ShimInit(mappingName) on a fresh thread, so hooks are installed outside DllMain (inside DllMain
// calling MinHook / LoadLibrary is unsafe because of the loader lock).

#include <windows.h>
#include <cstdarg>
#include <cstdio>
#include <cwchar>

#include "hooks.h"
#include "shim_shared.h"

NengShimShared* volatile g_shared = nullptr;

namespace
{
    HMODULE g_module = nullptr;
    bool g_initialized = false;
    bool g_debugChecked = false;
    bool g_debug = false;
    FILE* g_logFile = nullptr;

    void EnsureDebugLog()
    {
        if (g_debugChecked)
        {
            return;
        }

        g_debugChecked = true;
        wchar_t value[8] = {};
        if (GetEnvironmentVariableW(L"NETENGINE_SHIM_DEBUG", value, 8) == 0 || value[0] != L'1')
        {
            return;
        }

        g_debug = true;
        wchar_t temp[MAX_PATH] = {};
        if (GetTempPathW(MAX_PATH, temp) == 0)
        {
            return;
        }

        wchar_t path[MAX_PATH] = {};
        swprintf_s(path, L"%sNetEngine-shim-%lu.log", temp, GetCurrentProcessId());
        g_logFile = _wfsopen(path, L"a", _SH_DENYNO);
    }

    void ShimLog(const wchar_t* format, ...)
    {
        EnsureDebugLog();
        if (!g_debug || g_logFile == nullptr)
        {
            return;
        }

        va_list args;
        va_start(args, format);
        vfwprintf(g_logFile, format, args);
        va_end(args);
        fwprintf(g_logFile, L"\n");
        fflush(g_logFile);
    }
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_module = hModule;
        DisableThreadLibraryCalls(hModule);
    }

    return TRUE;
}

// Returns 0 on success. Any other value is reported back through the remote thread exit code.
extern "C" __declspec(dllexport) DWORD WINAPI ShimInit(LPVOID parameter)
{
    const wchar_t* mappingName = static_cast<const wchar_t*>(parameter);
    if (mappingName == nullptr || mappingName[0] == L'\0')
    {
        return 1;
    }

    EnsureDebugLog();
    ShimLog(L"ShimInit: pid=%lu mapping=%s", GetCurrentProcessId(), mappingName);

    // The engine creates the mapping before launching/injecting; retry briefly for robustness.
    HANDLE mapping = nullptr;
    for (int attempt = 0; attempt < 100 && mapping == nullptr; ++attempt)
    {
        mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, mappingName);
        if (mapping == nullptr)
        {
            Sleep(10);
        }
    }

    if (mapping == nullptr)
    {
        ShimLog(L"ShimInit: OpenFileMapping failed, error=%lu", GetLastError());
        return 2;
    }

    void* view = MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(NengShimShared));
    if (view == nullptr)
    {
        const DWORD error = GetLastError();
        CloseHandle(mapping);
        ShimLog(L"ShimInit: MapViewOfFile failed, error=%lu", error);
        return 3;
    }

    NengShimShared* shared = static_cast<NengShimShared*>(view);
    if (shared->magic != NENG_SHIM_MAGIC || shared->version != NENG_SHIM_VERSION)
    {
        ShimLog(L"ShimInit: bad shared header magic=0x%08X version=%u", shared->magic, shared->version);
        UnmapViewOfFile(view);
        CloseHandle(mapping);
        return 4;
    }

    // Publish the new view. On re-injection (engine restarted) the old view is intentionally kept
    // mapped: other threads may still be reading it and the engine has already switched it to
    // System mode before the engine stopped.
    InterlockedExchangePointer(reinterpret_cast<PVOID volatile*>(&g_shared), view);
    CloseHandle(mapping); // the view keeps the section alive

    int hookResult = 0;
    if (!g_initialized)
    {
        hookResult = NetEngineInstallHooks();
        if (hookResult != 0)
        {
            ShimLog(L"ShimInit: failed to install Winsock hooks, code=%d", hookResult);
            return 100 + static_cast<DWORD>(hookResult);
        }

        g_initialized = true;
    }

    NetEngineOnSharedMemoryChanged();
    ShimLog(L"ShimInit: hooks installed (mode=%ld if4=%ld if6=%ld active=%ld)", shared->mode, shared->if_index_v4, shared->if_index_v6, shared->active);
    return 0;
}
