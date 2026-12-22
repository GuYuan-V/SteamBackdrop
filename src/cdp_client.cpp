#include "cdp_client.h"

#include <cstdio>
#include <cstring>

namespace steam_mh {

std::string JsonEscape(const std::string& s) {
    std::string out;
    out.reserve(s.size() + 32);
    for (unsigned char c : s) {
        switch (c) {
            case '"':  out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\b': out += "\\b"; break;
            case '\f': out += "\\f"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20) {
                    char buf[8];
                    snprintf(buf, sizeof(buf), "\\u%04x", c);
                    out += buf;
                } else {
                    out.push_back(static_cast<char>(c));
                }
                break;
        }
    }
    return out;
}

namespace {

bool HttpGetLocal(uint16_t port, const wchar_t* path, std::string& outBody) {
    outBody.clear();
    HINTERNET hSession = WinHttpOpen(
        L"SteamMH/1.0",
        WINHTTP_ACCESS_TYPE_NO_PROXY,
        WINHTTP_NO_PROXY_NAME,
        WINHTTP_NO_PROXY_BYPASS,
        0);
    if (!hSession) return false;

    WinHttpSetTimeouts(hSession, 1500, 1500, 2500, 2500);

    HINTERNET hConnect = WinHttpConnect(hSession, L"127.0.0.1", port, 0);
    if (!hConnect) {
        WinHttpCloseHandle(hSession);
        return false;
    }

    HINTERNET hRequest = WinHttpOpenRequest(
        hConnect, L"GET", path, nullptr,
        WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, 0);
    if (!hRequest) {
        WinHttpCloseHandle(hConnect);
        WinHttpCloseHandle(hSession);
        return false;
    }

    bool ok = false;
    if (WinHttpSendRequest(hRequest, WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                           WINHTTP_NO_REQUEST_DATA, 0, 0, 0) &&
        WinHttpReceiveResponse(hRequest, nullptr)) {
        DWORD statusCode = 0;
        DWORD statusSize = sizeof(statusCode);
        WinHttpQueryHeaders(
            hRequest,
            WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
            WINHTTP_HEADER_NAME_BY_INDEX,
            &statusCode, &statusSize, WINHTTP_NO_HEADER_INDEX);

        if (statusCode == 200) {
            DWORD avail = 0;
            while (WinHttpQueryDataAvailable(hRequest, &avail) && avail > 0) {
                size_t oldSize = outBody.size();
                outBody.resize(oldSize + avail);
                DWORD readBytes = 0;
                if (!WinHttpReadData(hRequest, &outBody[oldSize], avail, &readBytes)) {
                    outBody.resize(oldSize);
                    break;
                }
                outBody.resize(oldSize + readBytes);
            }
            ok = true;
        }
    }

    WinHttpCloseHandle(hRequest);
    WinHttpCloseHandle(hConnect);
    WinHttpCloseHandle(hSession);
    return ok;
}

// Minimal JSON string unescaper starting at the opening quote.
bool ParseJsonString(const std::string& src, size_t& pos, std::string& out) {
    if (pos >= src.size() || src[pos] != '"') return false;
    ++pos;
    out.clear();
    while (pos < src.size()) {
        char c = src[pos++];
        if (c == '"') return true;
        if (c == '\\' && pos < src.size()) {
            char e = src[pos++];
            switch (e) {
                case '"':  out.push_back('"'); break;
                case '\\': out.push_back('\\'); break;
                case '/':  out.push_back('/'); break;
                case 'b':  out.push_back('\b'); break;
                case 'f':  out.push_back('\f'); break;
                case 'n':  out.push_back('\n'); break;
                case 'r':  out.push_back('\r'); break;
                case 't':  out.push_back('\t'); break;
                case 'u': {
                    if (pos + 4 <= src.size()) {
                        unsigned int code = 0;
                        if (sscanf(src.c_str() + pos, "%4x", &code) == 1) {
                            pos += 4;
                            if (code < 0x80) {
                                out.push_back(static_cast<char>(code));
                            } else if (code < 0x800) {
                                out.push_back(static_cast<char>(0xC0 | (code >> 6)));
                                out.push_back(static_cast<char>(0x80 | (code & 0x3F)));
                            } else {
                                out.push_back(static_cast<char>(0xE0 | (code >> 12)));
                                out.push_back(static_cast<char>(0x80 | ((code >> 6) & 0x3F)));
                                out.push_back(static_cast<char>(0x80 | (code & 0x3F)));
                            }
                        }
                    }
                    break;
                }
                default:
                    out.push_back(e);
                    break;
            }
        } else {
            out.push_back(c);
        }
    }
    return false;
}

void SkipWs(const std::string& s, size_t& pos) {
    while (pos < s.size() && (s[pos] == ' ' || s[pos] == '\t' || s[pos] == '\r' || s[pos] == '\n')) {
        ++pos;
    }
}

void SkipJsonValue(const std::string& s, size_t& pos) {
    SkipWs(s, pos);
    if (pos >= s.size()) return;
    char c = s[pos];
    if (c == '"') {
        std::string dummy;
        ParseJsonString(s, pos, dummy);
    } else if (c == '{' || c == '[') {
        char open = c;
        char close = (c == '{') ? '}' : ']';
        int depth = 0;
        bool inStr = false;
        while (pos < s.size()) {
            char ch = s[pos++];
            if (inStr) {
                if (ch == '\\' && pos < s.size()) { ++pos; }
                else if (ch == '"') inStr = false;
            } else {
                if (ch == '"') inStr = true;
                else if (ch == open) ++depth;
                else if (ch == close) {
                    if (--depth == 0) break;
                }
            }
        }
    } else {
        while (pos < s.size() && s[pos] != ',' && s[pos] != '}' && s[pos] != ']') {
            ++pos;
        }
    }
}

std::string ExtractWsPath(const std::string& wsUrl) {
    // e.g. ws://127.0.0.1:19839/devtools/page/XXXX -> /devtools/page/XXXX
    size_t schemeEnd = wsUrl.find("://");
    if (schemeEnd == std::string::npos) return "";
    size_t slash = wsUrl.find('/', schemeEnd + 3);
    if (slash == std::string::npos) return "";
    return wsUrl.substr(slash);
}

bool HasExactJsonId(const std::string& json, int targetId) {
    size_t pos = 0;
    while ((pos = json.find("\"id\"", pos)) != std::string::npos) {
        size_t p = pos + 4;
        SkipWs(json, p);
        if (p < json.size() && json[p] == ':') {
            ++p;
            SkipWs(json, p);
            char* endPtr = nullptr;
            long val = strtol(json.c_str() + p, &endPtr, 10);
            if (endPtr != json.c_str() + p && val == targetId) {
                if (pos == 1 && json[0] == '{') return true;
                if (pos > 0 && (json[pos - 1] == '{' || json[pos - 1] == ',' || json[pos - 1] == ' ' || json[pos - 1] == '\t')) return true;
            }
        }
        pos += 4;
    }
    return false;
}

} // namespace

