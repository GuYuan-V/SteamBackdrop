using System.IO;
using System.Text.Json;

namespace SteamMhConfigTool;

public static class PackWorkspace
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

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
            return File.Exists(last) ? File.ReadAllText(last) : "亮色主题";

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
                EffectFiles.Save(initial, "effects/light-theme.css", PackExporter.Asset("light_theme.css"));
            }
        }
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
