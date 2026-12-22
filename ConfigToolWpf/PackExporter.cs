using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SteamMhConfigTool;

public static class PackExporter
{
    public static readonly string[] VideoExts = [".mp4", ".webm", ".mov", ".m4v", ".ogv"];

    public static bool IsMedia(string file)
    {
        var ext = Path.GetExtension(file).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".svg" || VideoExts.Contains(ext);
    }

    public static string Asset(string name)
    {
        using var stream = typeof(PackExporter).Assembly.GetManifestResourceStream("Backdrop." + name)
            ?? throw new InvalidDataException($"制作器缺少内置资源 {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string ResolveMedia(string root, string pack, string setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return "";
        if (!IsMedia(setting) || Path.GetFileName(setting) != setting) return "";
        string[] candidates = [
            Path.Combine(pack, "backgrounds", setting), Path.Combine(pack, setting),
            Path.Combine(root, "backgrounds", setting)
        ];
        return candidates.FirstOrDefault(File.Exists) ?? "";
    }

    internal static string Bootstrap() => Asset("style_picker.js") + "\n;\n" + Asset("static_bootstrap.js");

    internal static string StylePath(string name)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16].ToLowerInvariant();
        return $"styles/override-{id}.css";
    }

    public static string Export(string steamDir, string root, string[] names, string defaultPack, string destination,
        bool includeEntry = false, bool includeInstaller = false, string? installerSourcePath = null,
        string? versionDllSourcePath = null, bool includeGuide = false)
    {
        if (!names.Contains(defaultPack) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new ArgumentException("请勾选默认美化包，并确保包名不重复。");
        if (IsWithin(destination, steamDir) || IsWithin(destination, root))
            throw new IOException("请选择 Steam 和草稿目录以外的导出位置，例如桌面。");

        string rev = Guid.NewGuid().ToString("N");
        var (html, version) = includeEntry ? ModePatchManager.ReadTemplate(steamDir, rev) : ("", "");
        var media = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string MediaName(string source)
        {
            if (!media.TryGetValue(source, out string? file))
                media[source] = file = $"bg-{media.Count + 1}{Path.GetExtension(source).ToLowerInvariant()}";
            return $"{file}?v={rev}";
        }
        // Validate all media before creating the output folder.
        var packs = names.Select(name => BuildPack(root, name, MediaName)).ToArray();

        string title = names.Length == 1 ? defaultPack : $"{names.Length}款合集";
        string format = includeEntry ? $"CL{version}" : "独立样式";
        string folder = Path.Combine(destination, $"SteamBackdrop-{title}-{format}-{rev[..8]}");
        if (Directory.Exists(folder)) throw new IOException("导出目录已存在，请重试。");
        string ui = Path.Combine(folder, "steamui");
        string assets = Path.Combine(ui, "steam_mh_static");
        string backgrounds = Path.Combine(assets, "media");
        Directory.CreateDirectory(backgrounds);
        foreach (var (source, file) in media)
            File.Copy(source, Path.Combine(backgrounds, file));
        Directory.CreateDirectory(Path.Combine(assets, "styles"));
        foreach (var pack in packs)
            File.WriteAllText(Path.Combine(assets, pack["styleFile"]!.ToString()), pack["customCss"]!.ToString());
        File.WriteAllText(Path.Combine(assets, "bootstrap.js"), Bootstrap());
        File.WriteAllText(Path.Combine(assets, "theme_runtime.js"), Asset("theme_runtime.js"));
        File.WriteAllText(Path.Combine(assets, "bundle.json"),
            JsonSerializer.Serialize(new { rev, defaultPack, enabled = true, liveUpdates = true, packs }));
        File.WriteAllText(Path.Combine(assets, "revision.json"), JsonSerializer.Serialize(new { rev }));
        // Write the entry point last, so a failed copy cannot yield a usable-looking patch.
        if (includeEntry) File.WriteAllText(Path.Combine(ui, "index.html"), html);
        bool hasDll = false;
        if (includeInstaller)
        {
            string? src = installerSourcePath ?? Environment.ProcessPath;
            if (!string.IsNullOrEmpty(src) && File.Exists(src))
                File.Copy(src, Path.Combine(folder, "美化包安装器.exe"), overwrite: true);
            hasDll = ModePatchManager.CopyBundledVersionDll(
                Path.Combine(folder, "loader", "version.dll"),
                explicitPath: versionDllSourcePath);
        }
        if (includeGuide || includeInstaller)
        {
            File.WriteAllText(Path.Combine(folder, "安装说明.txt"),
                BuildInstallGuide(names, defaultPack, includeEntry, includeInstaller, hasDll, version),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        AppLogger.Info("Export",
            $"Exported folder={folder} packs=[{string.Join(",", names)}] default='{defaultPack}' " +
            $"entry={includeEntry} installer={includeInstaller} hasDll={hasDll} guide={includeGuide}");
        return folder;
    }

    public static string BuildInstallGuide(string[] names, string defaultPack, bool includeEntry,
        bool includeInstaller, bool hasDll, string version)
    {
        string packList = string.Join("、", names.Select(n => n == defaultPack ? $"{n}（默认）" : n));
        string clNote = includeEntry && !string.IsNullOrEmpty(version)
            ? $"（本包附带 steamui\\index.html，仅适用于 CL{version} 同版本 Steam）"
            : "（本包为独立样式包，不含 steamui\\index.html，手动覆盖前需 Steam 已有美化入口）";
        string autoSection = includeInstaller
            ? $"""
              【方式一：一键自动安装（推荐）】
              1. 双击本目录下的「美化包安装器.exe」。
              2. 确认目标 Steam 目录（若未自动识别，点「浏览…」选择包含 steam.exe 的目录）。
              3. 在「安装模式」中选择：
                 - 方案 A：version.dll 模式（完整，含社区与商店）—— 随 Steam 启动与退出、零多余后台软件；无需修改 index.html、无需 -noverifyfiles 快捷方式，直接从官方 Steam 启动，更新校验不失效，同时美化 store.steampowered.com 与 steamcommunity.com{(hasDll ? "（本包已内置 loader\\version.dll）" : "（需自备 loader\\version.dll）")}。
                 - 方案 B：零 DLL 补丁模式（仅客户端与下拉菜单）—— 零 DLL 文件，需使用 -noverifyfiles 快捷方式启动，商店/社区网页保持 Steam 原版深色。
              4. 方案 B 建议勾选「导入后自动创建桌面 Steam (美化版) 快捷方式（-noverifyfiles）」；方案 A 无需勾选，直接用官方 Steam 启动即可。
              5. 点击「一键导入 Steam」—— 自动合并到现有美化清单，同名主题更新，其他已安装主题全部保留！
              6. 首次安装、升级加载器或切换方案 A/B 后，完全退出并重开一次 Steam 即可生效。

              """
            : "";
        string dllManualStep = hasDll
            ? "3. （可选，启用方案 A 商店与社区网页美化）将本目录下的 loader\\version.dll 复制到 Steam 根目录（与 steam.exe 同级）。若想保持零 DLL（方案 B），跳过此步即可。"
            : "3. （可选，启用方案 A 商店与社区网页美化）从发布页下载 version.dll 放到 Steam 根目录（与 steam.exe 同级）。若想保持零 DLL（方案 B），跳过此步即可。";
        string entryManualStep = includeEntry
            ? $"2. 将本目录下的 steamui 文件夹复制到 Steam 根目录（与 steam.exe 同级），合并目录并替换同名文件（含 index.html，仅限 CL{version} 同版本客户端）。"
            : "2. 将本目录下的 steamui 文件夹复制到 Steam 根目录（与 steam.exe 同级），合并目录并替换同名文件。\n   ※ 注意：手动复制会替换 Steam 现有的美化包清单（bundle.json），仅保留本包内的主题；如需叠加保留旧主题，请使用「美化包安装器.exe」或 SteamBackdrop 的「快速导入 Steam」。";

        return $"""
            SteamBackdrop 美化包安装说明
            ================================
            包含主题：{packList}
            包格式：{clNote}

            {autoSection}【方式二：纯手动安装教程】
            1. 完全退出 Steam（右键右下角系统托盘 Steam 图标 → 退出 Steam），并提前备份原有的 steamui\index.html 与 steamui\steam_mh_static\（若有）。
            {entryManualStep}
            {dllManualStep}
            4. 防止 Steam 启动校验覆盖美化入口：
               右键桌面 Steam 快捷方式 → 属性 → 在「目标」路径末尾加一个空格和 -noverifyfiles
               示例："C:\Program Files (x86)\Steam\steam.exe" -noverifyfiles
               （也可直接运行「美化包安装器.exe」点「创建桌面快捷方式」自动生成。）
            5. 启动 Steam，在主窗口顶部中央点击「美化包」下拉栏，即可随时切换主题或点「恢复原版」。

            【卸载方法】
            - 临时停用：在 Steam 主窗口顶部「美化包」菜单点击「恢复原版」。
            - 彻底卸载：打开「美化包安装器.exe」或 SteamBackdrop 主程序，点击「卸载美化…」；
              - 卸载选中主题：仅移除指定主题并保留其他主题及共享素材；
              - 卸载全部美化：需先完全退出 Steam，自动剥离 index.html 加载标签并归档静态文件到 %LOCALAPPDATA%\SteamBackdrop\backups\。
              - 若之前启用了方案 A，也可在安装器中改选方案 B 或手动删除 Steam 根目录下的 version.dll。

            【常见问题】
            - Steam 更新后美化失效：Steam 大版本更新可能恢复 steamui\index.html；请使用 -noverifyfiles 快捷方式启动，或在更新后重新运行一次「美化包安装器.exe」导入。
            - 商店/社区网页仍是深色：零 DLL 模式（方案 B）受浏览器同源限制无法注入网页正文；切换到方案 A（version.dll）并完全重启一次 Steam 即可。
            - 为什么不要把 version.dll 放在安装器同目录：本包将其放在 loader\version.dll，避免 Windows 加载到安装器自身；请勿随意移到美化包安装器.exe 旁边。
            - 安装失败或美化未生效怎么排查：点击「美化包安装器.exe」右上角「导出日志…」一键打包日志（含安装器日志 installer.log、软件日志与 Steam 运行日志）；或在 Steam 顶栏点击「美化包 → 日志」查看实时加载日志。
            """;
    }

    internal static JsonObject BuildPack(string root, string name, Func<string, string> mediaName, ThemeConfigData? cfg = null)
    {
        if (name != Path.GetFileName(name) || string.IsNullOrWhiteSpace(name) || name.EndsWith('.'))
            throw new InvalidDataException($"无效的美化包名 {name}");
        var dir = Path.Combine(root, "packs", name);
        cfg ??= ReadConfig(dir);

        (string Css, string Video) Slot(string value)
        {
            if (cfg.overridesOnly || string.IsNullOrWhiteSpace(value)) return ("none", "");
            string src = ResolveMedia(root, dir, value);
            if (src.Length == 0)
                throw new InvalidDataException($"「{name}」找不到可用的壁纸 {value}，请先在制作器中重新选择。");
            string ext = Path.GetExtension(src).ToLowerInvariant();
            string url = $"https://steamloopback.host/steam_mh_static/media/{mediaName(src)}";
            return VideoExts.Contains(ext) ? ("none", url) : ($"url(\"{url}\")", "");
        }

        var main = Slot(cfg.mainBackground);
        var store = string.IsNullOrWhiteSpace(cfg.storeBackground) ? main : Slot(cfg.storeBackground);
        var friends = string.IsNullOrWhiteSpace(cfg.friendsBackground) ? main : Slot(cfg.friendsBackground);
        var chat = string.IsNullOrWhiteSpace(cfg.chatBackground) ? friends : Slot(cfg.chatBackground);
        var login = string.IsNullOrWhiteSpace(cfg.loginBackground) ? main : Slot(cfg.loginBackground);
        var loading = string.IsNullOrWhiteSpace(cfg.loadingBackground) ? login : Slot(cfg.loadingBackground);
        var settings = string.IsNullOrWhiteSpace(cfg.settingsBackground) ? main : Slot(cfg.settingsBackground);
        var overlay = string.IsNullOrWhiteSpace(cfg.overlayBackground) ? main : Slot(cfg.overlayBackground);

        string animUrl = "";
        bool animIsVideo = false;
        if (!cfg.overridesOnly &&
            string.Equals(cfg.loadingAnimType, "custom", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(cfg.loadingAnimMedia))
        {
            string animSrc = ResolveMedia(root, dir, cfg.loadingAnimMedia);
            if (!string.IsNullOrEmpty(animSrc))
            {
                string animExt = Path.GetExtension(animSrc).ToLowerInvariant();
                animIsVideo = VideoExts.Contains(animExt);
                animUrl = $"https://steamloopback.host/steam_mh_static/media/{mediaName(animSrc)}";
            }
        }

        Dictionary<string, List<ViewportScrim>>? scrimsOut = null;
        if (!cfg.overridesOnly && cfg.pageScrims != null)
        {
            var filtered = cfg.pageScrims
                .Where(kv => kv.Value != null && kv.Value.Count > 0)
                .ToDictionary(kv => kv.Key.ToLowerInvariant(), kv => kv.Value);
            if (filtered.Count > 0) scrimsOut = filtered;
        }

        string theme = Path.Combine(dir, "theme.css");
        var effects = EffectFiles.Load(dir);
        return JsonSerializer.SerializeToNode(new {
            name, cfg.themeFriends, cfg.themeStore, cfg.overridesOnly, styleFile = StylePath(name), cfg.bgPosition,
            hideWhatsNew = !cfg.overridesOnly && cfg.hideWhatsNew,
            transparentSidebar = !cfg.overridesOnly && cfg.transparentSidebar,
            varsCss = cfg.overridesOnly ? "" : BuildVariablesCss(cfg, main.Css, friends.Css, chat.Css, login.Css, settings.Css, overlay.Css, store.Css, loading.Css),
            themeCss = cfg.overridesOnly ? "" : File.Exists(theme) ? File.ReadAllText(theme) : Asset("theme.css"),
            customCss = EffectFiles.Css(effects), effectsHtml = EffectFiles.Frame(effects),
            scrims = scrimsOut,
            loadingAnim = cfg.overridesOnly ? null : new {
                type = string.IsNullOrWhiteSpace(cfg.loadingAnimType) ? "default" : cfg.loadingAnimType.ToLowerInvariant(),
                url = animUrl,
                isVideo = animIsVideo,
                sizePx = Math.Clamp(cfg.loadingAnimSizePx, 32, 240),
                speedMs = Math.Clamp(cfg.loadingAnimSpeedMs, 400, 3000),
                color = cfg.EffectiveLoadingAnimColor(),
                global = cfg.loadingAnimGlobal
            },
            videos = new { main = main.Video, store = store.Video, friends = friends.Video, chat = chat.Video,
                           login = login.Video, loading = loading.Video, settings = settings.Video, overlay = overlay.Video }
        })!.AsObject();
    }

    private static bool IsWithin(string path, string directory)
    {
        if (string.IsNullOrEmpty(directory)) return false;
        string relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(@"..\");
    }

    public static ThemeConfigData ReadConfig(string pack)
    {
        try
        {
            return JsonSerializer.Deserialize<ThemeConfigData>(File.ReadAllText(Path.Combine(pack, "config.json")),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new JsonException();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new InvalidDataException($"无法读取「{Path.GetFileName(pack)}」的 config.json。{ex.Message}", ex);
        }
    }

    public static string BuildVariablesCss(
        ThemeConfigData cfg, string mainBg, string frBg, string chBg, string lgBg, string stBg, string ovBg, string storeBg = "none", string loadingBg = "none")
    {
        static string FmtAlpha(int pct) => (Math.Clamp(pct, 0, 100) / 100.0).ToString("0.00", CultureInfo.InvariantCulture);
        static string FmtScale(int blurPx) => blurPx > 0 ? "1.04" : "1";
        static string FmtBgFilter(int blurPx) => blurPx > 0 ? $"blur({blurPx}px)" : "none";
        static string FmtBgTransform(int blurPx) => blurPx > 0 ? "scale(1.04)" : "none";
        static string FmtBackdrop(int blurPx, int saturatePct) => blurPx > 0 ? $"blur({blurPx}px) saturate({saturatePct}%)" : "none";

        string rgb = HexToRgbTuple(cfg.accentColor);
        int gd = Math.Clamp(cfg.globalDarkness, 0, 85);
        int mainBgBlur = Math.Clamp(cfg.mainBgBlurPx, 0, 20);
        int sa = Math.Clamp(cfg.sidebarOpacity, 0, 90);
        int glBlur = Math.Clamp(cfg.gameListBlurPx, 0, 30);
        int ma = Math.Clamp(cfg.mainContentDarkness, 0, 90);
        int mcBlur = Math.Clamp(cfg.mainContentBlurPx, 0, 30);
        int ha = cfg.EffectiveHeaderOpacity();
        int hBlur = cfg.EffectiveHeaderBlurPx();
        int borderPct = Math.Clamp(cfg.borderGlowOpacity, 0, 100);
        int radius = Math.Clamp(cfg.panelRadiusPx, 0, 16);

        int storeBgDark = cfg.EffectiveStoreBgDarkness();
        int storeBgBlur = cfg.EffectiveStoreBgBlurPx();
        int storeHeaderAlpha = cfg.EffectiveStoreHeaderOpacity();
        int storeAlpha = Math.Clamp(cfg.storeOpacity, 0, 95);
        int storeBlur = cfg.EffectiveStoreBlurPx();

        int frBgDark = cfg.EffectiveFriendsBgDarkness();
        int frBgBlur = cfg.EffectiveFriendsBgBlurPx();
        int frHeaderAlpha = cfg.EffectiveFriendsHeaderOpacity();
        int frPanelAlpha = cfg.EffectiveFriendsPanelOpacity();
        int frBlur = cfg.EffectiveFriendsBlurPx();

        int chBgDark = cfg.EffectiveChatBgDarkness();
        int chBgBlur = cfg.EffectiveChatBgBlurPx();
        int chHeaderAlpha = cfg.EffectiveChatHeaderOpacity();
        int chPanelAlpha = cfg.EffectiveChatPanelOpacity();
        int chBlur = cfg.EffectiveChatBlurPx();
        int chInputAlpha = cfg.EffectiveChatInputOpacity();
        int chMsgAlpha = cfg.EffectiveChatMsgOpacity();
        int chMsgBlur = cfg.EffectiveChatMsgBlurPx();

        int lgBgDark = cfg.EffectiveLoginBgDarkness();
        int lgBgBlur = cfg.EffectiveLoginBgBlurPx();
        int lgPanelAlpha = cfg.EffectiveLoginPanelOpacity();
        int lgPanelBlur = cfg.EffectiveLoginPanelBlurPx();
        int lgInputAlpha = cfg.EffectiveLoginInputOpacity();
        int ldBgDark = cfg.EffectiveLoadingBgDarkness();
        int ldBgBlur = cfg.EffectiveLoadingBgBlurPx();
        int loaderSize = Math.Clamp(cfg.loadingAnimSizePx, 32, 240);
        int loaderSpeed = Math.Clamp(cfg.loadingAnimSpeedMs, 400, 3000);
        string loaderColor = cfg.EffectiveLoadingAnimColor();

        int stBgDark = cfg.EffectiveSettingsBgDarkness();
        int stBgBlur = cfg.EffectiveSettingsBgBlurPx();
        int stSidebarAlpha = cfg.EffectiveSettingsSidebarOpacity();
        int stPanelAlpha = cfg.EffectiveSettingsPanelOpacity();
        int stBlur = cfg.EffectiveSettingsBlurPx();

        int ovBgDark = cfg.EffectiveOverlayBgDarkness();
        int ovBgBlur = cfg.EffectiveOverlayBgBlurPx();
        int ovPanelAlpha = cfg.EffectiveOverlayPanelOpacity();
        int ovBlur = cfg.EffectiveOverlayBlurPx();
        int ovBarAlpha = cfg.EffectiveOverlayBarOpacity();

        return
            ":root {\n" +
            $"  --smh-bg-main: {mainBg};\n" +
            $"  --smh-bg-store: {storeBg};\n" +
            $"  --smh-bg-friends: {frBg};\n" +
            $"  --smh-bg-chat: {chBg};\n" +
            $"  --smh-bg-login: {lgBg};\n" +
            $"  --smh-bg-loading: {loadingBg};\n" +
            $"  --smh-bg-settings: {stBg};\n" +
            $"  --smh-bg-overlay: {ovBg};\n" +
            $"  --smh-bg-position: {(string.IsNullOrWhiteSpace(cfg.bgPosition) ? "center center" : cfg.bgPosition)};\n" +
            $"  --smh-accent: {cfg.accentColor};\n" +
            $"  --smh-accent-hover: {cfg.accentHover};\n" +
            $"  --smh-accent-rgb: {rgb};\n" +
            $"  --smh-global-alpha: {FmtAlpha(gd)};\n" +
            $"  --smh-page-scrim: {FmtAlpha(gd)};\n" +
            $"  --smh-page-bg-blur: {mainBgBlur}px;\n" +
            $"  --smh-page-bg-scale: {FmtScale(mainBgBlur)};\n" +
            $"  --smh-page-bg-filter: {FmtBgFilter(mainBgBlur)};\n" +
            $"  --smh-page-bg-transform: {FmtBgTransform(mainBgBlur)};\n" +
            $"  --smh-sidebar-alpha: {FmtAlpha(sa)};\n" +
            $"  --smh-maincontent-alpha: {FmtAlpha(ma)};\n" +
            $"  --smh-store-header-alpha: {FmtAlpha(storeHeaderAlpha)};\n" +
            $"  --smh-store-alpha: {FmtAlpha(storeAlpha)};\n" +
            $"  --smh-store-blur: {storeBlur}px;\n" +
            $"  --smh-header-alpha: {FmtAlpha(ha)};\n" +
            $"  --smh-header-blur: {hBlur}px;\n" +
            $"  --smh-header-backdrop: {FmtBackdrop(hBlur, 118)};\n" +
            $"  --smh-gamelist-blur: {glBlur}px;\n" +
            $"  --smh-gamelist-backdrop: {FmtBackdrop(glBlur, 118)};\n" +
            $"  --smh-maincontent-blur: {mcBlur}px;\n" +
            $"  --smh-maincontent-backdrop: {FmtBackdrop(mcBlur, 120)};\n" +
            $"  --smh-login-panel-backdrop: {FmtBackdrop(lgPanelBlur, 115)};\n" +
            $"  --smh-border-alpha: {FmtAlpha(borderPct)};\n" +
            $"  --smh-radius: {radius}px;\n" +
            $"  --smh-input-alpha: {FmtAlpha(52)};\n" +
            $"  --smh-chat-msg-alpha: {FmtAlpha(chMsgAlpha)};\n" +
            $"  --smh-chat-msg-blur: {chMsgBlur}px;\n" +
            $"  --smh-chat-msg-backdrop: {FmtBackdrop(chMsgBlur, 120)};\n" +
            $"  --smh-font-family: {cfg.fontFamily};\n" +
            $"  --smh-font-size: {Math.Clamp(cfg.fontSize, 11, 20)}px;\n" +
            $"  --smh-loader-size: {loaderSize}px;\n" +
            $"  --smh-loader-speed: {loaderSpeed}ms;\n" +
            $"  --smh-loader-color: {loaderColor};\n" +
            "}\n" +
            "html.smh-main {\n" +
            $"  --smh-page-scrim: {FmtAlpha(gd)};\n" +
            $"  --smh-page-bg-blur: {mainBgBlur}px;\n" +
            $"  --smh-page-bg-scale: {FmtScale(mainBgBlur)};\n" +
            $"  --smh-page-bg-filter: {FmtBgFilter(mainBgBlur)};\n" +
            $"  --smh-page-bg-transform: {FmtBgTransform(mainBgBlur)};\n" +
            $"  --smh-header-alpha: {FmtAlpha(ha)};\n" +
            $"  --smh-header-blur: {hBlur}px;\n" +
            $"  --smh-header-backdrop: {FmtBackdrop(hBlur, 118)};\n" +
            $"  --smh-sidebar-alpha: {FmtAlpha(sa)};\n" +
            $"  --smh-gamelist-blur: {glBlur}px;\n" +
            $"  --smh-gamelist-backdrop: {FmtBackdrop(glBlur, 118)};\n" +
            $"  --smh-maincontent-alpha: {FmtAlpha(ma)};\n" +
            $"  --smh-maincontent-blur: {mcBlur}px;\n" +
            $"  --smh-maincontent-backdrop: {FmtBackdrop(mcBlur, 120)};\n" +
            "}\n" +
            "html.smh-store {\n" +
            $"  --smh-page-scrim: {FmtAlpha(storeBgDark)};\n" +
            $"  --smh-page-bg-blur: {storeBgBlur}px;\n" +
            $"  --smh-page-bg-scale: {FmtScale(storeBgBlur)};\n" +
            $"  --smh-page-bg-filter: {FmtBgFilter(storeBgBlur)};\n" +
            $"  --smh-page-bg-transform: {FmtBgTransform(storeBgBlur)};\n" +
            $"  --smh-store-header-alpha: {FmtAlpha(storeHeaderAlpha)};\n" +
            $"  --smh-store-alpha: {FmtAlpha(storeAlpha)};\n" +
            $"  --smh-store-blur: {storeBlur}px;\n" +
            "}\n" +
            "html.smh-friends {\n" +
            $"  --smh-page-scrim: {FmtAlpha(frBgDark)};\n" +
            $"  --smh-page-bg-blur: {frBgBlur}px;\n" +
            $"  --smh-page-bg-scale: {FmtScale(frBgBlur)};\n" +
            $"  --smh-page-bg-filter: {FmtBgFilter(frBgBlur)};\n" +
            $"  --smh-page-bg-transform: {FmtBgTransform(frBgBlur)};\n" +
            $"  --smh-header-alpha: {FmtAlpha(frHeaderAlpha)};\n" +
            $"  --smh-maincontent-alpha: {FmtAlpha(frPanelAlpha)};\n" +
            $"  --smh-maincontent-blur: {frBlur}px;\n" +
            $"  --smh-maincontent-backdrop: {FmtBackdrop(frBlur, 120)};\n" +
            $"  --smh-chat-msg-alpha: {FmtAlpha(chMsgAlpha)};\n" +
            $"  --smh-chat-msg-blur: {chMsgBlur}px;\n" +
            $"  --smh-chat-msg-backdrop: {FmtBackdrop(chMsgBlur, 120)};\n" +
            "}\n" +
            "html.smh-chat {\n" +
            $"  --smh-page-scrim: {FmtAlpha(chBgDark)};\n" +
            $"  --smh-page-bg-blur: {chBgBlur}px;\n" +
            $"  --smh-page-bg-scale: {FmtScale(chBgBlur)};\n" +
            $"  --smh-page-bg-filter: {FmtBgFilter(chBgBlur)};\n" +
            $"  --smh-page-bg-transform: {FmtBgTransform(chBgBlur)};\n" +
            $"  --smh-header-alpha: {FmtAlpha(chHeaderAlpha)};\n" +
            $"  --smh-header-backdrop: {FmtBackdrop(chBlur, 118)};\n" +
            $"  --smh-maincontent-alpha: {FmtAlpha(chPanelAlpha)};\n" +
            $"  --smh-maincontent-blur: {chBlur}px;\n" +
            $"  --smh-maincontent-backdrop: {FmtBackdrop(chBlur, 120)};\n" +
            $"  --smh-input-alpha: {FmtAlpha(chInputAlpha)};\n" +
            $"  --smh-chat-msg-alpha: {FmtAlpha(chMsgAlpha)};\n" +
            $"  --smh-chat-msg-blur: {chMsgBlur}px;\n" +
            $"  --smh-chat-msg-backdrop: {FmtBackdrop(chMsgBlur, 120)};\n" +
            "}\n" +
            "html.smh-login {\n" +
            $"  --smh-page-scrim: {FmtAlpha(lgBgDark)};\n" +
            $"  --smh-page-bg-blur: {lgBgBlur}px;\n" +
            $"  --smh-page-bg-scale: {FmtScale(lgBgBlur)};\n" +
            $"  --smh-page-bg-filter: {FmtBgFilter(lgBgBlur)};\n" +
            $"  --smh-page-bg-transform: {FmtBgTransform(lgBgBlur)};\n" +
            $"  --smh-login-panel-alpha: {FmtAlpha(lgPanelAlpha)};\n" +
            $"  --smh-login-panel-blur: {lgPanelBlur}px;\n" +
            $"  --smh-login-panel-backdrop: {FmtBackdrop(lgPanelBlur, 115)};\n" +
            $"  --smh-input-alpha: {FmtAlpha(lgInputAlpha)};\n" +
            "}\n" +
            "html.smh-loading-active {\n" +
            $"  --smh-page-scrim: {FmtAlpha(ldBgDark)};\n" +
            $"  --smh-page-bg-blur: {ldBgBlur}px;\n" +
            $"  --smh-page-bg-scale: {FmtScale(ldBgBlur)};\n" +
            $"  --smh-page-bg-filter: {FmtBgFilter(ldBgBlur)};\n" +
            $"  --smh-page-bg-transform: {FmtBgTransform(ldBgBlur)};\n" +
            "}\n" +
            "html.smh-settings {\n" +
            $"  --smh-page-scrim: {FmtAlpha(stBgDark)};\n" +
            $"  --smh-page-bg-blur: {stBgBlur}px;\n" +
            $"  --smh-page-bg-scale: {FmtScale(stBgBlur)};\n" +
            $"  --smh-page-bg-filter: {FmtBgFilter(stBgBlur)};\n" +
            $"  --smh-page-bg-transform: {FmtBgTransform(stBgBlur)};\n" +
            $"  --smh-sidebar-alpha: {FmtAlpha(stSidebarAlpha)};\n" +
            $"  --smh-maincontent-alpha: {FmtAlpha(stPanelAlpha)};\n" +
            $"  --smh-maincontent-blur: {stBlur}px;\n" +
            $"  --smh-maincontent-backdrop: {FmtBackdrop(stBlur, 120)};\n" +
            "}\n" +
            "html.smh-overlay {\n" +
            $"  --smh-page-scrim: {FmtAlpha(ovBgDark)};\n" +
            $"  --smh-page-bg-blur: {ovBgBlur}px;\n" +
            $"  --smh-page-bg-scale: {FmtScale(ovBgBlur)};\n" +
            $"  --smh-page-bg-filter: {FmtBgFilter(ovBgBlur)};\n" +
            $"  --smh-page-bg-transform: {FmtBgTransform(ovBgBlur)};\n" +
            $"  --smh-header-alpha: {FmtAlpha(ovBarAlpha)};\n" +
            $"  --smh-maincontent-alpha: {FmtAlpha(ovPanelAlpha)};\n" +
            $"  --smh-maincontent-blur: {ovBlur}px;\n" +
            $"  --smh-maincontent-backdrop: {FmtBackdrop(ovBlur, 120)};\n" +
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
}
