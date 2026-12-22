#include "theme_engine.h"
#include "cdp_client.h"
#include "iat_hook.h"

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <mutex>
#include <thread>
#include <unordered_map>
#include <unordered_set>

namespace steam_mh {

namespace {

bool ExtractJsonStringVal(const std::string& json, const std::string& key, std::string& out) {
    std::string pat = "\"" + key + "\"";
    size_t pos = json.find(pat);
    if (pos == std::string::npos) return false;
    pos = json.find(':', pos + pat.size());
    if (pos == std::string::npos) return false;
    ++pos;
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) ++pos;
    if (pos >= json.size() || json[pos] != '"') return false;
    ++pos;
    out.clear();
    while (pos < json.size()) {
        char c = json[pos++];
        if (c == '"') return true;
        if (c == '\\' && pos < json.size()) {
            char e = json[pos++];
            switch (e) {
                case '"': out.push_back('"'); break;
                case '\\': out.push_back('\\'); break;
                case '/': out.push_back('/'); break;
                case 'n': out.push_back('\n'); break;
                case 'r': out.push_back('\r'); break;
                case 't': out.push_back('\t'); break;
                case 'u': {
                    if (pos + 4 <= json.size()) {
                        unsigned int code = 0;
                        if (sscanf(json.c_str() + pos, "%4x", &code) == 1) {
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
                default: out.push_back(e); break;
            }
        } else {
            out.push_back(c);
        }
    }
    return false;
}

bool ExtractJsonBoolVal(const std::string& json, const std::string& key, bool& out) {
    std::string pat = "\"" + key + "\"";
    size_t pos = json.find(pat);
    if (pos == std::string::npos) return false;
    pos = json.find(':', pos + pat.size());
    if (pos == std::string::npos) return false;
    ++pos;
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) ++pos;
    if (json.compare(pos, 4, "true") == 0) { out = true; return true; }
    if (json.compare(pos, 5, "false") == 0) { out = false; return true; }
    return false;
}

bool ExtractJsonIntVal(const std::string& json, const std::string& key, int& out) {
    std::string pat = "\"" + key + "\"";
    size_t pos = json.find(pat);
    if (pos == std::string::npos) return false;
    pos = json.find(':', pos + pat.size());
    if (pos == std::string::npos) return false;
    ++pos;
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) ++pos;
    if (pos >= json.size()) return false;
    char* endPtr = nullptr;
    long v = strtol(json.c_str() + pos, &endPtr, 10);
    if (endPtr == json.c_str() + pos) return false;
    out = static_cast<int>(v);
    return true;
}

bool DirExistsW(const std::wstring& path) {
    DWORD attr = GetFileAttributesW(path.c_str());
    return (attr != INVALID_FILE_ATTRIBUTES) && ((attr & FILE_ATTRIBUTE_DIRECTORY) != 0);
}

struct ActivePackInfo {
    std::string packName;
    std::wstring packDir;
    bool globalEnabled = true;
};

ActivePackInfo ResolveActivePack() {
    ActivePackInfo info;
    info.packDir = g_state.themeDir;

    std::string activeJson;
    if (ReadFileUtf8(g_state.themeDir + L"\\active.json", activeJson)) {
        ExtractJsonBoolVal(activeJson, "enabled", info.globalEnabled);
        std::string name;
        if (ExtractJsonStringVal(activeJson, "activePack", name) && !name.empty()) {
            std::wstring candidate = g_state.themeDir + L"\\packs\\" + Utf8ToWide(name);
            if (DirExistsW(candidate)) {
                info.packName = name;
                info.packDir = candidate;
            }
        }
    }
    return info;
}

ThemeConfig LoadThemeConfig(const ActivePackInfo& pack) {
    ThemeConfig cfg;
    std::wstring cfgPath = pack.packDir + L"\\config.json";
    if (!FileExistsW(cfgPath)) {
        cfgPath = g_state.themeDir + L"\\config.json";
    }

    std::string json;
    if (!ReadFileUtf8(cfgPath, json)) {
        cfg.enabled = pack.globalEnabled;
        return cfg;
    }

    ExtractJsonBoolVal(json, "enabled", cfg.enabled);
    if (!pack.globalEnabled) cfg.enabled = false;

    ExtractJsonStringVal(json, "preset", cfg.preset);
    ExtractJsonStringVal(json, "mainBackground", cfg.mainBackground);
    ExtractJsonStringVal(json, "friendsBackground", cfg.friendsBackground);
    ExtractJsonStringVal(json, "chatBackground", cfg.chatBackground);
    ExtractJsonStringVal(json, "loginBackground", cfg.loginBackground);
    ExtractJsonStringVal(json, "settingsBackground", cfg.settingsBackground);
    ExtractJsonStringVal(json, "overlayBackground", cfg.overlayBackground);
    ExtractJsonStringVal(json, "bgPosition", cfg.bgPosition);
    ExtractJsonStringVal(json, "accentColor", cfg.accentColor);
    ExtractJsonStringVal(json, "accentHover", cfg.accentHover);

    int legacyOverlay = -1, legacyPanel = -1, legacyBlur = -1;
    if (ExtractJsonIntVal(json, "overlayOpacity", legacyOverlay)) {
        cfg.globalDarkness = std::clamp(legacyOverlay / 2, 0, 85);
        cfg.mainContentDarkness = std::clamp(legacyOverlay, 0, 90);
    }
    if (ExtractJsonIntVal(json, "panelOpacity", legacyPanel)) {
        cfg.sidebarOpacity = std::clamp(legacyPanel, 0, 90);
    }
    if (ExtractJsonIntVal(json, "blurPx", legacyBlur)) {
        cfg.mainContentBlurPx = std::clamp(legacyBlur, 0, 30);
    }

    ExtractJsonIntVal(json, "globalDarkness", cfg.globalDarkness);
    ExtractJsonIntVal(json, "gameListBlurPx", cfg.gameListBlurPx);
    ExtractJsonIntVal(json, "sidebarOpacity", cfg.sidebarOpacity);
    ExtractJsonIntVal(json, "mainContentBlurPx", cfg.mainContentBlurPx);
    ExtractJsonIntVal(json, "mainContentDarkness", cfg.mainContentDarkness);

    ExtractJsonStringVal(json, "fontFamily", cfg.fontFamily);
    ExtractJsonIntVal(json, "fontSize", cfg.fontSize);
    ExtractJsonBoolVal(json, "themeFriends", cfg.themeFriends);
    ExtractJsonBoolVal(json, "themeStore", cfg.themeStore);
    ExtractJsonBoolVal(json, "hideWhatsNew", cfg.hideWhatsNew);
    ExtractJsonBoolVal(json, "transparentSidebar", cfg.transparentSidebar);

    cfg.globalDarkness = std::clamp(cfg.globalDarkness, 0, 85);
    cfg.gameListBlurPx = std::clamp(cfg.gameListBlurPx, 0, 30);
    cfg.sidebarOpacity = std::clamp(cfg.sidebarOpacity, 0, 90);
    cfg.mainContentBlurPx = std::clamp(cfg.mainContentBlurPx, 0, 30);
    cfg.mainContentDarkness = std::clamp(cfg.mainContentDarkness, 0, 90);
    cfg.fontSize = std::clamp(cfg.fontSize, 11, 20);
    if (cfg.bgPosition.empty()) cfg.bgPosition = "center center";
    return cfg;
}

std::string HexToRgbTuple(const std::string& hex) {
    std::string h = hex;
    if (!h.empty() && h[0] == '#') h.erase(0, 1);
    if (h.size() == 3) {
        h = {h[0], h[0], h[1], h[1], h[2], h[2]};
    }
    if (h.size() != 6) return "57, 197, 187";
    unsigned int r = 57, g = 197, b = 187;
    if (sscanf(h.c_str(), "%2x%2x%2x", &r, &g, &b) != 3) {
        return "57, 197, 187";
    }
    char buf[32];
    snprintf(buf, sizeof(buf), "%u, %u, %u", r, g, b);
    return buf;
}

std::wstring ResolveBgPath(const ActivePackInfo& pack, const std::string& bgSetting) {
    if (bgSetting.empty()) return L"";
    std::wstring w = Utf8ToWide(bgSetting);
    if (w.size() >= 2 && (w[1] == L':' || (w[0] == L'\\' && w[1] == L'\\'))) {
        return FileExistsW(w) ? w : L"";
    }
    std::wstring candidates[] = {
        pack.packDir + L"\\backgrounds\\" + w,
        pack.packDir + L"\\" + w,
        g_state.themeDir + L"\\backgrounds\\" + w,
        g_state.themeDir + L"\\" + w
    };
    for (const auto& c : candidates) {
        if (FileExistsW(c)) return c;
    }
    return L"";
}

std::wstring GetExtensionLower(const std::wstring& path) {
    size_t dot = path.find_last_of(L'.');
    if (dot == std::wstring::npos) return L".png";
    return ToLowerW(path.substr(dot));
}

bool IsVideoExt(const std::wstring& ext) {
    return ext == L".mp4" || ext == L".webm" || ext == L".mov" || ext == L".m4v" || ext == L".ogv";
}

struct SyncedSlot {
    std::string cssUrl = "none";
    std::string videoUrl;
};

bool FilesIdenticalMeta(const std::wstring& a, const std::wstring& b) {
    WIN32_FILE_ATTRIBUTE_DATA fa{}, fb{};
    if (!GetFileAttributesExW(a.c_str(), GetFileExInfoStandard, &fa)) return false;
    if (!GetFileAttributesExW(b.c_str(), GetFileExInfoStandard, &fb)) return false;
    return fa.nFileSizeHigh == fb.nFileSizeHigh &&
           fa.nFileSizeLow == fb.nFileSizeLow &&
           fa.ftLastWriteTime.dwHighDateTime == fb.ftLastWriteTime.dwHighDateTime &&
           fa.ftLastWriteTime.dwLowDateTime == fb.ftLastWriteTime.dwLowDateTime;
}

SyncedSlot SyncWallpaperToSteamUi(const std::wstring& srcPath, const wchar_t* slotName, uint32_t rev) {
    SyncedSlot slot;
    if (srcPath.empty() || !FileExistsW(srcPath)) return slot;

    std::wstring ext = GetExtensionLower(srcPath);
    std::wstring dir = g_state.steamDir + L"\\steamui\\steam_mh_bg";
    CreateDirectoryW(dir.c_str(), nullptr);

    std::wstring dstFile = std::wstring(slotName) + ext;
    std::wstring dstPath = dir + L"\\" + dstFile;

    // Skip copying large unchanged video/image files on slider-only hot reloads
    if (!FilesIdenticalMeta(srcPath, dstPath)) {
        if (!CopyFileW(srcPath.c_str(), dstPath.c_str(), FALSE)) {
            LogInfo("[Theme] Failed to mirror wallpaper %s -> %s (err=%lu)",
                    WideToUtf8(srcPath).c_str(), WideToUtf8(dstPath).c_str(), GetLastError());
            return slot;
        }
    }

    uint64_t stamp = GetFileModTime64(dstPath);
    std::string rawUrl = "https://steamloopback.host/steam_mh_bg/" +
                         WideToUtf8(dstFile) + "?t=" + std::to_string(stamp ? stamp : rev);
    if (IsVideoExt(ext)) {
        slot.videoUrl = rawUrl;
        slot.cssUrl = "none";
    } else {
        slot.cssUrl = "url(\"" + rawUrl + "\")";
    }
    return slot;
}

struct SyncedWallpapers {
    SyncedSlot mainSlot;
    SyncedSlot friendsSlot;
    SyncedSlot chatSlot;
    SyncedSlot loginSlot;
    SyncedSlot settingsSlot;
    SyncedSlot overlaySlot;
};

const SyncedSlot& PickSlotOrFallback(const SyncedSlot& primary, const SyncedSlot& fallback) {
    return (!primary.videoUrl.empty() || primary.cssUrl != "none") ? primary : fallback;
}

std::string BuildVariablesCss(const ThemeConfig& cfg, const SyncedWallpapers& wp) {
    char globalAlpha[16], sidebarAlpha[16], mainAlpha[16], headerAlpha[16];
    snprintf(globalAlpha, sizeof(globalAlpha), "%.2f", cfg.globalDarkness / 100.0);
    snprintf(sidebarAlpha, sizeof(sidebarAlpha), "%.2f", cfg.sidebarOpacity / 100.0);
    snprintf(mainAlpha, sizeof(mainAlpha), "%.2f", cfg.mainContentDarkness / 100.0);
    snprintf(headerAlpha, sizeof(headerAlpha), "%.2f", std::min(0.88, (cfg.sidebarOpacity + 16) / 100.0));

    std::string accentRgb = HexToRgbTuple(cfg.accentColor);
    const auto& frSlot = PickSlotOrFallback(wp.friendsSlot, wp.mainSlot);
    const auto& chSlot = PickSlotOrFallback(wp.chatSlot, frSlot);
    const auto& lgSlot = PickSlotOrFallback(wp.loginSlot, wp.mainSlot);
    const auto& stSlot = PickSlotOrFallback(wp.settingsSlot, wp.mainSlot);
    const auto& ovSlot = PickSlotOrFallback(wp.overlaySlot, wp.mainSlot);

    std::string css;
    css.reserve(1600);
    css += ":root {\n";
    css += "  --smh-bg-main: " + wp.mainSlot.cssUrl + ";\n";
    css += "  --smh-bg-friends: " + frSlot.cssUrl + ";\n";
    css += "  --smh-bg-chat: " + chSlot.cssUrl + ";\n";
    css += "  --smh-bg-login: " + lgSlot.cssUrl + ";\n";
    css += "  --smh-bg-settings: " + stSlot.cssUrl + ";\n";
    css += "  --smh-bg-overlay: " + ovSlot.cssUrl + ";\n";
    css += "  --smh-bg-position: " + cfg.bgPosition + ";\n";
    css += "  --smh-accent: " + cfg.accentColor + ";\n";
    css += "  --smh-accent-hover: " + cfg.accentHover + ";\n";
    css += "  --smh-accent-rgb: " + accentRgb + ";\n";
    css += "  --smh-global-alpha: " + std::string(globalAlpha) + ";\n";
    css += "  --smh-sidebar-alpha: " + std::string(sidebarAlpha) + ";\n";
    css += "  --smh-maincontent-alpha: " + std::string(mainAlpha) + ";\n";
    css += "  --smh-store-alpha: " + std::string(mainAlpha) + ";\n";
    css += "  --smh-header-alpha: " + std::string(headerAlpha) + ";\n";
    css += "  --smh-gamelist-blur: " + std::to_string(cfg.gameListBlurPx) + "px;\n";
    css += "  --smh-maincontent-blur: " + std::to_string(cfg.mainContentBlurPx) + "px;\n";
    css += "  --smh-font-family: " + cfg.fontFamily + ";\n";
    css += "  --smh-font-size: " + std::to_string(cfg.fontSize) + "px;\n";
    css += "}\n";
    return css;
}

enum class TargetKind {
    Ignore,
    MainOrUi,
    Friends,
    Chat,
    Login,
    Settings,
    Overlay,
    StoreOrCommunity
};

TargetKind ClassifyTarget(const CdpTarget& t, const ThemeConfig& cfg) {
    if (t.type != "page") return TargetKind::Ignore;

    std::string urlLow = ToLowerA(t.url);
    std::string titleLow = ToLowerA(t.title);

    if (titleLow == "sharedjscontext") return TargetKind::Ignore;
    if (urlLow.find("devtools://") == 0 || urlLow.find("chrome-extension://") == 0) {
        return TargetKind::Ignore;
    }

    if (urlLow.find("https://store.steampowered.com") == 0 ||
        urlLow.find("https://steamcommunity.com") == 0) {
        return cfg.themeStore ? TargetKind::StoreOrCommunity : TargetKind::Ignore;
    }

    bool isInternal = (urlLow.find("https://steamloopback.host") == 0) ||
                      (urlLow.find("about:blank") == 0);
    if (!isInternal) return TargetKind::Ignore;

    if (titleLow.find("sp overlay") != std::string::npos ||
        titleLow.find("overlay") != std::string::npos) {
        return TargetKind::Overlay;
    }

    if (titleLow.find("sign in") != std::string::npos ||
        titleLow.find("login") != std::string::npos ||
        t.title.find("\xE7\x99\xBB\xE5\xBD\x95") != std::string::npos) {
        return TargetKind::Login;
    }

    if (titleLow.find("settings") != std::string::npos ||
        titleLow.find("properties") != std::string::npos ||
        t.title.find("\xE8\xAE\xBE\xE7\xBD\xAE") != std::string::npos ||
        t.title.find("\xE5\xB1\x9E\xE6\x80\xA7") != std::string::npos) {
        return TargetKind::Settings;
    }

    bool isFriendsTitle = (titleLow.find("friends list") != std::string::npos) ||
                          (t.title.find("\xE5\xA5\xBD\xE5\x8F\x8B\xE5\x88\x97\xE8\xA1\xA8") != std::string::npos);
    if (isFriendsTitle) {
        return cfg.themeFriends ? TargetKind::Friends : TargetKind::Ignore;
    }

    bool isChatTitle = (titleLow.find("chat") != std::string::npos) ||
                       (titleLow.find("friends") != std::string::npos) ||
                       (t.title.find("\xE8\x81\x8A\xE5\xA4\xA9") != std::string::npos) ||
                       (t.title.find("\xE5\xA5\xBD\xE5\x8F\x8B") != std::string::npos);
    if (isChatTitle && titleLow.find("root menu") == std::string::npos) {
        return cfg.themeFriends ? TargetKind::Chat : TargetKind::Ignore;
    }

    return TargetKind::MainOrUi;
}

const char* KindToCssClass(TargetKind kind) {
    switch (kind) {
        case TargetKind::Friends:          return "smh-friends";
        case TargetKind::Chat:             return "smh-chat";
        case TargetKind::Login:            return "smh-login";
        case TargetKind::Settings:         return "smh-settings";
        case TargetKind::Overlay:          return "smh-overlay";
        case TargetKind::StoreOrCommunity: return "smh-store";
        default:                           return "smh-main";
    }
}

std::string ResolveVideoUrlForKind(TargetKind kind, const SyncedWallpapers& wp) {
    const auto& frSlot = PickSlotOrFallback(wp.friendsSlot, wp.mainSlot);
    switch (kind) {
        case TargetKind::Friends:  return frSlot.videoUrl;
        case TargetKind::Chat:     return PickSlotOrFallback(wp.chatSlot, frSlot).videoUrl;
        case TargetKind::Login:    return PickSlotOrFallback(wp.loginSlot, wp.mainSlot).videoUrl;
        case TargetKind::Settings: return PickSlotOrFallback(wp.settingsSlot, wp.mainSlot).videoUrl;
        case TargetKind::Overlay:  return PickSlotOrFallback(wp.overlaySlot, wp.mainSlot).videoUrl;
        case TargetKind::MainOrUi: return wp.mainSlot.videoUrl;
        default:                   return "";
    }
}

std::string BuildInjectionScript(const ThemeConfig& cfg,
                                 TargetKind kind,
                                 const SyncedWallpapers& wp,
                                 const std::string& varsCss,
                                 const std::string& themeCss,
                                 const std::string& customCss,
                                 const std::string& runtimeJs,
                                 uint32_t rev) {
    if (!cfg.enabled) {
        return
            "(function(){"
            "['steam-mh-vars','steam-mh-theme','steam-mh-custom'].forEach(function(id){"
            "  var el=document.getElementById(id); if(el) el.remove();"
            "});"
            "if(document.documentElement){"
            "  document.documentElement.classList.remove('smh-enabled','smh-main','smh-friends','smh-chat','smh-login','smh-settings','smh-overlay','smh-store','smh-hide-whatsnew','smh-transparent-sidebar');"
            "}"
            "if(window.__steamMhCleanup){try{window.__steamMhCleanup();}catch(e){}}"
            "})();";
    }

    std::string kindClass = KindToCssClass(kind);
    std::string videoUrl = ResolveVideoUrlForKind(kind, wp);

    std::string js;
    js.reserve(varsCss.size() + themeCss.size() + customCss.size() + runtimeJs.size() + 1200);
    js += "(function(){\n";
    js += "try {\n";
    js += "  var root = document.documentElement;\n";
    js += "  if (!root || !document.head) return;\n";
    js += "  root.classList.remove('smh-main','smh-friends','smh-chat','smh-login','smh-settings','smh-overlay','smh-store');\n";
    js += "  root.classList.add('smh-enabled', '" + kindClass + "');\n";
    js += "  root.classList.toggle('smh-hide-whatsnew', " + std::string(cfg.hideWhatsNew ? "true" : "false") + ");\n";
    js += "  root.classList.toggle('smh-transparent-sidebar', " + std::string(cfg.transparentSidebar ? "true" : "false") + ");\n";
    js += "  root.setAttribute('data-smh-rev', '" + std::to_string(rev) + "');\n";
    js += "  function upsertStyle(id, css) {\n";
    js += "    var el = document.getElementById(id);\n";
    js += "    if (!el) {\n";
    js += "      el = document.createElement('style');\n";
    js += "      el.id = id;\n";
    js += "      el.type = 'text/css';\n";
    js += "      document.head.appendChild(el);\n";
    js += "    }\n";
    js += "    if (el.textContent !== css) el.textContent = css;\n";
    js += "  }\n";
    js += "  upsertStyle('steam-mh-vars', \"" + JsonEscape(varsCss) + "\");\n";
    js += "  upsertStyle('steam-mh-theme', \"" + JsonEscape(themeCss) + "\");\n";
    js += "  upsertStyle('steam-mh-custom', \"" + JsonEscape(customCss) + "\");\n";
    if (!runtimeJs.empty() && kind != TargetKind::StoreOrCommunity) {
        js += "  window.__steamMhConfig = { rev: " + std::to_string(rev) +
              ", kind: '" + kindClass + "'" +
              ", videoUrl: \"" + JsonEscape(videoUrl) + "\"" +
              ", bgPosition: \"" + JsonEscape(cfg.bgPosition) + "\"" +
              ", hideWhatsNew: " + std::string(cfg.hideWhatsNew ? "true" : "false") +
              ", transparentSidebar: " + std::string(cfg.transparentSidebar ? "true" : "false") +
              " };\n";
        js += runtimeJs + "\n";
    }
    js += "} catch(e) {}\n";
    js += "})();";
    return js;
}

uint64_t HashString64(const std::string& s) {
    uint64_t h = 1469598103934665603ULL;
    for (unsigned char c : s) {
        h ^= c;
        h *= 1099511628211ULL;
    }
    return h;
}

uint64_t ComputeThemeFingerprint(const ActivePackInfo& pack, const ThemeConfig& cfg) {
    uint64_t fp = HashString64(pack.packName) ^ (pack.globalEnabled ? 0xA5A5A5A5ULL : 0ULL);
    fp ^= GetFileModTime64(g_state.themeDir + L"\\active.json") * 911382323ULL;
    fp ^= GetFileModTime64(pack.packDir + L"\\config.json") * 1315423911ULL;
    fp ^= GetFileModTime64(pack.packDir + L"\\theme.css") * 2654435761ULL;
    fp ^= GetFileModTime64(pack.packDir + L"\\custom.css") * 2246822519ULL;
    fp ^= GetFileModTime64(g_state.themeDir + L"\\theme.css") * 19349663ULL;
    fp ^= GetFileModTime64(g_state.themeDir + L"\\theme_runtime.js") * 3266489917ULL;
    const std::string* bgs[] = {
        &cfg.mainBackground, &cfg.friendsBackground, &cfg.chatBackground,
        &cfg.loginBackground, &cfg.settingsBackground, &cfg.overlayBackground
    };
    uint64_t salt = 668265263ULL;
    for (const auto* b : bgs) {
        std::wstring p = ResolveBgPath(pack, *b);
        if (!p.empty()) fp ^= GetFileModTime64(p) * salt;
        fp ^= HashString64(*b) * (salt + 7);
        salt += 2654435761ULL;
    }
    return fp;
}

void ReadFirstExisting(const std::wstring& p1, const std::wstring& p2, std::string& out) {
    if (FileExistsW(p1) && ReadFileUtf8(p1, out)) return;
    if (FileExistsW(p2) && ReadFileUtf8(p2, out)) return;
    out.clear();
}

bool IsStoreOrCommunityUrl(const std::string& url) {
    std::string urlLow = ToLowerA(url);
    return urlLow.find("https://store.steampowered.com") == 0 ||
           urlLow.find("https://steamcommunity.com") == 0;
}

// Reads a top-level string/bool property from a flat JSON object string without
// letting matching substrings inside CSS values collide with key names.
bool ReadFlatJsonField(const std::string& json, const std::string& targetKey, std::string& outStr, bool& outBool, bool expectBool) {
    size_t pos = 0;
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) ++pos;
    if (pos >= json.size() || json[pos] != '{') return false;
    ++pos;

