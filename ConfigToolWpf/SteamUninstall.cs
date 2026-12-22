using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SteamMhConfigTool;

// The selection and the confirmation both refer to this snapshot, never to a draft.
public sealed class SteamUninstall
{
    private readonly string steam, ui, assets, index, bundle, stamp, html, original, stripped;
    private readonly JsonObject? catalog;
    private readonly Dictionary<string, (long Size, long Modified)> owned = new(StringComparer.OrdinalIgnoreCase);
    public string[] Names { get; } = [];
    public bool Installed => html != stripped || catalog != null || owned.Count > 0;

    public static SteamUninstall Inspect(string steamDir) => new(steamDir);

    private static void CheckPath(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"检测到链接目录或文件，无法安全卸载：{path}");
    }

    private void Track(string path)
    {
        CheckPath(path);
        var info = new FileInfo(path);
        if (info.Exists) owned[path] = (info.Length, info.LastWriteTimeUtc.Ticks);
    }

    private SteamUninstall(string steamDir)
    {
        if (!Path.IsPathFullyQualified(steamDir)) throw new IOException("请先选择 Steam 根目录。");
        steam = Path.GetFullPath(steamDir);
        ui = Path.Combine(steam, "steamui");
        assets = Path.Combine(ui, "steam_mh_static");
        index = Path.Combine(ui, "index.html");
        bundle = Path.Combine(assets, "bundle.json");
        stamp = Path.Combine(assets, "revision.json");
        string legacy = Path.Combine(ui, "steam_mh_bg");
        string media = Path.Combine(assets, "media");
        string styles = Path.Combine(assets, "styles");
        foreach (string path in new[] { steam, ui, index, assets, bundle, media, styles, legacy }) CheckPath(path);
        if (!File.Exists(index)) throw new IOException(@"未找到 steamui\index.html，请确认选择的 Steam 根目录。");
        // Preserve a UTF-8 BOM and all changes made by Steam or other software.
        html = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(index));
        stripped = ModePatchManager.StripEntry(html);
        if (stripped.Contains("STEAM-MH-STATIC") || stripped.Contains("/steam_mh_static/bootstrap.js"))
            throw new InvalidDataException("页面中的美化入口格式无法识别，已保留现有文件。");

        original = File.Exists(bundle) ? File.ReadAllText(bundle) : "";
        if (original.Length > 0)
        {
            try
            {
                var parsed = JsonNode.Parse(original) as JsonObject;
                if (parsed?["packs"] is JsonArray list)
                {
                    Names = list.Select(p => p?["name"]?.GetValue<string>() ?? "").ToArray();
                    if (Names.Any(string.IsNullOrWhiteSpace) || Names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Names.Length)
                        Names = [];
                    catalog = parsed;
                }
                else if (parsed?["varsCss"] != null && parsed["themeCss"] != null)
                {
                    Names = ["旧版单包"];
                    catalog = parsed;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // A damaged catalog with a known entry can still be archived in full.
            }
        }
        foreach (string script in new[] { "bootstrap.js", "theme_runtime.js" })
        {
            string path = Path.Combine(assets, script);
            CheckPath(path);
            if (File.Exists(path) && File.ReadAllText(path).Contains(script == "bootstrap.js" ? "__steamMhStaticBooted" : "__steamMhConfig"))
                Track(path);
        }
        if (!Installed) return;
        Track(bundle);
        Track(stamp);
        if (Directory.Exists(styles))
            foreach (string file in Directory.EnumerateFiles(styles))
                if (Regex.IsMatch(Path.GetFileName(file), @"^override-[0-9a-f]{16}\.css$")) Track(file);
        foreach (var dir in new[] { media, legacy })
        {
            if (!Directory.Exists(dir)) continue;
            string pattern = dir == media ? @"^(bg-\d+|live-[0-9a-f]{64})$" : @"^(main|friends|chat|login|settings|overlay)$";
            foreach (var file in Directory.EnumerateFiles(dir))
                if (PackExporter.IsMedia(file) && Regex.IsMatch(Path.GetFileNameWithoutExtension(file), pattern, RegexOptions.IgnoreCase))
                    Track(file);
        }
    }

    public string Remove(string workspace, string? name)
    {
        var current = Inspect(steam);
        if (!Installed || current.html != html || current.original != original || current.owned.Count != owned.Count ||
            owned.Any(pair => !current.owned.TryGetValue(pair.Key, out var value) || value != pair.Value))
            throw new IOException("安装内容已改变，请重新打开卸载窗口确认。");

        string rev = Guid.NewGuid().ToString("N");
        var archive = owned.Keys.ToList();
        var changes = new Dictionary<string, string>();
        if (name == null)
        {
            if (html != stripped) changes[index] = stripped;
        }
        else
        {
            if (Names.Length < 2) throw new InvalidOperationException("仅剩一个主题，请使用「卸载全部美化」。");
            int position = Array.FindIndex(Names, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            if (position < 0) throw new InvalidOperationException("请选择已安装的美化包。");
            var packs = catalog!["packs"]!.DeepClone().AsArray();
            string removed = packs[position]!.ToJsonString();
            packs.RemoveAt(position);
            string remaining = packs.ToJsonString();
            var active = packs.FirstOrDefault(p => string.Equals(p!["name"]!.ToString(), catalog["defaultPack"]?.ToString(), StringComparison.OrdinalIgnoreCase)) ?? packs[0]!;
            var next = active.DeepClone().AsObject();
            next["packs"] = packs;
            next["rev"] = rev;
            next["defaultPack"] = active["name"]!.ToString();
            next["enabled"] = catalog["enabled"]?.GetValue<bool>() ?? true;
            next["liveUpdates"] = catalog["liveUpdates"]?.GetValue<bool>() ?? false;
            changes[bundle] = next.ToJsonString();
            changes[stamp] = JsonSerializer.Serialize(new { rev });
            archive.RemoveAll(path => (!PackExporter.IsMedia(path) && !path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) ||
                !removed.Contains("/" + Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) ||
                remaining.Contains("/" + Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
        }

        string backup = Path.Combine(workspace, "backups", $"uninstall-{DateTime.Now:yyyyMMdd-HHmmss}-{rev[..8]}");
        string BackupPath(string path) => Path.Combine(backup, Path.GetRelativePath(steam, path));
        foreach (var path in archive.Concat(changes.Keys))
            Directory.CreateDirectory(Path.GetDirectoryName(BackupPath(path))!);
        foreach (var path in changes.Keys.Where(File.Exists)) File.Copy(path, BackupPath(path));
        var moved = new Stack<string>();
        var written = new Stack<string>();
        try
        {
            if (name == null)
            {
                // Full uninstall: remove the entry first, then archive static files.
                foreach (var (path, text) in changes)
                {
                    EffectFiles.AtomicWrite(path, text);
                    written.Push(path);
                }
                foreach (var path in archive)
                {
                    File.Move(path, BackupPath(path));
                    moved.Push(path);
                }
            }
            else
            {
                // Single-pack uninstall: update bundle, archive unreferenced files, publish revision marker LAST.
                if (changes.TryGetValue(bundle, out var bundleText))
                {
                    EffectFiles.AtomicWrite(bundle, bundleText);
                    written.Push(bundle);
                }
                foreach (var path in archive)
                {
                    File.Move(path, BackupPath(path));
                    moved.Push(path);
                }
                if (changes.TryGetValue(stamp, out var stampText))
                {
                    EffectFiles.AtomicWrite(stamp, stampText);
                    written.Push(stamp);
                }
            }
        }
        catch (Exception ex)
        {
            try
            {
                foreach (var path in moved) File.Move(BackupPath(path), path);
                foreach (var path in written)
                {
                    if (File.Exists(BackupPath(path))) EffectFiles.AtomicWrite(path, File.ReadAllText(BackupPath(path)));
                    else File.Move(path, BackupPath(path) + ".unused");
                }
            }
            catch (Exception rollback)
            {
                throw new IOException($"未能完整还原，请检查备份 {backup}。{rollback.Message}", ex);
            }
            throw new IOException($"卸载失败，已还原改动。{ex.Message}", ex);
        }
        AppLogger.Info("Uninstall", $"Removed target={(name ?? "<ALL>")} steam={steam} archived={archive.Count} backup={backup}");
        return backup;
    }
}
