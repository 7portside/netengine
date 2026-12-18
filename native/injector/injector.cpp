// ne-inject.exe — tiny native injector that loads shim.dll into an existing process and calls
// ShimInit(mappingName). The engine picks the build matching the target architecture
// (x64\ne-inject.exe or x86\ne-inject.exe), so injector and target are always the same bitness.
//
// Exit codes are consumed by NetEngine.Core.Services.ShimInjector:
//   0  success
//   2  bad arguments
//   10 access denied
//   11 process not found / already exited
//   12 remote allocation or WriteProcessMemory failed
//   13 LoadLibraryW injection failed
//   14 ShimInit returned an error
//   15 ShimInit thread failed or timed out
//   16 architecture mismatch (injector bitness != target bitness)

#include <windows.h>
#include <tlhelp32.h>
#include <cstdio>
#include <cstdlib>
#include <cwchar>
#include <string>

namespace
{
    struct ModuleInfo
    {
        BYTE* base = nullptr;
        DWORD size = 0;
        std::wstring name;
        std::wstring path;
    };

    void PrintError(const wchar_t* stage, DWORD code, const wchar_t* detail)
    {
        fwprintf(stderr, L"ERR:%s:%lu:%s\n", stage, code, detail != nullptr ? detail : L"");
        fflush(stderr);
    }

    void EnableDebugPrivilege()
    {
        HANDLE token = nullptr;
        if (OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, &token) == FALSE)
        {
            return;
        }

        LUID luid = {};
        if (LookupPrivilegeValueW(nullptr, SE_DEBUG_NAME, &luid) != FALSE)
        {
            TOKEN_PRIVILEGES privileges = {};
            privileges.PrivilegeCount = 1;
            privileges.Privileges[0].Luid = luid;
            privileges.Privileges[0].Attributes = SE_PRIVILEGE_ENABLED;
            AdjustTokenPrivileges(token, FALSE, &privileges, sizeof(privileges), nullptr, nullptr);
        }

        CloseHandle(token);
    }

    bool FindModule(DWORD pid, const wchar_t* needle, bool fullPath, ModuleInfo* out)
    {
        HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
        if (snapshot == INVALID_HANDLE_VALUE)
        {
            return false;
        }

        bool found = false;
        MODULEENTRY32W entry = {};
        entry.dwSize = sizeof(entry);
        if (Module32FirstW(snapshot, &entry))
        {
            do
            {
                const wchar_t* candidate = fullPath ? entry.szExePath : entry.szModule;
                if (candidate != nullptr && _wcsicmp(candidate, needle) == 0)
                {
                    out->base = reinterpret_cast<BYTE*>(entry.modBaseAddr);
                    out->size = entry.modBaseSize;
                    out->name = entry.szModule;
                    out->path = entry.szExePath;
                    found = true;
                    break;
                }
            } while (Module32NextW(snapshot, &entry));
        }

        CloseHandle(snapshot);
        return found;
    }

    bool GetRemoteKernel32Base(DWORD pid, BYTE** base)
    {
        // In a WOW64 process the 32-bit kernel32.dll is named kernel32.dll as well.
        HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
        if (snapshot == INVALID_HANDLE_VALUE)
        {
            return false;
        }

        bool found = false;
        MODULEENTRY32W entry = {};
        entry.dwSize = sizeof(entry);
        if (Module32FirstW(snapshot, &entry))
        {
            do
            {
                if (_wcsicmp(entry.szModule, L"kernel32.dll") == 0)
                {
                    *base = reinterpret_cast<BYTE*>(entry.modBaseAddr);
                    found = true;
                    break;
                }
            } while (Module32NextW(snapshot, &entry));
        }

        CloseHandle(snapshot);
        return found;
    }

    bool IsArchitectureCompatible(HANDLE process)
    {
        typedef BOOL(WINAPI * IsWow64Process2Fn)(HANDLE, USHORT*, USHORT*);
        static IsWow64Process2Fn isWow64Process2 = nullptr;
        static bool resolved = false;
        if (!resolved)
        {
            resolved = true;
            HMODULE kernel32 = GetModuleHandleW(L"kernel32.dll");
            if (kernel32 != nullptr)
            {
                isWow64Process2 = reinterpret_cast<IsWow64Process2Fn>(GetProcAddress(kernel32, "IsWow64Process2"));
            }
        }

        if (isWow64Process2 == nullptr)
        {
            return true; // Older Windows: the engine already selected the matching injector build.
        }

        USHORT processMachine = 0;
        USHORT nativeMachine = 0;
        if (!isWow64Process2(process, &processMachine, &nativeMachine))
        {
            return true;
        }

#ifdef _WIN64
        // A native x64 target reports IMAGE_FILE_MACHINE_UNKNOWN as ProcessMachine.
        // On ARM64 Windows, x64 processes under emulation may report IMAGE_FILE_MACHINE_AMD64.
        return processMachine == IMAGE_FILE_MACHINE_UNKNOWN || processMachine == IMAGE_FILE_MACHINE_AMD64;
#else
        // Running as a 32-bit injector: only 32-bit (WOW64) targets are valid.
        return processMachine == IMAGE_FILE_MACHINE_I386;
#endif
    }

    void WriteUsage()
    {
        fwprintf(stderr, L"Usage: ne-inject.exe --pid <pid> --dll <path-to-shim.dll> --map <mapping-name> [--debug]\n");
    }
}

