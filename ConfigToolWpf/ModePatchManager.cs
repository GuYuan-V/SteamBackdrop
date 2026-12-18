using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SteamMhConfigTool;

public sealed class HtmlPatchCheckResult
{
    public bool IndexExists { get; set; }
    public bool IsPatched { get; set; }
    public string CurrentClstamp { get; set; } = "";
}

public static class ModePatchManager
{
    public const string PatchTag = "<script src=\"/steam_mh_static/bootstrap.js\"></script><!-- STEAM-MH-STATIC -->";
    public const string PatchMarker = "<!-- STEAM-MH-STATIC -->";

    private static readonly string[] VideoExts = { ".mp4", ".webm", ".mov", ".m4v", ".ogv" };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string DetectSteamDir(string fallbackBaseDir)
    {
        try
        {
            using var k1 = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var p = k1?.GetValue("SteamPath") as string;
            if (string.IsNullOrWhiteSpace(p))
            {
                using var k2 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
                p = k2?.GetValue("InstallPath") as string;
            }
            if (!string.IsNullOrWhiteSpace(p))
            {
                p = p.Replace('/', '\\').TrimEnd('\\');
                if (File.Exists(Path.Combine(p, "steam.exe"))) return p;
            }
        }
        catch { }

        string? parent = Directory.GetParent(fallbackBaseDir)?.FullName;
        if (parent != null && File.Exists(Path.Combine(parent, "steam.exe")))
        {
            return parent;
        }
        return "";
    }

    public static HtmlPatchCheckResult CheckIndexHtmlPatch(string steamDir)
    {
        var res = new HtmlPatchCheckResult();
        if (string.IsNullOrEmpty(steamDir)) return res;

        string idxPath = Path.Combine(steamDir, "steamui", "index.html");
        if (!File.Exists(idxPath)) return res;

        res.IndexExists = true;
        string html = File.ReadAllText(idxPath);
        res.IsPatched = html.Contains(PatchMarker, StringComparison.Ordinal) &&
                        html.Contains("/steam_mh_static/bootstrap.js", StringComparison.Ordinal);

        var m = Regex.Match(html, @"CLSTAMP\s*=\s*""([^""]+)""");
        if (m.Success) res.CurrentClstamp = m.Groups[1].Value;
        return res;
    }

    public static void EnableCefDebugFile(string steamDir)
    {
        if (string.IsNullOrEmpty(steamDir) || !Directory.Exists(steamDir)) return;
        try
        {
            string flagPath = Path.Combine(steamDir, ".cef-enable-remote-debugging");
            if (!File.Exists(flagPath)) File.WriteAllBytes(flagPath, Array.Empty<byte>());
        }
        catch { }
    }

    public static void DisableCefDebugFile(string steamDir)
    {
        if (string.IsNullOrEmpty(steamDir)) return;
        try
        {
            string flagPath = Path.Combine(steamDir, ".cef-enable-remote-debugging");
            if (File.Exists(flagPath)) File.Delete(flagPath);
        }
        catch { }
    }

