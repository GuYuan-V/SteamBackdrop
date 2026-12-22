using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SteamMhConfigTool;

public sealed record PackageSummary(string PackageDir, string DefaultPack, string[] PackNames);
public sealed record PackInstallResult(string[] InstalledNames, string BackupDir, bool LoaderChanged);

public static class PackInstaller
{
    private static readonly Regex MediaUrlRegex = new(
        @"https://steamloopback\.host/steam_mh_static/media/([^""'\s?)]+)(?:\?[^""'\s)]*)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex StyleFileRegex = new(
        @"^styles/override-[0-9a-f]{16}\.css$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static PackageSummary InspectPackage(string packageDir)
    {
        if (string.IsNullOrWhiteSpace(packageDir))
            throw new InvalidDataException("请选择包含美化包的目录。");
        string bundlePath = Path.Combine(packageDir, "steamui", "steam_mh_static", "bundle.json");
        if (!File.Exists(bundlePath))
            throw new InvalidDataException(@"当前目录缺少 steamui\steam_mh_static\bundle.json。");

        JsonObject root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(bundlePath))?.AsObject()
                ?? throw new InvalidDataException("无法解析 bundle.json。");
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new InvalidDataException($"无法读取美化包清单：{ex.Message}", ex);
        }

        if (root["packs"] is not JsonArray arr || arr.Count == 0)
            throw new InvalidDataException("美化包清单中没有可用的美化包。");

        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in arr)
        {
            string? n = item?["name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(n))
                throw new InvalidDataException("美化包清单包含无效的名称。");
            if (!seen.Add(n))
                throw new InvalidDataException($"美化包清单包含重复的主题名称：{n}");
            names.Add(n);
        }

        string defaultPack = root["defaultPack"]?.GetValue<string>() ?? names[0];
        if (!names.Contains(defaultPack, StringComparer.OrdinalIgnoreCase))
            defaultPack = names[0];

        return new PackageSummary(packageDir, defaultPack, names.ToArray());
    }

    public static PackInstallResult InstallFromFolder(string packageDir, string steamDir, string backupRoot, bool patchIndex = true)
    {
        AppLogger.Info("Installer", $"InstallFromFolder start pkg={packageDir} steam={steamDir} patchIndex={patchIndex}");
        var summary = InspectPackage(packageDir);
        if (string.IsNullOrWhiteSpace(steamDir))
            throw new FileNotFoundException(@"请选择包含 steamui\index.html 的 Steam 根目录。");

        string srcAssets = Path.Combine(packageDir, "steamui", "steam_mh_static");
        string srcMediaDir = Path.Combine(srcAssets, "media");
        string srcBundlePath = Path.Combine(srcAssets, "bundle.json");
        var srcBundle = JsonNode.Parse(File.ReadAllText(srcBundlePath))!.AsObject();
        var srcPacks = srcBundle["packs"]!.AsArray();

        string rev = Guid.NewGuid().ToString("N");
        string ui = Path.Combine(steamDir, "steamui");
        string index = Path.Combine(ui, "index.html");
        string previousHtml = File.Exists(index) ? File.ReadAllText(index) : "";
        bool changeIndex = patchIndex && File.Exists(index) && previousHtml == ModePatchManager.StripEntry(previousHtml);
        string html = "";
        string version = "unknown";
        if (changeIndex)
        {
            (html, version) = ModePatchManager.ReadTemplate(steamDir, rev);
        }
        else
        {
            string clFile = Path.Combine(ui, "changelist.txt");
            if (File.Exists(clFile))
            {
                string rawCl = File.ReadAllText(clFile).Trim();
                if (!string.IsNullOrEmpty(rawCl) && rawCl.All(char.IsLetterOrDigit)) version = rawCl;
            }
        }

        string assets = Path.Combine(ui, "steam_mh_static");
        string bundle = Path.Combine(assets, "bundle.json");
        string stamp = Path.Combine(assets, "revision.json");
        string boot = Path.Combine(assets, "bootstrap.js");
        string runtime = Path.Combine(assets, "theme_runtime.js");
        string mediaDir = Path.Combine(assets, "media");
        string stylesDir = Path.Combine(assets, "styles");
        foreach (string dir in new[] { ui, assets, mediaDir, stylesDir })
            if (Directory.Exists(dir) && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"目标目录是链接，无法保证写入范围：{dir}");

        var old = File.Exists(bundle) ? JsonNode.Parse(File.ReadAllText(bundle))?.AsObject() : null;
        var incomingNames = summary.PackNames;
        var incomingSet = new HashSet<string>(incomingNames, StringComparer.OrdinalIgnoreCase);

        var merged = new JsonArray();
        if (old?["packs"] is JsonArray existing)
        {
            foreach (var pack in existing)
            {
                if (pack?["name"]?.GetValue<string>() is not string other)
                    throw new InvalidDataException("已安装的美化包清单缺少名称，已取消导入。");
                if (!incomingSet.Contains(other))
                    merged.Add(pack.DeepClone());
            }
        }
        else if (old != null)
        {
            if (old["varsCss"] == null || old["themeCss"] == null)
                throw new InvalidDataException("无法识别已安装的 bundle.json，已取消导入。");
            old["name"] = incomingSet.Contains("导入前主题") ? "原有主题" : "导入前主题";
            merged.Add(old);
        }

        var mediaMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pendingMedia = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string RewriteMediaUrl(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            return MediaUrlRegex.Replace(raw, match =>
            {
                string fileName = match.Groups[1].Value;
                if (Path.GetFileName(fileName) != fileName) return match.Value;
                string srcPath = Path.Combine(srcMediaDir, fileName);
                if (!File.Exists(srcPath)) return match.Value;
                if (!mediaMap.TryGetValue(fileName, out string? hashed))
                {
                    using var stream = File.OpenRead(srcPath);
                    string id = Convert.ToHexString(SHA256.HashData(stream));
                    hashed = $"live-{id}{Path.GetExtension(fileName).ToLowerInvariant()}";
                    mediaMap[fileName] = hashed;
                    pendingMedia[hashed] = srcPath;
                }
                return $"https://steamloopback.host/steam_mh_static/media/{hashed}";
            });
        }

        JsonObject? defaultNode = null;
        var styleWrites = new List<(string Target, string Content)>();
        var clonedIncoming = new List<JsonObject>();

        foreach (var node in srcPacks)
        {
            var packObj = node!.DeepClone().AsObject();
            string packName = packObj["name"]!.GetValue<string>();
            if (packObj["varsCss"] is JsonValue varsVal && varsVal.TryGetValue<string>(out var varsCss))
                packObj["varsCss"] = RewriteMediaUrl(varsCss);

            if (packObj["videos"] is JsonObject videos)
            {
                foreach (var key in videos.Select(kv => kv.Key).ToArray())
                {
                    if (videos[key] is JsonValue v && v.TryGetValue<string>(out var url) && !string.IsNullOrEmpty(url))
                        videos[key] = RewriteMediaUrl(url);
                }
            }

            if (packObj["loadingAnim"] is JsonObject animObj &&
                animObj["url"] is JsonValue animUrlVal &&
                animUrlVal.TryGetValue<string>(out var animUrl) &&
                !string.IsNullOrEmpty(animUrl))
            {
                animObj["url"] = RewriteMediaUrl(animUrl);
            }

            string? rawStyleRel = packObj["styleFile"]?.GetValue<string>();
            string styleRel = (!string.IsNullOrWhiteSpace(rawStyleRel) && StyleFileRegex.IsMatch(rawStyleRel))
                ? rawStyleRel
                : PackExporter.StylePath(packName);
            packObj["styleFile"] = styleRel;
            string customCss = packObj["customCss"]?.GetValue<string>() ?? "";
            if (string.IsNullOrEmpty(customCss) && !string.IsNullOrWhiteSpace(rawStyleRel) && StyleFileRegex.IsMatch(rawStyleRel))
            {
                string srcSidecar = Path.Combine(srcAssets, rawStyleRel);
                if (File.Exists(srcSidecar)) customCss = File.ReadAllText(srcSidecar);
            }
            packObj["customCss"] = customCss;
            styleWrites.Add((Path.Combine(assets, styleRel), customCss));

            if (string.Equals(packName, summary.DefaultPack, StringComparison.OrdinalIgnoreCase))
                defaultNode = packObj;
            clonedIncoming.Add(packObj);
        }

        defaultNode ??= clonedIncoming[0];
        for (int i = clonedIncoming.Count - 1; i >= 0; i--)
            merged.Insert(0, clonedIncoming[i]);

        var data = defaultNode.DeepClone().AsObject();
        data["rev"] = rev;
        data["enabled"] = true;
        data["liveUpdates"] = true;
        data["defaultPack"] = summary.DefaultPack;
        data["activateNonce"] = rev;
        data["packs"] = merged;

        string loader = PackExporter.Bootstrap();
        string adapter = PackExporter.Asset("theme_runtime.js");

        bool changeBoot = ModePatchManager.ShouldUpdateLoaderScript(boot, loader);
        bool changeRuntime = ModePatchManager.ShouldUpdateLoaderScript(runtime, adapter);
        bool loaderChanged = changeIndex || changeBoot || changeRuntime || old?["liveUpdates"]?.ToString() != "true";

        string backupDir = Path.Combine(backupRoot, "backups", $"CL{version}-{DateTime.Now:yyyyMMdd-HHmmss}-{rev[..8]}");
        var backupList = new List<string> { index, bundle, stamp, boot, runtime };
        backupList.AddRange(styleWrites.Select(s => s.Target));
        foreach (string file in backupList.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists))
        {
            string backup = Path.Combine(backupDir, Path.GetRelativePath(steamDir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.Copy(file, backup, true);
        }

        Directory.CreateDirectory(mediaDir);
        foreach (var (hashed, srcPath) in pendingMedia)
        {
            string target = Path.Combine(mediaDir, hashed);
            if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(srcPath).Length) continue;
            string temp = target + "." + rev + ".tmp";
            try
            {
                File.Copy(srcPath, temp, true);
                File.Move(temp, target, true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        if (changeIndex && File.ReadAllText(index) != previousHtml)
            throw new IOException("Steam 页面已更新，请重新导入。");

        if (changeBoot) EffectFiles.AtomicWrite(boot, loader);
        if (changeRuntime) EffectFiles.AtomicWrite(runtime, adapter);
        Directory.CreateDirectory(stylesDir);
        foreach (var (target, content) in styleWrites)
        {
            if (!File.Exists(target) || File.ReadAllText(target) != content)
                EffectFiles.AtomicWrite(target, content);
        }
        EffectFiles.AtomicWrite(bundle, data.ToJsonString());
        if (changeIndex) EffectFiles.AtomicWrite(index, html);
        EffectFiles.AtomicWrite(stamp, JsonSerializer.Serialize(new { rev }));

        AppLogger.Info("Installer",
            $"InstallFromFolder done installed=[{string.Join(",", incomingNames)}] loaderChanged={loaderChanged} " +
            $"changeIndex={changeIndex} backup={backupDir}");
        return new PackInstallResult(incomingNames, backupDir, loaderChanged);
    }
}