    auto readStr = [&](std::string& dst) -> bool {
        if (pos >= json.size() || json[pos] != '"') return false;
        ++pos;
        dst.clear();
        while (pos < json.size()) {
            char c = json[pos++];
            if (c == '"') return true;
            if (c == '\\' && pos < json.size()) {
                char e = json[pos++];
                switch (e) {
                    case '"': dst.push_back('"'); break;
                    case '\\': dst.push_back('\\'); break;
                    case '/': dst.push_back('/'); break;
                    case 'b': dst.push_back('\b'); break;
                    case 'f': dst.push_back('\f'); break;
                    case 'n': dst.push_back('\n'); break;
                    case 'r': dst.push_back('\r'); break;
                    case 't': dst.push_back('\t'); break;
                    case 'u': {
                        if (pos + 4 <= json.size()) {
                            unsigned int code = 0;
                            if (sscanf(json.c_str() + pos, "%4x", &code) == 1) {
                                pos += 4;
                                if (code < 0x80) dst.push_back(static_cast<char>(code));
                                else if (code < 0x800) {
                                    dst.push_back(static_cast<char>(0xC0 | (code >> 6)));
                                    dst.push_back(static_cast<char>(0x80 | (code & 0x3F)));
                                } else {
                                    dst.push_back(static_cast<char>(0xE0 | (code >> 12)));
                                    dst.push_back(static_cast<char>(0x80 | ((code >> 6) & 0x3F)));
                                    dst.push_back(static_cast<char>(0x80 | (code & 0x3F)));
                                }
                            }
                        }
                        break;
                    }
                    default: dst.push_back(e); break;
                }
            } else {
                dst.push_back(c);
            }
        }
        return false;
    };

