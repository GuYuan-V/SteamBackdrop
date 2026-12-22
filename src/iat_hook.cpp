#include "iat_hook.h"

#include <psapi.h>
#include <cwctype>
#include <cstring>

namespace steam_mh {

namespace {

using CreateProcessW_t = BOOL(WINAPI*)(
    LPCWSTR, LPWSTR, LPSECURITY_ATTRIBUTES, LPSECURITY_ATTRIBUTES,
    BOOL, DWORD, LPVOID, LPCWSTR, LPSTARTUPINFOW, LPPROCESS_INFORMATION);

using CreateProcessA_t = BOOL(WINAPI*)(
    LPCSTR, LPSTR, LPSECURITY_ATTRIBUTES, LPSECURITY_ATTRIBUTES,
    BOOL, DWORD, LPVOID, LPCSTR, LPSTARTUPINFOA, LPPROCESS_INFORMATION);

CreateProcessW_t g_realCreateProcessW = nullptr;
CreateProcessA_t g_realCreateProcessA = nullptr;
PVOID g_dllNotifyCookie = nullptr;
wchar_t g_steamDirLower[MAX_PATH] = {};

// Minimal NT structures for LdrRegisterDllNotification
struct UNICODE_STRING_MIN {
    USHORT Length;
    USHORT MaximumLength;
    PWSTR Buffer;
};

struct LDR_DLL_LOADED_NOTIFICATION_DATA_MIN {
    ULONG Flags;
    const UNICODE_STRING_MIN* FullDllName;
    const UNICODE_STRING_MIN* BaseDllName;
    PVOID DllBase;
    ULONG SizeOfImage;
};

struct LDR_DLL_UNLOADED_NOTIFICATION_DATA_MIN {
    ULONG Flags;
    const UNICODE_STRING_MIN* FullDllName;
    const UNICODE_STRING_MIN* BaseDllName;
    PVOID DllBase;
    ULONG SizeOfImage;
};

union LDR_DLL_NOTIFICATION_DATA_MIN {
    LDR_DLL_LOADED_NOTIFICATION_DATA_MIN Loaded;
    LDR_DLL_UNLOADED_NOTIFICATION_DATA_MIN Unloaded;
};

using PLDR_DLL_NOTIFICATION_FUNCTION_MIN = VOID(CALLBACK*)(
    ULONG NotificationReason,
    const LDR_DLL_NOTIFICATION_DATA_MIN* NotificationData,
    PVOID Context);

using LdrRegisterDllNotification_t = LONG(NTAPI*)(
    ULONG Flags,
    PLDR_DLL_NOTIFICATION_FUNCTION_MIN NotificationFunction,
    PVOID Context,
    PVOID* Cookie);

using LdrUnregisterDllNotification_t = LONG(NTAPI*)(PVOID Cookie);

constexpr ULONG LDR_DLL_NOTIFICATION_REASON_LOADED_MIN = 1;

uint16_t PickAvailableLocalPort() {
    WSADATA wsa{};
    bool wsaOk = (WSAStartup(MAKEWORD(2, 2), &wsa) == 0);
    uint16_t port = 19839;

    SOCKET sock = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (sock != INVALID_SOCKET) {
        sockaddr_in addr{};
        addr.sin_family = AF_INET;
        addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
        addr.sin_port = 0;
        if (bind(sock, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) == 0) {
            int len = sizeof(addr);
            if (getsockname(sock, reinterpret_cast<sockaddr*>(&addr), &len) == 0) {
                uint16_t assigned = ntohs(addr.sin_port);
                if (assigned >= 1024) {
                    port = assigned;
                }
            }
        }
        closesocket(sock);
    }

    if (wsaOk) {
        WSACleanup();
    }
    return port;
}

bool ContainsInsensitiveW(const std::wstring& hay, const wchar_t* needle) {
    if (!needle || !*needle) return false;
    std::wstring h = ToLowerW(hay);
    std::wstring n = ToLowerW(needle);
    return h.find(n) != std::wstring::npos;
}

bool ContainsInsensitiveA(const std::string& hay, const char* needle) {
    if (!needle || !*needle) return false;
    std::string h = ToLowerA(hay);
    std::string n = ToLowerA(needle);
    return h.find(n) != std::string::npos;
}

uint16_t ExtractExistingPortW(const std::wstring& cmd) {
    std::wstring lower = ToLowerW(cmd);
    size_t pos = lower.find(L"--remote-debugging-port=");
    if (pos == std::wstring::npos) return 0;
    pos += 24;
    unsigned long val = 0;
    while (pos < lower.size() && lower[pos] >= L'0' && lower[pos] <= L'9') {
        val = val * 10 + (lower[pos] - L'0');
        ++pos;
    }
    if (val > 0 && val <= 65535) return static_cast<uint16_t>(val);
    return 0;
}

uint16_t ExtractExistingPortA(const std::string& cmd) {
    std::string lower = ToLowerA(cmd);
    size_t pos = lower.find("--remote-debugging-port=");
    if (pos == std::string::npos) return 0;
    pos += 24;
    unsigned long val = 0;
    while (pos < lower.size() && lower[pos] >= '0' && lower[pos] <= '9') {
        val = val * 10 + (lower[pos] - '0');
        ++pos;
    }
    if (val > 0 && val <= 65535) return static_cast<uint16_t>(val);
    return 0;
}

BOOL WINAPI HookedCreateProcessW(
    LPCWSTR lpApplicationName,
    LPWSTR lpCommandLine,
    LPSECURITY_ATTRIBUTES lpProcessAttributes,
    LPSECURITY_ATTRIBUTES lpThreadAttributes,
    BOOL bInheritHandles,
    DWORD dwCreationFlags,
    LPVOID lpEnvironment,
    LPCWSTR lpCurrentDirectory,
    LPSTARTUPINFOW lpStartupInfo,
    LPPROCESS_INFORMATION lpProcessInformation) {

    std::wstring app = lpApplicationName ? lpApplicationName : L"";
    std::wstring cmd = lpCommandLine ? lpCommandLine : L"";

    bool isWebHelper = ContainsInsensitiveW(app, L"steamwebhelper.exe") ||
                       ContainsInsensitiveW(cmd, L"steamwebhelper.exe");
    bool isSubProcess = ContainsInsensitiveW(cmd, L"--type=");

    if (isWebHelper && !isSubProcess) {
        uint16_t existing = ExtractExistingPortW(cmd);
        if (existing != 0) {
            g_state.cdpPort.store(existing);
            g_state.cefEpoch.fetch_add(1);
            LogInfo("[Hook] steamwebhelper already has CDP port %u", existing);
        } else {
            uint16_t port = PickAvailableLocalPort();
            g_state.cdpPort.store(port);
            g_state.cefEpoch.fetch_add(1);

            std::wstring newCmd = cmd;
            if (newCmd.empty() && !app.empty()) {
                newCmd = L"\"" + app + L"\"";
            }
            newCmd += L" --remote-debugging-port=" + std::to_wstring(port);
            newCmd += L" --remote-debugging-address=127.0.0.1";

            LogInfo("[Hook] Injecting CDP flags into steamwebhelper.exe (port=%u)", port);

            std::vector<wchar_t> buf(newCmd.begin(), newCmd.end());
            buf.push_back(L'\0');

            return g_realCreateProcessW(
                lpApplicationName,
                buf.data(),
                lpProcessAttributes,
                lpThreadAttributes,
                bInheritHandles,
                dwCreationFlags,
                lpEnvironment,
                lpCurrentDirectory,
                lpStartupInfo,
                lpProcessInformation);
        }
    }

    return g_realCreateProcessW(
        lpApplicationName,
        lpCommandLine,
        lpProcessAttributes,
        lpThreadAttributes,
        bInheritHandles,
        dwCreationFlags,
        lpEnvironment,
        lpCurrentDirectory,
        lpStartupInfo,
        lpProcessInformation);
}

BOOL WINAPI HookedCreateProcessA(
    LPCSTR lpApplicationName,
    LPSTR lpCommandLine,
    LPSECURITY_ATTRIBUTES lpProcessAttributes,
    LPSECURITY_ATTRIBUTES lpThreadAttributes,
    BOOL bInheritHandles,
    DWORD dwCreationFlags,
    LPVOID lpEnvironment,
    LPCSTR lpCurrentDirectory,
    LPSTARTUPINFOA lpStartupInfo,
    LPPROCESS_INFORMATION lpProcessInformation) {

    std::string app = lpApplicationName ? lpApplicationName : "";
    std::string cmd = lpCommandLine ? lpCommandLine : "";

    bool isWebHelper = ContainsInsensitiveA(app, "steamwebhelper.exe") ||
                       ContainsInsensitiveA(cmd, "steamwebhelper.exe");
    bool isSubProcess = ContainsInsensitiveA(cmd, "--type=");

    if (isWebHelper && !isSubProcess) {
        uint16_t existing = ExtractExistingPortA(cmd);
        if (existing != 0) {
            g_state.cdpPort.store(existing);
            g_state.cefEpoch.fetch_add(1);
            LogInfo("[HookA] steamwebhelper already has CDP port %u", existing);
        } else {
            uint16_t port = PickAvailableLocalPort();
            g_state.cdpPort.store(port);
            g_state.cefEpoch.fetch_add(1);

            std::string newCmd = cmd;
            if (newCmd.empty() && !app.empty()) {
                newCmd = "\"" + app + "\"";
            }
            newCmd += " --remote-debugging-port=" + std::to_string(port);
            newCmd += " --remote-debugging-address=127.0.0.1";

            LogInfo("[HookA] Injecting CDP flags into steamwebhelper.exe (port=%u)", port);

            std::vector<char> buf(newCmd.begin(), newCmd.end());
            buf.push_back('\0');

            return g_realCreateProcessA(
                lpApplicationName,
                buf.data(),
                lpProcessAttributes,
                lpThreadAttributes,
                bInheritHandles,
                dwCreationFlags,
                lpEnvironment,
                lpCurrentDirectory,
                lpStartupInfo,
                lpProcessInformation);
        }
    }

    return g_realCreateProcessA(
        lpApplicationName,
        lpCommandLine,
        lpProcessAttributes,
        lpThreadAttributes,
        bInheritHandles,
        dwCreationFlags,
        lpEnvironment,
        lpCurrentDirectory,
        lpStartupInfo,
        lpProcessInformation);
}

static SRWLOCK g_iatLock = SRWLOCK_INIT;

bool PatchIatEntry(HMODULE hMod, const char* funcName, void* replacement) {
    if (!hMod || !replacement) return false;

    auto* base = reinterpret_cast<uint8_t*>(hMod);
    auto* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;

    auto* nt = reinterpret_cast<IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return false;
    if (nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return false;

    const auto& impDir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (impDir.VirtualAddress == 0 || impDir.Size == 0) return false;

    auto* desc = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + impDir.VirtualAddress);
    bool patched = false;

    AcquireSRWLockExclusive(&g_iatLock);
    for (; desc->Name != 0; ++desc) {
        const char* dllName = reinterpret_cast<const char*>(base + desc->Name);
        if (!dllName) continue;

        // Match KERNEL32.dll or api-ms-win-core-processthreads-*
        bool isKernel = (_stricmp(dllName, "kernel32.dll") == 0) ||
                        (_strnicmp(dllName, "api-ms-win-core-processthreads", 30) == 0);
        if (!isKernel) continue;

        auto* origThunk = reinterpret_cast<IMAGE_THUNK_DATA64*>(
            base + (desc->OriginalFirstThunk ? desc->OriginalFirstThunk : desc->FirstThunk));
        auto* iatThunk = reinterpret_cast<IMAGE_THUNK_DATA64*>(base + desc->FirstThunk);

        for (; origThunk->u1.AddressOfData != 0; ++origThunk, ++iatThunk) {
            if (IMAGE_SNAP_BY_ORDINAL64(origThunk->u1.Ordinal)) continue;
            auto* byName = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + origThunk->u1.AddressOfData);
            if (strcmp(reinterpret_cast<const char*>(byName->Name), funcName) == 0) {
                if (reinterpret_cast<void*>(iatThunk->u1.Function) == replacement) {
                    patched = true;
                    continue;
                }
                DWORD oldProt = 0;
                if (VirtualProtect(&iatThunk->u1.Function, sizeof(ULONG_PTR), PAGE_READWRITE, &oldProt)) {
                    InterlockedExchangePointer(
                        reinterpret_cast<PVOID*>(&iatThunk->u1.Function),
                        replacement);
                    VirtualProtect(&iatThunk->u1.Function, sizeof(ULONG_PTR), oldProt, &oldProt);
                    patched = true;
                }
            }
        }
    }
    ReleaseSRWLockExclusive(&g_iatLock);
    return patched;
}

bool IsTargetSteamModulePath(const wchar_t* fullPath, size_t lenChars) {
    if (!fullPath || lenChars == 0 || g_steamDirLower[0] == L'\0') return false;
    size_t prefixLen = wcslen(g_steamDirLower);
    if (lenChars < prefixLen) return false;

    for (size_t i = 0; i < prefixLen; ++i) {
        wchar_t a = static_cast<wchar_t>(towlower(fullPath[i]));
        wchar_t b = g_steamDirLower[i];
        if (a == L'/') a = L'\\';
        if (b == L'/') b = L'\\';
        if (a != b) return false;
    }
    return true;
}

void HookModuleIfRelevant(HMODULE hMod) {
    if (!hMod) return;
    // Never hook our own DLL
    HMODULE hSelf = nullptr;
    GetModuleHandleExW(
        GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&HookModuleIfRelevant),
        &hSelf);
    if (hMod == hSelf) return;