int wmain(int argc, wchar_t** argv)
{
    DWORD pid = 0;
    std::wstring dllPath;
    std::wstring mappingName;

    for (int i = 1; i < argc; ++i)
    {
        if (wcscmp(argv[i], L"--pid") == 0 && i + 1 < argc)
        {
            pid = static_cast<DWORD>(wcstoul(argv[++i], nullptr, 10));
        }
        else if (wcscmp(argv[i], L"--dll") == 0 && i + 1 < argc)
        {
            dllPath = argv[++i];
        }
        else if (wcscmp(argv[i], L"--map") == 0 && i + 1 < argc)
        {
            mappingName = argv[++i];
        }
        else if (wcscmp(argv[i], L"--debug") == 0)
        {
            // Reserved for compatibility; shim logging is controlled by NETENGINE_SHIM_DEBUG=1.
        }
        else
        {
            WriteUsage();
            return 2;
        }
    }

    if (pid == 0 || dllPath.empty() || mappingName.empty())
    {
        WriteUsage();
        return 2;
    }

    wchar_t fullDll[MAX_PATH * 4] = {};
    if (GetFullPathNameW(dllPath.c_str(), MAX_PATH * 4, fullDll, nullptr) == 0 ||
        GetFileAttributesW(fullDll) == INVALID_FILE_ATTRIBUTES)
    {
        PrintError(L"ShimDll", ERROR_FILE_NOT_FOUND, L"shim.dll not found");
        return 13;
    }

    EnableDebugPrivilege();

    const DWORD access = PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION |
                         PROCESS_VM_WRITE | PROCESS_VM_READ | PROCESS_SUSPEND_RESUME;
    HANDLE process = OpenProcess(access, FALSE, pid);
    if (process == nullptr)
    {
        const DWORD error = GetLastError();
        PrintError(L"OpenProcess", error, error == ERROR_INVALID_PARAMETER ? L"process not found" : L"cannot open process");
        return (error == ERROR_INVALID_PARAMETER) ? 11 : 10;
    }

    int exitCode = 0;
    void* remoteDll = nullptr;
    void* remoteMap = nullptr;
    HANDLE loadThread = nullptr;
    HANDLE initThread = nullptr;

    do
    {
        if (!IsArchitectureCompatible(process))
        {
            PrintError(L"Architecture", ERROR_BAD_EXE_FORMAT, L"injector and target architecture differ");
            exitCode = 16;
            break;
        }

        // Resolve LoadLibraryW in the remote process: same RVA as in our kernel32.dll, different base.
        HMODULE localKernel32 = GetModuleHandleW(L"kernel32.dll");
        FARPROC localLoadLibrary = GetProcAddress(localKernel32, "LoadLibraryW");
        BYTE* remoteKernel32Base = nullptr;
        BYTE* remoteLoadLibrary = reinterpret_cast<BYTE*>(localLoadLibrary);
        if (GetRemoteKernel32Base(pid, &remoteKernel32Base))
        {
            remoteLoadLibrary = remoteKernel32Base + (reinterpret_cast<BYTE*>(localLoadLibrary) - reinterpret_cast<BYTE*>(localKernel32));
        }

        const SIZE_T dllBytes = (wcslen(fullDll) + 1) * sizeof(wchar_t);
        remoteDll = VirtualAllocEx(process, nullptr, dllBytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        if (remoteDll == nullptr || WriteProcessMemory(process, remoteDll, fullDll, dllBytes, nullptr) == FALSE)
        {
            const DWORD error = GetLastError();
            PrintError(L"WriteDllPath", error, L"VirtualAllocEx/WriteProcessMemory failed");
            exitCode = 12;
            break;
        }

        loadThread = CreateRemoteThread(process, nullptr, 0, reinterpret_cast<LPTHREAD_START_ROUTINE>(remoteLoadLibrary), remoteDll, 0, nullptr);
        if (loadThread == nullptr)
        {
            const DWORD error = GetLastError();
            PrintError(L"LoadLibraryThread", error, L"CreateRemoteThread(LoadLibraryW) failed");
            exitCode = (error == ERROR_ACCESS_DENIED) ? 10 : 13;
            break;
        }

        if (WaitForSingleObject(loadThread, 10000) != WAIT_OBJECT_0)
        {
            PrintError(L"LoadLibraryWait", WAIT_TIMEOUT, L"LoadLibraryW did not finish in 10 seconds");
            exitCode = 13;
            break;
        }

        DWORD loadExitCode = 0;
        GetExitCodeThread(loadThread, &loadExitCode);

        ModuleInfo shimModule;
        bool moduleFound = false;
        for (int attempt = 0; attempt < 30 && !moduleFound; ++attempt)
        {
            moduleFound = FindModule(pid, fullDll, true, &shimModule);
            if (!moduleFound)
            {
                Sleep(10);
            }
        }

        if (!moduleFound)
        {
            PrintError(L"LoadLibrary", loadExitCode == 0 ? ERROR_MOD_NOT_FOUND : ERROR_DLL_INIT_FAILED, L"shim.dll was not loaded into the target process");
            exitCode = 13;
            break;
        }

        // Compute ShimInit RVA from a non-executing mapping of the same DLL (injector and target share bitness).
        HMODULE localShim = LoadLibraryExW(fullDll, nullptr, DONT_RESOLVE_DLL_REFERENCES);
        if (localShim == nullptr)
        {
            PrintError(L"MapLocalShim", GetLastError(), L"LoadLibraryEx(DONT_RESOLVE_DLL_REFERENCES) failed");
            exitCode = 13;
            break;
        }

        FARPROC localInit = GetProcAddress(localShim, "ShimInit");
        if (localInit == nullptr)
        {
            localInit = GetProcAddress(localShim, "_ShimInit@4"); // x86 stdcall decoration fallback
        }

        if (localInit == nullptr)
        {
            FreeLibrary(localShim);
            PrintError(L"FindShimInit", ERROR_PROC_NOT_FOUND, L"ShimInit export not found in shim.dll");
            exitCode = 13;
            break;
        }

        const SIZE_T initRva = reinterpret_cast<BYTE*>(localInit) - reinterpret_cast<BYTE*>(localShim);
        FreeLibrary(localShim);
        BYTE* remoteInit = shimModule.base + initRva;

        const SIZE_T mapBytes = (mappingName.size() + 1) * sizeof(wchar_t);
        remoteMap = VirtualAllocEx(process, nullptr, mapBytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        if (remoteMap == nullptr || WriteProcessMemory(process, remoteMap, mappingName.c_str(), mapBytes, nullptr) == FALSE)
        {
            const DWORD error = GetLastError();
            PrintError(L"WriteMappingName", error, L"VirtualAllocEx/WriteProcessMemory failed");
            exitCode = 12;
            break;
        }

        initThread = CreateRemoteThread(process, nullptr, 0, reinterpret_cast<LPTHREAD_START_ROUTINE>(remoteInit), remoteMap, 0, nullptr);
        if (initThread == nullptr)
        {
            const DWORD error = GetLastError();
            PrintError(L"ShimInitThread", error, L"CreateRemoteThread(ShimInit) failed");
            exitCode = (error == ERROR_ACCESS_DENIED) ? 10 : 15;
            break;
        }

        if (WaitForSingleObject(initThread, 10000) != WAIT_OBJECT_0)
        {
            PrintError(L"ShimInitWait", WAIT_TIMEOUT, L"ShimInit did not finish in 10 seconds");
            exitCode = 15;
            break;
        }

        DWORD initExitCode = 0;
        GetExitCodeThread(initThread, &initExitCode);
        if (initExitCode != 0)
        {
            wchar_t detail[64] = {};
            swprintf_s(detail, L"ShimInit returned %lu", initExitCode);
            PrintError(L"ShimInit", initExitCode, detail);
            exitCode = 14;
            break;
        }
    } while (false);

    if (initThread != nullptr)
    {
        CloseHandle(initThread);
    }

    if (loadThread != nullptr)
    {
        CloseHandle(loadThread);
    }

    if (remoteMap != nullptr)
    {
        VirtualFreeEx(process, remoteMap, 0, MEM_RELEASE);
    }

    if (remoteDll != nullptr)
    {
        VirtualFreeEx(process, remoteDll, 0, MEM_RELEASE);
    }

    CloseHandle(process);

    if (exitCode == 0)
    {
        wprintf(L"OK\n");
    }

    return exitCode;
}
