#pragma once

#include "common.h"

namespace steam_mh {

struct ThemeConfig {
    bool enabled = true;
    std::string preset = "cyber-teal";
    std::string mainBackground = "default_backdrop.svg";
    std::string friendsBackground = "";
    std::string chatBackground = "";
    std::string loginBackground = "";
    std::string settingsBackground = "";
    std::string overlayBackground = "";
    std::string bgPosition = "center center";
    std::string accentColor = "#39c5bb";
    std::string accentHover = "#5de2d8";
    int globalDarkness = 14;       // 0..85
    int gameListBlurPx = 4;        // 0..30
    int sidebarOpacity = 34;       // 0..90
    int mainContentBlurPx = 10;    // 0..30
    int mainContentDarkness = 38;  // 0..90
    std::string fontFamily = "Microsoft YaHei UI, Segoe UI, sans-serif";
    int fontSize = 14;
    bool themeFriends = true;
    bool themeStore = false;
    bool hideWhatsNew = false;
    bool transparentSidebar = true;
};

void RunThemeWorkerLoop();

} // namespace steam_mh