    PatchIatEntry(hMod, "CreateProcessW", reinterpret_cast<void*>(&HookedCreateProcessW));
    PatchIatEntry(hMod, "CreateProcessA", reinterpret_cast<void*>(&HookedCreateProcessA));
}

VOID CALLBACK OnDllNotification(
    ULONG NotificationReason,
    const LDR_DLL_NOTIFICATION_DATA_MIN* NotificationData,
    PVOID /*Context*/) {
    if (NotificationReason != LDR_DLL_NOTIFICATION_REASON_LOADED_MIN || !NotificationData) {
        return;
    }
    const auto& loaded = NotificationData->Loaded;
    if (!loaded.DllBase || !loaded.FullDllName || !loaded.FullDllName->Buffer) {
        return;
    }
    size_t lenChars = loaded.FullDllName->Length / sizeof(wchar_t);
    if (IsTargetSteamModulePath(loaded.FullDllName->Buffer, lenChars)) {
        HookModuleIfRelevant(reinterpret_cast<HMODULE>(loaded.DllBase));
    }
}

} // namespace

void InstallProcessHooks() {
    HMODULE hKernel32 = GetModuleHandleW(L"kernel32.dll");
    if (hKernel32) {
        g_realCreateProcessW = reinterpret_cast<CreateProcessW_t>(
            GetProcAddress(hKernel32, "CreateProcessW"));
        g_realCreateProcessA = reinterpret_cast<CreateProcessA_t>(
            GetProcAddress(hKernel32, "CreateProcessA"));
    }
    if (!g_realCreateProcessW || !g_realCreateProcessA) {
        return;
    }

    // Store lowercase SteamDir for lock-free prefix checks inside DLL notification
    std::wstring lowerDir = ToLowerW(g_state.steamDir);
    wcsncpy(g_steamDirLower, lowerDir.c_str(), MAX_PATH - 1);
    g_steamDirLower[MAX_PATH - 1] = L'\0';

    // Hook main steam.exe module immediately
    HookModuleIfRelevant(GetModuleHandleW(nullptr));

    // Register ntdll DLL load notification to catch tier0_s64.dll / steamui.dll / steamclient64.dll
    HMODULE hNtdll = GetModuleHandleW(L"ntdll.dll");
    if (hNtdll) {
        auto regFn = reinterpret_cast<LdrRegisterDllNotification_t>(
            GetProcAddress(hNtdll, "LdrRegisterDllNotification"));
        if (regFn) {
            regFn(0, &OnDllNotification, nullptr, &g_dllNotifyCookie);
        }
    }
}

void HookLoadedSteamModules() {
    if (!g_realCreateProcessW || !g_realCreateProcessA) return;

    HMODULE mods[512];
    DWORD needed = 0;
    if (!EnumProcessModules(GetCurrentProcess(), mods, sizeof(mods), &needed)) {
        return;
    }
    DWORD count = needed / sizeof(HMODULE);
    if (count > 512) count = 512;

    wchar_t modPath[MAX_PATH];
    for (DWORD i = 0; i < count; ++i) {
        DWORD len = GetModuleFileNameW(mods[i], modPath, MAX_PATH);
        if (len > 0 && IsTargetSteamModulePath(modPath, len)) {
            HookModuleIfRelevant(mods[i]);
        }
    }
}

void UninstallProcessHooks() {
    if (g_dllNotifyCookie) {
        HMODULE hNtdll = GetModuleHandleW(L"ntdll.dll");
        if (hNtdll) {
            auto unregFn = reinterpret_cast<LdrUnregisterDllNotification_t>(
                GetProcAddress(hNtdll, "LdrUnregisterDllNotification"));
            if (unregFn) {
                unregFn(g_dllNotifyCookie);
            }
        }
        g_dllNotifyCookie = nullptr;
    }
}

} // namespace steam_mh