    auto skipVal = [&]() {
        while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) ++pos;
        if (pos >= json.size()) return;
        if (json[pos] == '"') {
            std::string dummy;
            readStr(dummy);
        } else if (json[pos] == '{' || json[pos] == '[') {
            char open = json[pos], close = (open == '{') ? '}' : ']';
            int depth = 0;
            bool inStr = false;
            while (pos < json.size()) {
                char ch = json[pos++];
                if (inStr) {
                    if (ch == '\\' && pos < json.size()) ++pos;
                    else if (ch == '"') inStr = false;
                } else {
                    if (ch == '"') inStr = true;
                    else if (ch == open) ++depth;
                    else if (ch == close && --depth == 0) break;
                }
            }
        } else {
            while (pos < json.size() && json[pos] != ',' && json[pos] != '}') ++pos;
        }
    };

    while (pos < json.size()) {
        while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n' || json[pos] == ',')) ++pos;
        if (pos >= json.size() || json[pos] == '}') break;
        std::string key;
        if (!readStr(key)) break;
        while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) ++pos;
        if (pos >= json.size() || json[pos] != ':') break;
        ++pos;
        while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t' || json[pos] == '\r' || json[pos] == '\n')) ++pos;
        if (key == targetKey) {
            if (expectBool) {
                if (json.compare(pos, 4, "true") == 0) { outBool = true; return true; }
                if (json.compare(pos, 5, "false") == 0) { outBool = false; return true; }
                return false;
            }
            return readStr(outStr);
        }
        skipVal();
    }
    return false;
}

std::string Base64Encode(const std::string& bytes) {
    static constexpr char kTable[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    std::string out;
    out.reserve(((bytes.size() + 2) / 3) * 4);
    size_t i = 0;
    while (i + 2 < bytes.size()) {
        uint32_t v = (static_cast<uint32_t>(static_cast<unsigned char>(bytes[i])) << 16) |
                     (static_cast<uint32_t>(static_cast<unsigned char>(bytes[i + 1])) << 8) |
                     static_cast<uint32_t>(static_cast<unsigned char>(bytes[i + 2]));
        out.push_back(kTable[(v >> 18) & 0x3F]);
        out.push_back(kTable[(v >> 12) & 0x3F]);
        out.push_back(kTable[(v >> 6) & 0x3F]);
        out.push_back(kTable[v & 0x3F]);
        i += 3;
    }
    if (i < bytes.size()) {
        uint32_t v = static_cast<uint32_t>(static_cast<unsigned char>(bytes[i])) << 16;
        if (i + 1 < bytes.size()) {
            v |= static_cast<uint32_t>(static_cast<unsigned char>(bytes[i + 1])) << 8;
        }
        out.push_back(kTable[(v >> 18) & 0x3F]);
        out.push_back(kTable[(v >> 12) & 0x3F]);
        out.push_back((i + 1 < bytes.size()) ? kTable[(v >> 6) & 0x3F] : '=');
        out.push_back('=');
    }
    return out;
}

bool ReadFileBinaryLimited(const std::wstring& path, size_t maxBytes, std::string& out) {
    out.clear();
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER size{};
    if (!GetFileSizeEx(h, &size) || size.QuadPart <= 0 || static_cast<uint64_t>(size.QuadPart) > maxBytes) {
        CloseHandle(h);
        return false;
    }
    out.resize(static_cast<size_t>(size.QuadPart));
    DWORD read = 0;
    bool ok = ReadFile(h, out.data(), static_cast<DWORD>(out.size()), &read, nullptr) != FALSE;
    CloseHandle(h);
    if (!ok) { out.clear(); return false; }
    out.resize(read);
    return true;
}

std::string ImageMimeForExt(const std::string& extLow) {
    if (extLow == ".jpg" || extLow == ".jpeg") return "image/jpeg";
    if (extLow == ".png") return "image/png";
    if (extLow == ".webp") return "image/webp";
    if (extLow == ".gif") return "image/gif";
    if (extLow == ".svg") return "image/svg+xml";
    if (extLow == ".bmp") return "image/bmp";
    return "";
}

std::string VideoMimeForExt(const std::string& extLow) {
    if (extLow == ".mp4" || extLow == ".m4v") return "video/mp4";
    if (extLow == ".webm") return "video/webm";
    if (extLow == ".mov") return "video/quicktime";
    if (extLow == ".ogv") return "video/ogg";
    return "";
}

struct StoreMediaSpec {
    std::string fileName;
    std::string mime;
    std::string bgPosition = "center center";
    std::string key;
    std::wstring fullPath;
    uint64_t fileSize = 0;
    bool isVideo = false;
};

bool IsSafeMediaFileName(const std::string& fileName) {
    return !fileName.empty() &&
           fileName.find('/') == std::string::npos &&
           fileName.find('\\') == std::string::npos &&
           fileName.find("..") == std::string::npos;
}

std::string ExtractStaticMediaFileName(const std::string& url) {
    static const std::string kPrefix = "https://steamloopback.host/steam_mh_static/media/";
    if (url.compare(0, kPrefix.size(), kPrefix) != 0) return "";
    size_t start = kPrefix.size();
    size_t end = url.find('?', start);
    if (end == std::string::npos) end = url.size();
    std::string name = url.substr(start, end - start);
    return IsSafeMediaFileName(name) ? name : "";
}

uint64_t GetFileSize64(const std::wstring& path) {
    WIN32_FILE_ATTRIBUTE_DATA fa{};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &fa)) return 0;
    if ((fa.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) return 0;
    return (static_cast<uint64_t>(fa.nFileSizeHigh) << 32) | fa.nFileSizeLow;
}

std::string FilterStoreVarsCss(const std::string& varsCss) {
    // Store/Community pages only use --smh-bg-store / --smh-bg-main.
    // Remove ONLY the other 5 --smh-bg-* declarations so scoped html.smh-store { ... } blocks stay intact.
    std::string out = varsCss;
    static const char* kDropKeys[] = {
        "--smh-bg-friends:",
        "--smh-bg-chat:",
        "--smh-bg-login:",
        "--smh-bg-loading:",
        "--smh-bg-settings:",
        "--smh-bg-overlay:"
    };
    for (const char* key : kDropKeys) {
        size_t pos = 0;
        while ((pos = out.find(key, pos)) != std::string::npos) {
            size_t semi = out.find(';', pos);
            if (semi == std::string::npos) break;
            size_t eraseStart = pos;
            while (eraseStart > 0 && (out[eraseStart - 1] == ' ' || out[eraseStart - 1] == '\t')) --eraseStart;
            size_t eraseEnd = semi + 1;
            if (eraseEnd < out.size() && out[eraseEnd] == '\r') ++eraseEnd;
            if (eraseEnd < out.size() && out[eraseEnd] == '\n') ++eraseEnd;
            out.erase(eraseStart, eraseEnd - eraseStart);
            pos = eraseStart;
        }
    }
    return out;
}

bool HasResolvedStoreDataBg(const std::string& varsCss) {
    if (varsCss.find("--smh-bg-store:") != std::string::npos) {
        return varsCss.find("--smh-bg-store: url(\"data:image/") != std::string::npos;
    }
    return varsCss.find("--smh-bg-main: url(\"data:image/") != std::string::npos;
}

std::string ResolveStoreVarsDataUri(const std::wstring& steamDir,
                                    const std::string& rawVarsCss,
                                    StoreMediaSpec* outOverflowImage = nullptr) {
    static const std::string kPrefix = "https://steamloopback.host/steam_mh_static/media/";
    constexpr uint64_t kInlineMaxBytes = 8ULL * 1024ULL * 1024ULL;
    constexpr uint64_t kStreamImgMaxBytes = 128ULL * 1024ULL * 1024ULL;
    std::string varsCss = FilterStoreVarsCss(rawVarsCss);
    if (varsCss.find(kPrefix) == std::string::npos) return varsCss;

    std::unordered_map<std::string, std::string> cache;
    std::string result;
    result.reserve(varsCss.size());
    size_t cursor = 0;
    while (cursor < varsCss.size()) {
        size_t pos = varsCss.find(kPrefix, cursor);
        if (pos == std::string::npos) {
            result.append(varsCss, cursor, varsCss.size() - cursor);
            break;
        }
        result.append(varsCss, cursor, pos - cursor);

        size_t urlEnd = pos + kPrefix.size();
        while (urlEnd < varsCss.size()) {
            char c = varsCss[urlEnd];
            if (c == '"' || c == '\'' || c == ')' || c == ' ' || c == '\t' || c == '\r' || c == '\n') break;
            ++urlEnd;
        }
        std::string fullUrl = varsCss.substr(pos, urlEnd - pos);
        size_t fileStart = pos + kPrefix.size();
        size_t fileEnd = varsCss.find('?', fileStart);
        if (fileEnd == std::string::npos || fileEnd > urlEnd) fileEnd = urlEnd;
        std::string fileName = varsCss.substr(fileStart, fileEnd - fileStart);

        if (!IsSafeMediaFileName(fileName)) {
            result.append(fullUrl);
            cursor = urlEnd;
            continue;
        }

        auto it = cache.find(fileName);
        if (it != cache.end()) {
            result.append(it->second.empty() ? fullUrl : it->second);
            cursor = urlEnd;
            continue;
        }

        size_t dot = fileName.find_last_of('.');
        std::string extLow = dot == std::string::npos ? "" : ToLowerA(fileName.substr(dot));
        std::string mime = ImageMimeForExt(extLow);
        std::string dataUri;
        if (!mime.empty()) {
            std::wstring fullPath = steamDir + L"\\steamui\\steam_mh_static\\media\\" + Utf8ToWide(fileName);
            uint64_t fsize = GetFileSize64(fullPath);
            if (fsize > 0 && fsize <= kInlineMaxBytes) {
                std::string raw;
                if (ReadFileBinaryLimited(fullPath, static_cast<size_t>(kInlineMaxBytes), raw)) {
                    dataUri = "data:" + mime + ";base64," + Base64Encode(raw);
                    LogInfo("[Media] Resolved %s -> dataUri (rawBytes=%zu, uriLen=%zu)",
                            fileName.c_str(), raw.size(), dataUri.size());
                } else {
                    LogInfo("[Media] Skipped %s (unreadable)", fileName.c_str());
                }
            } else if (outOverflowImage && outOverflowImage->fileName.empty() && fsize > kInlineMaxBytes && fsize <= kStreamImgMaxBytes) {
                outOverflowImage->fileName = fileName;
                outOverflowImage->mime = mime;
                outOverflowImage->fullPath = fullPath;
                outOverflowImage->fileSize = fsize;
                outOverflowImage->isVideo = false;
                outOverflowImage->key = "i:" + fileName + ":" + std::to_string(fsize) + ":" + std::to_string(GetFileModTime64(fullPath));
                LogInfo("[Media] Queued large image %s for CDP Blob stream (bytes=%llu)", fileName.c_str(), static_cast<unsigned long long>(fsize));
            } else {
                LogInfo("[Media] Skipped %s (missing, empty, or >128MB)", fileName.c_str());
            }
        } else {
            LogInfo("[Media] Skipped %s (unsupported ext='%s')", fileName.c_str(), extLow.c_str());
        }
        cache[fileName] = dataUri;
        result.append(dataUri.empty() ? fullUrl : dataUri);
        cursor = urlEnd;
    }

    // If --smh-bg-store resolved to a data URI, strip --smh-bg-main so we never transmit the Base64 image twice.
    if (result.find("--smh-bg-store: url(\"data:image/") != std::string::npos) {
        size_t mainPos = result.find("--smh-bg-main:");
        if (mainPos != std::string::npos) {
            size_t mainSemi = result.find(';', mainPos);
            if (mainSemi != std::string::npos) {
                result.erase(mainPos, mainSemi - mainPos + 1);
            }
        }
    }
    return result;
}

