using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SteamMhConfigTool;

// Render a fresh entry point without modifying the source template.
public static class ModePatchManager
{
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

    internal static string StripEntry(string html) => Regex.Replace(html,
            """<script src="/steam_mh_static/bootstrap\.js(?:\?v=[a-zA-Z0-9-]+)?"></script>\s*<!-- STEAM-MH-STATIC -->""", "");

    public static bool HasEntry(string steamDir)
    {
        string path = Path.Combine(steamDir, "steamui", "index.html");
        if (steamDir.Length == 0 || !File.Exists(path)) return false;
        string html = File.ReadAllText(path);
        return html != StripEntry(html);
    }

    public static (string Html, string Version) ReadTemplate(string steamDir, string revision)
    {
        var ui = Path.Combine(steamDir, "steamui");
        string path = Path.Combine(ui, "index.html");
        if (string.IsNullOrEmpty(steamDir) || !File.Exists(path))
            throw new FileNotFoundException(@"请选择包含 steamui\index.html 的 Steam 根目录。");

        string html = File.ReadAllText(path);
        // Accept the old unversioned tag and our own previous exports, once or repeated.
        html = StripEntry(html);
        var stamp = Regex.Match(html, @"<script>\s*globalThis\.CLSTAMP\s*=\s*""(\d+)"";?\s*</script>");
        int end = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        if (end < 0 || !stamp.Success || !html.Contains("SharedJSContext") ||
            !Regex.IsMatch(html, @"<script type=""module"" src=""/library\.js(?:\?[^""]*)?""></script>") ||
            Regex.Matches(html, @"<script\b", RegexOptions.IgnoreCase).Count != 2 ||
            html.Contains("steam_mh_static/"))
            throw new InvalidDataException("Steam 页面模板不兼容或包含其他脚本。请使用当前版本的原版 steamui/index.html。");

        string version = stamp.Groups[1].Value;
        string changelist = Path.Combine(ui, "changelist.txt");
        if (File.Exists(changelist) && File.ReadAllText(changelist).Trim() != version)
            throw new InvalidDataException("Steam 页面与客户端版本不一致，请待 Steam 更新完成后重新导出。");

        string tag = $"<script src=\"/steam_mh_static/bootstrap.js?v={revision}\"></script><!-- STEAM-MH-STATIC -->";
        return (html.Insert(end, tag), version);
    }

    public static string DefaultShortcutPath()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Steam (美化版).lnk");