bool CdpListTargets(uint16_t port, std::vector<CdpTarget>& outTargets) {
    outTargets.clear();
    std::string body;
    if (!HttpGetLocal(port, L"/json/list", body)) {
        return false;
    }

    size_t pos = 0;
    SkipWs(body, pos);
    if (pos >= body.size() || body[pos] != '[') return false;
    ++pos;

    while (pos < body.size()) {
        SkipWs(body, pos);
        if (pos >= body.size() || body[pos] == ']') break;
        if (body[pos] == ',') { ++pos; continue; }
        if (body[pos] != '{') break;
        ++pos;

        CdpTarget target;
        while (pos < body.size()) {
            SkipWs(body, pos);
            if (pos >= body.size() || body[pos] == '}') { ++pos; break; }
            if (body[pos] == ',') { ++pos; continue; }

            std::string key;
            if (!ParseJsonString(body, pos, key)) break;
            SkipWs(body, pos);
            if (pos >= body.size() || body[pos] != ':') break;
            ++pos;
            SkipWs(body, pos);

            if (pos < body.size() && body[pos] == '"') {
                std::string val;
                if (ParseJsonString(body, pos, val)) {
                    if (key == "id") target.id = val;
                    else if (key == "type") target.type = val;
                    else if (key == "title") target.title = val;
                    else if (key == "url") target.url = val;
                    else if (key == "webSocketDebuggerUrl") target.wsPath = ExtractWsPath(val);
                }
            } else {
                SkipJsonValue(body, pos);
            }
        }

        if (!target.id.empty() && !target.wsPath.empty()) {
            outTargets.push_back(std::move(target));
        }
    }

    return true;
}

bool CdpEvaluateJs(uint16_t port, const std::string& wsPath, const std::string& jsExpression) {
    if (port == 0 || wsPath.empty()) return false;

    HINTERNET hSession = WinHttpOpen(
        L"SteamMH/1.0",
        WINHTTP_ACCESS_TYPE_NO_PROXY,
        WINHTTP_NO_PROXY_NAME,
        WINHTTP_NO_PROXY_BYPASS,
        0);
    if (!hSession) return false;

    WinHttpSetTimeouts(hSession, 1500, 3000, 8000, 8000);

    HINTERNET hConnect = WinHttpConnect(hSession, L"127.0.0.1", port, 0);
    if (!hConnect) {
        WinHttpCloseHandle(hSession);
        return false;
    }

    std::wstring wPath = Utf8ToWide(wsPath);
    HINTERNET hRequest = WinHttpOpenRequest(
        hConnect, L"GET", wPath.c_str(), nullptr,
        WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, 0);
    if (!hRequest) {
        WinHttpCloseHandle(hConnect);
        WinHttpCloseHandle(hSession);
        return false;
    }

    bool ok = false;
    if (WinHttpSetOption(hRequest, WINHTTP_OPTION_UPGRADE_TO_WEB_SOCKET, nullptr, 0) &&
        WinHttpSendRequest(hRequest, WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                           WINHTTP_NO_REQUEST_DATA, 0, 0, 0) &&
        WinHttpReceiveResponse(hRequest, nullptr)) {

        HINTERNET hWebSocket = WinHttpWebSocketCompleteUpgrade(hRequest, 0);
        WinHttpCloseHandle(hRequest);
        hRequest = nullptr;

        if (hWebSocket) {
            std::string payload =
                "{\"id\":1,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"" +
                JsonEscape(jsExpression) + "\",\"silent\":true}}";

            DWORD sendErr = WinHttpWebSocketSend(
                hWebSocket,
                WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE,
                const_cast<char*>(payload.data()),
                static_cast<DWORD>(payload.size()));

            if (sendErr == ERROR_SUCCESS) {
                // Read response frame(s) to confirm evaluation completed
                std::string resp;
                char buf[4096];
                for (int tries = 0; tries < 64; ++tries) {
                    DWORD bytesRead = 0;
                    WINHTTP_WEB_SOCKET_BUFFER_TYPE bufType = WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE;
                    DWORD recvErr = WinHttpWebSocketReceive(
                        hWebSocket, buf, sizeof(buf), &bytesRead, &bufType);
                    if (recvErr != ERROR_SUCCESS) break;
                    if (bufType == WINHTTP_WEB_SOCKET_CLOSE_BUFFER_TYPE) break;
                    resp.append(buf, bytesRead);
                    if (bufType == WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE) {
                        if (resp.find("\"method\":") == std::string::npos && HasExactJsonId(resp, 1)) {
                            ok = true;
                            break;
                        }
                        resp.clear();
                    }
                }
            }

            WinHttpWebSocketClose(hWebSocket, WINHTTP_WEB_SOCKET_SUCCESS_CLOSE_STATUS, nullptr, 0);
            WinHttpCloseHandle(hWebSocket);
        }
    }

    if (hRequest) WinHttpCloseHandle(hRequest);
    WinHttpCloseHandle(hConnect);
    WinHttpCloseHandle(hSession);
    return ok;
}