    public static (bool ok, string clstamp, string error) PatchIndexHtml(string steamDir)
    {
        string idxPath = Path.Combine(steamDir, "steamui", "index.html");
        if (!File.Exists(idxPath)) return (false, "", "未找到 steamui\\index.html");

        try
        {
            // Enable Steam's official zero-DLL CEF debug file so live preview works on port 8080
            EnableCefDebugFile(steamDir);

            string html = File.ReadAllText(idxPath);
            string bakPath = idxPath + ".steam_mh.bak";
            if (!html.Contains(PatchMarker, StringComparison.Ordinal))
            {
                File.Copy(idxPath, bakPath, true);
                int headEnd = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
                if (headEnd >= 0)
                {
                    html = html.Insert(headEnd, PatchTag);
                }
                else
                {
                    html += "\n" + PatchTag;
                }
                File.WriteAllText(idxPath, html);
            }

            var check = CheckIndexHtmlPatch(steamDir);
            return (check.IsPatched, check.CurrentClstamp, check.IsPatched ? "" : "写入 index.html 失败");
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    public static void UnpatchIndexHtml(string steamDir)
    {
        string idxPath = Path.Combine(steamDir, "steamui", "index.html");
        if (!File.Exists(idxPath)) return;
        try
        {
            string html = File.ReadAllText(idxPath);
            if (html.Contains(PatchMarker, StringComparison.Ordinal))
            {
                html = html.Replace(PatchTag, "", StringComparison.Ordinal);
                html = Regex.Replace(html, @"<script[^>]*steam_mh_static/bootstrap\.js[^>]*></script>\s*", "", RegexOptions.IgnoreCase);
                File.WriteAllText(idxPath, html);
            }
        }
        catch { }
    }

    public static bool WriteStaticBundle(
        string steamDir,
        string themeRootDir,
        string activePackDir,
        string exeDir,
        ThemeConfigData cfg)
    {
        if (string.IsNullOrEmpty(steamDir)) return false;

        string staticDir = Path.Combine(steamDir, "steamui", "steam_mh_static");
        string bgOutDir = Path.Combine(steamDir, "steamui", "steam_mh_bg");
        Directory.CreateDirectory(staticDir);
        Directory.CreateDirectory(bgOutDir);

        // Ensure bootstrap.js and theme_runtime.js are synced into steamui\steam_mh_static
        CopyFirstExisting(new[]
        {
            Path.Combine(themeRootDir, "static_bootstrap.js"),
            Path.Combine(exeDir, "static_bootstrap.js")
        }, Path.Combine(staticDir, "bootstrap.js"));

        CopyFirstExisting(new[]
        {
            Path.Combine(activePackDir, "theme_runtime.js"),
            Path.Combine(themeRootDir, "theme_runtime.js"),
            Path.Combine(exeDir, "theme_runtime.js")
        }, Path.Combine(staticDir, "theme_runtime.js"));

        long rev = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var mainSlot     = SyncBgSlot(bgOutDir, activePackDir, themeRootDir, exeDir, cfg.mainBackground,     "main",     rev);
        var friendsSlot  = SyncBgSlot(bgOutDir, activePackDir, themeRootDir, exeDir, cfg.friendsBackground,  "friends",  rev);
        var chatSlot     = SyncBgSlot(bgOutDir, activePackDir, themeRootDir, exeDir, cfg.chatBackground,     "chat",     rev);
        var loginSlot    = SyncBgSlot(bgOutDir, activePackDir, themeRootDir, exeDir, cfg.loginBackground,    "login",    rev);
        var settingsSlot = SyncBgSlot(bgOutDir, activePackDir, themeRootDir, exeDir, cfg.settingsBackground, "settings", rev);
        var overlaySlot  = SyncBgSlot(bgOutDir, activePackDir, themeRootDir, exeDir, cfg.overlayBackground,  "overlay",  rev);

        var frEff = HasSlot(friendsSlot)  ? friendsSlot  : mainSlot;
        var chEff = HasSlot(chatSlot)     ? chatSlot     : frEff;
        var lgEff = HasSlot(loginSlot)    ? loginSlot    : mainSlot;
        var stEff = HasSlot(settingsSlot) ? settingsSlot : mainSlot;
        var ovEff = HasSlot(overlaySlot)  ? overlaySlot  : mainSlot;

        string varsCss = BuildVariablesCss(cfg, mainSlot.cssUrl, frEff.cssUrl, chEff.cssUrl, lgEff.cssUrl, stEff.cssUrl, ovEff.cssUrl);
        string themeCss = ReadFirstExisting(new[]
        {
            Path.Combine(activePackDir, "theme.css"),
            Path.Combine(themeRootDir, "theme.css"),
            Path.Combine(exeDir, "theme.css")
        });
        string customCss = ReadFirstExisting(new[]
        {
            Path.Combine(activePackDir, "custom.css"),
            Path.Combine(themeRootDir, "custom.css")
        });

        var bundle = new
        {
            rev,
            enabled = cfg.enabled,
            themeFriends = cfg.themeFriends,
            hideWhatsNew = cfg.hideWhatsNew,
            transparentSidebar = cfg.transparentSidebar,
            bgPosition = string.IsNullOrWhiteSpace(cfg.bgPosition) ? "center center" : cfg.bgPosition,
            varsCss,
            themeCss,
            customCss,
            videos = new
            {
                main = mainSlot.videoUrl,
                friends = frEff.videoUrl,
                chat = chEff.videoUrl,
                login = lgEff.videoUrl,
                settings = stEff.videoUrl,
                overlay = ovEff.videoUrl
            }
        };

        File.WriteAllText(Path.Combine(staticDir, "bundle.json"), JsonSerializer.Serialize(bundle));
        return true;
    }

    public static (bool ok, string shortcutPath, string error) CreateDesktopShortcut(string steamDir, string configToolExePath)
    {
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string lnkPath = Path.Combine(desktop, "Steam (美化版).lnk");
            string steamExe = Path.Combine(steamDir, "steam.exe");

            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return (false, "", "无法创建 WScript.Shell COM 对象");

            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = configToolExePath;
            shortcut.Arguments = "--launch-steam";
            shortcut.WorkingDirectory = steamDir;
            shortcut.IconLocation = $"{steamExe},0";
            shortcut.Description = "启动 Steam（index.html 零DLL美化模式，自动检测更新补丁）";
            shortcut.Save();

            return (true, lnkPath, "");
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    public static void StopAllSteamProcesses(string steamDir)
    {
        string[] names = { "steam", "steamwebhelper", "steamerrorreporter", "steamerrorreporter64", "gameoverlayui", "gameoverlayui64" };
        if (Process.GetProcessesByName("steam").Length > 0 && File.Exists(Path.Combine(steamDir, "steam.exe")))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(steamDir, "steam.exe"),
                    Arguments = "-shutdown",
                    UseShellExecute = false
                });
            }
            catch { }
        }

