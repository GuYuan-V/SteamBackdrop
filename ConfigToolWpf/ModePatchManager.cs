using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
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
    public sealed record ComponentMeta(Version Version, long Revision);

    private static readonly Regex DllMetaRegex = new(
        @"STEAMBACKDROP_DLL_META\|ver=([0-9]+(?:\.[0-9]+){1,3})\|utc=([0-9]+)\|",
        RegexOptions.Compiled);

    private static readonly Regex ScriptMetaRegex = new(
        @"//\s*@smh-meta\s+ver=([0-9]+(?:\.[0-9]+){1,3})\s+rev=([0-9]+)",
        RegexOptions.Compiled);

    public static ComponentMeta? TryReadDllMeta(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0) return null;
        string ascii = Encoding.ASCII.GetString(bytes);
        var match = DllMetaRegex.Match(ascii);
        if (!match.Success) return null;
        if (!Version.TryParse(match.Groups[1].Value, out var ver)) return null;
        if (!long.TryParse(match.Groups[2].Value, out long utc)) return null;
        return new ComponentMeta(ver, utc);
    }

    public static ComponentMeta? TryReadScriptMeta(string? content)
    {
        if (string.IsNullOrEmpty(content)) return null;
        var match = ScriptMetaRegex.Match(content);
        if (!match.Success) return null;
        if (!Version.TryParse(match.Groups[1].Value, out var ver)) return null;
        if (!long.TryParse(match.Groups[2].Value, out long rev)) return null;
        return new ComponentMeta(ver, rev);
    }

    public static int CompareMeta(ComponentMeta? candidate, ComponentMeta? installed)
    {
        if (candidate == null && installed == null) return 0;
        if (candidate != null && installed == null) return 1;
        if (candidate == null && installed != null) return -1;
        int verCmp = candidate!.Version.CompareTo(installed!.Version);
        if (verCmp != 0) return verCmp;
        return candidate.Revision.CompareTo(installed.Revision);
    }

    public static bool ShouldUpdateDll(byte[] candidate, byte[] installed)
    {
        int cmp = CompareMeta(TryReadDllMeta(candidate), TryReadDllMeta(installed));
        if (cmp < 0) return false;
        string candHash = Convert.ToHexString(SHA256.HashData(candidate));
        string instHash = Convert.ToHexString(SHA256.HashData(installed));
        return !string.Equals(candHash, instHash, StringComparison.OrdinalIgnoreCase);
    }

    public static bool ShouldUpdateLoaderScript(string existingPath, string candidateContent)
    {
        if (!File.Exists(existingPath)) return true;
        string existing = File.ReadAllText(existingPath);
        if (existing == candidateContent) return false;
        return CompareMeta(TryReadScriptMeta(candidateContent), TryReadScriptMeta(existing)) >= 0;
    }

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
        if (!string.IsNullOrWhiteSpace(extraDir))
        {
            foreach (string rel in new[] { Path.Combine("loader", "version.dll"), Path.Combine("steam_mh", "loader", "version.dll") })
            {
                string scoped = Path.Combine(extraDir, rel);
                if (File.Exists(scoped)) return File.ReadAllBytes(scoped);
            }
        }
        using (var stream = typeof(ModePatchManager).Assembly.GetManifestResourceStream(EmbeddedVersionDllResource))
        {
            if (stream != null)
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }
        if (FindBundledVersionDll(extraDir) is string onDisk)
            return File.ReadAllBytes(onDisk);
        return null;
    }

    private static void AtomicWriteBytes(string targetPath, byte[] bytes)
    {
        string temp = targetPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            IOException? lastIo = null;
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    File.Move(temp, targetPath, overwrite: true);
                    return;
                }
                catch (IOException ex)
                {
                    lastIo = ex;
                    Thread.Sleep(250);
                }
                catch (UnauthorizedAccessException)
                {
                    if (i == 4) throw;
                    Thread.Sleep(250);
                }
            }
            if (lastIo != null) throw lastIo;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    private static void DeleteFileWithRetry(string targetPath)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                File.Delete(targetPath);
                return;
            }
            catch (IOException) when (i < 4) { Thread.Sleep(250); }
            catch (UnauthorizedAccessException) when (i < 4) { Thread.Sleep(250); }
        }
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
            bool dllLocked = false;
            byte[]? srcBytes = ReadBundledVersionDllBytes(extraDir, bundledDllPath);
            if (File.Exists(targetDll))
            {
                if (srcBytes == null)
                {
                    note = "保留 Steam 现有 version.dll";
                }
                else
                {
                    byte[] installedBytes = File.ReadAllBytes(targetDll);
                    string srcHash = Convert.ToHexString(SHA256.HashData(srcBytes));
                    string instHash = Convert.ToHexString(SHA256.HashData(installedBytes));
                    if (string.Equals(srcHash, instHash, StringComparison.OrdinalIgnoreCase))
                    {
                        note = "已启用方案 A（version.dll 已是最新）";
                    }
                    else if (CompareMeta(TryReadDllMeta(srcBytes), TryReadDllMeta(installedBytes)) < 0)
                    {
                        note = "已启用方案 A（保留 Steam 现有更新版 version.dll，未降级）";
                        AppLogger.Info("Mode", $"Skipped downgrading version.dll: installed={TryReadDllMeta(installedBytes)} candidate={TryReadDllMeta(srcBytes)}");
                    }
                    else
                    {
                        try
                        {
                            AtomicWriteBytes(targetDll, srcBytes);
                            changed = true;
                            needsRestart = true;
                            note = "已更新方案 A（version.dll）";
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            if (throwOnOverwriteLock) throw;
                            dllLocked = true;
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
                AtomicWriteBytes(targetDll, srcBytes);
                changed = true;
                needsRestart = true;
                note = "已启用方案 A（version.dll）";
            }

            if (!dllLocked && HasEntry(steamDir))
            {
                Directory.CreateDirectory(backupDir);
                File.Copy(indexPath, Path.Combine(backupDir, $"index.html-{DateTime.Now:yyyyMMdd-HHmmss}.bak"), overwrite: true);
                string stripped = StripEntry(File.ReadAllText(indexPath));
                EffectFiles.AtomicWrite(indexPath, stripped);
                changed = true;
                needsRestart = true;
                note += "（已清理原 0-DLL 的 index.html 入口）";
            }
            if (!dllLocked && SyncLoaderAssets(steamDir))
            {
                changed = true;
                needsRestart = true;
                note += "（已同步最新加载脚本）";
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
            DeleteFileWithRetry(targetDll);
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
        if (SyncLoaderAssets(steamDir))
        {
            bChanged = true;
            bNeedsRestart = true;
            bNotes.Add("已同步最新加载脚本");
        }
        var resultB = new RunModeApplyResult(bChanged, bNeedsRestart, string.Join("，", bNotes));
        AppLogger.Info("Mode", $"ApplyRunMode done enableDll=False changed={resultB.Changed} needsRestart={resultB.NeedsRestart} note={resultB.Note}");
        return resultB;
    }

    public static bool NeedsLoaderAssetsUpdate(string steamDir)
    {
        if (string.IsNullOrWhiteSpace(steamDir)) return false;
        string assets = Path.Combine(steamDir, "steamui", "steam_mh_static");
        if (!File.Exists(Path.Combine(assets, "bundle.json"))) return false;
        string boot = Path.Combine(assets, "bootstrap.js");
        string runtime = Path.Combine(assets, "theme_runtime.js");
        string expectedBoot = PackExporter.Bootstrap();
        string expectedRuntime = PackExporter.Asset("theme_runtime.js");
        return ShouldUpdateLoaderScript(boot, expectedBoot) ||
               ShouldUpdateLoaderScript(runtime, expectedRuntime);
    }

    private static bool SyncLoaderAssets(string steamDir)
    {
        if (string.IsNullOrWhiteSpace(steamDir)) return false;
        string assets = Path.Combine(steamDir, "steamui", "steam_mh_static");
        if (!File.Exists(Path.Combine(assets, "bundle.json"))) return false;
        string boot = Path.Combine(assets, "bootstrap.js");
        string runtime = Path.Combine(assets, "theme_runtime.js");
        string expectedBoot = PackExporter.Bootstrap();
        string expectedRuntime = PackExporter.Asset("theme_runtime.js");
        bool updated = false;
        if (ShouldUpdateLoaderScript(boot, expectedBoot))
        {
            EffectFiles.AtomicWrite(boot, expectedBoot);
            updated = true;
        }
        if (ShouldUpdateLoaderScript(runtime, expectedRuntime))
        {
            EffectFiles.AtomicWrite(runtime, expectedRuntime);
            updated = true;
        }
        return updated;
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
        return ShouldUpdateDll(srcBytes, File.ReadAllBytes(targetDll));
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int flags, System.Text.StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static string? TryGetProcessImagePath(int pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static (List<Process> matches, bool hasInaccessible) FindSteamProcesses(string steamDir, bool includeHelpers)
    {
        var matches = new List<Process>();
        bool hasInaccessible = false;
        if (string.IsNullOrWhiteSpace(steamDir) || !Path.IsPathFullyQualified(steamDir)) return (matches, false);
        string prefix = Path.GetFullPath(steamDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string[] names = includeHelpers
            ? ["steam", "steamwebhelper", "GameOverlayUI", "GameOverlayUI64", "steamerrorreporter", "steamerrorreporter64", "streaming_client"]
            : ["steam"];
        foreach (string procName in names)
        {
            foreach (var proc in Process.GetProcessesByName(procName))
            {
                bool keep = false;
                try
                {
                    string? path = TryGetProcessImagePath(proc.Id);
                    if (path == null)
                    {
                        if (procName is "steam" or "steamwebhelper" && !proc.HasExited)
                            hasInaccessible = true;
                    }
                    else if (Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(proc);
                        keep = true;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    if (ex is Win32Exception && procName is "steam" or "steamwebhelper")
                        hasInaccessible = true;
                }
                finally
                {
                    if (!keep) proc.Dispose();
                }
            }
        }
        return (matches, hasInaccessible);
    }

    public static bool IsSteamRunning(string steamDir)
    {
        var (procs, inaccessible) = FindSteamProcesses(steamDir, includeHelpers: true);
        try { return procs.Count > 0 || inaccessible; }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    public static async Task<bool> ShutdownSteamAsync(string steamDir, int timeoutMs = 15000)
    {
        var (initial, initInaccessible) = FindSteamProcesses(steamDir, includeHelpers: true);
        int initialCount = initial.Count;
        bool anyRunning = initialCount > 0 || initInaccessible;
        foreach (var p in initial) p.Dispose();
        if (!anyRunning) return true;
        if (initialCount == 0 && initInaccessible)
        {
            AppLogger.Warn("Mode", $"ShutdownSteam detected inaccessible Steam process (possibly elevated) steamDir={steamDir}");
            return false;
        }

        var sw = Stopwatch.StartNew();
        AppLogger.Info("Mode", $"ShutdownSteam start steamDir={steamDir} pidCount={initialCount} timeoutMs={timeoutMs}");
        string steamExe = Path.Combine(steamDir, "steam.exe");
        if (File.Exists(steamExe))
        {
            try
            {
                using var shutdownProc = Process.Start(new ProcessStartInfo(steamExe, "-shutdown")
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
            var (alive, inaccessible) = FindSteamProcesses(steamDir, includeHelpers: true);
            bool still = alive.Count > 0 || inaccessible;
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
        var (remaining, _) = FindSteamProcesses(steamDir, includeHelpers: true);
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

        var killDeadline = DateTime.UtcNow.AddMilliseconds(3000);
        while (DateTime.UtcNow < killDeadline)
        {
            var (alive, inaccessible) = FindSteamProcesses(steamDir, includeHelpers: true);
            bool still = alive.Count > 0 || inaccessible;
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

    public static void RegisterUriProtocol(string? exePath = null, string? workspaceDir = null)
    {
        string targetExe = string.IsNullOrWhiteSpace(exePath) ? (Environment.ProcessPath ?? "") : exePath;
        if (string.IsNullOrWhiteSpace(targetExe) || !File.Exists(targetExe)) return;

        using (var root = Registry.CurrentUser.CreateSubKey(@"Software\Classes\steambackdrop"))
        {
            root.SetValue("", "URL:SteamBackdrop Protocol");
            root.SetValue("URL Protocol", "");
            using var icon = root.CreateSubKey("DefaultIcon");
            icon.SetValue("", $"\"{targetExe}\",0");
            using var cmd = root.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", $"\"{targetExe}\" \"%1\"");
        }

        string ws = string.IsNullOrWhiteSpace(workspaceDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamBackdrop")
            : workspaceDir;
        Directory.CreateDirectory(ws);
        EffectFiles.AtomicWrite(Path.Combine(ws, "editor_path.txt"), targetExe);
    }

    public static (bool IsUninstall, string SteamDir, string? PreselectPack) ParseUninstallArgs(string[] args, string fallbackSteamDir)
    {
        if (args == null || args.Length == 0) return (false, fallbackSteamDir, null);
        string first = args[0] ?? "";

        if (string.Equals(first, "--uninstall", StringComparison.OrdinalIgnoreCase))
        {
            string steamDir = args.Length >= 2 && !string.IsNullOrWhiteSpace(args[1]) ? args[1] : fallbackSteamDir;
            string? pack = args.Length >= 3 && !string.IsNullOrWhiteSpace(args[2]) ? args[2] : null;
            return (true, steamDir, pack);
        }

        if (first.StartsWith("steambackdrop://", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(first, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Host, "uninstall", StringComparison.OrdinalIgnoreCase))
        {
            string steamDir = fallbackSteamDir;
            string? pack = null;
            string query = uri.Query.TrimStart('?');
            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                string key = Uri.UnescapeDataString(pair[..eq].Replace('+', ' '));
                string val = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                if (string.Equals(key, "steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(val))
                    steamDir = val;
                else if (string.Equals(key, "pack", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(val))
                    pack = val;
            }
            return (true, steamDir, pack);
        }

        return (false, fallbackSteamDir, null);
    }

    public static bool UninstallAllSteamArtifacts(string steamDir, string workspace, string? shortcutPath = null)
    {
        if (string.IsNullOrWhiteSpace(steamDir) || !Directory.Exists(steamDir))
            return true;

        if (IsSteamRunning(steamDir))
        {
            if (!ShutdownSteamAsync(steamDir).GetAwaiter().GetResult())
            {
                AppLogger.Warn("Uninstall", $"UninstallAllSteamArtifacts could not shut down Steam in {steamDir}");
                return false;
            }
        }

        string indexPath = Path.Combine(steamDir, "steamui", "index.html");
        if (File.Exists(indexPath))
        {
            var inst = SteamUninstall.Inspect(steamDir);
            if (inst.Installed) inst.Remove(workspace, null);
        }

        string dllPath = Path.Combine(steamDir, "version.dll");
        if (File.Exists(dllPath))
        {
            if (!string.IsNullOrWhiteSpace(workspace))
            {
                try
                {
                    string backupDir = Path.Combine(workspace, "backups");
                    Directory.CreateDirectory(backupDir);
                    File.Copy(dllPath, Path.Combine(backupDir, $"version.dll-{DateTime.Now:yyyyMMdd-HHmmss}.bak"), overwrite: true);
                }
                catch { }
            }
            DeleteFileWithRetry(dllPath);
            if (File.Exists(dllPath))
            {
                AppLogger.Warn("Uninstall", $"UninstallAllSteamArtifacts could not delete {dllPath}");
                return false;
            }
        }

        string staticDir = Path.Combine(steamDir, "steamui", "steam_mh_static");
        foreach (string leftover in new[] { "steam_mh.log", "steam_mh.prev.log", "cdp_port.txt" })
        {
            string p = Path.Combine(staticDir, leftover);
            if (File.Exists(p))
            {
                try { File.Delete(p); } catch { }
            }
        }
        try
        {
            if (Directory.Exists(staticDir) && !Directory.EnumerateFileSystemEntries(staticDir).Any())
                Directory.Delete(staticDir);
        }
        catch { }

        string lnk = string.IsNullOrWhiteSpace(shortcutPath) ? DefaultShortcutPath() : shortcutPath;
        if (File.Exists(lnk))
        {
            try { File.Delete(lnk); } catch { }
        }
        return true;
    }

    public static string BuildUninstallHelperScript() => """
param(
  [string]$Uri = '',
  [string]$SteamDir = '',
  [string]$Pack = '',
  [string]$Workspace = '',
  [string]$ShortcutPath = '',
  [string]$AutoAction = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms | Out-Null

if ([string]::IsNullOrWhiteSpace($Workspace)) {
  $Workspace = Join-Path $env:LOCALAPPDATA 'SteamBackdrop'
}
if (-not [string]::IsNullOrWhiteSpace($Uri) -and $Uri -match '^steambackdrop://uninstall') {
  try {
    $parsed = [System.Uri]$Uri
    $q = $parsed.Query.TrimStart('?')
    foreach ($pair in ($q -split '&')) {
      if ([string]::IsNullOrWhiteSpace($pair)) { continue }
      $eq = $pair.IndexOf('=')
      if ($eq -le 0) { continue }
      $k = [System.Uri]::UnescapeDataString($pair.Substring(0, $eq).Replace('+', ' '))
      $v = [System.Uri]::UnescapeDataString($pair.Substring($eq + 1).Replace('+', ' '))
      if ($k -ieq 'steam' -and -not [string]::IsNullOrWhiteSpace($v)) { $SteamDir = $v }
      elseif ($k -ieq 'pack' -and -not [string]::IsNullOrWhiteSpace($v)) { $Pack = $v }
    }
  } catch {}
}

if ([string]::IsNullOrWhiteSpace($SteamDir)) {
  $saved = Join-Path $Workspace 'steam_dir.txt'
  if (Test-Path -LiteralPath $saved) {
    $cand = (Get-Content -LiteralPath $saved -Encoding UTF8 -Raw).Trim()
    if (-not [string]::IsNullOrWhiteSpace($cand)) { $SteamDir = $cand }
  }
}
if ([string]::IsNullOrWhiteSpace($SteamDir)) {
  try {
    $p = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue).SteamPath
    if (-not [string]::IsNullOrWhiteSpace($p)) { $SteamDir = $p.Replace('/', '\').TrimEnd('\') }
  } catch {}
}
if ([string]::IsNullOrWhiteSpace($SteamDir)) {
  try {
    $p = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam' -Name InstallPath -ErrorAction SilentlyContinue).InstallPath
    if (-not [string]::IsNullOrWhiteSpace($p)) { $SteamDir = $p.Replace('/', '\').TrimEnd('\') }
  } catch {}
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$indexPath = if ($SteamDir) { Join-Path $SteamDir 'steamui\index.html' } else { '' }
if (-not $SteamDir -or -not (Test-Path -LiteralPath $indexPath)) {
  if (-not $AutoAction) {
    [System.Windows.Forms.MessageBox]::Show("未找到有效的 Steam 目录，无法自动卸载。`n请手动删除 Steam 目录下的 version.dll 和 steamui\steam_mh_static 文件夹。", 'SteamBackdrop 卸载', 'OK', 'Warning') | Out-Null
  }
  exit 1
}

$assets = Join-Path $SteamDir 'steamui\steam_mh_static'
$bundlePath = Join-Path $assets 'bundle.json'
$revPath = Join-Path $assets 'revision.json'
$bundleObj = $null
$packs = @()
if (Test-Path -LiteralPath $bundlePath) {
  try {
    $bundleObj = [System.IO.File]::ReadAllText($bundlePath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    if ($bundleObj.packs) { $packs = @($bundleObj.packs) }
  } catch {}
}

$matched = $null
if ($Pack -and $packs.Count -gt 0) {
  $matched = $packs | Where-Object { $_.name -ieq $Pack } | Select-Object -First 1
}

$action = $AutoAction.ToLowerInvariant()
if (-not $action) {
  if ($packs.Count -ge 2 -and $matched) {
    $r = [System.Windows.Forms.MessageBox]::Show(
      "检测到已安装 $($packs.Count) 款美化包。`n`n点「是」：仅卸载「$($matched.name)」（保留其他美化包，Steam 内自动刷新）`n点「否」：卸载全部美化包与 version.dll（自动关闭并重启原版 Steam）`n点「取消」：不执行任何操作",
      'SteamBackdrop 卸载美化', 'YesNoCancel', 'Question')
    if ($r -eq 'Yes') { $action = 'single' }
    elseif ($r -eq 'No') { $action = 'all' }
    else { exit 0 }
  } else {
    $r = [System.Windows.Forms.MessageBox]::Show(
      "确定要卸载 Steam 中的全部美化包与加载器吗？`n`nSteam 目录：$SteamDir`n将自动关闭 Steam，备份并清理美化文件与 version.dll，完成后自动重启原版 Steam。",
      'SteamBackdrop 卸载全部美化', 'YesNo', 'Warning')
    if ($r -eq 'Yes') { $action = 'all' } else { exit 0 }
  }
}

$ts = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$backupDir = Join-Path $Workspace "backups\builtin-uninstall-$ts"
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

function Backup-FileIfExists([string]$src) {
  if (-not (Test-Path -LiteralPath $src)) { return }
  $leaf = Split-Path -Leaf $src
  Copy-Item -LiteralPath $src -Destination (Join-Path $backupDir $leaf) -Force -ErrorAction SilentlyContinue
}

if ($action -eq 'single' -and $bundleObj -and $matched) {
  Backup-FileIfExists $bundlePath
  Backup-FileIfExists $revPath
  $removedStyle = [string]$matched.styleFile
  if ($removedStyle -match '^styles/override-[0-9a-f]{16}\.css$') {
    Backup-FileIfExists (Join-Path $assets ($removedStyle.Replace('/', '\')))
  }
  $remaining = @($packs | Where-Object { $_.name -ine $matched.name })
  if ($remaining.Count -eq 0) {
    $action = 'all'
  } else {
    $newRev = [guid]::NewGuid().ToString('N')
    $newDefault = if ($bundleObj.defaultPack -ieq $matched.name) { [string]$remaining[0].name } else { [string]$bundleObj.defaultPack }
    $activePack = ($remaining | Where-Object { $_.name -ieq $newDefault } | Select-Object -First 1)
    if (-not $activePack) { $activePack = $remaining[0] }
    $bundleObj.rev = $newRev
    $bundleObj.defaultPack = $newDefault
    $bundleObj.packs = $remaining
    foreach ($k in @('name','varsCss','themeCss','customCss','effectsHtml','videos','styleFile')) {
      if ($null -ne $activePack.$k) {
        $bundleObj | Add-Member -MemberType NoteProperty -Name $k -Value $activePack.$k -Force
      }
    }
    $newBundleJson = $bundleObj | ConvertTo-Json -Depth 12 -Compress
    [System.IO.File]::WriteAllText($bundlePath, $newBundleJson, $utf8NoBom)
    [System.IO.File]::WriteAllText($revPath, ('{"rev":"' + $newRev + '"}'), $utf8NoBom)

    if ($removedStyle -match '^styles/override-[0-9a-f]{16}\.css$') {
      $stylePath = Join-Path $assets ($removedStyle.Replace('/', '\'))
      if (Test-Path -LiteralPath $stylePath) { Remove-Item -LiteralPath $stylePath -Force -ErrorAction SilentlyContinue }
    }
    $mediaDir = Join-Path $assets 'media'
    if (Test-Path -LiteralPath $mediaDir) {
      Get-ChildItem -LiteralPath $mediaDir -File -ErrorAction SilentlyContinue | ForEach-Object {
        if ($_.BaseName -match '^(bg-\d+|live-[0-9a-f]{64})$' -and -not $newBundleJson.Contains($_.Name)) {
          Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
        }
      }
    }
    if (-not $AutoAction) {
      [System.Windows.Forms.MessageBox]::Show("已卸载「$($matched.name)」，其余美化包已保留。`n备份目录：$backupDir", '卸载完成', 'OK', 'Information') | Out-Null
    }
    exit 0
  }
}

$steamRoot = [System.IO.Path]::GetFullPath($SteamDir).TrimEnd('\') + '\'
function Get-TargetSteamProcesses {
  @(Get-Process -Name 'steam','steamwebhelper' -ErrorAction SilentlyContinue | Where-Object {
    try { $_.MainModule.FileName -and $_.MainModule.FileName.StartsWith($steamRoot, [System.StringComparison]::OrdinalIgnoreCase) } catch { $false }
  })
}

$wasRunning = $false
if (-not $AutoAction) {
  $running = Get-TargetSteamProcesses
  if ($running.Count -gt 0) {
    $wasRunning = $true
    $steamExe = Join-Path $SteamDir 'steam.exe'
    if (Test-Path -LiteralPath $steamExe) {
      Start-Process -FilePath $steamExe -ArgumentList '-shutdown' -WindowStyle Hidden -ErrorAction SilentlyContinue | Out-Null
    }
    $deadline = (Get-Date).AddSeconds(12)
    while ((Get-Date) -lt $deadline -and (Get-TargetSteamProcesses).Count -gt 0) {
      Start-Sleep -Milliseconds 300
    }
    foreach ($proc in (Get-TargetSteamProcesses)) {
      try { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue } catch {}
    }
    Start-Sleep -Milliseconds 400
  }
}

Backup-FileIfExists $indexPath
Backup-FileIfExists $bundlePath
$dllPath = Join-Path $SteamDir 'version.dll'
Backup-FileIfExists $dllPath

$html = [System.IO.File]::ReadAllText($indexPath, [System.Text.Encoding]::UTF8)
$stripped = [System.Text.RegularExpressions.Regex]::Replace($html, '<script src="/steam_mh_static/bootstrap\.js(?:\?v=[a-zA-Z0-9-]+)?"></script>\s*<!-- STEAM-MH-STATIC -->', '')
if ($stripped -ne $html) {
  [System.IO.File]::WriteAllText($indexPath, $stripped, $utf8NoBom)
}

foreach ($f in @('bundle.json','revision.json','bootstrap.js','theme_runtime.js','steam_mh.log','steam_mh.prev.log','cdp_port.txt')) {
  $p = Join-Path $assets $f
  if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue }
}
$stylesDir = Join-Path $assets 'styles'
if (Test-Path -LiteralPath $stylesDir) {
  Get-ChildItem -LiteralPath $stylesDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^override-[0-9a-f]{16}\.css$' } | ForEach-Object {
    Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
  }
  if (@(Get-ChildItem -LiteralPath $stylesDir -Force -ErrorAction SilentlyContinue).Count -eq 0) { Remove-Item -LiteralPath $stylesDir -Force -ErrorAction SilentlyContinue }
}
$mediaDir = Join-Path $assets 'media'
if (Test-Path -LiteralPath $mediaDir) {
  Get-ChildItem -LiteralPath $mediaDir -File -ErrorAction SilentlyContinue | Where-Object { $_.BaseName -match '^(bg-\d+|live-[0-9a-f]{64})$' } | ForEach-Object {
    Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
  }
  if (@(Get-ChildItem -LiteralPath $mediaDir -Force -ErrorAction SilentlyContinue).Count -eq 0) { Remove-Item -LiteralPath $mediaDir -Force -ErrorAction SilentlyContinue }
}
if ((Test-Path -LiteralPath $assets) -and @(Get-ChildItem -LiteralPath $assets -Force -ErrorAction SilentlyContinue).Count -eq 0) {
  Remove-Item -LiteralPath $assets -Force -ErrorAction SilentlyContinue
}
$legacyDir = Join-Path $SteamDir 'steamui\steam_mh_bg'
if (Test-Path -LiteralPath $legacyDir) {
  Get-ChildItem -LiteralPath $legacyDir -File -ErrorAction SilentlyContinue | Where-Object { $_.BaseName -match '^(main|friends|chat|login|settings|overlay)$' } | ForEach-Object {
    Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
  }
  if (@(Get-ChildItem -LiteralPath $legacyDir -Force -ErrorAction SilentlyContinue).Count -eq 0) { Remove-Item -LiteralPath $legacyDir -Force -ErrorAction SilentlyContinue }
}

if (Test-Path -LiteralPath $dllPath) {
  for ($i = 0; $i -lt 5 -and (Test-Path -LiteralPath $dllPath); $i++) {
    Remove-Item -LiteralPath $dllPath -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $dllPath) { Start-Sleep -Milliseconds 250 }
  }
}

$lnk = if ([string]::IsNullOrWhiteSpace($ShortcutPath)) {
  Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Steam (美化版).lnk'
} else { $ShortcutPath }
if (Test-Path -LiteralPath $lnk) { Remove-Item -LiteralPath $lnk -Force -ErrorAction SilentlyContinue }

if ($wasRunning -and -not $AutoAction) {
  $steamExe = Join-Path $SteamDir 'steam.exe'
  if (Test-Path -LiteralPath $steamExe) {
    Start-Process -FilePath $steamExe -WorkingDirectory $SteamDir -ErrorAction SilentlyContinue | Out-Null
  }
}

if (-not $AutoAction) {
  $msg = if ($wasRunning) { "已卸载全部美化包与加载器，并已重新启动原版 Steam。`n备份目录：$backupDir" } else { "已卸载全部美化包与加载器。下次启动 Steam 即为原版。`n备份目录：$backupDir" }
  [System.Windows.Forms.MessageBox]::Show($msg, '卸载完成', 'OK', 'Information') | Out-Null
}
exit 0
""";

    public static string EnsureFallbackUninstallerScript(string? workspaceDir = null)
    {
        string ws = string.IsNullOrWhiteSpace(workspaceDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamBackdrop")
            : workspaceDir;
        Directory.CreateDirectory(ws);
        string helperPath = Path.Combine(ws, "uninstall_helper.ps1");
        File.WriteAllText(helperPath, BuildUninstallHelperScript(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return helperPath;
    }

    public static void RegisterFallbackUriProtocolIfNeeded(string steamDir, string? workspaceDir = null)
    {
        string ws = string.IsNullOrWhiteSpace(workspaceDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamBackdrop")
            : workspaceDir;
        Directory.CreateDirectory(ws);
        if (!string.IsNullOrWhiteSpace(steamDir))
            EffectFiles.AtomicWrite(Path.Combine(ws, "steam_dir.txt"), steamDir);

        string helperPath = EnsureFallbackUninstallerScript(ws);

        bool hasEditor = false;
        try
        {
            string editorFile = Path.Combine(ws, "editor_path.txt");
            if (File.Exists(editorFile))
            {
                string p = File.ReadAllText(editorFile).Trim();
                if (!string.IsNullOrEmpty(p) && File.Exists(p)) hasEditor = true;
            }
            if (!hasEditor)
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\SteamBackdrop");
                if (k?.GetValue("InstallLocation") is string loc && !string.IsNullOrWhiteSpace(loc))
                {
                    if (File.Exists(Path.Combine(loc, "SteamBackdrop.exe"))) hasEditor = true;
                }
            }
        }
        catch { }

        if (hasEditor) return;

        using var root = Registry.CurrentUser.CreateSubKey(@"Software\Classes\steambackdrop");
        root.SetValue("", "URL:SteamBackdrop Protocol");
        root.SetValue("URL Protocol", "");
        using var cmd = root.CreateSubKey(@"shell\open\command");
        cmd.SetValue("", $"powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{helperPath}\" -Uri \"%1\"");
    }
}
