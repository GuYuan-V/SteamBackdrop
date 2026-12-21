#include "theme_engine.h"
#include "cdp_client.h"
#include "iat_hook.h"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <unordered_map>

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

std::string ResolveStoreVarsDataUri(const std::wstring& steamDir, const std::string& varsCss) {
    static const std::string kPrefix = "https://steamloopback.host/steam_mh_static/media/";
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

        bool safeName = !fileName.empty() &&
                        fileName.find('/') == std::string::npos &&
                        fileName.find('\\') == std::string::npos &&
                        fileName.find("..") == std::string::npos;
        if (!safeName) {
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
            std::string raw;
            if (ReadFileBinaryLimited(fullPath, 8 * 1024 * 1024, raw)) {
                dataUri = "data:" + mime + ";base64," + Base64Encode(raw);
                LogInfo("[Media] Resolved %s -> dataUri (rawBytes=%zu, uriLen=%zu)",
                        fileName.c_str(), raw.size(), dataUri.size());
            } else {
                LogInfo("[Media] Skipped %s (missing, unreadable, empty, or >8MB)", fileName.c_str());
            }
        } else {
            LogInfo("[Media] Skipped %s (unsupported ext='%s')", fileName.c_str(), extLow.c_str());
        }
        cache[fileName] = dataUri;
        result.append(dataUri.empty() ? fullUrl : dataUri);
        cursor = urlEnd;
    }
    return result;
}

std::string BuildStoreInjectionScript(bool enabled,
                                      const std::string& rev,
                                      const std::string& varsCss,
                                      const std::string& themeCss,
                                      const std::string& customCss) {
    if (!enabled) {
        return
            "(function(){"
            "['steam-mh-vars','steam-mh-theme','steam-mh-custom'].forEach(function(id){"
            "  var el=document.getElementById(id); if(el) el.remove();"
            "});"
            "var bg=document.getElementById('smh-bg-layer'); if(bg) bg.remove();"
            "if(document.documentElement){"
            "  document.documentElement.classList.remove('smh-enabled','smh-main','smh-friends','smh-chat','smh-login','smh-settings','smh-overlay','smh-store','smh-store-bg','smh-hide-whatsnew','smh-transparent-sidebar');"
            "  document.documentElement.removeAttribute('data-smh-rev');"
            "}"
            "})();";
    }

    bool hasStoreDataBg = varsCss.find("--smh-bg-store: url(\"data:image/") != std::string::npos ||
                          varsCss.find("--smh-bg-main: url(\"data:image/") != std::string::npos;

    std::string js;
    js.reserve(varsCss.size() + themeCss.size() + customCss.size() + 1280);
    js += "(function(){\n";
    js += "try {\n";
    js += "  var root = document.documentElement;\n";
    js += "  if (!root || !document.head) return;\n";
    js += "  root.classList.remove('smh-main','smh-friends','smh-chat','smh-login','smh-settings','smh-overlay');\n";
    js += "  root.classList.add('smh-enabled', 'smh-store');\n";
    js += "  root.classList.toggle('smh-store-bg', " + std::string(hasStoreDataBg ? "true" : "false") + ");\n";
    js += "  root.setAttribute('data-smh-rev', \"" + JsonEscape(rev) + "\");\n";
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
    if (hasStoreDataBg) {
        js += "  if (document.body && !document.getElementById('smh-bg-layer')) {\n";
        js += "    var bg = document.createElement('div');\n";
        js += "    bg.id = 'smh-bg-layer';\n";
        js += "    bg.setAttribute('aria-hidden', 'true');\n";
        js += "    document.body.insertBefore(bg, document.body.firstChild);\n";
        js += "  }\n";
    } else {
        js += "  var oldBg = document.getElementById('smh-bg-layer'); if (oldBg) oldBg.remove();\n";
    }
    js += "} catch(e) {}\n";
    js += "})();";
    return js;
}