std::string BuildStoreInjectionScript(bool enabled,
                                      const std::string& rev,
                                      const std::string& varsCss,
                                      const std::string& themeCss,
                                      const std::string& customCss,
                                      bool hasStoreVisualBg,
                                      bool hasBlobMedia,
                                      bool isVideoMedia,
                                      const std::string& bgPosition,
                                      const std::string& storeScrimsJson,
                                      const std::string& mediaKey) {
    if (!enabled) {
        return
            "(function(){"
            "var _h=(location&&location.hostname||'').toLowerCase();"
            "if(_h!=='store.steampowered.com'&&_h!=='steamcommunity.com')return;"
            "if(window.__smhStoreBootObs){try{window.__smhStoreBootObs.disconnect();}catch(e){}window.__smhStoreBootObs=null;}"
            "['steam-mh-vars','steam-mh-theme','steam-mh-custom'].forEach(function(id){"
            "  var el=document.getElementById(id); if(el) el.remove();"
            "});"
            "if(window.__smhStoreVideoWatchdog){clearInterval(window.__smhStoreVideoWatchdog);window.__smhStoreVideoWatchdog=0;}"
            "var sc=document.getElementById('smh-scrim-layer'); if(sc) sc.remove();"
            "var v=document.getElementById('smh-bg-video'); if(v){try{v.pause();v.removeAttribute('src');v.load();}catch(e){} v.remove();}"
            "var bg=document.getElementById('smh-bg-layer'); if(bg) bg.remove();"
            "if(window.__smhStoreBlobUrl){try{URL.revokeObjectURL(window.__smhStoreBlobUrl);}catch(e){} window.__smhStoreBlobUrl='';}"
            "delete window.__smhStoreMediaLoadedKey;"
            "delete window.__smhStoreMediaCacheState;"
            "delete window.__smhStoreMediaWantKey;"
            "try{localStorage.removeItem('smh_store_poster_v1');}catch(e){}"
            "if(document.documentElement){"
            "  document.documentElement.classList.remove('smh-enabled','smh-main','smh-friends','smh-chat','smh-login','smh-settings','smh-overlay','smh-store','smh-store-bg','smh-hide-whatsnew','smh-transparent-sidebar');"
            "  document.documentElement.removeAttribute('data-smh-rev');"
            "}"
            "})();";
    }

    std::string js;
    js.reserve(varsCss.size() + themeCss.size() + customCss.size() + 6400);
    js += "(function(){\n";
    js += "try {\n";
    js += "  var _h = (location && location.hostname || '').toLowerCase();\n";
    js += "  if (_h !== 'store.steampowered.com' && _h !== 'steamcommunity.com') return;\n";
    js += "  if (window.__smhStoreBootObs) { try { window.__smhStoreBootObs.disconnect(); } catch(e){} window.__smhStoreBootObs = null; }\n";
    js += "  var REV = \"" + JsonEscape(rev) + "\";\n";
    js += "  var HAS_BG = " + std::string(hasStoreVisualBg ? "true" : "false") + ";\n";
    js += "  var HAS_BLOB = " + std::string(hasBlobMedia ? "true" : "false") + ";\n";
    js += "  var IS_VIDEO = " + std::string(isVideoMedia ? "true" : "false") + ";\n";
    js += "  var MEDIA_KEY = \"" + JsonEscape(hasBlobMedia ? mediaKey : "") + "\";\n";
    js += "  var BG_POS = \"" + JsonEscape(bgPosition.empty() ? "center center" : bgPosition) + "\";\n";
    js += "  var VARS_CSS = \"" + JsonEscape(varsCss) + "\";\n";
    js += "  var THEME_CSS = \"" + JsonEscape(themeCss) + "\";\n";
    js += "  var CUSTOM_CSS = \"" + JsonEscape(customCss) + "\";\n";
    js += "  var SCRIMS_JSON = \"" + JsonEscape(storeScrimsJson.empty() ? "[]" : storeScrimsJson) + "\";\n";
    js += "  window.__smhStoreMediaWantKey = HAS_BLOB ? MEDIA_KEY : '';\n";
    js += "  var posterUrl = '';\n";
    js += "  if (HAS_BG && HAS_BLOB && MEDIA_KEY) {\n";
    js += "    try {\n";
    js += "      var _pr = localStorage.getItem('smh_store_poster_v1');\n";
    js += "      if (_pr) { var _po = JSON.parse(_pr); if (_po && _po.key === MEDIA_KEY && typeof _po.url === 'string' && _po.url.indexOf('data:image/') === 0) posterUrl = _po.url; }\n";
    js += "    } catch(e) {}\n";
    js += "  }\n";
    js += "  function upsertStyle(id, css) {\n";
    js += "    var parent = document.head || document.documentElement;\n";
    js += "    if (!parent) return;\n";
    js += "    var el = document.getElementById(id);\n";
    js += "    if (!el) {\n";
    js += "      el = document.createElement('style');\n";
    js += "      el.id = id;\n";
    js += "      el.type = 'text/css';\n";
    js += "      parent.appendChild(el);\n";
    js += "    } else if (document.head && el.parentNode !== document.head) {\n";
    js += "      document.head.appendChild(el);\n";
    js += "    }\n";
    js += "    if (el.textContent !== css) el.textContent = css;\n";
    js += "  }\n";
    js += "  function savePosterFromEl(el, w, h, key) {\n";
    js += "    try {\n";
    js += "      if (!w || !h || !key) return;\n";
    js += "      var raw = localStorage.getItem('smh_store_poster_v1');\n";
    js += "      if (raw) { try { var p = JSON.parse(raw); if (p && p.key === key && p.url) return; } catch(e){} }\n";
    js += "      var scale = Math.min(1, 640 / Math.max(w, h));\n";
    js += "      var cw = Math.max(1, Math.round(w * scale)), ch = Math.max(1, Math.round(h * scale));\n";
    js += "      var c = document.createElement('canvas'); c.width = cw; c.height = ch;\n";
    js += "      var ctx = c.getContext('2d'); if (!ctx) return;\n";
    js += "      ctx.drawImage(el, 0, 0, cw, ch);\n";
    js += "      var durl = c.toDataURL('image/jpeg', 0.72);\n";
    js += "      if (durl && durl.length <= 140000) localStorage.setItem('smh_store_poster_v1', JSON.stringify({ key: key, url: durl }));\n";
    js += "    } catch(e) {}\n";
    js += "  }\n";
    js += "  function clearBlobMedia() {\n";
    js += "    if (window.__smhStoreVideoWatchdog) { clearInterval(window.__smhStoreVideoWatchdog); window.__smhStoreVideoWatchdog = 0; }\n";
    js += "    var oldV = document.getElementById('smh-bg-video'); if (oldV) { try { oldV.pause(); oldV.removeAttribute('src'); oldV.load(); } catch(e){} oldV.remove(); }\n";
    js += "    if (window.__smhStoreBlobUrl) { try { URL.revokeObjectURL(window.__smhStoreBlobUrl); } catch(e){} window.__smhStoreBlobUrl = ''; }\n";
    js += "    delete window.__smhStoreMediaLoadedKey;\n";
    js += "    delete window.__smhStoreMediaCacheState;\n";
    js += "  }\n";
    js += "  function mountIdbBlob(bg, blob) {\n";
    js += "    if (!document.documentElement || !document.documentElement.classList.contains('smh-store')) return;\n";
    js += "    if (window.__smhStoreMediaWantKey !== MEDIA_KEY || window.__smhStoreMediaLoadedKey === MEDIA_KEY) return;\n";
    js += "    var url = URL.createObjectURL(blob);\n";
    js += "    if (window.__smhStoreBlobUrl) { try { URL.revokeObjectURL(window.__smhStoreBlobUrl); } catch(e){} }\n";
    js += "    window.__smhStoreBlobUrl = url;\n";
    js += "    window.__smhStoreMediaLoadedKey = MEDIA_KEY;\n";
    js += "    window.__smhStoreMediaCacheState = 'hit';\n";
    js += "    if (!window.__smhStorePagehideBound) {\n";
    js += "      window.__smhStorePagehideBound = true;\n";
    js += "      window.addEventListener('pagehide', function() {\n";
    js += "        if (window.__smhStoreVideoWatchdog) { clearInterval(window.__smhStoreVideoWatchdog); window.__smhStoreVideoWatchdog = 0; }\n";
    js += "        if (window.__smhStoreBlobUrl) { try { URL.revokeObjectURL(window.__smhStoreBlobUrl); } catch(e){} window.__smhStoreBlobUrl = ''; }\n";
    js += "        delete window.__smhStoreMediaLoadedKey;\n";
    js += "        delete window.__smhStoreMediaCacheState;\n";
    js += "      });\n";
    js += "    }\n";
    js += "    if (IS_VIDEO) {\n";
    js += "      var v = document.getElementById('smh-bg-video');\n";
    js += "      if (!v) {\n";
    js += "        v = document.createElement('video');\n";
    js += "        v.id = 'smh-bg-video';\n";
    js += "        v.setAttribute('aria-hidden', 'true');\n";
    js += "        v.defaultMuted = true; v.muted = true; v.autoplay = true; v.loop = true; v.playsInline = true; v.preload = 'auto';\n";
    js += "        v.setAttribute('muted', ''); v.setAttribute('autoplay', ''); v.setAttribute('loop', ''); v.setAttribute('playsinline', '');\n";
    js += "        bg.appendChild(v);\n";
    js += "      }\n";
    js += "      v.style.objectPosition = BG_POS;\n";
    js += "      var reveal = function() {\n";
    js += "        var ev = document.getElementById('smh-bg-video'); if (!ev) return;\n";
    js += "        ev.style.opacity = '1';\n";
    js += "        if (document.documentElement) document.documentElement.classList.add('smh-store-bg');\n";
    js += "        savePosterFromEl(ev, ev.videoWidth, ev.videoHeight, MEDIA_KEY);\n";
    js += "      };\n";
    js += "      var tryPlay = function() {\n";
    js += "        var ev = document.getElementById('smh-bg-video');\n";
    js += "        if (!document.hidden && ev && ev.paused) { try { var p = ev.play(); if (p && p.catch) p.catch(function(){}); } catch(e){} }\n";
    js += "      };\n";
    js += "      if (v.src !== url) { v.style.opacity = '0'; v.style.transition = 'opacity 0.16s ease'; }\n";
    js += "      v.onloadedmetadata = tryPlay;\n";
    js += "      v.onloadeddata = function() { tryPlay(); reveal(); };\n";
    js += "      v.oncanplay = function() { tryPlay(); reveal(); };\n";
    js += "      v.onplaying = reveal;\n";
    js += "      if (v.src !== url) v.src = url;\n";
    js += "      if (v.readyState >= 2) reveal();\n";
    js += "      if (!window.__smhStoreVisBound) {\n";
    js += "        window.__smhStoreVisBound = true;\n";
    js += "        document.addEventListener('visibilitychange', function() {\n";
    js += "          var ev = document.getElementById('smh-bg-video'); if (!ev) return;\n";
    js += "          if (document.hidden) { try { ev.pause(); } catch(e){} } else { tryPlay(); }\n";
    js += "        });\n";
    js += "        window.addEventListener('focus', tryPlay);\n";
    js += "      }\n";
    js += "      if (window.__smhStoreVideoWatchdog) clearInterval(window.__smhStoreVideoWatchdog);\n";
    js += "      window.__smhStoreVideoWatchdog = setInterval(tryPlay, 2500);\n";
    js += "      tryPlay();\n";
    js += "    } else {\n";
    js += "      var ov = document.getElementById('smh-bg-video'); if (ov) { try { ov.pause(); ov.removeAttribute('src'); ov.load(); } catch(e){} ov.remove(); }\n";
    js += "      var im = new Image();\n";
    js += "      im.onload = function() {\n";
    js += "        bg.style.setProperty('background-image', 'url(\"' + url + '\")', 'important');\n";
    js += "        if (document.documentElement) document.documentElement.classList.add('smh-store-bg');\n";
    js += "        savePosterFromEl(im, im.naturalWidth, im.naturalHeight, MEDIA_KEY);\n";
    js += "      };\n";
    js += "      im.onerror = function() {\n";
    js += "        bg.style.setProperty('background-image', 'url(\"' + url + '\")', 'important');\n";
    js += "        if (document.documentElement) document.documentElement.classList.add('smh-store-bg');\n";
    js += "      };\n";
    js += "      im.src = url;\n";
    js += "    }\n";
    js += "  }\n";
    js += "  function loadFromIdb(bg) {\n";
    js += "    if (!window.indexedDB || !MEDIA_KEY) { window.__smhStoreMediaCacheState = 'miss'; return; }\n";
    js += "    window.__smhStoreMediaCacheState = 'pending';\n";
    js += "    var settled = false;\n";
    js += "    var markMiss = function() { if (!settled && window.__smhStoreMediaLoadedKey !== MEDIA_KEY && window.__smhStoreMediaWantKey === MEDIA_KEY) { settled = true; window.__smhStoreMediaCacheState = 'miss'; } };\n";
    js += "    var tm = setTimeout(markMiss, 1800);\n";
    js += "    try {\n";
    js += "      var req = indexedDB.open('smh_media_cache_v1', 1);\n";
    js += "      req.onupgradeneeded = function() {\n";
    js += "        var db = req.result; if (!db.objectStoreNames.contains('media')) db.createObjectStore('media', { keyPath: 'key' });\n";
    js += "      };\n";
    js += "      req.onerror = function() { clearTimeout(tm); markMiss(); };\n";
    js += "      req.onblocked = function() { clearTimeout(tm); markMiss(); };\n";
    js += "      req.onsuccess = function() {\n";
    js += "        var db = req.result;\n";
    js += "        try {\n";
    js += "          var tx = db.transaction('media', 'readonly');\n";
    js += "          var gr = tx.objectStore('media').get(MEDIA_KEY);\n";
    js += "          gr.onerror = function() { clearTimeout(tm); try { db.close(); } catch(e){} markMiss(); };\n";
    js += "          gr.onsuccess = function() {\n";
    js += "            clearTimeout(tm);\n";
    js += "            try { db.close(); } catch(e){}\n";
    js += "            if (settled || window.__smhStoreMediaWantKey !== MEDIA_KEY) return;\n";
    js += "            var rec = gr.result;\n";
    js += "            if (rec && rec.blob) { settled = true; mountIdbBlob(bg, rec.blob); }\n";
    js += "            else { markMiss(); }\n";
    js += "          };\n";
    js += "        } catch(e) { clearTimeout(tm); try { db.close(); } catch(e2){} markMiss(); }\n";
    js += "      };\n";
    js += "    } catch(e) { clearTimeout(tm); markMiss(); }\n";
    js += "  }\n";
    js += "  function applyHead() {\n";
    js += "    var root = document.documentElement;\n";
    js += "    if (!root) return false;\n";
    js += "    root.classList.remove('smh-main','smh-friends','smh-chat','smh-login','smh-settings','smh-overlay');\n";
    js += "    root.classList.add('smh-enabled', 'smh-store');\n";
    js += "    if (!HAS_BG) root.classList.remove('smh-store-bg');\n";
    js += "    else if (!HAS_BLOB || posterUrl || (MEDIA_KEY && window.__smhStoreMediaLoadedKey === MEDIA_KEY)) root.classList.add('smh-store-bg');\n";
    js += "    root.setAttribute('data-smh-rev', REV);\n";
    js += "    upsertStyle('steam-mh-vars', VARS_CSS);\n";
    js += "    upsertStyle('steam-mh-theme', THEME_CSS);\n";
    js += "    upsertStyle('steam-mh-custom', CUSTOM_CSS);\n";
    js += "    return true;\n";
    js += "  }\n";
    js += "  function applyBody() {\n";
    js += "    if (!document.body) return false;\n";
    js += "    var root = document.documentElement;\n";
    js += "    if (document.head) {\n";
    js += "      upsertStyle('steam-mh-vars', VARS_CSS);\n";
    js += "      upsertStyle('steam-mh-theme', THEME_CSS);\n";
    js += "      upsertStyle('steam-mh-custom', CUSTOM_CSS);\n";
    js += "    }\n";
    js += "    if (HAS_BG) {\n";
    js += "      var bg = document.getElementById('smh-bg-layer');\n";
    js += "      if (!bg) {\n";
    js += "        bg = document.createElement('div');\n";
    js += "        bg.id = 'smh-bg-layer';\n";
    js += "        bg.setAttribute('aria-hidden', 'true');\n";
    js += "        document.body.insertBefore(bg, document.body.firstChild);\n";
    js += "      }\n";
    js += "      if (!HAS_BLOB) {\n";
    js += "        clearBlobMedia();\n";
    js += "        bg.style.removeProperty('background-image');\n";
    js += "        try { localStorage.removeItem('smh_store_poster_v1'); } catch(e) {}\n";
    js += "      } else {\n";
    js += "        if (posterUrl && (IS_VIDEO || window.__smhStoreMediaLoadedKey !== MEDIA_KEY)) {\n";
    js += "          bg.style.setProperty('background-image', 'url(\"' + posterUrl + '\")', 'important');\n";
    js += "          if (root) root.classList.add('smh-store-bg');\n";
    js += "        }\n";
    js += "        if (IS_VIDEO) {\n";
    js += "          var curV = document.getElementById('smh-bg-video'); if (curV) curV.style.objectPosition = BG_POS;\n";
    js += "        }\n";
    js += "        if (MEDIA_KEY && window.__smhStoreMediaLoadedKey !== MEDIA_KEY) {\n";
    js += "          loadFromIdb(bg);\n";
    js += "        }\n";
    js += "      }\n";
    js += "      try {\n";
    js += "        var scrims = JSON.parse(SCRIMS_JSON);\n";
    js += "        var sl = document.getElementById('smh-scrim-layer');\n";
    js += "        if (!Array.isArray(scrims) || scrims.length === 0) { if (sl) sl.remove(); }\n";
    js += "        else {\n";
    js += "          if (!sl) { sl = document.createElement('div'); sl.id = 'smh-scrim-layer'; sl.setAttribute('aria-hidden','true'); bg.appendChild(sl); }\n";
    js += "          sl.innerHTML = '';\n";
    js += "          for (var si = 0; si < scrims.length; si++) {\n";
    js += "            var s = scrims[si]; if (!s || ((Number(s.opacity)||0)<=0 && (Number(s.backdropBlurPx)||0)<=0)) continue;\n";
    js += "            var rw = Math.max(1, Number(s.refW)||1280), rh = Math.max(1, Number(s.refH)||720);\n";
    js += "            var sx = Number(s.x)||0, sy = Number(s.y)||0, sw = Math.max(0.01, Number(s.w)||0.2), sh = Math.max(0.01, Number(s.h)||0.2);\n";
    js += "            var an = String(s.anchor||'percent').toLowerCase();\n";
    js += "            var css = 'position:absolute;pointer-events:none;box-sizing:border-box;';\n";
    js += "            if (an==='left') css += 'left:'+Math.round(sx*rw)+'px;width:'+Math.round(sw*rw)+'px;top:'+(sy*100).toFixed(3)+'%;height:'+(sh*100).toFixed(3)+'%;';\n";
    js += "            else if (an==='right') css += 'right:'+Math.round((1-sx-sw)*rw)+'px;width:'+Math.round(sw*rw)+'px;top:'+(sy*100).toFixed(3)+'%;height:'+(sh*100).toFixed(3)+'%;';\n";
    js += "            else if (an==='top') css += 'top:'+Math.round(sy*rh)+'px;height:'+Math.round(sh*rh)+'px;left:'+(sx*100).toFixed(3)+'%;width:'+(sw*100).toFixed(3)+'%;';\n";
    js += "            else if (an==='bottom') css += 'bottom:'+Math.round((1-sy-sh)*rh)+'px;height:'+Math.round(sh*rh)+'px;left:'+(sx*100).toFixed(3)+'%;width:'+(sw*100).toFixed(3)+'%;';\n";
    js += "            else if (an==='center') { var dx=Math.round((sx+sw*0.5-0.5)*rw), dy=Math.round((sy+sh*0.5-0.5)*rh); css += 'left:50%;top:50%;width:'+Math.round(sw*rw)+'px;height:'+Math.round(sh*rh)+'px;transform:translate(calc(-50% + '+dx+'px),calc(-50% + '+dy+'px));'; }\n";
    js += "            else css += 'left:'+(sx*100).toFixed(3)+'%;top:'+(sy*100).toFixed(3)+'%;width:'+(sw*100).toFixed(3)+'%;height:'+(sh*100).toFixed(3)+'%;';\n";
    js += "            var hx = String(s.colorHex||'#080d14').trim().replace(/^#/,''); if (hx.length!==6||!/^[0-9a-f]{6}$/i.test(hx)) hx='080d14';\n";
    js += "            var sa = Math.max(0,Math.min(100,Number(s.opacity)||0))/100;\n";
    js += "            css += 'background:rgba('+parseInt(hx.slice(0,2),16)+','+parseInt(hx.slice(2,4),16)+','+parseInt(hx.slice(4,6),16)+','+sa.toFixed(3)+');';\n";
    js += "            css += 'border-radius:'+(s.shape==='ellipse'?'50%':(Math.max(0,Number(s.cornerRadiusPx)||0)+'px'))+';';\n";
    js += "            if ((Number(s.featherPx)||0)>0) css += 'filter:blur('+Math.round(Number(s.featherPx)*0.65)+'px);';\n";
    js += "            if ((Number(s.backdropBlurPx)||0)>0) css += 'backdrop-filter:blur('+Number(s.backdropBlurPx)+'px);';\n";
    js += "            var sd = document.createElement('div'); sd.style.cssText = css; sl.appendChild(sd);\n";
    js += "          }\n";
    js += "        }\n";
    js += "      } catch(e) {}\n";
    js += "    } else {\n";
    js += "      clearBlobMedia();\n";
    js += "      var oldBg = document.getElementById('smh-bg-layer'); if (oldBg) oldBg.remove();\n";
    js += "    }\n";
    js += "    return true;\n";
    js += "  }\n";
    js += "  var hOk = applyHead();\n";
    js += "  var bOk = hOk ? applyBody() : false;\n";
    js += "  if (!hOk || !bOk) {\n";
    js += "    var finished = false;\n";
    js += "    var tryFinish = function() {\n";
    js += "      if (finished) return;\n";
    js += "      if (applyHead() && applyBody()) {\n";
    js += "        finished = true;\n";
    js += "        if (window.__smhStoreBootObs) { try { window.__smhStoreBootObs.disconnect(); } catch(e){} window.__smhStoreBootObs = null; }\n";
    js += "      }\n";
    js += "    };\n";
    js += "    if (typeof MutationObserver !== 'undefined') {\n";
    js += "      var obs = new MutationObserver(tryFinish);\n";
    js += "      window.__smhStoreBootObs = obs;\n";
    js += "      obs.observe(document, { childList: true, subtree: true });\n";
    js += "    }\n";
    js += "    document.addEventListener('DOMContentLoaded', tryFinish, { once: true });\n";
    js += "  }\n";
    js += "} catch(e) {}\n";
    js += "})();";
    return js;
}

