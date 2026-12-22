#pragma once

#include "common.h"

namespace steam_mh {

struct CdpTarget {
    std::string id;
    std::string type;
    std::string title;
    std::string url;
    std::string wsPath; // e.g. /devtools/page/XXXX
};

// Queries http://127.0.0.1:<port>/json/list and parses CDP page targets.
bool CdpListTargets(uint16_t port, std::vector<CdpTarget>& outTargets);

// Evaluates a JavaScript expression on a CDP target via WinHTTP WebSocket.
// Returns true if the CDP server acknowledged the command.
bool CdpEvaluateJs(uint16_t port, const std::string& wsPath, const std::string& jsExpression);

// Evaluates a JavaScript expression with returnByValue=true and extracts a string result.
// Returns true if CDP responded with a JSON string value in result.result.value.
bool CdpEvaluateString(uint16_t port, const std::string& wsPath, const std::string& jsExpression, std::string& outValue);

// Escapes a UTF-8 string into a JSON string literal (without outer quotes).
std::string JsonEscape(const std::string& s);

// Streams a local video or large image file into a cross-origin Store/Community tab
// via page-level CDP Fetch.enable interception + same-origin fetch() -> Blob URL.
bool CdpStreamStoreMedia(uint16_t port,
                         const std::string& wsPath,
                         const std::wstring& fullPath,
                         const std::string& fileName,
                         uint64_t fileSize,
                         const std::string& mime,
                         bool isVideo,
                         const std::string& mediaKey,
                         const std::string& bgPosition);

struct CdpPreloadSession {
    HINTERNET hSession = nullptr;
    HINTERNET hConnect = nullptr;
    HINTERNET hWebSocket = nullptr;
    int nextId = 1;
    std::string scriptId;
    std::string rev;
    bool IsOpen() const { return hWebSocket != nullptr; }
};

// Registers or replaces a Page.addScriptToEvaluateOnNewDocument preload script
// on a persistent CDP WebSocket (without calling Page.enable so Chromium emits no event spam).
// Pass empty source to remove the registered preload script and close the session.
bool CdpPreloadSetScript(uint16_t port,
                         const std::string& wsPath,
                         CdpPreloadSession& sess,
                         const std::string& source);

void CdpPreloadClose(CdpPreloadSession& sess);

} // namespace steam_mh
