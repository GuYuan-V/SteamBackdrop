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

} // namespace steam_mh