    public static string CreateDesktopShortcut(string steamDir, string? destinationPath = null)
    {
        if (string.IsNullOrWhiteSpace(steamDir))
            throw new FileNotFoundException("请先选择 Steam 根目录。");
        string steamExe = Path.Combine(steamDir, "steam.exe");
        if (!File.Exists(steamExe))
            throw new FileNotFoundException($"未在 {steamDir} 找到 steam.exe。");

        string lnkPath = string.IsNullOrWhiteSpace(destinationPath) ? DefaultShortcutPath() : destinationPath;
        Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);

        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
            throw new InvalidOperationException("系统缺少 WScript.Shell 组件，无法创建快捷方式。");

        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType)
                ?? throw new InvalidOperationException("无法初始化 WScript.Shell。");
            shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [lnkPath])
                ?? throw new InvalidOperationException("无法创建快捷方式对象。");
            Type scType = shortcut.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, [steamExe]);
            scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, ["-noverifyfiles"]);
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, [steamDir]);
            scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, [steamExe + ",0"]);
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut,
                ["使用 -noverifyfiles 启动 Steam（防止启动校验覆盖美化入口）"]);
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        }
        finally
        {
            if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
            if (shell != null) Marshal.FinalReleaseComObject(shell);
        }
        AppLogger.Info("Mode", $"Created desktop shortcut path={lnkPath} target={steamExe}");
        return lnkPath;
    }

    public sealed record RunModeApplyResult(bool Changed, bool NeedsRestart, string Note);

    public static string? FindBundledVersionDll(string? extraDir = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(extraDir))
        {
            candidates.Add(Path.Combine(extraDir, "loader", "version.dll"));
            candidates.Add(Path.Combine(extraDir, "steam_mh", "loader", "version.dll"));
        }
        string baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "loader", "version.dll"));
        candidates.Add(Path.Combine(baseDir, "steam_mh", "loader", "version.dll"));
        candidates.Add(Path.Combine(baseDir, "version.dll"));
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "loader", "version.dll")));
        return candidates.FirstOrDefault(File.Exists);
    }

    private const string EmbeddedVersionDllResource = "Backdrop.version.dll";

    public static bool HasEmbeddedVersionDll()
        => typeof(ModePatchManager).Assembly.GetManifestResourceInfo(EmbeddedVersionDllResource) != null;

    public static bool HasAvailableVersionDll(string? extraDir = null)
        => FindBundledVersionDll(extraDir) != null || HasEmbeddedVersionDll();

    public static byte[]? ReadBundledVersionDllBytes(string? extraDir = null, string? explicitPath = null)
    {
        if (!string.IsNullOrEmpty(explicitPath) && File.Exists(explicitPath))
            return File.ReadAllBytes(explicitPath);
        using (var stream = typeof(ModePatchManager).Assembly.GetManifestResourceStream(EmbeddedVersionDllResource))
        {
            if (stream != null)
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }
        if (!string.IsNullOrWhiteSpace(extraDir))
        {
            string[] extraCandidates = [
                Path.Combine(extraDir, "loader", "version.dll"),
                Path.Combine(extraDir, "steam_mh", "loader", "version.dll")
            ];
            string? extraHit = extraCandidates.FirstOrDefault(File.Exists);
            if (extraHit != null) return File.ReadAllBytes(extraHit);
        }
        if (FindBundledVersionDll(extraDir) is string onDisk)
            return File.ReadAllBytes(onDisk);
        return null;
    }

    public static bool CopyBundledVersionDll(string destinationPath, string? extraDir = null, string? explicitPath = null)
    {
        byte[]? bytes = ReadBundledVersionDllBytes(extraDir, explicitPath);
        if (bytes == null || bytes.Length == 0) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.WriteAllBytes(destinationPath, bytes);
        return true;
    }

    private static string FileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static RunModeApplyResult ApplyRunMode(string steamDir, string backupRoot, bool enableDll,
        string? bundledDllPath = null, string? extraDir = null, bool throwOnOverwriteLock = false)
    {
        AppLogger.Info("Mode", $"ApplyRunMode start enableDll={enableDll} steamDir={steamDir} extraDir={extraDir ?? ""}");
        string targetDll = Path.Combine(steamDir, "version.dll");
        string indexPath = Path.Combine(steamDir, "steamui", "index.html");
        string backupDir = Path.Combine(backupRoot, "backups");
        if (enableDll)
        {
            bool changed = false;
            bool needsRestart = false;
            string note;
            byte[]? srcBytes = ReadBundledVersionDllBytes(extraDir, bundledDllPath);
            if (File.Exists(targetDll))
            {
                if (srcBytes == null)
                {
                    note = "保留 Steam 现有 version.dll";
                }
                else
                {
                    string srcHash = Convert.ToHexString(SHA256.HashData(srcBytes));
                    if (string.Equals(srcHash, FileSha256(targetDll), StringComparison.OrdinalIgnoreCase))
                    {
                        note = "已启用方案 A（version.dll 已是最新）";
                    }
                    else
                    {
                        try
                        {
                            File.WriteAllBytes(targetDll, srcBytes);
                            changed = true;
                            needsRestart = true;
                            note = "已更新方案 A（version.dll）";
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            if (throwOnOverwriteLock) throw;
                            needsRestart = true;
                            note = "已保留现有 version.dll（Steam 运行中无法覆盖，退出后重试即可更新）";
                        }
                    }
                }
            }
            else
            {
                if (srcBytes == null)
                    throw new FileNotFoundException(@"未找到自带的 version.dll（请确保导出目录包含 loader\version.dll，或改选方案 B）。");
                File.WriteAllBytes(targetDll, srcBytes);
                changed = true;
                needsRestart = true;
                note = "已启用方案 A（version.dll）";
            }

            if (HasEntry(steamDir))
            {
                Directory.CreateDirectory(backupDir);
                File.Copy(indexPath, Path.Combine(backupDir, $"index.html-{DateTime.Now:yyyyMMdd-HHmmss}.bak"), overwrite: true);
                string stripped = StripEntry(File.ReadAllText(indexPath));
                EffectFiles.AtomicWrite(indexPath, stripped);
                changed = true;
                needsRestart = true;
                note += "（已清理原 0-DLL 的 index.html 入口）";
            }
            AppLogger.Info("Mode", $"ApplyRunMode done enableDll=True changed={changed} needsRestart={needsRestart} note={note}");
            return new RunModeApplyResult(changed, needsRestart, note);
        }

        bool bChanged = false;
        bool bNeedsRestart = false;
        var bNotes = new List<string>();
        if (File.Exists(targetDll))
        {
            Directory.CreateDirectory(backupDir);
            File.Copy(targetDll, Path.Combine(backupDir, $"version.dll-{DateTime.Now:yyyyMMdd-HHmmss}.bak"), overwrite: true);
            File.Delete(targetDll);
            bChanged = true;
            bNeedsRestart = true;
            bNotes.Add("已切换为方案 B（已备份并移除 version.dll）");
        }
        else
        {
            bNotes.Add("已保持方案 B（零 DLL）");
        }

        string staticBundle = Path.Combine(steamDir, "steamui", "steam_mh_static", "bundle.json");
        if (File.Exists(staticBundle) && File.Exists(indexPath) && !HasEntry(steamDir))
        {
            try
            {
                var (patchedHtml, _) = ReadTemplate(steamDir, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(backupDir);
                File.Copy(indexPath, Path.Combine(backupDir, $"index.html-{DateTime.Now:yyyyMMdd-HHmmss}.bak"), overwrite: true);
                EffectFiles.AtomicWrite(indexPath, patchedHtml);
                bChanged = true;
                bNeedsRestart = true;
                bNotes.Add("已恢复 0-DLL 的 index.html 入口");
            }
            catch (InvalidDataException)
            {
                bNotes.Add("index.html 模板不兼容，请手动重新导入");
            }
        }
        var resultB = new RunModeApplyResult(bChanged, bNeedsRestart, string.Join("，", bNotes));
        AppLogger.Info("Mode", $"ApplyRunMode done enableDll=False changed={resultB.Changed} needsRestart={resultB.NeedsRestart} note={resultB.Note}");
        return resultB;
    }

    public static bool NeedsDllUpdate(string steamDir, bool enableDll, string? extraDir = null, string? bundledDllPath = null)
    {
        string targetDll = Path.Combine(steamDir, "version.dll");
        bool exists = File.Exists(targetDll);
        if (!enableDll)
        {
            if (exists) return true;
            string staticBundle = Path.Combine(steamDir, "steamui", "steam_mh_static", "bundle.json");
            return File.Exists(staticBundle) && !HasEntry(steamDir);
        }
        if (!exists || HasEntry(steamDir)) return true;
        byte[]? srcBytes = ReadBundledVersionDllBytes(extraDir, bundledDllPath);
        if (srcBytes == null) return false;
        string srcHash = Convert.ToHexString(SHA256.HashData(srcBytes));
        return !string.Equals(srcHash, FileSha256(targetDll), StringComparison.OrdinalIgnoreCase);
    }

    private static List<Process> FindSteamProcesses(string steamDir, bool includeWebHelper)
    {
        var matches = new List<Process>();
        if (string.IsNullOrWhiteSpace(steamDir) || !Path.IsPathFullyQualified(steamDir)) return matches;
        string prefix = Path.GetFullPath(steamDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string[] names = includeWebHelper ? ["steam", "steamwebhelper"] : ["steam"];
        foreach (string procName in names)
        {
            foreach (var proc in Process.GetProcessesByName(procName))
            {
                bool keep = false;
                try
                {
                    string? path = proc.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(path) &&
                        Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(proc);
                        keep = true;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
                finally
                {
                    if (!keep) proc.Dispose();
                }
            }
        }
        return matches;
    }

    public static bool IsSteamRunning(string steamDir)
    {
        var procs = FindSteamProcesses(steamDir, includeWebHelper: true);
        try { return procs.Count > 0; }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    public static async Task<bool> ShutdownSteamAsync(string steamDir, int timeoutMs = 10000)
    {
        var initial = FindSteamProcesses(steamDir, includeWebHelper: true);
        int initialCount = initial.Count;
        bool anyRunning = initialCount > 0;
        foreach (var p in initial) p.Dispose();
        if (!anyRunning) return true;

        var sw = Stopwatch.StartNew();
        AppLogger.Info("Mode", $"ShutdownSteam start steamDir={steamDir} pidCount={initialCount} timeoutMs={timeoutMs}");
        string steamExe = Path.Combine(steamDir, "steam.exe");
        if (File.Exists(steamExe))
        {
            try
            {
                Process.Start(new ProcessStartInfo(steamExe, "-shutdown")
                {
                    WorkingDirectory = steamDir,
                    UseShellExecute = false
                });
            }
            catch (Exception ex) { AppLogger.Warn("Mode", "steam.exe -shutdown failed", ex); }
        }

        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var alive = FindSteamProcesses(steamDir, includeWebHelper: true);
            bool still = alive.Count > 0;
            foreach (var p in alive) p.Dispose();
            if (!still)
            {
                await Task.Delay(400).ConfigureAwait(false);
                AppLogger.Info("Mode", $"ShutdownSteam graceful ok elapsedMs={sw.ElapsedMilliseconds}");
                return true;
            }
            await Task.Delay(250).ConfigureAwait(false);
        }

        // Graceful shutdown timed out: terminate only processes inside the target Steam directory.
        var remaining = FindSteamProcesses(steamDir, includeWebHelper: true);
        int forceKilled = remaining.Count;
        try
        {
            foreach (var p in remaining)
            {
                try { p.Kill(entireProcessTree: true); }
                catch (Exception ex) { AppLogger.Warn("Mode", $"Failed to kill pid={p.Id}", ex); }
            }
        }
        finally
        {
            foreach (var p in remaining) p.Dispose();
        }

        var killDeadline = DateTime.UtcNow.AddMilliseconds(2500);
        while (DateTime.UtcNow < killDeadline)
        {
            var alive = FindSteamProcesses(steamDir, includeWebHelper: true);
            bool still = alive.Count > 0;
            foreach (var p in alive) p.Dispose();
            if (!still) break;
            await Task.Delay(200).ConfigureAwait(false);
        }
        await Task.Delay(400).ConfigureAwait(false);
        bool stopped = !IsSteamRunning(steamDir);
        AppLogger.Warn("Mode", $"ShutdownSteam forced killCount={forceKilled} stopped={stopped} elapsedMs={sw.ElapsedMilliseconds}");
        return stopped;
    }

    public static void LaunchSteam(string steamDir, bool noVerifyFiles)
    {
        string steamExe = Path.Combine(steamDir, "steam.exe");
        if (!File.Exists(steamExe))
        {
            AppLogger.Warn("Mode", $"LaunchSteam skipped, missing {steamExe}");
            return;
        }
        string args = noVerifyFiles ? "-noverifyfiles" : "";
        AppLogger.Info("Mode", $"LaunchSteam exe={steamExe} args='{args}'");
        Process.Start(new ProcessStartInfo(steamExe, args)
        {
            WorkingDirectory = steamDir,
            UseShellExecute = true
        });
    }
}
