using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SteamMhConfigTool;

public static class PackWorkspace
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const string LightThemeSidecar = ".light-theme.sha256";
    private static readonly HashSet<string> KnownBuiltinLightThemeHashes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ce024888cf1d91b208fe422e089593964a84ec0be09604cbdb59723b8e0d0e43",
        "653cb9d3d6229712839f711a2c6aa23ecd33f189051a7c2436114a784bbf7420",
        "1feb2417deda72ff1a583e0ad02610cc29f3a692cc54832ff538fb2c01610566",
        "87faaea094076b8f2a487ae07a046eba3013452d40a5c5b3516aa953d8e6f6c2",
        "643c450ffaab7936120f13e062e44b6da4132e2d38ffe6afd3fe11c21f3db8bc"
    };

    private static string NormalizedSha256(string text)
    {
        string normalized = text.Replace("\r\n", "\n");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
    }

    private static void UpgradeBuiltinLightThemes(string packsDir)
    {
        if (!Directory.Exists(packsDir)) return;
        string latest = PackExporter.Asset("light_theme.css");
        string latestHash = NormalizedSha256(latest);
        foreach (string packDir in Directory.EnumerateDirectories(packsDir))
        {
            string effectsDir = Path.Combine(packDir, "effects");
            string cssPath = Path.Combine(effectsDir, "light-theme.css");
            if (!File.Exists(cssPath)) continue;
            try
            {
                string current = File.ReadAllText(cssPath);
                string currentHash = NormalizedSha256(current);
                string sidecarPath = Path.Combine(effectsDir, LightThemeSidecar);
                if (string.Equals(currentHash, latestHash, StringComparison.OrdinalIgnoreCase))
                {
                    if (!File.Exists(sidecarPath) || !string.Equals(File.ReadAllText(sidecarPath).Trim(), latestHash, StringComparison.OrdinalIgnoreCase))
                        EffectFiles.AtomicWrite(sidecarPath, latestHash);
                    continue;
                }
                string recordedHash = File.Exists(sidecarPath) ? File.ReadAllText(sidecarPath).Trim() : "";
                bool isUnmodifiedBuiltin = KnownBuiltinLightThemeHashes.Contains(currentHash) ||
                    (!string.IsNullOrEmpty(recordedHash) && string.Equals(currentHash, recordedHash, StringComparison.OrdinalIgnoreCase));
                if (!isUnmodifiedBuiltin) continue;
                EffectFiles.Save(packDir, "effects/light-theme.css", latest);
                EffectFiles.AtomicWrite(sidecarPath, latestHash);
                AppLogger.Info("Workspace", $"Upgraded unmodified builtin light-theme.css in {Path.GetFileName(packDir)} ({currentHash[..8]} -> {latestHash[..8]})");
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Workspace", $"Failed to inspect/upgrade light-theme.css in {packDir}", ex);
            }
        }
    }

    // The installed legacy packs are input only, never the editor's working files.
    public static string Initialize(string root, string steamDir)
    {
        string packs = Path.Combine(root, "packs");
        string backgrounds = Path.Combine(root, "backgrounds");
        Directory.CreateDirectory(packs);
        Directory.CreateDirectory(backgrounds);
        string image = Path.Combine(backgrounds, "default_backdrop.svg");
        if (!File.Exists(image)) File.WriteAllText(image, PackExporter.Asset("default_backdrop.svg"));
        string lightImage = Path.Combine(backgrounds, "light_backdrop.svg");
        if (!File.Exists(lightImage)) File.WriteAllText(lightImage, PackExporter.Asset("light_backdrop.svg"));

        string last = Path.Combine(root, "last-pack.txt");
        bool HasDrafts() => Directory.EnumerateDirectories(packs)
            .Any(dir => File.Exists(Path.Combine(dir, "config.json")));
        if (HasDrafts())
        {
            UpgradeBuiltinLightThemes(packs);
            return File.Exists(last) ? File.ReadAllText(last) : "亮色主题";
        }

        string selected = "亮色主题";
        string legacy = Path.Combine(steamDir, "steam_mh");
        string oldPacks = Path.Combine(legacy, "packs");
        if (steamDir.Length > 0 && Directory.Exists(oldPacks))
        {
            foreach (var dir in Directory.GetDirectories(oldPacks))
            {
                if (File.Exists(Path.Combine(dir, "config.json")))
                {
                    try { CopyPack(legacy, dir, Path.Combine(packs, Path.GetFileName(dir))); }
                    catch (Exception ex) { AppLogger.Warn("Workspace", $"Skipped corrupt legacy pack dir={dir}", ex); }
                }
            }
            string active = Path.Combine(legacy, "active.json");
            if (File.Exists(active))
            {
                try
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(active));
                    if (json.RootElement.ValueKind == JsonValueKind.Object &&
                        json.RootElement.TryGetProperty("activePack", out var pack) && pack.ValueKind == JsonValueKind.String)
                        selected = pack.GetString()!;
                }
                catch (JsonException) { /* Allow opening the drafts without a legacy selection. */ }
            }
        }
        if (!HasDrafts())
        {
            selected = "亮色主题";
            string initial = Path.Combine(packs, selected);
            if (steamDir.Length > 0 && File.Exists(Path.Combine(legacy, "config.json")))
                CopyPack(legacy, legacy, initial);
            else
            {
                Create(initial, new() {
                    preset = "cyber-blue",
                    mainBackground = "light_backdrop.svg",
                    accentColor = "#0969da",
                    accentHover = "#218bff",
                    globalDarkness = 0,
                    gameListBlurPx = 10,
                    sidebarOpacity = 88,
                    mainContentBlurPx = 12,
                    mainContentDarkness = 86,
                    storeOpacity = 86,
                    themeFriends = true,
                    themeStore = true,
                    transparentSidebar = true
                });
                string lightCss = PackExporter.Asset("light_theme.css");
                EffectFiles.Save(initial, "effects/light-theme.css", lightCss);
                EffectFiles.AtomicWrite(Path.Combine(initial, "effects", LightThemeSidecar), NormalizedSha256(lightCss));
            }
        }
        UpgradeBuiltinLightThemes(packs);
        File.WriteAllText(last, selected);
        return selected;
    }

    public static void Create(string dir, ThemeConfigData config)
    {
        Directory.CreateDirectory(Path.Combine(dir, "backgrounds"));
        File.WriteAllText(Path.Combine(dir, "custom.css"), PackExporter.Asset("custom.css"));
        Save(dir, config);
    }

    public static void Save(string dir, ThemeConfigData config)
        => File.WriteAllText(Path.Combine(dir, "config.json"), JsonSerializer.Serialize(config, JsonOptions));

    public static void CopyPack(string sourceRoot, string source, string destination)
    {
        var cfg = PackExporter.ReadConfig(source);
        string media = Path.Combine(destination, "backgrounds");
        Directory.CreateDirectory(media);
        foreach (var file in new[] { "custom.css", "theme.css" })
        {
            string path = Path.Combine(source, file);
            if (File.Exists(path)) File.Copy(path, Path.Combine(destination, file));
        }
        foreach (var (relative, text) in EffectFiles.Load(source))
            if (relative.StartsWith("effects/")) EffectFiles.Save(destination, relative, text);
        // Bring referenced media into the draft, including legacy shared or absolute paths.
        var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string CopySlot(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string path = Path.IsPathFullyQualified(value) ? value : PackExporter.ResolveMedia(sourceRoot, source, value);
            if (!File.Exists(path) || !PackExporter.IsMedia(path)) return value;
            if (!copied.TryGetValue(path, out var name))
                copied[path] = name = ImportMedia(path, media);
            return name;
        }
        cfg.mainBackground = CopySlot(cfg.mainBackground);
        cfg.storeBackground = CopySlot(cfg.storeBackground);
        cfg.friendsBackground = CopySlot(cfg.friendsBackground);
        cfg.chatBackground = CopySlot(cfg.chatBackground);
        cfg.loginBackground = CopySlot(cfg.loginBackground);
        cfg.settingsBackground = CopySlot(cfg.settingsBackground);
        cfg.overlayBackground = CopySlot(cfg.overlayBackground);
        Save(destination, cfg);
    }

    public static string ImportMedia(string source, string media)
    {
        Directory.CreateDirectory(media);
        string name = Path.GetFileName(source);
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(Path.Combine(media, name)), StringComparison.OrdinalIgnoreCase))
            return name;
        for (int i = 2; File.Exists(Path.Combine(media, name)); i++)
            name = $"{Path.GetFileNameWithoutExtension(source)}-{i}{Path.GetExtension(source)}";
        File.Copy(source, Path.Combine(media, name));
        return name;
    }
}
