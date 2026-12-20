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

    WinHttpSetTimeouts(hSession, 1500, 1500, 3000, 3000);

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
                for (int tries = 0; tries < 8; ++tries) {
                    DWORD bytesRead = 0;
                    WINHTTP_WEB_SOCKET_BUFFER_TYPE bufType = WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE;
                    DWORD recvErr = WinHttpWebSocketReceive(
                        hWebSocket, buf, sizeof(buf), &bytesRead, &bufType);
                    if (recvErr != ERROR_SUCCESS) break;
                    if (bufType == WINHTTP_WEB_SOCKET_CLOSE_BUFFER_TYPE) break;
                    resp.append(buf, bytesRead);
                    if (bufType == WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE) {
                        if (resp.find("\"id\":1") != std::string::npos) {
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

    WinHttpSetTimeouts(hSession, 1500, 1500, 3000, 3000);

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
                        if (resp.find("\"id\":1") != std::string::npos) {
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

} // namespace steam_mh