bool CdpEvaluateString(uint16_t port, const std::string& wsPath, const std::string& jsExpression, std::string& outValue) {
    outValue.clear();
    if (port == 0 || wsPath.empty()) return false;

    HINTERNET hSession = WinHttpOpen(
        L"SteamMH/1.0",
        WINHTTP_ACCESS_TYPE_NO_PROXY,
        WINHTTP_NO_PROXY_NAME,
        WINHTTP_NO_PROXY_BYPASS,
        0);
    if (!hSession) return false;

    WinHttpSetTimeouts(hSession, 1500, 3000, 8000, 8000);

    HINTERNET hConnect = WinHttpConnect(hSession, L"127.0.0.1", port, 0);
    if (!hConnect) {
        WinHttpCloseHandle(hSession);
        return false;
    }

    std::wstring wPath = Utf8ToWide(wsPath);
    HINTERNET hRequest = WinHttpOpenRequest(
        hConnect, L"GET", wPath.c_str(), nullptr,
        WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, 0);
    if (!hRequest) {
        WinHttpCloseHandle(hConnect);
        WinHttpCloseHandle(hSession);
        return false;
    }

    bool ok = false;
    if (WinHttpSetOption(hRequest, WINHTTP_OPTION_UPGRADE_TO_WEB_SOCKET, nullptr, 0) &&
        WinHttpSendRequest(hRequest, WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                           WINHTTP_NO_REQUEST_DATA, 0, 0, 0) &&
        WinHttpReceiveResponse(hRequest, nullptr)) {

        HINTERNET hWebSocket = WinHttpWebSocketCompleteUpgrade(hRequest, 0);
        WinHttpCloseHandle(hRequest);
        hRequest = nullptr;

        if (hWebSocket) {
            std::string payload =
                "{\"id\":1,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"" +
                JsonEscape(jsExpression) + "\",\"returnByValue\":true,\"silent\":true}}";

            DWORD sendErr = WinHttpWebSocketSend(
                hWebSocket,
                WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE,
                const_cast<char*>(payload.data()),
                static_cast<DWORD>(payload.size()));

            if (sendErr == ERROR_SUCCESS) {
                std::string resp;
                std::vector<char> buf(16384);
                constexpr size_t kMaxResponseBytes = 4 * 1024 * 1024;
                for (int tries = 0; tries < 256; ++tries) {
                    DWORD bytesRead = 0;
                    WINHTTP_WEB_SOCKET_BUFFER_TYPE bufType = WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE;
                    DWORD recvErr = WinHttpWebSocketReceive(
                        hWebSocket, buf.data(), static_cast<DWORD>(buf.size()), &bytesRead, &bufType);
                    if (recvErr != ERROR_SUCCESS) break;
                    if (bufType == WINHTTP_WEB_SOCKET_CLOSE_BUFFER_TYPE) break;
                    if (resp.size() + bytesRead > kMaxResponseBytes) break;
                    resp.append(buf.data(), bytesRead);
                    if (bufType == WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE) {
                        if (resp.find("\"method\":") == std::string::npos && HasExactJsonId(resp, 1)) {
                            size_t valKey = resp.find("\"value\"");
                            if (valKey != std::string::npos) {
                                size_t pos = resp.find(':', valKey + 7);
                                if (pos != std::string::npos) {
                                    ++pos;
                                    SkipWs(resp, pos);
                                    if (pos < resp.size() && resp[pos] == '"') {
                                        ok = ParseJsonString(resp, pos, outValue);
                                    }
                                }
                            }
                            break;
                        }
                        resp.clear();
                    }
                }
            }

            WinHttpWebSocketClose(hWebSocket, WINHTTP_WEB_SOCKET_SUCCESS_CLOSE_STATUS, nullptr, 0);
            WinHttpCloseHandle(hWebSocket);
        }
    }

    if (hRequest) WinHttpCloseHandle(hRequest);
    WinHttpCloseHandle(hConnect);
    WinHttpCloseHandle(hSession);
    return ok;
}

