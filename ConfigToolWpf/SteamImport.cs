using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

namespace SteamMhConfigTool;

// One session has one target and one draft. Keep other installed packs and media intact.
public sealed class SteamImport(string steam, string workspace, string name, bool installEntry = false, bool activateOnSteam = false)
{
    private readonly Dictionary<string, (long Size, long Modified, string File)> media = new(StringComparer.OrdinalIgnoreCase);
    private string? lastRevision;
    private string? installedHtml;
    public string Backup { get; private set; } = "";
    public bool LoaderChanged { get; private set; }

    public void Publish(ThemeConfigData cfg)
    {
        string rev = Guid.NewGuid().ToString("N");
        string ui = Path.Combine(steam, "steamui");
        string index = Path.Combine(ui, "index.html");
        string previousHtml = File.Exists(index) ? File.ReadAllText(index) : "";
        bool dllMode = File.Exists(Path.Combine(steam, "version.dll"));
        bool changeIndex = !dllMode && File.Exists(index) && previousHtml == ModePatchManager.StripEntry(previousHtml);
        if (changeIndex && (!installEntry || lastRevision != null))
            throw new IOException("未找到美化入口。独立导入不会修改 Steam 原文件，请先安装入口或导出独立样式包。");
        string html = "";
        string version = "unknown";
        if (changeIndex)
        {
            (html, version) = ModePatchManager.ReadTemplate(steam, rev);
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
        string style = Path.Combine(assets, PackExporter.StylePath(name));
        foreach (string dir in new[] { ui, assets, mediaDir, stylesDir })
            if (Directory.Exists(dir) && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"目标目录是链接，无法保证写入范围：{dir}");

        var old = File.Exists(bundle) ? JsonNode.Parse(File.ReadAllText(bundle))?.AsObject() : null;
        if (lastRevision != null && (old?["rev"]?.ToString() != lastRevision || (changeIndex && previousHtml != installedHtml)))
            throw new IOException("检测到 Steam 页面或已安装的合集发生变化，请检查版本后重新导入。");

        var packs = new JsonArray();
        string latestBaseTheme = PackExporter.Asset("theme.css");
        if (old?["packs"] is JsonArray existing)
        {
            foreach (var pack in existing)
            {
                if (pack?["name"]?.GetValue<string>() is not string other)
                    throw new InvalidDataException("已安装的美化包清单缺少名称，已取消导入。");
                if (!string.Equals(name, other, StringComparison.OrdinalIgnoreCase))
                {
                    var clone = pack.DeepClone().AsObject();
                    if (clone["overridesOnly"]?.GetValue<bool>() != true &&
                        clone["themeCss"]?.GetValue<string>() is string oldCss &&
                        oldCss.TrimStart().StartsWith("/* ============================================================", StringComparison.Ordinal) &&
                        oldCss.Contains("SteamBackdrop Standalone Theme", StringComparison.Ordinal))
                    {
                        clone["themeCss"] = latestBaseTheme;
                    }
                    packs.Add(clone);
                }
            }
        }
        else if (old != null)
        {
            if (old["varsCss"] == null || old["themeCss"] == null)
                throw new InvalidDataException("无法识别已安装的 bundle.json，已取消导入。");
            old["name"] = name == "导入前主题" ? "原有主题" : "导入前主题";
            packs.Add(old);
        }

        var pending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string MediaName(string path)
        {
            var info = new FileInfo(path);
            long modified = info.LastWriteTimeUtc.Ticks;
            if (!media.TryGetValue(path, out var entry) || entry.Size != info.Length || entry.Modified != modified)
            {
                using var file = File.OpenRead(path);
                string id = Convert.ToHexString(SHA256.HashData(file));
                entry = (info.Length, modified, $"live-{id}{info.Extension.ToLowerInvariant()}");
                media[path] = entry;
            }
            pending[entry.File] = path;
            return entry.File;
        }

        var draft = PackExporter.BuildPack(workspace, name, MediaName, cfg);
        packs.Insert(0, draft);
        // Older single-pack clients read the active theme directly from the root until restarted.
        var data = draft.DeepClone().AsObject();
        data["rev"] = rev;
        data["enabled"] = true;
        data["liveUpdates"] = true;
        data["defaultPack"] = name;
        if (activateOnSteam && lastRevision == null) data["activateNonce"] = rev;
        data["packs"] = packs;

        string loader = PackExporter.Bootstrap();
        string adapter = PackExporter.Asset("theme_runtime.js");
        bool changeBoot = !File.Exists(boot) || File.ReadAllText(boot) != loader;
        bool changeRuntime = !File.Exists(runtime) || File.ReadAllText(runtime) != adapter;
        bool changeStyle = !File.Exists(style) || File.ReadAllText(style) != draft["customCss"]!.ToString();
        if (lastRevision != null && (changeBoot || changeRuntime || changeIndex))
            throw new IOException("Steam 加载文件发生变化，已停止自动同步。");

        if (lastRevision == null)
        {
            LoaderChanged = changeIndex || changeBoot || changeRuntime || old?["liveUpdates"]?.ToString() != "true";
            Backup = Path.Combine(workspace, "backups", $"CL{version}-{DateTime.Now:yyyyMMdd-HHmmss}-{rev[..8]}");
            foreach (string file in new[] { index, bundle, stamp, boot, runtime, style }.Where(File.Exists))
            {
                string backup = Path.Combine(Backup, Path.GetRelativePath(steam, file));
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(file, backup);
            }
        }

        Directory.CreateDirectory(mediaDir);
        foreach (var (file, source) in pending)
        {
            string target = Path.Combine(mediaDir, file);
            if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(source).Length) continue;
            string temp = target + "." + rev + ".tmp";
            try
            {
                File.Copy(source, temp, true);
                File.Move(temp, target, true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
        // A large video copy may outlast a client update. Never replace a changed entry point.
        if (changeIndex && File.ReadAllText(index) != previousHtml) throw new IOException("Steam 页面已更新，请重新导入。");
        if (changeBoot) EffectFiles.AtomicWrite(boot, loader);
        if (changeRuntime) EffectFiles.AtomicWrite(runtime, adapter);
        if (changeStyle)
        {
            Directory.CreateDirectory(stylesDir);
            EffectFiles.AtomicWrite(style, draft["customCss"]!.ToString());
        }
        EffectFiles.AtomicWrite(bundle, data.ToJsonString());
        if (changeIndex) EffectFiles.AtomicWrite(index, html);
        EffectFiles.AtomicWrite(stamp, JsonSerializer.Serialize(new { rev }));
        installedHtml = changeIndex ? html : previousHtml;
        lastRevision = rev;
        AppLogger.Info("Import",
            $"Published pack='{name}' rev={rev[..8]} dllMode={dllMode} activate={activateOnSteam && Backup.Length > 0} " +
            $"loaderChanged={LoaderChanged} packs={packs.Count} themeStore={cfg.themeStore} themeFriends={cfg.themeFriends}");
    }
}
