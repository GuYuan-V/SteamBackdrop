#include "common.h"
#include "iat_hook.h"
#include "theme_engine.h"

#include <algorithm>
#include <cstdarg>
#include <cstdio>
#include <cwctype>

#ifndef STEAMBACKDROP_DLL_VERSION
#define STEAMBACKDROP_DLL_VERSION "1.0.0"
#endif
#ifndef STEAMBACKDROP_DLL_BUILD_UTC
#define STEAMBACKDROP_DLL_BUILD_UTC "0"
#endif
extern "C" volatile const char kSteamBackdropDllMeta[] =
    "STEAMBACKDROP_DLL_META|ver=" STEAMBACKDROP_DLL_VERSION "|utc=" STEAMBACKDROP_DLL_BUILD_UTC "|";

// ============================================================
// Real System32\version.dll function pointers (used by version_proxy.S)
// ============================================================
extern "C" {
void* real_GetFileVersionInfoA = nullptr;
void* real_GetFileVersionInfoByHandle = nullptr;
void* real_GetFileVersionInfoExA = nullptr;
void* real_GetFileVersionInfoExW = nullptr;
void* real_GetFileVersionInfoSizeA = nullptr;
void* real_GetFileVersionInfoSizeExA = nullptr;
void* real_GetFileVersionInfoSizeExW = nullptr;
void* real_GetFileVersionInfoSizeW = nullptr;
void* real_GetFileVersionInfoW = nullptr;
void* real_VerFindFileA = nullptr;
void* real_VerFindFileW = nullptr;
void* real_VerInstallFileA = nullptr;
void* real_VerInstallFileW = nullptr;
void* real_VerLanguageNameA = nullptr;
void* real_VerLanguageNameW = nullptr;
void* real_VerQueryValueA = nullptr;
void* real_VerQueryValueW = nullptr;
}

static INIT_ONCE g_versionInitOnce = INIT_ONCE_STATIC_INIT;
static HMODULE g_realVersionDll = nullptr;

static BOOL CALLBACK InitRealVersionOnce(PINIT_ONCE, PVOID, PVOID*) {
    wchar_t sysDir[MAX_PATH] = {};
    UINT len = GetSystemDirectoryW(sysDir, MAX_PATH);
    if (len == 0 || len >= MAX_PATH - 16) {
        return FALSE;
    }
    std::wstring realPath = std::wstring(sysDir, len) + L"\\version.dll";
    g_realVersionDll = LoadLibraryW(realPath.c_str());
    if (!g_realVersionDll) {
        return FALSE;
    }

    #define LOAD_VER(fn) real_##fn = reinterpret_cast<void*>(GetProcAddress(g_realVersionDll, #fn))
    LOAD_VER(GetFileVersionInfoA);
    LOAD_VER(GetFileVersionInfoByHandle);
    LOAD_VER(GetFileVersionInfoExA);
    LOAD_VER(GetFileVersionInfoExW);
    LOAD_VER(GetFileVersionInfoSizeA);
    LOAD_VER(GetFileVersionInfoSizeExA);
    LOAD_VER(GetFileVersionInfoSizeExW);
    LOAD_VER(GetFileVersionInfoSizeW);
    LOAD_VER(GetFileVersionInfoW);
    LOAD_VER(VerFindFileA);
    LOAD_VER(VerFindFileW);
    LOAD_VER(VerInstallFileA);
    LOAD_VER(VerInstallFileW);
    LOAD_VER(VerLanguageNameA);
    LOAD_VER(VerLanguageNameW);
    LOAD_VER(VerQueryValueA);
    LOAD_VER(VerQueryValueW);
    #undef LOAD_VER
    return TRUE;
}

extern "C" void InitRealVersionDll() {
    InitOnceExecuteOnce(&g_versionInitOnce, InitRealVersionOnce, nullptr, nullptr);
}