namespace {

std::string Base64EncodeBytes(const unsigned char* data, size_t len) {
    static constexpr char kTable[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    std::string out;
    out.reserve(((len + 2) / 3) * 4);
    size_t i = 0;
    while (i + 2 < len) {
        uint32_t v = (static_cast<uint32_t>(data[i]) << 16) |
                     (static_cast<uint32_t>(data[i + 1]) << 8) |
                     static_cast<uint32_t>(data[i + 2]);
        out.push_back(kTable[(v >> 18) & 0x3F]);
        out.push_back(kTable[(v >> 12) & 0x3F]);
        out.push_back(kTable[(v >> 6) & 0x3F]);
        out.push_back(kTable[v & 0x3F]);
        i += 3;
    }
    if (i < len) {
        uint32_t v = static_cast<uint32_t>(data[i]) << 16;
        if (i + 1 < len) v |= static_cast<uint32_t>(data[i + 1]) << 8;
        out.push_back(kTable[(v >> 18) & 0x3F]);
        out.push_back(kTable[(v >> 12) & 0x3F]);
        out.push_back((i + 1 < len) ? kTable[(v >> 6) & 0x3F] : '=');
        out.push_back('=');
    }
    return out;
}

bool ExtractStringAfterKey(const std::string& json, const char* key, std::string& out) {
    std::string pat = std::string("\"") + key + "\"";
    size_t pos = json.find(pat);
    if (pos == std::string::npos) return false;
    pos = json.find(':', pos + pat.size());
    if (pos == std::string::npos) return false;
    ++pos;
    SkipWs(json, pos);
    return ParseJsonString(json, pos, out);
}

uint64_t ExtractQueryUint64(const std::string& url, const char* name, uint64_t fallback) {
    std::string pat = std::string(name) + "=";
    size_t pos = url.find('?');
    while (pos != std::string::npos) {
        pos = url.find(pat, pos + 1);
        if (pos == std::string::npos) break;
        char prev = url[pos - 1];
        if (prev == '?' || prev == '&') {
            size_t start = pos + pat.size();
            char* endPtr = nullptr;
            unsigned long long v = strtoull(url.c_str() + start, &endPtr, 10);
            if (endPtr != url.c_str() + start) return static_cast<uint64_t>(v);
        }
    }
    return fallback;
}

bool WsSendText(HINTERNET hWebSocket, const std::string& payload) {
    return WinHttpWebSocketSend(
        hWebSocket,
        WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE,
        const_cast<char*>(payload.data()),
        static_cast<DWORD>(payload.size())) == ERROR_SUCCESS;
}

bool WsRecvFullMessage(HINTERNET hWebSocket, std::vector<char>& scratch, std::string& outMsg, size_t maxBytes) {
    outMsg.clear();
    for (int frag = 0; frag < 4096; ++frag) {
        DWORD bytesRead = 0;
        WINHTTP_WEB_SOCKET_BUFFER_TYPE bufType = WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE;
        DWORD recvErr = WinHttpWebSocketReceive(
            hWebSocket, scratch.data(), static_cast<DWORD>(scratch.size()), &bytesRead, &bufType);
        if (recvErr != ERROR_SUCCESS) return false;
        if (bufType == WINHTTP_WEB_SOCKET_CLOSE_BUFFER_TYPE) return false;
        if (outMsg.size() + bytesRead > maxBytes) return false;
        outMsg.append(scratch.data(), bytesRead);
        if (bufType == WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE) return true;
        if (bufType != WINHTTP_WEB_SOCKET_UTF8_FRAGMENT_BUFFER_TYPE) return false;
    }
    return false;
}

} // namespace

bool CdpStreamStoreMedia(uint16_t port,
                         const std::string& wsPath,
                         const std::wstring& fullPath,
                         const std::string& fileName,
                         uint64_t fileSize,
                         const std::string& mime,
                         bool isVideo,
                         const std::string& mediaKey,
                         const std::string& bgPosition) {
    if (port == 0 || wsPath.empty() || fullPath.empty() || fileSize == 0 || mime.empty()) return false;

    HANDLE hFile = CreateFileW(
        fullPath.c_str(), GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hFile == INVALID_HANDLE_VALUE) return false;

    LARGE_INTEGER actualSize{};
    if (!GetFileSizeEx(hFile, &actualSize) || actualSize.QuadPart <= 0) {
        CloseHandle(hFile);
        return false;
    }
    fileSize = static_cast<uint64_t>(actualSize.QuadPart);

    HINTERNET hSession = WinHttpOpen(
        L"SteamMH/1.0",
        WINHTTP_ACCESS_TYPE_NO_PROXY,
        WINHTTP_NO_PROXY_NAME,
        WINHTTP_NO_PROXY_BYPASS,
        0);
    if (!hSession) {
        CloseHandle(hFile);
        return false;
    }
    WinHttpSetTimeouts(hSession, 2000, 3000, 15000, 15000);

    HINTERNET hConnect = WinHttpConnect(hSession, L"127.0.0.1", port, 0);
    if (!hConnect) {
        WinHttpCloseHandle(hSession);
        CloseHandle(hFile);
        return false;
    }

    std::wstring wPath = Utf8ToWide(wsPath);
    HINTERNET hRequest = WinHttpOpenRequest(
        hConnect, L"GET", wPath.c_str(), nullptr,
        WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, 0);
    if (!hRequest) {
        WinHttpCloseHandle(hConnect);
        WinHttpCloseHandle(hSession);
        CloseHandle(hFile);
        return false;
    }

    constexpr uint64_t kChunkSize = 4ULL * 1024ULL * 1024ULL;
    bool ok = false;
    if (WinHttpSetOption(hRequest, WINHTTP_OPTION_UPGRADE_TO_WEB_SOCKET, nullptr, 0) &&
        WinHttpSendRequest(hRequest, WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                           WINHTTP_NO_REQUEST_DATA, 0, 0, 0) &&
        WinHttpReceiveResponse(hRequest, nullptr)) {

        HINTERNET hWebSocket = WinHttpWebSocketCompleteUpgrade(hRequest, 0);
        WinHttpCloseHandle(hRequest);
        hRequest = nullptr;

        if (hWebSocket) {
            std::vector<char> scratch(32768);
            std::string msg;
            std::vector<unsigned char> chunkBuf;

            // Enable page-level Fetch interception scoped exclusively to our synthetic path.
            const std::string enableCmd =
                "{\"id\":1,\"method\":\"Fetch.enable\",\"params\":{\"patterns\":[{\"urlPattern\":\"*__smh_media*\"}]}}";
            bool fetchEnabled = false;
            if (WsSendText(hWebSocket, enableCmd)) {
                for (int i = 0; i < 64 && !g_state.stopRequested.load(); ++i) {
                    if (!WsRecvFullMessage(hWebSocket, scratch, msg, 4 * 1024 * 1024)) {
                        LogInfo("[Media] Fetch.enable recv failed for '%s'", fileName.c_str());
                        break;
                    }
                    if (msg.find("\"method\":") == std::string::npos && HasExactJsonId(msg, 1)) {
                        fetchEnabled = (msg.find("\"error\"") == std::string::npos);
                        if (!fetchEnabled) {
                            LogInfo("[Media] Fetch.enable error for '%s': %s", fileName.c_str(), msg.substr(0, 200).c_str());
                        }
                        break;
                    }
                }
            } else {
                LogInfo("[Media] Fetch.enable send failed for '%s'", fileName.c_str());
            }

            if (fetchEnabled && !g_state.stopRequested.load()) {
                std::string safePos = bgPosition.empty() ? "center center" : bgPosition;
                std::string evalJs =
                    "(async () => {\n"
                    "  const key = \"" + JsonEscape(mediaKey) + "\";\n"
                    "  const isVideo = " + std::string(isVideo ? "true" : "false") + ";\n"
                    "  const fileName = \"" + JsonEscape(fileName) + "\";\n"
                    "  const total = " + std::to_string(fileSize) + ";\n"
                    "  const chunkSize = " + std::to_string(kChunkSize) + ";\n"
                    "  const mime = \"" + JsonEscape(mime) + "\";\n"
                    "  const bgPos = \"" + JsonEscape(safePos) + "\";\n"
                    "  if (window.__smhStoreMediaLoadedKey === key && (isVideo ? !!document.getElementById('smh-bg-video') : true)) return 'cached';\n"
                    "  const curLock = window.__smhStoreMediaLoading;\n"
                    "  if (curLock && curLock.key === key && (Date.now() - (curLock.ts || 0)) < 20000) return 'busy';\n"
                    "  window.__smhStoreMediaLoading = { key, ts: Date.now() };\n"
                    "  const idbOpen = () => new Promise((resolve) => {\n"
                    "    let done = false;\n"
                    "    const finish = (v) => { if (!done) { done = true; resolve(v); } };\n"
                    "    const tm = setTimeout(() => finish(null), 1500);\n"
                    "    try {\n"
                    "      if (!window.indexedDB) { clearTimeout(tm); return finish(null); }\n"
                    "      const req = indexedDB.open('smh_media_cache_v1', 1);\n"
                    "      req.onupgradeneeded = () => {\n"
                    "        const db = req.result;\n"
                    "        if (!db.objectStoreNames.contains('media')) db.createObjectStore('media', { keyPath: 'key' });\n"
                    "      };\n"
                    "      req.onsuccess = () => { clearTimeout(tm); finish(req.result); };\n"
                    "      req.onerror = () => { clearTimeout(tm); finish(null); };\n"
                    "      req.onblocked = () => { clearTimeout(tm); finish(null); };\n"
                    "    } catch (_) { clearTimeout(tm); finish(null); }\n"
                    "  });\n"
                    "  const idbGet = async (k) => {\n"
                    "    const db = await idbOpen();\n"
                    "    if (!db) return null;\n"
                    "    return new Promise((resolve) => {\n"
                    "      let done = false;\n"
                    "      const finish = (v) => { if (!done) { done = true; try { db.close(); } catch (_) {} resolve(v); } };\n"
                    "      const tm = setTimeout(() => finish(null), 1500);\n"
                    "      try {\n"
                    "        const tx = db.transaction('media', 'readonly');\n"
                    "        const r = tx.objectStore('media').get(k);\n"
                    "        r.onsuccess = () => { clearTimeout(tm); finish(r.result && r.result.blob ? r.result.blob : null); };\n"
                    "        r.onerror = () => { clearTimeout(tm); finish(null); };\n"
                    "      } catch (_) { clearTimeout(tm); finish(null); }\n"
                    "    });\n"
                    "  };\n"
                    "  const idbPut = async (k, blob) => {\n"
                    "    const db = await idbOpen();\n"
                    "    if (!db) return;\n"
                    "    try {\n"
                    "      const tx = db.transaction('media', 'readwrite');\n"
                    "      const st = tx.objectStore('media');\n"
                    "      st.clear();\n"
                    "      st.put({ key: k, blob, mime, isVideo, ts: Date.now() });\n"
                    "      tx.oncomplete = () => { try { db.close(); } catch (_) {} };\n"
                    "      tx.onerror = () => { try { db.close(); } catch (_) {} };\n"
                    "      tx.onabort = () => { try { db.close(); } catch (_) {} };\n"
                    "    } catch (_) { try { db.close(); } catch (_) {} }\n"
                    "  };\n"
                    "  const savePosterFromEl = (el, w, h) => {\n"
                    "    try {\n"
                    "      if (!w || !h) return;\n"
                    "      const raw = localStorage.getItem('smh_store_poster_v1');\n"
                    "      if (raw) { try { const p = JSON.parse(raw); if (p && p.key === key && p.url) return; } catch (_) {} }\n"
                    "      const scale = Math.min(1, 640 / Math.max(w, h));\n"
                    "      const cw = Math.max(1, Math.round(w * scale));\n"
                    "      const ch = Math.max(1, Math.round(h * scale));\n"
                    "      const c = document.createElement('canvas');\n"
                    "      c.width = cw; c.height = ch;\n"
                    "      const ctx = c.getContext('2d');\n"
                    "      if (!ctx) return;\n"
                    "      ctx.drawImage(el, 0, 0, cw, ch);\n"
                    "      const durl = c.toDataURL('image/jpeg', 0.72);\n"
                    "      if (durl && durl.length <= 140000) {\n"
                    "        localStorage.setItem('smh_store_poster_v1', JSON.stringify({ key, url: durl }));\n"
                    "      }\n"
                    "    } catch (_) {}\n"
                    "  };\n"
                    "  const mountBlob = (blob) => {\n"
                    "    const url = URL.createObjectURL(blob);\n"
                    "    if (window.__smhStoreBlobUrl) { try { URL.revokeObjectURL(window.__smhStoreBlobUrl); } catch (_) {} }\n"
                    "    window.__smhStoreBlobUrl = url;\n"
                    "    window.__smhStoreMediaLoadedKey = key;\n"
                    "    window.__smhStoreMediaCacheState = 'hit';\n"
                    "    if (!window.__smhStorePagehideBound) {\n"
                    "      window.__smhStorePagehideBound = true;\n"
                    "      window.addEventListener('pagehide', () => {\n"
                    "        if (window.__smhStoreVideoWatchdog) { clearInterval(window.__smhStoreVideoWatchdog); window.__smhStoreVideoWatchdog = 0; }\n"
                    "        if (window.__smhStoreBlobUrl) { try { URL.revokeObjectURL(window.__smhStoreBlobUrl); } catch (_) {} window.__smhStoreBlobUrl = ''; }\n"
                    "        delete window.__smhStoreMediaLoadedKey;\n"
                    "        delete window.__smhStoreMediaCacheState;\n"
                    "      });\n"
                    "    }\n"
                    "    let bg = document.getElementById('smh-bg-layer');\n"
                    "    if (!bg) {\n"
                    "      bg = document.createElement('div');\n"
                    "      bg.id = 'smh-bg-layer';\n"
                    "      bg.setAttribute('aria-hidden', 'true');\n"
                    "      document.body.insertBefore(bg, document.body.firstChild);\n"
                    "    }\n"
                    "    if (isVideo) {\n"
                    "      let v = document.getElementById('smh-bg-video');\n"
                    "      if (!v) {\n"
                    "        v = document.createElement('video');\n"
                    "        v.id = 'smh-bg-video';\n"
                    "        v.setAttribute('aria-hidden', 'true');\n"
                    "        v.defaultMuted = true; v.muted = true; v.autoplay = true; v.loop = true; v.playsInline = true; v.preload = 'auto';\n"
                    "        v.setAttribute('muted', ''); v.setAttribute('autoplay', ''); v.setAttribute('loop', ''); v.setAttribute('playsinline', '');\n"
                    "        bg.appendChild(v);\n"
                    "      } else {\n"
                    "        v.defaultMuted = true; v.muted = true; v.autoplay = true; v.loop = true; v.playsInline = true; v.preload = 'auto';\n"
                    "        v.setAttribute('muted', ''); v.setAttribute('autoplay', ''); v.setAttribute('loop', ''); v.setAttribute('playsinline', '');\n"
                    "      }\n"
                    "      v.style.objectPosition = bgPos;\n"
                    "      const reveal = () => {\n"
                    "        const ev = document.getElementById('smh-bg-video');\n"
                    "        if (!ev) return;\n"
                    "        ev.style.opacity = '1';\n"
                    "        if (document.documentElement) document.documentElement.classList.add('smh-store-bg');\n"
                    "        savePosterFromEl(ev, ev.videoWidth, ev.videoHeight);\n"
                    "      };\n"
                    "      const tryPlay = () => {\n"
                    "        const ev = document.getElementById('smh-bg-video');\n"
                    "        if (!document.hidden && ev && ev.paused) { try { const p = ev.play(); if (p && p.catch) p.catch(() => {}); } catch (_) {} }\n"
                    "      };\n"
                    "      if (v.src !== url) {\n"
                    "        v.style.opacity = '0';\n"
                    "        v.style.transition = 'opacity 0.16s ease';\n"
                    "      }\n"
                    "      v.onloadedmetadata = tryPlay;\n"
                    "      v.onloadeddata = () => { tryPlay(); reveal(); };\n"
                    "      v.oncanplay = () => { tryPlay(); reveal(); };\n"
                    "      v.onplaying = reveal;\n"
                    "      if (v.src !== url) v.src = url;\n"
                    "      if (v.readyState >= 2) reveal();\n"
                    "      if (!window.__smhStoreVisBound) {\n"
                    "        window.__smhStoreVisBound = true;\n"
                    "        document.addEventListener('visibilitychange', () => {\n"
                    "          const ev = document.getElementById('smh-bg-video');\n"
                    "          if (!ev) return;\n"
                    "          if (document.hidden) { try { ev.pause(); } catch (_) {} }\n"
                    "          else { tryPlay(); }\n"
                    "        });\n"
                    "        window.addEventListener('focus', tryPlay);\n"
                    "      }\n"
                    "      if (window.__smhStoreVideoWatchdog) clearInterval(window.__smhStoreVideoWatchdog);\n"
                    "      window.__smhStoreVideoWatchdog = setInterval(tryPlay, 2500);\n"
                    "      tryPlay();\n"
                    "    } else {\n"
                    "      const oldV = document.getElementById('smh-bg-video');\n"
                    "      if (oldV) { try { oldV.pause(); oldV.removeAttribute('src'); oldV.load(); } catch (_) {} oldV.remove(); }\n"
                    "      const im = new Image();\n"
                    "      im.onload = () => {\n"
                    "        bg.style.setProperty('background-image', 'url(\"' + url + '\")', 'important');\n"
                    "        if (document.documentElement) document.documentElement.classList.add('smh-store-bg');\n"
                    "        savePosterFromEl(im, im.naturalWidth, im.naturalHeight);\n"
                    "      };\n"
                    "      im.onerror = () => {\n"
                    "        bg.style.setProperty('background-image', 'url(\"' + url + '\")', 'important');\n"
                    "        if (document.documentElement) document.documentElement.classList.add('smh-store-bg');\n"
                    "      };\n"
                    "      im.src = url;\n"
                    "    }\n"
                    "  };\n"
                    "  try {\n"
                    "    const cachedBlob = await idbGet(key);\n"
                    "    if (cachedBlob) {\n"
                    "      if (!document.body || !document.documentElement.classList.contains('smh-store')) return 'aborted';\n"
                    "      mountBlob(cachedBlob);\n"
                    "      return 'idb-cached';\n"
                    "    }\n"
                    "    const parts = [];\n"
                    "    for (let off = 0; off < total; off += chunkSize) {\n"
                    "      const len = Math.min(chunkSize, total - off);\n"
                    "      const ac = new AbortController();\n"
                    "      const tm = setTimeout(() => ac.abort(), 8000);\n"
                    "      try {\n"
                    "        const r = await fetch(location.origin + '/__smh_media/' + encodeURIComponent(fileName) + '?off=' + off + '&len=' + len, { cache: 'no-store', signal: ac.signal });\n"
                    "        if (!r.ok) return 'http-' + r.status;\n"
                    "        parts.push(await r.arrayBuffer());\n"
                    "      } finally {\n"
                    "        clearTimeout(tm);\n"
                    "      }\n"
                    "    }\n"
                    "    if (!document.body || !document.documentElement.classList.contains('smh-store')) return 'aborted';\n"
                    "    const blob = new Blob(parts, { type: mime });\n"
                    "    idbPut(key, blob);\n"
                    "    mountBlob(blob);\n"
                    "    return 'ok';\n"
                    "  } catch (e) {\n"
                    "    return 'err:' + (e && e.message ? e.message : String(e));\n"
                    "  } finally {\n"
                    "    if (window.__smhStoreMediaLoading && window.__smhStoreMediaLoading.key === key) delete window.__smhStoreMediaLoading;\n"
                    "  }\n"
                    "})()";

                std::string evalCmd =
                    "{\"id\":2,\"method\":\"Runtime.evaluate\",\"params\":{\"expression\":\"" +
                    JsonEscape(evalJs) + "\",\"awaitPromise\":true,\"returnByValue\":true,\"silent\":true}}";

                if (WsSendText(hWebSocket, evalCmd)) {
                    int nextId = 100;
                    int chunksServed = 0;
                    uint64_t deadline = GetTickCount64() + 45000;
                    bool gotEvalResponse = false;
                    while (!g_state.stopRequested.load() && GetTickCount64() < deadline) {
                        if (!WsRecvFullMessage(hWebSocket, scratch, msg, 4 * 1024 * 1024)) {
                            LogInfo("[Media] WsRecvFullMessage failed for '%s' after %d chunks", fileName.c_str(), chunksServed);
                            break;
                        }
                        if (msg.find("\"method\":") == std::string::npos && HasExactJsonId(msg, 2)) {
                            gotEvalResponse = true;
                            std::string val;
                            if (ExtractStringAfterKey(msg, "value", val)) {
                                ok = (val == "ok" || val == "cached" || val == "idb-cached");
                                if (!ok) {
                                    LogInfo("[Media] Store stream result='%s' file='%s' chunks=%d", val.c_str(), fileName.c_str(), chunksServed);
                                } else {
                                    LogInfo("[Media] Store stream result='%s' file='%s' chunks=%d", val.c_str(), fileName.c_str(), chunksServed);
                                }
                            } else {
                                LogInfo("[Media] Store stream unexpected id=2 resp for '%s': %s", fileName.c_str(), msg.substr(0, 240).c_str());
                            }
                            break;
                        }
                        if (msg.find("\"method\":\"Fetch.requestPaused\"") != std::string::npos) {
                            std::string reqId, reqUrl;
                            if (!ExtractStringAfterKey(msg, "requestId", reqId)) continue;
                            ExtractStringAfterKey(msg, "url", reqUrl);
                            uint64_t off = ExtractQueryUint64(reqUrl, "off", 0);
                            uint64_t reqLen = ExtractQueryUint64(reqUrl, "len", kChunkSize);
                            if (reqLen == 0 || reqLen > kChunkSize) reqLen = kChunkSize;
                            if (off >= fileSize) {
                                std::string failCmd =
                                    "{\"id\":" + std::to_string(nextId++) +
                                    ",\"method\":\"Fetch.fulfillRequest\",\"params\":{\"requestId\":\"" +
                                    JsonEscape(reqId) + "\",\"responseCode\":416,\"responseHeaders\":[]}}";
                                WsSendText(hWebSocket, failCmd);
                                continue;
                            }
                            uint64_t toRead = std::min(reqLen, fileSize - off);
                            chunkBuf.resize(static_cast<size_t>(toRead));
                            LARGE_INTEGER li{};
                            li.QuadPart = static_cast<LONGLONG>(off);
                            DWORD bytesRead = 0;
                            bool readOk = SetFilePointerEx(hFile, li, nullptr, FILE_BEGIN) &&
                                          ReadFile(hFile, chunkBuf.data(), static_cast<DWORD>(toRead), &bytesRead, nullptr);
                            if (!readOk || bytesRead == 0) {
                                std::string failCmd =
                                    "{\"id\":" + std::to_string(nextId++) +
                                    ",\"method\":\"Fetch.fulfillRequest\",\"params\":{\"requestId\":\"" +
                                    JsonEscape(reqId) + "\",\"responseCode\":500,\"responseHeaders\":[]}}";
                                WsSendText(hWebSocket, failCmd);
                                continue;
                            }
                            std::string b64 = Base64EncodeBytes(chunkBuf.data(), bytesRead);
                            std::string fulfillCmd =
                                "{\"id\":" + std::to_string(nextId++) +
                                ",\"method\":\"Fetch.fulfillRequest\",\"params\":{\"requestId\":\"" +
                                JsonEscape(reqId) +
                                "\",\"responseCode\":200,\"responseHeaders\":["
                                "{\"name\":\"Content-Type\",\"value\":\"application/octet-stream\"},"
                                "{\"name\":\"Cache-Control\",\"value\":\"no-store\"}"
                                "],\"body\":\"" + b64 + "\"}}";
                            if (!WsSendText(hWebSocket, fulfillCmd)) {
                                LogInfo("[Media] WsSendText fulfill failed for '%s' chunk=%d", fileName.c_str(), chunksServed);
                                break;
                            }
                            ++chunksServed;
                        }
                    }
                    if (!gotEvalResponse && !g_state.stopRequested.load()) {
                        LogInfo("[Media] Store stream ended without eval response for '%s' (chunksServed=%d)", fileName.c_str(), chunksServed);
                    }
                } else {
                    LogInfo("[Media] Eval send failed for '%s'", fileName.c_str());
                }
            }

            if (fetchEnabled) {
                WsSendText(hWebSocket, "{\"id\":999999,\"method\":\"Fetch.disable\",\"params\":{}}");
            }
            WinHttpWebSocketClose(hWebSocket, WINHTTP_WEB_SOCKET_SUCCESS_CLOSE_STATUS, nullptr, 0);
            WinHttpCloseHandle(hWebSocket);
        }
    }

    if (hRequest) WinHttpCloseHandle(hRequest);
    WinHttpCloseHandle(hConnect);
    WinHttpCloseHandle(hSession);
    CloseHandle(hFile);
    return ok;
}

void CdpPreloadClose(CdpPreloadSession& sess) {
    if (sess.hWebSocket) {
        WinHttpWebSocketClose(sess.hWebSocket, WINHTTP_WEB_SOCKET_SUCCESS_CLOSE_STATUS, nullptr, 0);
        WinHttpCloseHandle(sess.hWebSocket);
        sess.hWebSocket = nullptr;
    }
    if (sess.hConnect) {
        WinHttpCloseHandle(sess.hConnect);
        sess.hConnect = nullptr;
    }
    if (sess.hSession) {
        WinHttpCloseHandle(sess.hSession);
        sess.hSession = nullptr;
    }
    sess.scriptId.clear();
    sess.rev.clear();
    sess.nextId = 1;
}

namespace {

bool PreloadOpenWs(uint16_t port, const std::string& wsPath, CdpPreloadSession& sess) {
    if (sess.IsOpen()) return true;
    if (port == 0 || wsPath.empty()) return false;

    HINTERNET hSession = WinHttpOpen(
        L"SteamMH/1.0",
        WINHTTP_ACCESS_TYPE_NO_PROXY,
        WINHTTP_NO_PROXY_NAME,
        WINHTTP_NO_PROXY_BYPASS,
        0);
    if (!hSession) return false;
    WinHttpSetTimeouts(hSession, 2000, 3000, 10000, 10000);

    HINTERNET hConnect = WinHttpConnect(hSession, L"127.0.0.1", port, 0);
    if (!hConnect) {
        WinHttpCloseHandle(hSession);
        return false;
    }

    std::wstring wPath = Utf8ToWide(wsPath);
    HINTERNET hRequest = WinHttpOpenRequest(
        hConnect, L"GET", wPath.c_str(), nullptr,
        WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, 0);
    if (!hRequest) {
        WinHttpCloseHandle(hConnect);
        WinHttpCloseHandle(hSession);
        return false;
    }

    HINTERNET hWebSocket = nullptr;
    if (WinHttpSetOption(hRequest, WINHTTP_OPTION_UPGRADE_TO_WEB_SOCKET, nullptr, 0) &&
        WinHttpSendRequest(hRequest, WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                           WINHTTP_NO_REQUEST_DATA, 0, 0, 0) &&
        WinHttpReceiveResponse(hRequest, nullptr)) {
        hWebSocket = WinHttpWebSocketCompleteUpgrade(hRequest, 0);
    }
    WinHttpCloseHandle(hRequest);

    if (!hWebSocket) {
        WinHttpCloseHandle(hConnect);
        WinHttpCloseHandle(hSession);
        return false;
    }

    sess.hSession = hSession;
    sess.hConnect = hConnect;
    sess.hWebSocket = hWebSocket;
    sess.nextId = 1;
    sess.scriptId.clear();
    return true;
}

bool PreloadRecvById(HINTERNET hWebSocket, int cmdId, std::string& outMsg) {
    std::vector<char> scratch(16384);
    for (int i = 0; i < 64; ++i) {
        if (!WsRecvFullMessage(hWebSocket, scratch, outMsg, 4 * 1024 * 1024)) {
            return false;
        }
        if (outMsg.find("\"method\":") == std::string::npos && HasExactJsonId(outMsg, cmdId)) {
            return true;
        }
    }
    return false;
}

} // namespace

bool CdpPreloadSetScript(uint16_t port,
                         const std::string& wsPath,
                         CdpPreloadSession& sess,
                         const std::string& source) {
    if (source.empty()) {
        if (sess.IsOpen() && !sess.scriptId.empty()) {
            int rmId = sess.nextId++;
            std::string rmCmd =
                "{\"id\":" + std::to_string(rmId) +
                ",\"method\":\"Page.removeScriptToEvaluateOnNewDocument\",\"params\":{\"identifier\":\"" +
                JsonEscape(sess.scriptId) + "\"}}";
            std::string resp;
            if (WsSendText(sess.hWebSocket, rmCmd)) {
                PreloadRecvById(sess.hWebSocket, rmId, resp);
            }
        }
        CdpPreloadClose(sess);
        return true;
    }

    auto tryApply = [&]() -> bool {
        if (!PreloadOpenWs(port, wsPath, sess)) return false;

        // Do NOT call Page.enable so Chromium emits no event spam on this persistent socket.
        std::string resp;
        if (!sess.scriptId.empty()) {
            int rmId = sess.nextId++;
            std::string rmCmd =
                "{\"id\":" + std::to_string(rmId) +
                ",\"method\":\"Page.removeScriptToEvaluateOnNewDocument\",\"params\":{\"identifier\":\"" +
                JsonEscape(sess.scriptId) + "\"}}";
            if (!WsSendText(sess.hWebSocket, rmCmd) || !PreloadRecvById(sess.hWebSocket, rmId, resp)) {
                return false;
            }
            sess.scriptId.clear();
        }

        int addId = sess.nextId++;
        std::string addCmd =
            "{\"id\":" + std::to_string(addId) +
            ",\"method\":\"Page.addScriptToEvaluateOnNewDocument\",\"params\":{\"source\":\"" +
            JsonEscape(source) + "\"}}";
        if (!WsSendText(sess.hWebSocket, addCmd) || !PreloadRecvById(sess.hWebSocket, addId, resp)) {
            return false;
        }
        if (resp.find("\"error\"") != std::string::npos) {
            return false;
        }
        std::string newId;
        if (!ExtractStringAfterKey(resp, "identifier", newId) || newId.empty()) {
            return false;
        }
        sess.scriptId = std::move(newId);
        return true;
    };

    bool wasOpen = sess.IsOpen();
    if (tryApply()) return true;
    CdpPreloadClose(sess);
    if (wasOpen && tryApply()) return true;
    CdpPreloadClose(sess);
    return false;
}

} // namespace steam_mh
