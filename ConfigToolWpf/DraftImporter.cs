using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SteamMhConfigTool;

public sealed record DraftImportResult(string[] ImportedNames, string PrimaryName);

public static class DraftImporter
{
    private const long MaxZipBytes = 512L * 1024 * 1024;
    private const long MaxExtractedBytes = 1024L * 1024 * 1024;
    private const int MaxZipEntries = 2000;

    private static readonly Regex CssVarRegex = new(
        @"(--smh-[a-z-]+)\s*:\s*([^;}\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MediaUrlRegex = new(
        @"https://steamloopback\.host/steam_mh_static/media/([^""'\s?)]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FrameScriptRegex = new(
        @"node\.textContent\s*=\s*(""(?:\\.|[^""\\])*"")\s*;\s*document\.body\.appendChild\(node\)",
        RegexOptions.Compiled);

    private static readonly Regex SourceUrlRegex = new(
        @"(?:\r?\n)?//# sourceURL=([^\r\n]+)\s*$",
        RegexOptions.Compiled);

    public static bool CanAcceptDropPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (File.Exists(path))
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            string name = Path.GetFileName(path);
            return ext == ".zip" ||
                   string.Equals(name, "bundle.json", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "config.json", StringComparison.OrdinalIgnoreCase);
        }
        if (Directory.Exists(path))
        {
            return FindBundleFile(path) != null ||
                   File.Exists(Path.Combine(path, "config.json")) ||
                   Directory.EnumerateDirectories(path).Any(d => File.Exists(Path.Combine(d, "config.json")));
        }
        return false;
    }

    public static DraftImportResult ImportFromPath(string sourcePath, string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("请选择要导入的美化包路径。", nameof(sourcePath));

        string full = Path.GetFullPath(sourcePath);
        AppLogger.Info("DraftImport", $"ImportFromPath start source={full}");

        DraftImportResult result;
        if (File.Exists(full))
        {
            string ext = Path.GetExtension(full).ToLowerInvariant();
            string fileName = Path.GetFileName(full);
            if (ext == ".zip")
            {
                result = ImportFromZip(full, workspaceRoot);
            }
            else if (string.Equals(fileName, "bundle.json", StringComparison.OrdinalIgnoreCase))
            {
                result = ImportFromBundleFile(full, workspaceRoot);
            }
            else if (string.Equals(fileName, "config.json", StringComparison.OrdinalIgnoreCase))
            {
                string dir = Path.GetDirectoryName(full)!;
                result = ImportFromConfigDir(dir, workspaceRoot);
            }
            else
            {
                throw new InvalidDataException("不支持的文件类型。请选择 .zip 压缩包、bundle.json、config.json 或美化包文件夹。");
            }
        }
        else if (Directory.Exists(full))
        {
            result = ImportFromDirectory(full, workspaceRoot);
        }
        else
        {
            throw new FileNotFoundException($"找不到要导入的路径：{full}");
        }

        AppLogger.Info("DraftImport",
            $"ImportFromPath done imported=[{string.Join(",", result.ImportedNames)}] primary='{result.PrimaryName}'");
        return result;
    }

    private static DraftImportResult ImportFromZip(string zipPath, string workspaceRoot)
    {
        var fi = new FileInfo(zipPath);
        if (fi.Length > MaxZipBytes)
            throw new InvalidDataException("压缩包超过 512 MB 上限，请先手动解压后选择文件夹导入。");

        string tempDir = Path.Combine(Path.GetTempPath(), "SteamBackdrop-Import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string tempPrefix = Path.GetFullPath(tempDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        try
        {
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                if (archive.Entries.Count > MaxZipEntries)
                    throw new InvalidDataException($"压缩包内文件过多（>{MaxZipEntries}），已拒绝导入。");

                long totalBytes = 0;
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.FullName)) continue;
                    string normalized = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    if (Path.IsPathRooted(normalized))
                        throw new InvalidDataException($"压缩包包含非法绝对路径：{entry.FullName}");

                    string destPath = Path.GetFullPath(Path.Combine(tempDir, normalized));
                    if (!destPath.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(destPath, Path.GetFullPath(tempDir), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"检测到不安全的压缩包路径（已阻止解压）：{entry.FullName}");
                    }

                    if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                    {
                        Directory.CreateDirectory(destPath);
                        continue;
                    }

                    totalBytes += entry.Length;
                    if (totalBytes > MaxExtractedBytes)
                        throw new InvalidDataException("压缩包解压后体积超过 1 GB 上限，已拒绝导入。");

                    Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                    entry.ExtractToFile(destPath, overwrite: true);
                }
            }

            return ImportFromDirectory(tempDir, workspaceRoot);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static DraftImportResult ImportFromDirectory(string dir, string workspaceRoot)
    {
        string? bundlePath = FindBundleFile(dir);
        if (bundlePath != null)
            return ImportFromBundleFile(bundlePath, workspaceRoot);

        if (File.Exists(Path.Combine(dir, "config.json")))
            return ImportFromConfigDir(dir, workspaceRoot);

        var subConfigDirs = Directory.GetDirectories(dir)
            .Where(sub => File.Exists(Path.Combine(sub, "config.json")))
            .OrderBy(sub => sub, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (subConfigDirs.Length > 0)
        {
            var imported = new List<string>();
            foreach (var sub in subConfigDirs)
            {
                var r = ImportFromConfigDir(sub, workspaceRoot, parentRoot: dir);
                imported.AddRange(r.ImportedNames);
            }
            return new DraftImportResult(imported.ToArray(), imported[0]);
        }

        // Single wrapper directory containing a config dir
        var subDirs = Directory.GetDirectories(dir);
        if (subDirs.Length == 1)
        {
            var nested = subDirs[0];
            if (FindBundleFile(nested) is string nestedBundle)
                return ImportFromBundleFile(nestedBundle, workspaceRoot);
            if (File.Exists(Path.Combine(nested, "config.json")))
                return ImportFromConfigDir(nested, workspaceRoot);
        }

        throw new InvalidDataException(
            "未在所选目录找到可导入的美化包。\n" +
            @"支持格式：导出的美化包文件夹（含 steamui\steam_mh_static\bundle.json）、.zip 压缩包、bundle.json 或包含 config.json 的草稿目录。");
    }

    private static string? FindBundleFile(string dir)
    {
        string[] direct = [
            Path.Combine(dir, "bundle.json"),
            Path.Combine(dir, "steamui", "steam_mh_static", "bundle.json"),
            Path.Combine(dir, "steam_mh_static", "bundle.json")
        ];
        foreach (string c in direct)
            if (File.Exists(c)) return c;

        foreach (string sub in Directory.EnumerateDirectories(dir))
        {
            string candidate = Path.Combine(sub, "steamui", "steam_mh_static", "bundle.json");
            if (File.Exists(candidate)) return candidate;
            string alt = Path.Combine(sub, "bundle.json");
            if (File.Exists(alt)) return alt;
        }
        return null;
    }

    private static DraftImportResult ImportFromConfigDir(string dir, string workspaceRoot, string? parentRoot = null)
    {
        string rawName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string packsRoot = Path.Combine(workspaceRoot, "packs");
        Directory.CreateDirectory(packsRoot);
        string draftName = AllocateUniqueDraftName(packsRoot, rawName);
        string destination = Path.Combine(packsRoot, draftName);
        string srcRoot = parentRoot ?? Directory.GetParent(dir)?.Parent?.FullName ?? dir;
        try
        {
            PackWorkspace.CopyPack(srcRoot, dir, destination);
            return new DraftImportResult([draftName], draftName);
        }
        catch
        {
            try { if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true); } catch { }
            throw;
        }
    }

    private static DraftImportResult ImportFromBundleFile(string bundlePath, string workspaceRoot)
    {
        string staticDir = Path.GetDirectoryName(bundlePath)!;
        JsonObject root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(bundlePath))?.AsObject()
                ?? throw new InvalidDataException("无法解析 bundle.json。");
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new InvalidDataException($"读取 bundle.json 失败：{ex.Message}", ex);
        }

        string packsRoot = Path.Combine(workspaceRoot, "packs");
        Directory.CreateDirectory(packsRoot);

        var entries = new List<(string RawName, JsonObject Node)>();
        string defaultRawName = root["defaultPack"]?.GetValue<string>() ?? "";
        if (root["packs"] is JsonArray arr && arr.Count > 0)
        {
            foreach (var item in arr)
            {
                if (item is JsonObject obj)
                {
                    string n = obj["name"]?.GetValue<string>() ?? "导入主题";
                    entries.Add((n, obj));
                }
            }
        }
        else if (root["varsCss"] != null || root["themeCss"] != null)
        {
            string n = root["name"]?.GetValue<string>() ?? "导入主题";
            entries.Add((n, root));
            defaultRawName = n;
        }
        else
        {
            throw new InvalidDataException("bundle.json 中不包含任何可识别的美化包。");
        }

        var imported = new List<string>();
        string primary = "";
        foreach (var (rawName, obj) in entries)
        {
            string draftName = AllocateUniqueDraftName(packsRoot, rawName);
            string draftDir = Path.Combine(packsRoot, draftName);
            try
            {
                WriteDraftFromBundleNode(obj, staticDir, draftDir);
                imported.Add(draftName);
                if (string.IsNullOrEmpty(primary) ||
                    (!string.IsNullOrEmpty(defaultRawName) &&
                     string.Equals(rawName, defaultRawName, StringComparison.OrdinalIgnoreCase)))
                {
                    primary = draftName;
                }
            }
            catch
            {
                try { if (Directory.Exists(draftDir)) Directory.Delete(draftDir, recursive: true); } catch { }
                throw;
            }
        }

        if (imported.Count == 0)
            throw new InvalidDataException("未能从清单中导入任何美化包。");

        return new DraftImportResult(imported.ToArray(), string.IsNullOrEmpty(primary) ? imported[0] : primary);
    }

    private static void WriteDraftFromBundleNode(JsonObject node, string staticDir, string draftDir)
    {
        string bgDir = Path.Combine(draftDir, "backgrounds");
        Directory.CreateDirectory(bgDir);

        var cfg = new ThemeConfigData
        {
            overridesOnly = node["overridesOnly"]?.GetValue<bool>() ?? false,
            themeFriends = node["themeFriends"]?.GetValue<bool>() ?? true,
            themeStore = node["themeStore"]?.GetValue<bool>() ?? false,
            hideWhatsNew = node["hideWhatsNew"]?.GetValue<bool>() ?? false,
            transparentSidebar = node["transparentSidebar"]?.GetValue<bool>() ?? true,
            bgPosition = string.IsNullOrWhiteSpace(node["bgPosition"]?.GetValue<string>())
                ? "center center"
                : node["bgPosition"]!.GetValue<string>(),
            mainBackground = ""
        };

        string varsCss = node["varsCss"]?.GetValue<string>() ?? "";
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in CssVarRegex.Matches(varsCss))
            vars[m.Groups[1].Value] = m.Groups[2].Value.Trim();

        if (vars.TryGetValue("--smh-bg-position", out var pos) && !string.IsNullOrWhiteSpace(pos))
            cfg.bgPosition = pos;
        if (vars.TryGetValue("--smh-accent", out var accent) && accent.StartsWith('#'))
            cfg.accentColor = accent;
        if (vars.TryGetValue("--smh-accent-hover", out var accentHover) && accentHover.StartsWith('#'))
            cfg.accentHover = accentHover;
        if (TryParseAlphaPercent(vars, "--smh-global-alpha", out int gd))
            cfg.globalDarkness = Math.Clamp(gd, 0, 85);
        if (TryParseAlphaPercent(vars, "--smh-sidebar-alpha", out int sa))
            cfg.sidebarOpacity = Math.Clamp(sa, 0, 90);
        if (TryParseAlphaPercent(vars, "--smh-maincontent-alpha", out int md))
            cfg.mainContentDarkness = Math.Clamp(md, 0, 90);
        if (TryParseAlphaPercent(vars, "--smh-store-alpha", out int sta))
            cfg.storeOpacity = Math.Clamp(sta, 0, 95);
        else
            cfg.storeOpacity = Math.Clamp(cfg.mainContentDarkness, 0, 95);
        if (TryParsePx(vars, "--smh-gamelist-blur", out int gb))
            cfg.gameListBlurPx = Math.Clamp(gb, 0, 30);
        if (TryParsePx(vars, "--smh-maincontent-blur", out int mb))
            cfg.mainContentBlurPx = Math.Clamp(mb, 0, 30);
        if (vars.TryGetValue("--smh-font-family", out var font) && !string.IsNullOrWhiteSpace(font))
            cfg.fontFamily = font;
        if (TryParsePx(vars, "--smh-font-size", out int fs))
            cfg.fontSize = Math.Clamp(fs, 11, 20);

        string mediaSrcDir = Path.Combine(staticDir, "media");
        var videosObj = node["videos"] as JsonObject;
        var copiedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string ResolveSlotSourceFile(string slot)
        {
            string videoUrl = videosObj?[slot]?.GetValue<string>() ?? "";
            string raw = !string.IsNullOrWhiteSpace(videoUrl)
                ? videoUrl
                : (vars.TryGetValue($"--smh-bg-{slot}", out var bgVal) ? bgVal : "");
            if (string.IsNullOrWhiteSpace(raw) || raw.Equals("none", StringComparison.OrdinalIgnoreCase))
                return "";

            var m = MediaUrlRegex.Match(raw);
            if (!m.Success) return "";
            string fileName = Uri.UnescapeDataString(m.Groups[1].Value);
            if (Path.GetFileName(fileName) != fileName) return "";
            string srcPath = Path.Combine(mediaSrcDir, fileName);
            return File.Exists(srcPath) && PackExporter.IsMedia(srcPath) ? srcPath : "";
        }

        string CopySlot(string srcPath)
        {
            if (string.IsNullOrEmpty(srcPath)) return "";
            if (!copiedFiles.TryGetValue(srcPath, out string? localName))
                copiedFiles[srcPath] = localName = PackWorkspace.ImportMedia(srcPath, bgDir);
            return localName;
        }

        string mainSrc = ResolveSlotSourceFile("main");
        string storeSrc = ResolveSlotSourceFile("store");
        string friendsSrc = ResolveSlotSourceFile("friends");
        string chatSrc = ResolveSlotSourceFile("chat");
        string loginSrc = ResolveSlotSourceFile("login");
        string settingsSrc = ResolveSlotSourceFile("settings");
        string overlaySrc = ResolveSlotSourceFile("overlay");

        cfg.mainBackground = CopySlot(mainSrc);
        cfg.storeBackground = string.Equals(storeSrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(storeSrc);
        cfg.friendsBackground = string.Equals(friendsSrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(friendsSrc);
        string chatRef = string.IsNullOrEmpty(friendsSrc) ? mainSrc : friendsSrc;
        cfg.chatBackground = string.Equals(chatSrc, chatRef, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(chatSrc);
        cfg.loginBackground = string.Equals(loginSrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(loginSrc);
        cfg.settingsBackground = string.Equals(settingsSrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(settingsSrc);
        cfg.overlayBackground = string.Equals(overlaySrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(overlaySrc);

        // CSS restoration
        string customCss = node["customCss"]?.GetValue<string>() ?? "";
        if (string.IsNullOrEmpty(customCss) && node["styleFile"]?.GetValue<string>() is string styleRel &&
            Regex.IsMatch(styleRel, @"^styles/override-[0-9a-f]{16}\.css$", RegexOptions.IgnoreCase))
        {
            string sidecar = Path.Combine(staticDir, styleRel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(sidecar)) customCss = File.ReadAllText(sidecar);
        }
        File.WriteAllText(Path.Combine(draftDir, "custom.css"),
            string.IsNullOrWhiteSpace(customCss) ? PackExporter.Asset("custom.css") : customCss);

        string themeCss = node["themeCss"]?.GetValue<string>() ?? "";
        if (!cfg.overridesOnly && !string.IsNullOrWhiteSpace(themeCss))
        {
            string builtInTheme = PackExporter.Asset("theme.css");
            bool isStockBase = string.Equals(themeCss.Trim(), builtInTheme.Trim(), StringComparison.Ordinal) ||
                               (themeCss.TrimStart().StartsWith("/* ============================================================", StringComparison.Ordinal) &&
                                themeCss.Contains("SteamBackdrop Standalone Theme", StringComparison.Ordinal));
            if (!isStockBase)
                File.WriteAllText(Path.Combine(draftDir, "theme.css"), themeCss);
        }

        // JS effects restoration (best-effort)
        string effectsHtml = node["effectsHtml"]?.GetValue<string>() ?? "";
        if (!string.IsNullOrWhiteSpace(effectsHtml))
            RestoreEffectScripts(effectsHtml, draftDir);

        PackWorkspace.Save(draftDir, cfg);
    }

    private static void RestoreEffectScripts(string effectsHtml, string draftDir)
    {
        try
        {
            var matches = FrameScriptRegex.Matches(effectsHtml);
            int idx = 1;
            foreach (Match m in matches)
            {
                try
                {
                    string? decoded = JsonSerializer.Deserialize<string>(m.Groups[1].Value);
                    if (string.IsNullOrWhiteSpace(decoded)) continue;

                    string fileName = $"effect-{idx}.js";
                    var srcMatch = SourceUrlRegex.Match(decoded);
                    if (srcMatch.Success)
                    {
                        string rawUrl = Uri.UnescapeDataString(srcMatch.Groups[1].Value.Trim());
                        string candidate = Path.GetFileName(rawUrl);
                        if (!string.IsNullOrWhiteSpace(candidate) &&
                            candidate.EndsWith(".js", StringComparison.OrdinalIgnoreCase) &&
                            candidate.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                        {
                            fileName = candidate;
                        }
                        decoded = decoded[..srcMatch.Index];
                    }

                    string targetName = AllocateUniqueFileName(Path.Combine(draftDir, "effects"), fileName);
                    EffectFiles.Save(draftDir, "effects/" + targetName, decoded);
                    idx++;
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("DraftImport", "Skipped one malformed effect script block", ex);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("DraftImport", "Failed to parse effectsHtml", ex);
        }
    }

    private static string AllocateUniqueFileName(string dir, string preferredName)
    {
        string stem = Path.GetFileNameWithoutExtension(preferredName);
        string ext = Path.GetExtension(preferredName);
        string name = preferredName;
        for (int i = 2; File.Exists(Path.Combine(dir, name)); i++)
            name = $"{stem}-{i}{ext}";
        return name;
    }

    private static string AllocateUniqueDraftName(string packsRoot, string rawName)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        string cleaned = new string((rawName ?? "").Trim().Where(c => !invalid.Contains(c)).ToArray()).TrimEnd('.');
        if (string.IsNullOrWhiteSpace(cleaned)) cleaned = "导入主题";
        if (cleaned.Length > 80) cleaned = cleaned[..80].TrimEnd('.');
        if (!Directory.Exists(Path.Combine(packsRoot, cleaned))) return cleaned;

        string first = $"{cleaned}-导入";
        if (!Directory.Exists(Path.Combine(packsRoot, first))) return first;
        for (int i = 2; ; i++)
        {
            string candidate = $"{cleaned}-导入-{i}";
            if (!Directory.Exists(Path.Combine(packsRoot, candidate))) return candidate;
        }
    }

    private static bool TryParseAlphaPercent(Dictionary<string, string> vars, string key, out int percent)
    {
        percent = 0;
        if (!vars.TryGetValue(key, out string? raw)) return false;
        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return false;
        percent = (int)Math.Round(v * 100.0);
        return true;
    }

    private static bool TryParsePx(Dictionary<string, string> vars, string key, out int px)
    {
        px = 0;
        if (!vars.TryGetValue(key, out string? raw)) return false;
        var m = Regex.Match(raw.Trim(), @"^(-?\d+(?:\.\d+)?)\s*px$", RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return false;
        px = (int)Math.Round(v);
        return true;
    }
}