std::wstring FindSteamBackdropEditorExe() {
    wchar_t localAppData[MAX_PATH] = {};
    DWORD envLen = GetEnvironmentVariableW(L"LOCALAPPDATA", localAppData, MAX_PATH);
    if (envLen > 0 && envLen < MAX_PATH) {
        std::wstring base(localAppData, envLen);
        std::string savedUtf8;
        if (ReadFileUtf8(base + L"\\SteamBackdrop\\editor_path.txt", savedUtf8)) {
            while (!savedUtf8.empty() && (savedUtf8.back() == '\r' || savedUtf8.back() == '\n' || savedUtf8.back() == ' ')) {
                savedUtf8.pop_back();
            }
            if (!savedUtf8.empty()) {
                std::wstring candidate = Utf8ToWide(savedUtf8);
                if (FileExistsW(candidate)) return candidate;
            }
        }
    }

    HKEY hKey = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER,
                      L"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\SteamBackdrop",
                      0, KEY_READ, &hKey) == ERROR_SUCCESS) {
        wchar_t buf[MAX_PATH] = {};
        DWORD bufSize = sizeof(buf);
        DWORD type = 0;
        LSTATUS st = RegQueryValueExW(hKey, L"InstallLocation", nullptr, &type, reinterpret_cast<LPBYTE>(buf), &bufSize);
        RegCloseKey(hKey);
        if (st == ERROR_SUCCESS && (type == REG_SZ || type == REG_EXPAND_SZ) && buf[0] != L'\0') {
            std::wstring candidate = std::wstring(buf) + L"\\SteamBackdrop.exe";
            if (FileExistsW(candidate)) return candidate;
        }
    }

    if (envLen > 0 && envLen < MAX_PATH) {
        std::wstring fallback = std::wstring(localAppData, envLen) + L"\\Programs\\SteamBackdrop\\SteamBackdrop.exe";
        if (FileExistsW(fallback)) return fallback;
    }
    return L"";
}