// ============================================================
// Shared helpers & logging
// ============================================================
namespace steam_mh {

GlobalState g_state;

namespace {
CRITICAL_SECTION g_logCs;
bool g_logCsReady = false;
std::wstring g_logPath;
HANDLE g_workerThread = nullptr;
}

void LogInit(const std::wstring& logPath) {
    if (!g_logCsReady) {
        InitializeCriticalSection(&g_logCs);
        g_logCsReady = true;
    }
    g_logPath = logPath;
    if (FileExistsW(logPath)) {
        size_t dot = logPath.find_last_of(L'.');
        std::wstring prevPath = (dot != std::wstring::npos)
            ? logPath.substr(0, dot) + L".prev.log"
            : logPath + L".prev";
        MoveFileExW(logPath.c_str(), prevPath.c_str(), MOVEFILE_REPLACE_EXISTING);
    }
    HANDLE h = CreateFileW(logPath.c_str(), GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h != INVALID_HANDLE_VALUE) {
        CloseHandle(h);
    }
}

void LogInfo(const char* fmt, ...) {
    if (!g_logCsReady || g_logPath.empty()) return;
    char msg[1536];
    va_list args;
    va_start(args, fmt);
    vsnprintf(msg, sizeof(msg), fmt, args);
    va_end(args);

    SYSTEMTIME st{};
    GetLocalTime(&st);
    char line[1664];
    int n = snprintf(line, sizeof(line), "[%02u:%02u:%02u.%03u] %s\r\n",
                     st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, msg);
    if (n <= 0) return;

    EnterCriticalSection(&g_logCs);
    static DWORD g_logBytesWritten = 0;
    constexpr DWORD kMaxSessionLogBytes = 2 * 1024 * 1024;
    if (g_logBytesWritten < kMaxSessionLogBytes) {
        HANDLE h = CreateFileW(g_logPath.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                               nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            DWORD written = 0;
            if (WriteFile(h, line, static_cast<DWORD>(n), &written, nullptr))
                g_logBytesWritten += written;
            CloseHandle(h);
        }
    }
    LeaveCriticalSection(&g_logCs);
}

std::string WideToUtf8(const std::wstring& w) {
    if (w.empty()) return "";
    int needed = WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()),
                                     nullptr, 0, nullptr, nullptr);
    if (needed <= 0) return "";
    std::string out(needed, '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()),
                        out.data(), needed, nullptr, nullptr);
    return out;
}

std::wstring Utf8ToWide(const std::string& s) {
    if (s.empty()) return L"";
    int needed = MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()),
                                     nullptr, 0);
    if (needed <= 0) return L"";
    std::wstring out(needed, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()),
                        out.data(), needed);
    return out;
}

std::wstring ToLowerW(std::wstring s) {
    std::transform(s.begin(), s.end(), s.begin(),
                   [](wchar_t c) { return static_cast<wchar_t>(towlower(c)); });
    return s;
}

std::string ToLowerA(std::string s) {
    std::transform(s.begin(), s.end(), s.begin(),
                   [](unsigned char c) { return static_cast<char>(tolower(c)); });
    return s;
}

bool FileExistsW(const std::wstring& path) {
    DWORD attr = GetFileAttributesW(path.c_str());
    return (attr != INVALID_FILE_ATTRIBUTES) && !(attr & FILE_ATTRIBUTE_DIRECTORY);
}

bool ReadFileUtf8(const std::wstring& path, std::string& out) {
    out.clear();
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER size{};
    if (!GetFileSizeEx(h, &size) || size.QuadPart <= 0 || size.QuadPart > 16 * 1024 * 1024) {
        CloseHandle(h);
        return size.QuadPart == 0;
    }
    out.resize(static_cast<size_t>(size.QuadPart));
    DWORD read = 0;
    bool ok = ReadFile(h, out.data(), static_cast<DWORD>(out.size()), &read, nullptr) != FALSE;
    CloseHandle(h);
    if (!ok) { out.clear(); return false; }
    out.resize(read);
    // Strip UTF-8 BOM if present
    if (out.size() >= 3 &&
        static_cast<unsigned char>(out[0]) == 0xEF &&
        static_cast<unsigned char>(out[1]) == 0xBB &&
        static_cast<unsigned char>(out[2]) == 0xBF) {
        out.erase(0, 3);
    }
    return true;
}

bool WriteFileBytes(const std::wstring& path, const void* data, size_t len) {
    HANDLE h = CreateFileW(path.c_str(), GENERIC_WRITE, FILE_SHARE_READ,
                           nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    DWORD written = 0;
    bool ok = WriteFile(h, data, static_cast<DWORD>(len), &written, nullptr) != FALSE;
    CloseHandle(h);
    return ok && written == len;
}

uint64_t GetFileModTime64(const std::wstring& path) {
    WIN32_FILE_ATTRIBUTE_DATA fad{};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &fad)) {
        return 0;
    }
    ULARGE_INTEGER uli{};
    uli.LowPart = fad.ftLastWriteTime.dwLowDateTime;
    uli.HighPart = fad.ftLastWriteTime.dwHighDateTime;
    return uli.QuadPart;
}

