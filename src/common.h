#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif

#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <winhttp.h>

#include <atomic>
#include <cstdint>
#include <string>
#include <vector>

namespace steam_mh {

struct GlobalState {
    std::wstring steamDir;
    std::wstring themeDir;
    std::atomic<uint16_t> cdpPort{0};
    std::atomic<uint32_t> cefEpoch{0};
    std::atomic<bool> stopRequested{false};
};

extern GlobalState g_state;

void LogInit(const std::wstring& logPath);
void LogInfo(const char* fmt, ...);
std::string WideToUtf8(const std::wstring& w);
std::wstring Utf8ToWide(const std::string& s);
std::wstring ToLowerW(std::wstring s);
std::string ToLowerA(std::string s);
bool FileExistsW(const std::wstring& path);
bool ReadFileUtf8(const std::wstring& path, std::string& out);
bool WriteFileBytes(const std::wstring& path, const void* data, size_t len);
uint64_t GetFileModTime64(const std::wstring& path);

} // namespace steam_mh