void PushDllStatusAndLog(uint16_t port, const std::string& sharedWs, const char* level, const std::string& msg) {
    if (sharedWs.empty()) return;
    std::string status = "方案 A (version.dll, CDP 127.0.0.1:" + std::to_string(port) +
                         ", 日志: " + WideToUtf8(g_state.themeDir + L"\\steam_mh.log") + ")";
    std::string js = "(function(){try{window.__steamMhDllStatus=\"" + JsonEscape(status) + "\";";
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
    std::string lastStoreRev;
    bool lastStoreEnabled = false;
    std::string storeVarsCss, storeResolvedVarsCss, storeThemeCss, storeCustomCss;
    std::string lastPickerId = "0";
    std::string storePickerCode;
    uint32_t statusPushedEpoch = 0;
    int rehookCountdown = 5;

    while (!g_state.stopRequested.load()) {
        if (rehookCountdown > 0 && g_state.cdpPort.load() == 0) {
            HookLoadedSteamModules();
            --rehookCountdown;
        }

        uint16_t port = g_state.cdpPort.load();
        if (port == 0) {
            Sleep(250);
            continue;
        }

        uint32_t epoch = g_state.cefEpoch.load();
        if (epoch != lastEpoch) {
            lastEpoch = epoch;
            injectedTargets.clear();
            staticStoreInjected.clear();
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
                    if (statusPushedEpoch != epoch) {
                        statusPushedEpoch = epoch;
                        PushDllStatusAndLog(port, sharedWs, "INFO",
                            "version.dll attached CDP 127.0.0.1:" + std::to_string(port));
                    }

                    // In 方案 A (version.dll mode), Steam's index.html may be completely unmodified
                    // (or restored by a Steam update/verify). Load bootstrap.js via same-origin script tag.
                    std::string bootState;
                    if (CdpEvaluateString(port, sharedWs,
                            "document.head ? ((window.__steamMhStaticBooted || document.getElementById('steam-mh-cdp-boot')) ? '1' : '0') : 'wait'",
                            bootState) && bootState == "0") {
                        const char* injectLoader =
                            "(function(){"
                            "if(window.__steamMhStaticBooted||document.getElementById('steam-mh-cdp-boot'))return;"
                            "var s=document.createElement('script');"
                            "s.id='steam-mh-cdp-boot';"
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
                            if (rev != lastStoreRev || enabled != lastStoreEnabled) {
                                lastStoreRev = rev;
                                lastStoreEnabled = enabled;
                                bool hasStoreDataBg = false;
                                if (enabled) {
                                    ReadFlatJsonField(payloadJson, "varsCss", storeVarsCss, dummyBool, false);
                                    ReadFlatJsonField(payloadJson, "themeCss", storeThemeCss, dummyBool, false);
                                    ReadFlatJsonField(payloadJson, "customCss", storeCustomCss, dummyBool, false);
                                    storeResolvedVarsCss = ResolveStoreVarsDataUri(g_state.steamDir, storeVarsCss);
                                    hasStoreDataBg = storeResolvedVarsCss.find("--smh-bg-store: url(\"data:image/") != std::string::npos ||
                                                     storeResolvedVarsCss.find("--smh-bg-main: url(\"data:image/") != std::string::npos;
                                } else {
                                    storeVarsCss.clear();
                                    storeResolvedVarsCss.clear();
                                    storeThemeCss.clear();
                                    storeCustomCss.clear();
                                }
                                LogInfo("[StaticBridge] Store/Community payload rev='%s' enabled=%d hasStoreDataBg=%d cssLen=%zu resolvedVarsLen=%zu",
                                        lastStoreRev.c_str(), lastStoreEnabled ? 1 : 0, hasStoreDataBg ? 1 : 0, storeThemeCss.size(), storeResolvedVarsCss.size());
                                PushDllStatusAndLog(port, sharedWs, "INFO",
                                    "Store payload rev=" + lastStoreRev + " enabled=" + std::string(lastStoreEnabled ? "1" : "0") +
                                    " hasStoreDataBg=" + std::string(hasStoreDataBg ? "1" : "0"));
                            }
                        }
                    }

                    std::string pickerId = "0";
                    if (CdpEvaluateString(port, sharedWs,
                            "window.__steamMhPickerState ? (window.__steamMhPickerState.active ? String(window.__steamMhPickerState.id) : '0') : '0'",
                            pickerId)) {
                        if (pickerId != "0" && !pickerId.empty()) {
                            if (storePickerCode.empty()) {
                                CdpEvaluateString(port, sharedWs, "window.__steamMhPickerCode || ''", storePickerCode);
                            }
                            if (!storePickerCode.empty()) {
                                for (const auto& t : targets) {
                                    if (t.type != "page" || !IsStoreOrCommunityUrl(t.url)) continue;
                                    if (storePickerSent[t.id] == pickerId) continue;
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
                        } else if (lastPickerId != "0") {
                            for (const auto& t : targets) {
                                if (t.type != "page" || !IsStoreOrCommunityUrl(t.url)) continue;
                                CdpEvaluateJs(port, t.wsPath,
                                    "(function(){try{if(window.__steamMhPicker&&window.__steamMhPicker.isWaiting&&window.__steamMhPicker.isWaiting()){window.__steamMhPicker.stop();}}catch(e){}})();");
                            }
                            storePickerSent.clear();
                        }
                        lastPickerId = pickerId.empty() ? "0" : pickerId;
                    }
                }

                if (!lastStoreRev.empty()) {
                    std::unordered_map<std::string, std::string> nextMap;
                    for (const auto& t : targets) {
                        auto it = staticStoreInjected.find(t.id);
                        if (it != staticStoreInjected.end()) nextMap[t.id] = it->second;
                    }
                    staticStoreInjected.swap(nextMap);

                    for (const auto& t : targets) {
                        if (t.type != "page" || !IsStoreOrCommunityUrl(t.url)) continue;
                        std::string key = lastStoreRev + ":" + t.url + (lastStoreEnabled ? ":1" : ":0");
                        auto it = staticStoreInjected.find(t.id);
                        if (it != staticStoreInjected.end() && it->second == key) {
                            if (!lastStoreEnabled) continue;
                            // Detect F5 reload inside an unchanged URL tab.
                            std::string currentRev;
                            if (CdpEvaluateString(port, t.wsPath,
                                    "document.documentElement ? (document.documentElement.getAttribute('data-smh-rev') || '') : ''",
                                    currentRev) && currentRev == lastStoreRev) {
                                continue;
                            }
                        }

                        std::string script = BuildStoreInjectionScript(
                            lastStoreEnabled, lastStoreRev, storeResolvedVarsCss, storeThemeCss, storeCustomCss);
                        if (CdpEvaluateJs(port, t.wsPath, script)) {
                            staticStoreInjected[t.id] = key;
                            LogInfo("[StaticBridge] %s rev='%s' on '%s'",
                                    lastStoreEnabled ? "Injected" : "Cleared",
                                    lastStoreRev.c_str(), t.url.c_str());
                            PushDllStatusAndLog(port, sharedWs, "INFO",
                                std::string(lastStoreEnabled ? "Injected" : "Cleared") + " rev=" + lastStoreRev + " on " + t.url);
                        } else {
                            LogInfo("[StaticBridge] Failed to inject rev='%s' on '%s' (scriptLen=%zu)",
                                    lastStoreRev.c_str(), t.url.c_str(), script.size());
                            PushDllStatusAndLog(port, sharedWs, "WARN",
                                "Failed to inject rev=" + lastStoreRev + " on " + t.url);
                        }
                    }
                }
            }

            for (int i = 0; i < 10 && !g_state.stopRequested.load(); ++i) {
                Sleep(100);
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

    LogInfo("[Worker] Theme worker exiting cleanly.");
}

void PushDllStatusAndLog(uint16_t port, const std::string& sharedWs, const char* level, const std::string& msg) {
    if (sharedWs.empty()) return;
    std::string status = "方案 A (version.dll, CDP 127.0.0.1:" + std::to_string(port) +
                         ", 日志: " + WideToUtf8(g_state.themeDir + L"\\steam_mh.log") + ")";
    std::string js = "(function(){try{window.__steamMhDllStatus=\"" + JsonEscape(status) + "\";";
    if (!msg.empty()) {
        js += "if(window.__steamMhLog)window.__steamMhLog(\"" + JsonEscape(level ? level : "INFO") +
              "\",\"dll\",\"" + JsonEscape(msg) + "\");";
    }
    js += "}catch(e){}})();";
    CdpEvaluateJs(port, sharedWs, js);
}

} // namespace steam_mh