static DWORD WINAPI WorkerThreadProc(LPVOID) {
    RunThemeWorkerLoop();
    return 0;
}

static bool IsCurrentHostSteamExe(std::wstring& outSteamDir) {
    wchar_t exePath[MAX_PATH] = {};
    DWORD len = GetModuleFileNameW(nullptr, exePath, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return false;

    std::wstring full(exePath, len);
    size_t slash = full.find_last_of(L"\\/");
    if (slash == std::wstring::npos) return false;

    std::wstring name = ToLowerW(full.substr(slash + 1));
    if (name != L"steam.exe") return false;

    outSteamDir = full.substr(0, slash);
    return true;
}

} // namespace steam_mh

BOOL WINAPI DllMain(HINSTANCE hinstDLL, DWORD fdwReason, LPVOID lpvReserved) {
    if (fdwReason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hinstDLL);

        std::wstring steamDir;
        if (steam_mh::IsCurrentHostSteamExe(steamDir)) {
            std::wstring legacyThemeDir = steamDir + L"\\steam_mh";
            DWORD attr = GetFileAttributesW(legacyThemeDir.c_str());
            bool hasLegacyDir = (attr != INVALID_FILE_ATTRIBUTES) && ((attr & FILE_ATTRIBUTE_DIRECTORY) != 0);
            std::wstring staticDir = steamDir + L"\\steamui\\steam_mh_static";
            DWORD staticAttr = GetFileAttributesW(staticDir.c_str());
            bool hasStaticDir = (staticAttr != INVALID_FILE_ATTRIBUTES) && ((staticAttr & FILE_ATTRIBUTE_DIRECTORY) != 0);
            bool hasStaticBundle = steam_mh::FileExistsW(staticDir + L"\\bundle.json");
            bool hasLegacyActive = hasLegacyDir && steam_mh::FileExistsW(legacyThemeDir + L"\\active.json");
            bool useLegacy = hasLegacyActive && !hasStaticDir && !hasStaticBundle;

            // Always initialize hooks & worker in steam.exe when version.dll is present,
            // so importing a pack after enabling Scheme A activates immediately without an extra restart.
            steam_mh::g_state.steamDir = steamDir;
            steam_mh::g_state.themeDir = useLegacy ? legacyThemeDir : staticDir;
            CreateDirectoryW(steam_mh::g_state.themeDir.c_str(), nullptr);
            std::wstring logFile = steam_mh::g_state.themeDir + L"\\steam_mh.log";
            steam_mh::LogInit(logFile);
            steam_mh::LogInfo("=== SteamBackdrop Proxy DLL Loaded (x64, built %s %s) ===", __DATE__, __TIME__);
            steam_mh::LogInfo("[Init] meta=%s", const_cast<const char*>(kSteamBackdropDllMeta));
            steam_mh::LogInfo("[Init] mode=%s steamDir=%s themeDir=%s logPath=%s",
                              useLegacy ? "legacy steam_mh" : (hasStaticBundle ? "static bundle.json" : "static standby"),
                              steam_mh::WideToUtf8(steamDir).c_str(),
                              steam_mh::WideToUtf8(steam_mh::g_state.themeDir).c_str(),
                              steam_mh::WideToUtf8(logFile).c_str());
            // Pin module so FreeLibrary cannot unmap code while hooked IAT entries are active.
            HMODULE pinned = nullptr;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN | GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                               reinterpret_cast<LPCWSTR>(&DllMain), &pinned);
            steam_mh::InstallProcessHooks();
            steam_mh::g_workerThread = CreateThread(
                nullptr, 0, &steam_mh::WorkerThreadProc, nullptr, 0, nullptr);
        }
    } else if (fdwReason == DLL_PROCESS_DETACH) {
        steam_mh::g_state.stopRequested.store(true);
        if (lpvReserved == nullptr) {
            steam_mh::LogInfo("=== SteamBackdrop Proxy DLL Unloading ===");
            steam_mh::UninstallProcessHooks();
            if (steam_mh::g_workerThread) {
                WaitForSingleObject(steam_mh::g_workerThread, 500);
                CloseHandle(steam_mh::g_workerThread);
                steam_mh::g_workerThread = nullptr;
            }
        }
    }
    return TRUE;
}
