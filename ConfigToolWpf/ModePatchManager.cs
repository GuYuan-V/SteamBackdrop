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
        if (FindBundledVersionDll(extraDir) is string onDisk)
            return File.ReadAllBytes(onDisk);
        using var stream = typeof(ModePatchManager).Assembly.GetManifestResourceStream(EmbeddedVersionDllResource);
        if (stream == null) return null;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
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
        string? bundledDllPath = null, string? extraDir = null)
    {
        string targetDll = Path.Combine(steamDir, "version.dll");
        if (enableDll)
        {
            byte[]? srcBytes = ReadBundledVersionDllBytes(extraDir, bundledDllPath);
            if (File.Exists(targetDll))
            {
                if (srcBytes == null)
                    return new RunModeApplyResult(false, false, "保留 Steam 现有 version.dll");
                string srcHash = Convert.ToHexString(SHA256.HashData(srcBytes));
                if (string.Equals(srcHash, FileSha256(targetDll), StringComparison.OrdinalIgnoreCase))
                    return new RunModeApplyResult(false, false, "已启用方案 A（version.dll 已是最新）");
                try
                {
                    File.WriteAllBytes(targetDll, srcBytes);
                    return new RunModeApplyResult(true, true, "已更新方案 A（version.dll）");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return new RunModeApplyResult(false, true, "已保留现有 version.dll（Steam 运行中无法覆盖，退出后重试即可更新）");
                }
            }
            if (srcBytes == null)
                throw new FileNotFoundException(@"未找到自带的 version.dll（请确保导出目录包含 loader\version.dll，或改选方案 B）。");
            File.WriteAllBytes(targetDll, srcBytes);
            return new RunModeApplyResult(true, true, "已启用方案 A（version.dll）");
        }

        if (!File.Exists(targetDll))
            return new RunModeApplyResult(false, false, "已保持方案 B（零 DLL）");

        string backupDir = Path.Combine(backupRoot, "backups");
        Directory.CreateDirectory(backupDir);
        File.Copy(targetDll, Path.Combine(backupDir, $"version.dll-{DateTime.Now:yyyyMMdd-HHmmss}.bak"), overwrite: true);
        File.Delete(targetDll);
        return new RunModeApplyResult(true, true, "已切换为方案 B（已备份并移除 version.dll）");
    }
}
