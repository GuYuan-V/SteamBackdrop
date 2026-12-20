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
        bool includeEntry = false, bool includeInstaller = false, string? installerSourcePath = null)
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
        if (includeInstaller)
        {
            string? src = installerSourcePath ?? Environment.ProcessPath;
            if (!string.IsNullOrEmpty(src) && File.Exists(src))
                File.Copy(src, Path.Combine(folder, "美化包安装器.exe"), overwrite: true);
        }
        return folder;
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
        var friends = string.IsNullOrWhiteSpace(cfg.friendsBackground) ? main : Slot(cfg.friendsBackground);
        var chat = string.IsNullOrWhiteSpace(cfg.chatBackground) ? friends : Slot(cfg.chatBackground);
        var login = string.IsNullOrWhiteSpace(cfg.loginBackground) ? main : Slot(cfg.loginBackground);
        var settings = string.IsNullOrWhiteSpace(cfg.settingsBackground) ? main : Slot(cfg.settingsBackground);
        var overlay = string.IsNullOrWhiteSpace(cfg.overlayBackground) ? main : Slot(cfg.overlayBackground);
        string theme = Path.Combine(dir, "theme.css");
        var effects = EffectFiles.Load(dir);
        return JsonSerializer.SerializeToNode(new {
            name, cfg.themeFriends, cfg.overridesOnly, styleFile = StylePath(name), cfg.bgPosition,
            hideWhatsNew = !cfg.overridesOnly && cfg.hideWhatsNew,
            transparentSidebar = !cfg.overridesOnly && cfg.transparentSidebar,
            varsCss = cfg.overridesOnly ? "" : BuildVariablesCss(cfg, main.Css, friends.Css, chat.Css, login.Css, settings.Css, overlay.Css),
            themeCss = cfg.overridesOnly ? "" : File.Exists(theme) ? File.ReadAllText(theme) : Asset("theme.css"),
            customCss = EffectFiles.Css(effects), effectsHtml = EffectFiles.Frame(effects),
            videos = new { main = main.Video, friends = friends.Video, chat = chat.Video,
                           login = login.Video, settings = settings.Video, overlay = overlay.Video }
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

    internal static string BuildVariablesCss(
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
            $"  --smh-global-alpha: {ga.ToString("0.00", CultureInfo.InvariantCulture)};\n" +
            $"  --smh-sidebar-alpha: {sa.ToString("0.00", CultureInfo.InvariantCulture)};\n" +
            $"  --smh-maincontent-alpha: {ma.ToString("0.00", CultureInfo.InvariantCulture)};\n" +
            $"  --smh-header-alpha: {ha.ToString("0.00", CultureInfo.InvariantCulture)};\n" +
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
}