void LaunchUninstallWindow(const std::wstring& exePath, const std::wstring& steamDir, const std::string& packName) {
    if (exePath.empty()) return;
    std::wstring cmd = L"\"" + exePath + L"\" --uninstall \"" + steamDir + L"\"";
    if (!packName.empty()) {
        cmd += L" \"" + Utf8ToWide(packName) + L"\"";
    }
    std::vector<wchar_t> cmdBuf(cmd.begin(), cmd.end());
    cmdBuf.push_back(L'\0');
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    if (CreateProcessW(exePath.c_str(), cmdBuf.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        LogInfo("[Uninstall] Launched editor uninstall dialog: %s", WideToUtf8(cmd).c_str());
    } else {
        LogInfo("[Uninstall] CreateProcessW failed err=%lu cmd=%s", GetLastError(), WideToUtf8(cmd).c_str());
    }
}

void LaunchFallbackUninstaller(const std::wstring& steamDir, const std::string& packName) {
    std::wstring scriptPath;
    wchar_t localAppData[MAX_PATH] = {};
    DWORD envLen = GetEnvironmentVariableW(L"LOCALAPPDATA", localAppData, MAX_PATH);
    if (envLen > 0 && envLen < MAX_PATH) {
        std::wstring candidate = std::wstring(localAppData, envLen) + L"\\SteamBackdrop\\uninstall_helper.ps1";
        if (FileExistsW(candidate)) scriptPath = candidate;
    }

    if (scriptPath.empty()) {
        wchar_t tempDir[MAX_PATH] = {};
        DWORD tempLen = GetTempPathW(MAX_PATH, tempDir);
        if (tempLen == 0 || tempLen >= MAX_PATH) return;
        scriptPath = std::wstring(tempDir) + L"steambackdrop_uninstall_fallback.ps1";
        static const char* kInlineFallbackPs1 =
            "\xEF\xBB\xBF"
            "param([string]$SteamDir='', [string]$Pack='')\r\n"
            "$ErrorActionPreference='SilentlyContinue'\r\n"
            "Add-Type -AssemblyName System.Windows.Forms | Out-Null\r\n"
            "$r=[System.Windows.Forms.MessageBox]::Show(\"确定要卸载 Steam 中的全部美化包与 version.dll 吗？`n`nSteam 目录：$SteamDir`n将自动关闭 Steam，清理美化文件并重新启动原版 Steam。\",'SteamBackdrop 卸载美化','YesNo','Warning')\r\n"
            "if($r -ne 'Yes'){ Remove-Item -LiteralPath $PSCommandPath -Force; exit 0 }\r\n"
            "$root=[System.IO.Path]::GetFullPath($SteamDir).TrimEnd('\\')+'\\'\r\n"
            "$exe=Join-Path $SteamDir 'steam.exe'\r\n"
            "if(Test-Path -LiteralPath $exe){ Start-Process -FilePath $exe -ArgumentList '-shutdown' -WindowStyle Hidden | Out-Null }\r\n"
            "$end=(Get-Date).AddSeconds(12)\r\n"
            "while((Get-Date) -lt $end){\r\n"
            "  $ps=@(Get-Process -Name 'steam','steamwebhelper' | Where-Object { try{ $_.MainModule.FileName.StartsWith($root,[System.StringComparison]::OrdinalIgnoreCase) }catch{$false} })\r\n"
            "  if($ps.Count -eq 0){ break }\r\n"
            "  Start-Sleep -Milliseconds 300\r\n"
            "}\r\n"
            "@(Get-Process -Name 'steam','steamwebhelper' | Where-Object { try{ $_.MainModule.FileName.StartsWith($root,[System.StringComparison]::OrdinalIgnoreCase) }catch{$false} }) | ForEach-Object { Stop-Process -Id $_.Id -Force }\r\n"
            "Start-Sleep -Milliseconds 400\r\n"
            "$idx=Join-Path $SteamDir 'steamui\\index.html'\r\n"
            "if(Test-Path -LiteralPath $idx){\r\n"
            "  $h=[System.IO.File]::ReadAllText($idx,[System.Text.Encoding]::UTF8)\r\n"
            "  $s=[System.Text.RegularExpressions.Regex]::Replace($h,'<script src=\"/steam_mh_static/bootstrap\\.js(?:\\?v=[a-zA-Z0-9-]+)?\"></script>\\s*<!-- STEAM-MH-STATIC -->','')\r\n"
            "  if($s -ne $h){ [System.IO.File]::WriteAllText($idx,$s,(New-Object System.Text.UTF8Encoding($false))) }\r\n"
            "}\r\n"
            "$st=Join-Path $SteamDir 'steamui\\steam_mh_static'\r\n"
            "if(Test-Path -LiteralPath $st){ Remove-Item -LiteralPath $st -Recurse -Force }\r\n"
            "$dll=Join-Path $SteamDir 'version.dll'\r\n"
            "for($i=0;$i -lt 6 -and (Test-Path -LiteralPath $dll);$i++){ Remove-Item -LiteralPath $dll -Force; if(Test-Path -LiteralPath $dll){ Start-Sleep -Milliseconds 250 } }\r\n"
            "$lnk=Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Steam (美化版).lnk'\r\n"
            "if(Test-Path -LiteralPath $lnk){ Remove-Item -LiteralPath $lnk -Force }\r\n"
            "if(Test-Path -LiteralPath $exe){ Start-Process -FilePath $exe -WorkingDirectory $SteamDir | Out-Null }\r\n"
            "[System.Windows.Forms.MessageBox]::Show('已卸载全部美化包与 version.dll，并已重启原版 Steam。','卸载完成','OK','Information') | Out-Null\r\n"
            "Remove-Item -LiteralPath $PSCommandPath -Force\r\n";
        HANDLE hf = CreateFileW(scriptPath.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (hf == INVALID_HANDLE_VALUE) return;
        DWORD written = 0;
        WriteFile(hf, kInlineFallbackPs1, static_cast<DWORD>(strlen(kInlineFallbackPs1)), &written, nullptr);
        CloseHandle(hf);
    }

    std::wstring cmd = L"powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" +
        scriptPath + L"\" -SteamDir \"" + steamDir + L"\"";
    if (!packName.empty()) {
        cmd += L" -Pack \"" + Utf8ToWide(packName) + L"\"";
    }
    std::vector<wchar_t> cmdBuf(cmd.begin(), cmd.end());
    cmdBuf.push_back(L'\0');
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    if (CreateProcessW(nullptr, cmdBuf.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        LogInfo("[Uninstall] Launched fallback uninstaller: %s", WideToUtf8(cmd).c_str());
    } else {
        LogInfo("[Uninstall] Fallback CreateProcessW failed err=%lu cmd=%s", GetLastError(), WideToUtf8(cmd).c_str());
    }
}

void PushDllStatusAndLog(uint16_t port, const std::string& sharedWs, const char* level, const std::string& msg) {
    if (sharedWs.empty()) return;
    std::string status = "方案 A (version.dll, CDP 127.0.0.1:" + std::to_string(port) +
                         ", 日志: " + WideToUtf8(g_state.themeDir + L"\\steam_mh.log") + ")";
    std::string js = "(function(){try{window.__steamMhDllStatus=\"" + JsonEscape(status) + "\";"
                     "if(window.__steamMhRefreshMode)window.__steamMhRefreshMode();";
    if (!msg.empty()) {
        js += "if(window.__steamMhLog)window.__steamMhLog(\"" + JsonEscape(level ? level : "INFO") +
              "\",\"dll\",\"" + JsonEscape(msg) + "\");";
    }
    js += "}catch(e){}})();";
    CdpEvaluateJs(port, sharedWs, js);
}

} // namespace

void RunThemeWorkerLoop() {
    LogInfo("[Worker] Theme worker started. SteamDir=%s", WideToUtf8(g_state.steamDir).c_str());

    HookLoadedSteamModules();

    uint32_t lastEpoch = 0;
    uint32_t revision = 0;
    uint64_t lastFingerprint = 0;

    ThemeConfig cfg;
    SyncedWallpapers wp;
    std::string varsCss, themeCss, customCss, runtimeJs;

    std::unordered_map<std::string, uint32_t> injectedTargets;
    std::unordered_map<std::string, std::string> staticStoreInjected;
    std::unordered_map<std::string, std::string> storePickerSent;
    std::unordered_map<std::string, CdpPreloadSession> storePreloadSessions;
    std::unordered_map<std::string, uint64_t> lastPreloadFailTick;
    std::unordered_map<std::string, uint64_t> storeCachePendingSince;
    std::unordered_map<std::string, uint64_t> lastInjectFailTick;
    std::unordered_map<std::string, uint64_t> lastMediaFailTick;
    std::mutex activeMediaMu;
    std::unordered_set<std::string> activeMediaTargets;
    std::atomic<int> activeMediaThreads{0};
    std::string lastStoreRev;
    bool lastStoreEnabled = false;
    bool lastStoreHasVisualBg = false;
    std::string storeVarsCss, storeResolvedVarsCss, storeThemeCss, storeCustomCss;
    std::string storeBgPosition = "center center";
    std::string storeScrimsJson = "[]";
    StoreMediaSpec storeMedia;
    std::string cachedStoreInjectScript;
    std::string cachedStoreInjectKey;
    std::string lastUninstallReqId;
    std::string lastPickerId = "0";
    std::string storePickerCode;
    bool bootLogPushed = false;
    int rehookCountdown = 5;

    auto closeAllPreloadSessions = [&]() {
        for (auto& kv : storePreloadSessions) {
            CdpPreloadClose(kv.second);
        }
        storePreloadSessions.clear();
    };

    while (!g_state.stopRequested.load()) {
        if (rehookCountdown > 0 && g_state.cdpPort.load() == 0) {
            HookLoadedSteamModules();
            --rehookCountdown;
        }

        uint16_t port = g_state.cdpPort.load();
        if (port == 0) {
            Sleep(50);
            continue;
        }

        uint32_t epoch = g_state.cefEpoch.load();
        if (epoch != lastEpoch) {
            lastEpoch = epoch;
            injectedTargets.clear();
            staticStoreInjected.clear();
            storePickerSent.clear();
            closeAllPreloadSessions();
            lastPreloadFailTick.clear();
            storeCachePendingSince.clear();
            cachedStoreInjectScript.clear();
            cachedStoreInjectKey.clear();
            lastInjectFailTick.clear();
            lastPickerId = "0";
            storePickerCode.clear();
            bootLogPushed = false;
            std::string portStr = std::to_string(port);
            WriteFileBytes(g_state.themeDir + L"\\cdp_port.txt", portStr.data(), portStr.size());
            LogInfo("[Worker] Attached to CEF epoch %u on 127.0.0.1:%u", epoch, port);
        }

        // Static-catalog mode: static_bootstrap.js owns all steamloopback.host popups.
        // Here we only bridge its active selection onto cross-origin Store/Community views.
        if (FileExistsW(g_state.steamDir + L"\\steamui\\steam_mh_static\\bundle.json")) {
            std::vector<CdpTarget> targets;
            if (CdpListTargets(port, targets)) {
                std::string sharedWs;
                for (const auto& t : targets) {
                    if (t.type == "page" && ToLowerA(t.title) == "sharedjscontext") {
                        sharedWs = t.wsPath;
                        break;
                    }
                }

                if (!sharedWs.empty()) {
                    // Single batched CDP poll on SharedJSContext instead of 5 separate WebSocket round-trips.
                    std::string batchState;
                    bool gotBatch = CdpEvaluateString(port, sharedWs,
                        "(function(){"
                        "var p=window.__steamMhStorePayload;"
                        "var pk=window.__steamMhPickerState;"
                        "var u=window.__steamMhUninstallReq;"
                        "return ["
                        "  window.__steamMhStaticBooted?'1':'0',"
                        "  window.__steamMhDllStatus?'1':'0',"
                        "  document.head?'1':'0',"
                        "  document.getElementById('steam-mh-cdp-boot')?'1':'0',"
                        "  p?String(p.rev||''):'',"
                        "  (p&&p.enabled)?'1':'0',"
                        "  (pk&&pk.active)?String(pk.id||'0'):'0',"
                        "  u?String(u.id||''):'',"
                        "  u?String(u.pack||''):''"
                        "].join('\\x1f');"
                        "})()",
                        batchState);

                    if (gotBatch) {
                        std::vector<std::string> fields;
                        fields.reserve(9);
                        size_t pos = 0;
                        for (int fi = 0; fi < 8; ++fi) {
                            size_t sep = batchState.find('\x1f', pos);
                            if (sep == std::string::npos) {
                                fields.push_back(batchState.substr(pos));
                                pos = batchState.size();
                                break;
                            }
                            fields.push_back(batchState.substr(pos, sep - pos));
                            pos = sep + 1;
                        }
                        fields.push_back(pos <= batchState.size() ? batchState.substr(pos) : "");
                        while (fields.size() < 9) fields.emplace_back();

                        const bool booted = (fields[0] == "1");
                        const bool hasStatus = (fields[1] == "1");
                        const bool hasHead = (fields[2] == "1");
                        const bool hasBootTag = (fields[3] == "1");
                        const std::string& payloadRev = fields[4];
                        const std::string& payloadEnabled = fields[5];
                        const std::string& pickerId = fields[6].empty() ? "0" : fields[6];
                        const std::string& reqId = fields[7];
                        const std::string& reqPack = fields[8];

                        if (!hasStatus || (booted && !bootLogPushed)) {
                            if (booted) bootLogPushed = true;
                            PushDllStatusAndLog(port, sharedWs, "INFO",
                                "version.dll attached CDP 127.0.0.1:" + std::to_string(port));
                        }

                        // In 方案 A (version.dll mode), Steam's index.html may be completely unmodified
                        // (or restored by a Steam update/verify). Load bootstrap.js via same-origin script tag.
                        if (hasHead && !booted && !hasBootTag) {
                            const char* injectLoader =
                                "(function(){"
                                "if(window.__steamMhStaticBooted||document.getElementById('steam-mh-cdp-boot'))return;"
                                "var s=document.createElement('script');"
                                "s.id='steam-mh-cdp-boot';"
                                "s.onerror=function(){try{s.remove();}catch(e){}};"
                                "s.src='https://steamloopback.host/steam_mh_static/bootstrap.js?v='+Date.now();"
                                "document.head.appendChild(s);"
                                "})();";
                            if (CdpEvaluateJs(port, sharedWs, injectLoader)) {
                                LogInfo("[StaticBridge] Injected bootstrap.js loader into SharedJSContext via CDP");
                                PushDllStatusAndLog(port, sharedWs, "INFO", "Injected bootstrap.js loader via CDP");
                            } else {
                                LogInfo("[StaticBridge] Failed to inject bootstrap.js loader into SharedJSContext");
                                PushDllStatusAndLog(port, sharedWs, "WARN", "Failed to inject bootstrap.js loader via CDP");
                            }
                        }

                        // Poll in-Steam uninstall requests from static_bootstrap.js (方案 A launcher).
                        if (!reqId.empty() && reqId != lastUninstallReqId) {
                            lastUninstallReqId = reqId;
                            CdpEvaluateJs(port, sharedWs, "window.__steamMhUninstallReq = null;");
                            std::wstring editorExe = FindSteamBackdropEditorExe();
                            if (!editorExe.empty()) {
                                LaunchUninstallWindow(editorExe, g_state.steamDir, reqPack);
                                PushDllStatusAndLog(port, sharedWs, "INFO", "已打开卸载窗口 (pack=" + (reqPack.empty() ? "<ALL>" : reqPack) + ")");
                            } else {
                                LaunchFallbackUninstaller(g_state.steamDir, reqPack);
                                PushDllStatusAndLog(port, sharedWs, "INFO", "未检测到制作器，已启动内置卸载向导");
                            }
                        }

                        // Only fetch full payload JSON when rev/enabled signature changes.
                        if (!payloadRev.empty()) {
                            std::string payloadSig = payloadRev + "|" + payloadEnabled;
                            std::string currentSig = lastStoreRev + "|" + (lastStoreEnabled ? "1" : "0");
                            if (payloadSig != currentSig) {
                                std::string payloadJson;
                                if (CdpEvaluateString(port, sharedWs,
                                        "window.__steamMhStorePayload ? JSON.stringify(window.__steamMhStorePayload) : ''",
                                        payloadJson) && !payloadJson.empty()) {
                                    std::string rev;
                                    bool enabled = false;
                                    bool dummyBool = false;
                                    std::string dummyStr;
                                    if (ReadFlatJsonField(payloadJson, "rev", rev, dummyBool, false) &&
                                        ReadFlatJsonField(payloadJson, "enabled", dummyStr, enabled, true)) {
                                        lastStoreRev = rev;
                                        lastStoreEnabled = enabled;
                                        storeMedia = StoreMediaSpec{};
                                        storeBgPosition = "center center";
                                        storeScrimsJson = "[]";
                                        bool hasStoreDataBg = false;
                                        if (enabled) {
                                            ReadFlatJsonField(payloadJson, "varsCss", storeVarsCss, dummyBool, false);
                                            ReadFlatJsonField(payloadJson, "themeCss", storeThemeCss, dummyBool, false);
                                            ReadFlatJsonField(payloadJson, "customCss", storeCustomCss, dummyBool, false);
                                            std::string rawScrims;
                                            if (ReadFlatJsonField(payloadJson, "storeScrims", rawScrims, dummyBool, false) && !rawScrims.empty()) {
                                                storeScrimsJson = rawScrims;
                                            }
                                            std::string rawBgPos;
                                            if (ReadFlatJsonField(payloadJson, "bgPosition", rawBgPos, dummyBool, false) && !rawBgPos.empty()) {
                                                storeBgPosition = rawBgPos;
                                            }
                                            std::string rawVideoUrl;
                                            ReadFlatJsonField(payloadJson, "videoUrl", rawVideoUrl, dummyBool, false);

                                            // Check video slot first (capped at 256 MB for Blob RAM safety).
                                            std::string videoFile = ExtractStaticMediaFileName(rawVideoUrl);
                                            if (!videoFile.empty()) {
                                                size_t dot = videoFile.find_last_of('.');
                                                std::string extLow = dot == std::string::npos ? "" : ToLowerA(videoFile.substr(dot));
                                                std::string vmime = VideoMimeForExt(extLow);
                                                if (!vmime.empty()) {
                                                    std::wstring fullPath = g_state.steamDir + L"\\steamui\\steam_mh_static\\media\\" + Utf8ToWide(videoFile);
                                                    uint64_t fsize = GetFileSize64(fullPath);
                                                    constexpr uint64_t kMaxVideoBytes = 256ULL * 1024ULL * 1024ULL;
                                                    if (fsize > 0 && fsize <= kMaxVideoBytes) {
                                                        storeMedia.fileName = videoFile;
                                                        storeMedia.mime = vmime;
                                                        storeMedia.bgPosition = storeBgPosition;
                                                        storeMedia.fullPath = fullPath;
                                                        storeMedia.fileSize = fsize;
                                                        storeMedia.isVideo = true;
                                                        storeMedia.key = "v:" + videoFile + ":" + std::to_string(fsize) + ":" + std::to_string(GetFileModTime64(fullPath));
                                                    } else {
                                                        LogInfo("[Media] Skipped video %s (missing, empty, or >256MB, bytes=%llu)",
                                                                videoFile.c_str(), static_cast<unsigned long long>(fsize));
                                                    }
                                                }
                                            }

                                            StoreMediaSpec overflowImg;
                                            storeResolvedVarsCss = ResolveStoreVarsDataUri(g_state.steamDir, storeVarsCss, &overflowImg);
                                            hasStoreDataBg = HasResolvedStoreDataBg(storeResolvedVarsCss);
                                            if (storeMedia.fileName.empty() && !hasStoreDataBg && !overflowImg.fileName.empty()) {
                                                overflowImg.bgPosition = storeBgPosition;
                                                storeMedia = std::move(overflowImg);
                                            }
                                        } else {
                                            storeVarsCss.clear();
                                            storeResolvedVarsCss.clear();
                                            storeThemeCss.clear();
                                            storeCustomCss.clear();
                                        }
                                        lastStoreHasVisualBg = hasStoreDataBg || !storeMedia.fileName.empty();
                                        cachedStoreInjectKey.clear();
                                        LogInfo("[StaticBridge] Store/Community payload rev='%s' enabled=%d hasVisualBg=%d dataBg=%d streamMedia='%s' isVideo=%d cssLen=%zu resolvedVarsLen=%zu",
                                                lastStoreRev.c_str(), lastStoreEnabled ? 1 : 0, lastStoreHasVisualBg ? 1 : 0, hasStoreDataBg ? 1 : 0,
                                                storeMedia.fileName.c_str(), storeMedia.isVideo ? 1 : 0, storeThemeCss.size(), storeResolvedVarsCss.size());
                                        PushDllStatusAndLog(port, sharedWs, "INFO",
                                            "Store payload rev=" + lastStoreRev + " enabled=" + std::string(lastStoreEnabled ? "1" : "0") +
                                            " visualBg=" + std::string(lastStoreHasVisualBg ? "1" : "0") +
                                            (storeMedia.fileName.empty() ? "" : (" stream=" + storeMedia.fileName)));
                                    }
                                }
                            }
                        }

                        if (pickerId != "0") {
                            if (storePickerCode.empty()) {
                                CdpEvaluateString(port, sharedWs, "window.__steamMhPickerCode || ''", storePickerCode);
                            }
                            bool storeCaptured = false;
                            if (!storePickerCode.empty()) {
                                for (const auto& t : targets) {
                                    if (t.type != "page" || !IsStoreOrCommunityUrl(t.url)) continue;
                                    if (storePickerSent[t.id] == pickerId) {
                                        std::string waiting;
                                        if (CdpEvaluateString(port, t.wsPath,
                                                "(window.__steamMhPicker && window.__steamMhPicker.isWaiting && window.__steamMhPicker.isWaiting()) ? '1' : '0'",
                                                waiting) && waiting == "0") {
                                            storeCaptured = true;
                                            break;
                                        }
                                        continue;
                                    }
                                    std::string pickerJs =
                                        "(function(){try{if(!window.__steamMhPicker){" + storePickerCode +
                                        "}if(window.__steamMhPicker){window.__steamMhPicker.start([window],{storePage:true});}}catch(e){}})();";
                                    if (CdpEvaluateJs(port, t.wsPath, pickerJs)) {
                                        storePickerSent[t.id] = pickerId;
                                        LogInfo("[StaticBridge] Bridged style picker id=%s to '%s'", pickerId.c_str(), t.url.c_str());
                                        PushDllStatusAndLog(port, sharedWs, "INFO", "Bridged style picker id=" + pickerId + " to " + t.url);
                                    } else {
                                        LogInfo("[StaticBridge] Failed to bridge style picker id=%s to '%s'", pickerId.c_str(), t.url.c_str());
                                    }
                                }
                            }
                            if (storeCaptured) {
                                CdpEvaluateJs(port, sharedWs,
                                    "(function(){try{if(window.__steamMhPicker)window.__steamMhPicker.stop();window.__steamMhPickerState={active:false,id:0};}catch(e){}})();");
                                storePickerSent.clear();
                                lastPickerId = "0";
                            } else {
                                lastPickerId = pickerId;
                            }
                        } else if (lastPickerId != "0") {
                            for (const auto& t : targets) {
                                if (t.type != "page" || !IsStoreOrCommunityUrl(t.url)) continue;
                                CdpEvaluateJs(port, t.wsPath,
                                    "(function(){try{if(window.__steamMhPicker&&window.__steamMhPicker.isWaiting&&window.__steamMhPicker.isWaiting()){window.__steamMhPicker.stop();}}catch(e){}})();");
                            }
                            storePickerSent.clear();
                            lastPickerId = "0";
                        }
                    }
                }

                if (!lastStoreRev.empty()) {
                    std::unordered_set<std::string> liveTargetIds;
                    liveTargetIds.reserve(targets.size());
                    for (const auto& t : targets) liveTargetIds.insert(t.id);

                    std::unordered_map<std::string, std::string> nextMap;
                    for (const auto& t : targets) {
                        auto it = staticStoreInjected.find(t.id);
                        if (it != staticStoreInjected.end()) nextMap[t.id] = it->second;
                    }
                    staticStoreInjected.swap(nextMap);

                    for (auto it = storePreloadSessions.begin(); it != storePreloadSessions.end(); ) {
                        if (liveTargetIds.find(it->first) == liveTargetIds.end()) {
                            CdpPreloadClose(it->second);
                            it = storePreloadSessions.erase(it);
                        } else {
                            ++it;
                        }
                    }
                    for (auto it = lastPreloadFailTick.begin(); it != lastPreloadFailTick.end(); ) {
                        if (liveTargetIds.find(it->first) == liveTargetIds.end()) it = lastPreloadFailTick.erase(it);
                        else ++it;
                    }
                    for (auto it = storeCachePendingSince.begin(); it != storeCachePendingSince.end(); ) {
                        if (liveTargetIds.find(it->first) == liveTargetIds.end()) it = storeCachePendingSince.erase(it);
                        else ++it;
                    }

                    std::string desiredInjectKey = lastStoreRev + "|" + (lastStoreEnabled ? "1" : "0") + "|" + storeMedia.key;
                    if (cachedStoreInjectKey != desiredInjectKey) {
                        cachedStoreInjectScript = BuildStoreInjectionScript(
                            lastStoreEnabled, lastStoreRev, storeResolvedVarsCss, storeThemeCss, storeCustomCss,
                            lastStoreHasVisualBg, !storeMedia.fileName.empty(), storeMedia.isVideo,
                            storeBgPosition, storeScrimsJson, storeMedia.key);
                        cachedStoreInjectKey = desiredInjectKey;
                    }

                    for (const auto& t : targets) {
                        if (t.type != "page" || !IsStoreOrCommunityUrl(t.url)) continue;

                        // Register/update persistent document-start preload script so in-tab navigations apply with 0ms flash.
                        if (lastStoreEnabled) {
                            auto& sess = storePreloadSessions[t.id];
                            if (sess.rev != cachedStoreInjectKey || !sess.IsOpen()) {
                                uint64_t nowTick = GetTickCount64();
                                auto fit = lastPreloadFailTick.find(t.id);
                                if (fit == lastPreloadFailTick.end() || nowTick - fit->second > 15000) {
                                    if (CdpPreloadSetScript(port, t.wsPath, sess, cachedStoreInjectScript)) {
                                        sess.rev = cachedStoreInjectKey;
                                        lastPreloadFailTick.erase(t.id);
                                        LogInfo("[StaticBridge] Registered preload rev='%s' on '%s'", lastStoreRev.c_str(), t.url.c_str());
                                    } else {
                                        lastPreloadFailTick[t.id] = nowTick;
                                        LogInfo("[StaticBridge] Failed to register preload rev='%s' on '%s'", lastStoreRev.c_str(), t.url.c_str());
                                    }
                                }
                            }
                        } else {
                            auto pit = storePreloadSessions.find(t.id);
                            if (pit != storePreloadSessions.end()) {
                                CdpPreloadSetScript(port, t.wsPath, pit->second, "");
                                storePreloadSessions.erase(pit);
                            }
                        }

                        std::string key = lastStoreRev + ":" + t.url + (lastStoreEnabled ? ":1" : ":0");
                        auto it = staticStoreInjected.find(t.id);
                        bool needCssInject = (it == staticStoreInjected.end() || it->second != key);
                        std::string loadedMediaKey;
                        std::string cacheState;
                        if (lastStoreEnabled) {
                            std::string currentState;
                            if (CdpEvaluateString(port, t.wsPath,
                                    "document.documentElement ? ((document.documentElement.getAttribute('data-smh-rev') || '') + '|' + (document.getElementById('smh-bg-layer') ? '1' : '0') + '|' + (window.__smhStoreMediaLoadedKey || '') + '|' + (window.__smhStoreMediaCacheState || '')) : ''",
                                    currentState)) {
                                size_t s1 = currentState.find('|');
                                size_t s2 = (s1 == std::string::npos) ? std::string::npos : currentState.find('|', s1 + 1);
                                size_t s3 = (s2 == std::string::npos) ? std::string::npos : currentState.find('|', s2 + 1);
                                std::string curRev = (s1 == std::string::npos) ? currentState : currentState.substr(0, s1);
                                std::string curHasBg = (s1 == std::string::npos || s2 == std::string::npos) ? "" : currentState.substr(s1 + 1, s2 - s1 - 1);
                                loadedMediaKey = (s2 == std::string::npos) ? "" : (s3 == std::string::npos ? currentState.substr(s2 + 1) : currentState.substr(s2 + 1, s3 - s2 - 1));
                                cacheState = (s3 == std::string::npos) ? "" : currentState.substr(s3 + 1);
                                std::string expectedHasBg = lastStoreHasVisualBg ? "1" : "0";
                                if (curRev == lastStoreRev && curHasBg == expectedHasBg) {
                                    // Preload script (or previous injection) already applied this revision cleanly.
                                    needCssInject = false;
                                    staticStoreInjected[t.id] = key;
                                } else {
                                    needCssInject = true;
                                }
                            } else {
                                needCssInject = true;
                            }
                        }

                        bool justInjected = false;
                        if (needCssInject) {
                            if (CdpEvaluateJs(port, t.wsPath, cachedStoreInjectScript)) {
                                staticStoreInjected[t.id] = key;
                                lastInjectFailTick.erase(t.id);
                                justInjected = true;
                                LogInfo("[StaticBridge] %s rev='%s' on '%s'",
                                        lastStoreEnabled ? "Injected" : "Cleared",
                                        lastStoreRev.c_str(), t.url.c_str());
                                PushDllStatusAndLog(port, sharedWs, "INFO",
                                    std::string(lastStoreEnabled ? "Injected" : "Cleared") + " rev=" + lastStoreRev + " on " + t.url);
                            } else {
                                uint64_t nowTick = GetTickCount64();
                                if (nowTick - lastInjectFailTick[t.id] > 15000) {
                                    lastInjectFailTick[t.id] = nowTick;
                                    LogInfo("[StaticBridge] Failed to inject rev='%s' on '%s' (scriptLen=%zu)",
                                            lastStoreRev.c_str(), t.url.c_str(), cachedStoreInjectScript.size());
                                    PushDllStatusAndLog(port, sharedWs, "WARN",
                                        "Failed to inject rev=" + lastStoreRev + " on " + t.url);
                                }
                                continue;
                            }
                        }

                        if (lastStoreEnabled && !storeMedia.fileName.empty() && loadedMediaKey != storeMedia.key) {
                            uint64_t nowTick = GetTickCount64();
                            if (justInjected) {
                                // Give the page's local IndexedDB lookup one tick (~250ms) before streaming over CDP.
                                storeCachePendingSince[t.id] = nowTick;
                                continue;
                            }
                            if (cacheState == "hit") {
                                storeCachePendingSince.erase(t.id);
                                continue;
                            }
                            if (cacheState == "pending") {
                                auto pit = storeCachePendingSince.find(t.id);
                                if (pit == storeCachePendingSince.end()) {
                                    storeCachePendingSince[t.id] = nowTick;
                                    continue;
                                }
                                if (nowTick - pit->second < 2500) {
                                    continue;
                                }
                            }
                            storeCachePendingSince.erase(t.id);

                            if (lastMediaFailTick[t.id] != 0 && nowTick - lastMediaFailTick[t.id] < 15000) {
                                continue;
                            }
                            bool launch = false;
                            {
                                std::lock_guard<std::mutex> lk(activeMediaMu);
                                if (activeMediaTargets.find(t.id) == activeMediaTargets.end()) {
                                    activeMediaTargets.insert(t.id);
                                    launch = true;
                                }
                            }
                            if (launch) {
                                StoreMediaSpec spec = storeMedia;
                                std::string targetId = t.id;
                                std::string targetWs = t.wsPath;
                                std::string targetUrl = t.url;
                                std::string sharedWsCopy = sharedWs;
                                activeMediaThreads.fetch_add(1);
                                std::thread([port, targetId, targetWs, targetUrl, sharedWsCopy, spec,
                                             &activeMediaMu, &activeMediaTargets, &lastMediaFailTick, &activeMediaThreads]() {
                                    LogInfo("[Media] Streaming %s (%llu bytes, video=%d) -> '%s'",
                                            spec.fileName.c_str(), static_cast<unsigned long long>(spec.fileSize),
                                            spec.isVideo ? 1 : 0, targetUrl.c_str());
                                    bool streamOk = CdpStreamStoreMedia(
                                        port, targetWs, spec.fullPath, spec.fileName, spec.fileSize,
                                        spec.mime, spec.isVideo, spec.key, spec.bgPosition);
                                    {
                                        std::lock_guard<std::mutex> lk(activeMediaMu);
                                        activeMediaTargets.erase(targetId);
                                        if (streamOk) lastMediaFailTick.erase(targetId);
                                        else lastMediaFailTick[targetId] = GetTickCount64();
                                    }
                                    LogInfo("[Media] Stream %s for %s -> '%s'",
                                            streamOk ? "OK" : "FAILED", spec.fileName.c_str(), targetUrl.c_str());
                                    if (!sharedWsCopy.empty()) {
                                        PushDllStatusAndLog(port, sharedWsCopy, streamOk ? "INFO" : "WARN",
                                            std::string("Store media stream ") + (streamOk ? "ok: " : "failed: ") + spec.fileName);
                                    }
                                    activeMediaThreads.fetch_sub(1);
                                }).detach();
                            }
                        } else {
                            storeCachePendingSince.erase(t.id);
                        }
                    }
                }
            }

            if (!bootLogPushed) {
                Sleep(40);
            } else {
                for (int i = 0; i < 5 && !g_state.stopRequested.load(); ++i) {
                    Sleep(50);
                }
            }
            continue;
        }

        ActivePackInfo pack = ResolveActivePack();
        ThemeConfig freshCfg = LoadThemeConfig(pack);
        uint64_t fp = ComputeThemeFingerprint(pack, freshCfg);
        if (revision == 0 || fp != lastFingerprint) {
            lastFingerprint = fp;
            ++revision;
            cfg = freshCfg;

            ReadFirstExisting(pack.packDir + L"\\theme.css", g_state.themeDir + L"\\theme.css", themeCss);
            ReadFirstExisting(pack.packDir + L"\\custom.css", g_state.themeDir + L"\\custom.css", customCss);
            ReadFirstExisting(pack.packDir + L"\\theme_runtime.js", g_state.themeDir + L"\\theme_runtime.js", runtimeJs);

            wp = SyncedWallpapers{};
            wp.mainSlot     = SyncWallpaperToSteamUi(ResolveBgPath(pack, cfg.mainBackground),     L"main",     revision);
            wp.friendsSlot  = SyncWallpaperToSteamUi(ResolveBgPath(pack, cfg.friendsBackground),  L"friends",  revision);
            wp.chatSlot     = SyncWallpaperToSteamUi(ResolveBgPath(pack, cfg.chatBackground),     L"chat",     revision);
            wp.loginSlot    = SyncWallpaperToSteamUi(ResolveBgPath(pack, cfg.loginBackground),    L"login",    revision);
            wp.settingsSlot = SyncWallpaperToSteamUi(ResolveBgPath(pack, cfg.settingsBackground), L"settings", revision);
            wp.overlaySlot  = SyncWallpaperToSteamUi(ResolveBgPath(pack, cfg.overlayBackground),  L"overlay",  revision);
            varsCss = BuildVariablesCss(cfg, wp);

            LogInfo("[Theme] Loaded rev=%u pack='%s' enabled=%d accent=%s mainBg=%s video=%s",
                    revision, pack.packName.empty() ? "default" : pack.packName.c_str(),
                    cfg.enabled ? 1 : 0, cfg.accentColor.c_str(),
                    wp.mainSlot.cssUrl.c_str(), wp.mainSlot.videoUrl.c_str());
        }

        std::vector<CdpTarget> targets;
        if (CdpListTargets(port, targets)) {
            std::unordered_map<std::string, uint32_t> nextMap;
            for (const auto& t : targets) {
                auto it = injectedTargets.find(t.id);
                if (it != injectedTargets.end()) {
                    nextMap[t.id] = it->second;
                }
            }
            injectedTargets.swap(nextMap);

            for (const auto& t : targets) {
                TargetKind kind = ClassifyTarget(t, cfg);
                if (kind == TargetKind::Ignore) continue;

                auto it = injectedTargets.find(t.id);
                if (it != injectedTargets.end() && it->second == revision) {
                    continue;
                }

                std::string script = BuildInjectionScript(
                    cfg, kind, wp, varsCss, themeCss, customCss, runtimeJs, revision);
                if (CdpEvaluateJs(port, t.wsPath, script)) {
                    injectedTargets[t.id] = revision;
                    LogInfo("[CDP] Injected rev=%u (%s) into '%s'",
                            revision, KindToCssClass(kind), t.title.c_str());
                }
            }
        }

        for (int i = 0; i < 10 && !g_state.stopRequested.load(); ++i) {
            Sleep(100);
        }
    }

    closeAllPreloadSessions();
    for (int i = 0; i < 30 && activeMediaThreads.load() > 0; ++i) {
        Sleep(50);
    }
    LogInfo("[Worker] Theme worker exiting cleanly.");
}

} // namespace steam_mh
