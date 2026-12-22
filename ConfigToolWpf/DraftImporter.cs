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
            try
            {
                foreach (var sub in subConfigDirs)
                {
                    var r = ImportFromConfigDir(sub, workspaceRoot, parentRoot: dir);
                    imported.AddRange(r.ImportedNames);
                }
            }
            catch
            {
                string packsRoot = Path.Combine(workspaceRoot, "packs");
                foreach (var n in imported)
                {
                    try
                    {
                        string d = Path.Combine(packsRoot, n);
                        if (Directory.Exists(d)) Directory.Delete(d, recursive: true);
                    }
                    catch { }
                }
                throw;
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
            string staticAlt = Path.Combine(sub, "steam_mh_static", "bundle.json");
            if (File.Exists(staticAlt)) return staticAlt;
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
                foreach (var n in imported)
                {
                    try
                    {
                        string prev = Path.Combine(packsRoot, n);
                        if (Directory.Exists(prev)) Directory.Delete(prev, recursive: true);
                    }
                    catch { }
                }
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
        var scopedVars = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var blockMatches = Regex.Matches(varsCss, @"(:root|html\.smh-(?:main|store|friends|chat|login|loading-active|settings|overlay))\s*\{([^}]*)\}", RegexOptions.IgnoreCase);
        if (blockMatches.Count > 0)
        {
            foreach (Match bm in blockMatches)
            {
                string sel = bm.Groups[1].Value.Trim().ToLowerInvariant();
                var target = sel == ":root"
                    ? vars
                    : (scopedVars.TryGetValue(sel, out var existing) ? existing : (scopedVars[sel] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)));
                foreach (Match m in CssVarRegex.Matches(bm.Groups[2].Value))
                    target[m.Groups[1].Value] = m.Groups[2].Value.Trim();
            }
        }
        else
        {
            foreach (Match m in CssVarRegex.Matches(varsCss))
                vars[m.Groups[1].Value] = m.Groups[2].Value.Trim();
        }

        if (vars.TryGetValue("--smh-bg-position", out var pos) && !string.IsNullOrWhiteSpace(pos))
            cfg.bgPosition = pos;
        if (vars.TryGetValue("--smh-accent", out var accent) && accent.StartsWith('#'))
            cfg.accentColor = accent;
        if (vars.TryGetValue("--smh-accent-hover", out var accentHover) && accentHover.StartsWith('#'))
            cfg.accentHover = accentHover;
        if (TryParseAlphaPercent(vars, "--smh-global-alpha", out int gd))
            cfg.globalDarkness = Math.Clamp(gd, 0, 85);
        if (TryParsePx(vars, "--smh-page-bg-blur", out int mbb))
            cfg.mainBgBlurPx = Math.Clamp(mbb, 0, 20);
        if (TryParseAlphaPercent(vars, "--smh-sidebar-alpha", out int sa))
            cfg.sidebarOpacity = Math.Clamp(sa, 0, 90);
        if (TryParseAlphaPercent(vars, "--smh-maincontent-alpha", out int md))
            cfg.mainContentDarkness = Math.Clamp(md, 0, 90);
        if (TryParseAlphaPercent(vars, "--smh-header-alpha", out int ha))
            cfg.headerOpacity = Math.Clamp(ha, 0, 90);
        if (TryParsePx(vars, "--smh-header-blur", out int hb))
            cfg.headerBlurPx = Math.Clamp(hb, 0, 30);
        if (TryParseAlphaPercent(vars, "--smh-store-alpha", out int sta))
            cfg.storeOpacity = Math.Clamp(sta, 0, 95);
        else
            cfg.storeOpacity = Math.Clamp(cfg.mainContentDarkness, 0, 95);
        if (TryParseAlphaPercent(vars, "--smh-store-header-alpha", out int stha))
            cfg.storeHeaderOpacity = Math.Clamp(stha, 0, 95);
        if (TryParsePx(vars, "--smh-store-blur", out int stbl))
            cfg.storeBlurPx = Math.Clamp(stbl, 0, 30);
        if (TryParsePx(vars, "--smh-gamelist-blur", out int gb))
            cfg.gameListBlurPx = Math.Clamp(gb, 0, 30);
        if (TryParsePx(vars, "--smh-maincontent-blur", out int mb))
            cfg.mainContentBlurPx = Math.Clamp(mb, 0, 30);
        if (TryParseAlphaPercent(vars, "--smh-border-alpha", out int ba))
            cfg.borderGlowOpacity = Math.Clamp(ba, 0, 100);
        if (TryParsePx(vars, "--smh-radius", out int rad))
            cfg.panelRadiusPx = Math.Clamp(rad, 0, 16);
        if (vars.TryGetValue("--smh-font-family", out var font) && !string.IsNullOrWhiteSpace(font))
            cfg.fontFamily = font;
        if (TryParsePx(vars, "--smh-font-size", out int fs))
            cfg.fontSize = Math.Clamp(fs, 11, 20);

        if (scopedVars.TryGetValue("html.smh-main", out var mainV))
        {
            if (TryParseAlphaPercent(mainV, "--smh-page-scrim", out int v)) cfg.globalDarkness = Math.Clamp(v, 0, 85);
            if (TryParsePx(mainV, "--smh-page-bg-blur", out int v2)) cfg.mainBgBlurPx = Math.Clamp(v2, 0, 20);
            if (TryParseAlphaPercent(mainV, "--smh-header-alpha", out int v3)) cfg.headerOpacity = Math.Clamp(v3, 0, 90);
            if (TryParsePx(mainV, "--smh-header-blur", out int v4)) cfg.headerBlurPx = Math.Clamp(v4, 0, 30);
            if (TryParseAlphaPercent(mainV, "--smh-sidebar-alpha", out int v5)) cfg.sidebarOpacity = Math.Clamp(v5, 0, 90);
            if (TryParsePx(mainV, "--smh-gamelist-blur", out int v6)) cfg.gameListBlurPx = Math.Clamp(v6, 0, 30);
            if (TryParseAlphaPercent(mainV, "--smh-maincontent-alpha", out int v7)) cfg.mainContentDarkness = Math.Clamp(v7, 0, 90);
            if (TryParsePx(mainV, "--smh-maincontent-blur", out int v8)) cfg.mainContentBlurPx = Math.Clamp(v8, 0, 30);
        }
        if (scopedVars.TryGetValue("html.smh-store", out var storeV))
        {
            if (TryParseAlphaPercent(storeV, "--smh-page-scrim", out int v)) cfg.storeBgDarkness = Math.Clamp(v, 0, 85);
            if (TryParsePx(storeV, "--smh-page-bg-blur", out int v2)) cfg.storeBgBlurPx = Math.Clamp(v2, 0, 20);
            if (TryParseAlphaPercent(storeV, "--smh-store-header-alpha", out int v3)) cfg.storeHeaderOpacity = Math.Clamp(v3, 0, 95);
            if (TryParseAlphaPercent(storeV, "--smh-store-alpha", out int v4)) cfg.storeOpacity = Math.Clamp(v4, 0, 95);
            if (TryParsePx(storeV, "--smh-store-blur", out int v5)) cfg.storeBlurPx = Math.Clamp(v5, 0, 30);
        }
        if (scopedVars.TryGetValue("html.smh-friends", out var frV))
        {
            if (TryParseAlphaPercent(frV, "--smh-page-scrim", out int v)) cfg.friendsBgDarkness = Math.Clamp(v, 0, 85);
            if (TryParsePx(frV, "--smh-page-bg-blur", out int v2)) cfg.friendsBgBlurPx = Math.Clamp(v2, 0, 20);
            if (TryParseAlphaPercent(frV, "--smh-header-alpha", out int v3)) cfg.friendsHeaderOpacity = Math.Clamp(v3, 0, 90);
            if (TryParseAlphaPercent(frV, "--smh-maincontent-alpha", out int v4)) cfg.friendsPanelOpacity = Math.Clamp(v4, 0, 90);
            if (TryParsePx(frV, "--smh-maincontent-blur", out int v5)) cfg.friendsBlurPx = Math.Clamp(v5, 0, 30);
        }
        if (scopedVars.TryGetValue("html.smh-chat", out var chV))
        {
            if (TryParseAlphaPercent(chV, "--smh-page-scrim", out int v)) cfg.chatBgDarkness = Math.Clamp(v, 0, 85);
            if (TryParsePx(chV, "--smh-page-bg-blur", out int v2)) cfg.chatBgBlurPx = Math.Clamp(v2, 0, 20);
            if (TryParseAlphaPercent(chV, "--smh-header-alpha", out int v3)) cfg.chatHeaderOpacity = Math.Clamp(v3, 0, 90);
            if (TryParseAlphaPercent(chV, "--smh-maincontent-alpha", out int v4)) cfg.chatPanelOpacity = Math.Clamp(v4, 0, 90);
            if (TryParsePx(chV, "--smh-maincontent-blur", out int v5)) cfg.chatBlurPx = Math.Clamp(v5, 0, 30);
            if (TryParseAlphaPercent(chV, "--smh-input-alpha", out int v6)) cfg.chatInputOpacity = Math.Clamp(v6, 0, 95);
            if (TryParseAlphaPercent(chV, "--smh-chat-msg-alpha", out int v7)) cfg.chatMsgOpacity = Math.Clamp(v7, 0, 95);
            if (TryParsePx(chV, "--smh-chat-msg-blur", out int v8)) cfg.chatMsgBlurPx = Math.Clamp(v8, 0, 24);
        }
        if (scopedVars.TryGetValue("html.smh-login", out var lgV))
        {
            if (TryParseAlphaPercent(lgV, "--smh-page-scrim", out int v)) cfg.loginBgDarkness = Math.Clamp(v, 0, 85);
            if (TryParsePx(lgV, "--smh-page-bg-blur", out int v2)) cfg.loginBgBlurPx = Math.Clamp(v2, 0, 20);
            if (TryParseAlphaPercent(lgV, "--smh-login-panel-alpha", out int v3)) cfg.loginPanelOpacity = Math.Clamp(v3, 0, 90);
            if (TryParsePx(lgV, "--smh-login-panel-blur", out int v4)) cfg.loginPanelBlurPx = Math.Clamp(v4, 0, 30);
            if (TryParseAlphaPercent(lgV, "--smh-input-alpha", out int v5)) cfg.loginInputOpacity = Math.Clamp(v5, 0, 95);
        }
        if (scopedVars.TryGetValue("html.smh-loading-active", out var ldV))
        {
            if (TryParseAlphaPercent(ldV, "--smh-page-scrim", out int v)) cfg.loadingBgDarkness = Math.Clamp(v, 0, 85);
            if (TryParsePx(ldV, "--smh-page-bg-blur", out int v2)) cfg.loadingBgBlurPx = Math.Clamp(v2, 0, 20);
        }
        if (scopedVars.TryGetValue("html.smh-settings", out var stV))
        {
            if (TryParseAlphaPercent(stV, "--smh-page-scrim", out int v)) cfg.settingsBgDarkness = Math.Clamp(v, 0, 85);
            if (TryParsePx(stV, "--smh-page-bg-blur", out int v2)) cfg.settingsBgBlurPx = Math.Clamp(v2, 0, 20);
            if (TryParseAlphaPercent(stV, "--smh-sidebar-alpha", out int v3)) cfg.settingsSidebarOpacity = Math.Clamp(v3, 0, 90);
            if (TryParseAlphaPercent(stV, "--smh-maincontent-alpha", out int v4)) cfg.settingsPanelOpacity = Math.Clamp(v4, 0, 90);
            if (TryParsePx(stV, "--smh-maincontent-blur", out int v5)) cfg.settingsBlurPx = Math.Clamp(v5, 0, 30);
        }
        if (scopedVars.TryGetValue("html.smh-overlay", out var ovV))
        {
            if (TryParseAlphaPercent(ovV, "--smh-page-scrim", out int v)) cfg.overlayBgDarkness = Math.Clamp(v, 0, 85);
            if (TryParsePx(ovV, "--smh-page-bg-blur", out int v2)) cfg.overlayBgBlurPx = Math.Clamp(v2, 0, 20);
            if (TryParseAlphaPercent(ovV, "--smh-header-alpha", out int v3)) cfg.overlayBarOpacity = Math.Clamp(v3, 0, 90);
            if (TryParseAlphaPercent(ovV, "--smh-maincontent-alpha", out int v4)) cfg.overlayPanelOpacity = Math.Clamp(v4, 0, 90);
            if (TryParsePx(ovV, "--smh-maincontent-blur", out int v5)) cfg.overlayBlurPx = Math.Clamp(v5, 0, 30);
        }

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
        string loadingSrc = ResolveSlotSourceFile("loading");
        string settingsSrc = ResolveSlotSourceFile("settings");
        string overlaySrc = ResolveSlotSourceFile("overlay");

        cfg.mainBackground = CopySlot(mainSrc);
        cfg.storeBackground = string.Equals(storeSrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(storeSrc);
        cfg.friendsBackground = string.Equals(friendsSrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(friendsSrc);
        string chatRef = string.IsNullOrEmpty(friendsSrc) ? mainSrc : friendsSrc;
        cfg.chatBackground = string.Equals(chatSrc, chatRef, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(chatSrc);
        cfg.loginBackground = string.Equals(loginSrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(loginSrc);
        string loadingRef = string.IsNullOrEmpty(loginSrc) ? mainSrc : loginSrc;
        cfg.loadingBackground = string.Equals(loadingSrc, loadingRef, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(loadingSrc);
        cfg.settingsBackground = string.Equals(settingsSrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(settingsSrc);
        cfg.overlayBackground = string.Equals(overlaySrc, mainSrc, StringComparison.OrdinalIgnoreCase) ? "" : CopySlot(overlaySrc);

        // Responsive viewport scrims round-trip
        if (node["scrims"] is JsonObject scrimsObj)
        {
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var map = new Dictionary<string, List<ViewportScrim>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in scrimsObj)
            {
                try
                {
                    var list = kv.Value?.Deserialize<List<ViewportScrim>>(opts);
                    if (list != null && list.Count > 0) map[kv.Key.ToLowerInvariant()] = list;
                }
                catch { }
            }
            if (map.Count > 0) cfg.pageScrims = map;
        }

        // Loading animation round-trip
        if (node["loadingAnim"] is JsonObject animObj)
        {
            string? aType = animObj["type"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(aType)) cfg.loadingAnimType = aType.ToLowerInvariant();
            if (animObj["sizePx"] != null) cfg.loadingAnimSizePx = Math.Clamp(animObj["sizePx"]!.GetValue<int>(), 32, 240);
            if (animObj["speedMs"] != null) cfg.loadingAnimSpeedMs = Math.Clamp(animObj["speedMs"]!.GetValue<int>(), 400, 3000);
            if (animObj["global"] != null) cfg.loadingAnimGlobal = animObj["global"]!.GetValue<bool>();
            string? aCol = animObj["color"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(aCol) && aCol.StartsWith('#') && aCol.Length == 7)
                cfg.loadingAnimColor = aCol;
            string? aUrl = animObj["url"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(aUrl))
            {
                var am = MediaUrlRegex.Match(aUrl);
                if (am.Success)
                {
                    string fName = Uri.UnescapeDataString(am.Groups[1].Value);
                    if (Path.GetFileName(fName) == fName)
                    {
                        string srcPath = Path.Combine(mediaSrcDir, fName);
                        if (File.Exists(srcPath) && PackExporter.IsMedia(srcPath))
                            cfg.loadingAnimMedia = CopySlot(srcPath);
                    }
                }
            }
        }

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
