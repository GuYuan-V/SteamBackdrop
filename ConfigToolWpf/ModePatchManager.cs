using System.IO;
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
}