        for (int i = 0; i < 24; i++)
        {
            bool any = names.Any(n => Process.GetProcessesByName(n).Length > 0);
            if (!any) return;
            Thread.Sleep(500);
        }

        foreach (var n in names)
        {
            foreach (var p in Process.GetProcessesByName(n))
            {
                try { p.Kill(); } catch { }
            }
        }
        Thread.Sleep(600);
    }

    public static void LaunchSteam(string steamDir, bool noVerifyFiles)
    {
        string steamExe = Path.Combine(steamDir, "steam.exe");
        if (!File.Exists(steamExe)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = steamExe,
            Arguments = noVerifyFiles ? "-noverifyfiles" : "",
            WorkingDirectory = steamDir,
            UseShellExecute = true
        });
    }

    public static void HandleLaunchSteamCli()
    {
        string exeDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        string steamDir = DetectSteamDir(exeDir);
        if (string.IsNullOrEmpty(steamDir))
        {
            System.Windows.MessageBox.Show(
                "未找到 Steam 安装目录，请先打开 SteamBackdrop 主题配置确认路径。",
                "SteamBackdrop", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }

        string themeRoot = Path.Combine(steamDir, "steam_mh");
        string activePath = Path.Combine(themeRoot, "active.json");
        ActivePackData active = new();
        if (File.Exists(activePath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<ActivePackData>(File.ReadAllText(activePath), JsonOpts);
                if (loaded != null) active = loaded;
            }
            catch { }
        }

        if (!string.Equals(active.mode, "html-patch", StringComparison.OrdinalIgnoreCase))
        {
            LaunchSteam(steamDir, false);
            return;
        }

        // Ensure official zero-DLL preview flag is present before starting Steam
        EnableCefDebugFile(steamDir);

        // Check if Steam update wiped our index.html patch
        var check = CheckIndexHtmlPatch(steamDir);
        bool clChanged = !string.IsNullOrEmpty(active.patchedClstamp) &&
                         !string.IsNullOrEmpty(check.CurrentClstamp) &&
                         active.patchedClstamp != check.CurrentClstamp;

        if (!check.IsPatched || clChanged)
        {
            string reason = !check.IsPatched
                ? "检测到 Steam 客户端已更新或重置了 steamui\\index.html，美化补丁已失效！"
                : $"检测到 Steam 客户端已更新（版本 {active.patchedClstamp} → {check.CurrentClstamp}），建议重新应用美化补丁！";

            var ans = System.Windows.MessageBox.Show(
                $"{reason}\n\n是否立即自动重新打补丁并启动 Steam？",
                "SteamBackdrop 更新提醒",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Information);

            if (ans == System.Windows.MessageBoxResult.Yes)
            {
                string packDir = Path.Combine(themeRoot, "packs", active.activePack);
                if (!Directory.Exists(packDir)) packDir = themeRoot;
                ThemeConfigData cfg = new();
                string cfgPath = Path.Combine(packDir, "config.json");
                if (File.Exists(cfgPath))
                {
                    try
                    {
                        var c = JsonSerializer.Deserialize<ThemeConfigData>(File.ReadAllText(cfgPath), JsonOpts);
                        if (c != null) cfg = c;
                    }
                    catch { }
                }
                cfg.enabled = active.enabled;
                WriteStaticBundle(steamDir, themeRoot, packDir, exeDir, cfg);
                var (ok, cl, err) = PatchIndexHtml(steamDir);
                if (ok)
                {
                    active.patchedClstamp = cl;
                    File.WriteAllText(activePath, JsonSerializer.Serialize(active, JsonOpts));
                }
                else
                {
                    System.Windows.MessageBox.Show(
                        $"重新打补丁失败：{err}\n将以原版方式启动 Steam。",
                        "SteamBackdrop", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                }
            }
        }

        LaunchSteam(steamDir, true);
    }

    private static (string cssUrl, string videoUrl) SyncBgSlot(
        string bgOutDir, string activePackDir, string themeRootDir, string exeDir,
        string bgSetting, string slotName, long rev)
    {
        if (string.IsNullOrWhiteSpace(bgSetting)) return ("none", "");

        string src = "";
        if (Path.IsPathRooted(bgSetting) && File.Exists(bgSetting))
        {
            src = bgSetting;
        }
        else
        {
            string[] cands =
            {
                Path.Combine(activePackDir, "backgrounds", bgSetting),
                Path.Combine(activePackDir, bgSetting),
                Path.Combine(themeRootDir, "backgrounds", bgSetting),
                Path.Combine(themeRootDir, bgSetting),
                Path.Combine(exeDir, "backgrounds", bgSetting)
            };
            src = cands.FirstOrDefault(File.Exists) ?? "";
        }

        if (string.IsNullOrEmpty(src)) return ("none", "");

        string ext = Path.GetExtension(src).ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = ".png";
        string dstName = slotName + ext;
        string dstPath = Path.Combine(bgOutDir, dstName);

        var srcInfo = new FileInfo(src);
        bool same = File.Exists(dstPath) &&
                    new FileInfo(dstPath).Length == srcInfo.Length &&
                    File.GetLastWriteTimeUtc(dstPath) == srcInfo.LastWriteTimeUtc;
        if (!same)
        {
            File.Copy(src, dstPath, true);
        }

        long stamp = File.GetLastWriteTimeUtc(dstPath).Ticks;
        string rawUrl = $"https://steamloopback.host/steam_mh_bg/{dstName}?t={(stamp != 0 ? stamp : rev)}";
        return VideoExts.Contains(ext) ? ("none", rawUrl) : ($"url(\"{rawUrl}\")", "");
    }

    private static bool HasSlot((string cssUrl, string videoUrl) s)
        => !string.IsNullOrEmpty(s.videoUrl) || s.cssUrl != "none";

    private static string BuildVariablesCss(
        ThemeConfigData cfg, string mainBg, string frBg, string chBg, string lgBg, string stBg, string ovBg)
    {
        string rgb = HexToRgbTuple(cfg.accentColor);
        double ga = Math.Clamp(cfg.globalDarkness, 0, 85) / 100.0;
        double sa = Math.Clamp(cfg.sidebarOpacity, 0, 90) / 100.0;
        double ma = Math.Clamp(cfg.mainContentDarkness, 0, 90) / 100.0;
        double ha = Math.Min(0.88, (Math.Clamp(cfg.sidebarOpacity, 0, 90) + 16) / 100.0);

        return
            ":root {\n" +
            $"  --smh-bg-main: {mainBg};\n" +
            $"  --smh-bg-friends: {frBg};\n" +
            $"  --smh-bg-chat: {chBg};\n" +
            $"  --smh-bg-login: {lgBg};\n" +
            $"  --smh-bg-settings: {stBg};\n" +
            $"  --smh-bg-overlay: {ovBg};\n" +
            $"  --smh-bg-position: {(string.IsNullOrWhiteSpace(cfg.bgPosition) ? "center center" : cfg.bgPosition)};\n" +
            $"  --smh-accent: {cfg.accentColor};\n" +
            $"  --smh-accent-hover: {cfg.accentHover};\n" +
            $"  --smh-accent-rgb: {rgb};\n" +
            $"  --smh-global-alpha: {ga:0.00};\n" +
            $"  --smh-sidebar-alpha: {sa:0.00};\n" +
            $"  --smh-maincontent-alpha: {ma:0.00};\n" +
            $"  --smh-header-alpha: {ha:0.00};\n" +
            $"  --smh-gamelist-blur: {Math.Clamp(cfg.gameListBlurPx, 0, 30)}px;\n" +
            $"  --smh-maincontent-blur: {Math.Clamp(cfg.mainContentBlurPx, 0, 30)}px;\n" +
            $"  --smh-font-family: {cfg.fontFamily};\n" +
            $"  --smh-font-size: {Math.Clamp(cfg.fontSize, 11, 20)}px;\n" +
            "}\n";
    }

    private static string HexToRgbTuple(string hex)
    {
        string h = (hex ?? "").Trim().TrimStart('#');
        if (h.Length == 6 &&
            int.TryParse(h[..2], System.Globalization.NumberStyles.HexNumber, null, out int r) &&
            int.TryParse(h.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out int g) &&
            int.TryParse(h.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out int b))
        {
            return $"{r}, {g}, {b}";
        }
        return "57, 197, 187";
    }

    private static void CopyFirstExisting(string[] sources, string dst)
    {
        foreach (var s in sources)
        {
            if (File.Exists(s))
            {
                File.Copy(s, dst, true);
                return;
            }
        }
    }

    private static string ReadFirstExisting(string[] sources)
    {
        foreach (var s in sources)
        {
            if (File.Exists(s)) return File.ReadAllText(s);
        }
        return "";
    }
}
