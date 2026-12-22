using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace SteamMhConfigTool;

public static class EffectFiles
{
    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    public static Dictionary<string,string> Load(string packDir)
    {
        var files = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        string custom = Path.Combine(packDir, "custom.css");
        files.Add("custom.css", File.Exists(custom) ? ReadShared(custom) : "");
        string dir = Path.Combine(packDir, "effects");
        if (Directory.Exists(dir))
        {
            foreach (string path in Directory.EnumerateFiles(dir).Where(IsEffect).Order(StringComparer.OrdinalIgnoreCase))
                files.Add("effects/" + Path.GetFileName(path), ReadShared(path));
        }
        return files;
    }

    private static bool IsEffect(string file) => Path.GetExtension(file).ToLowerInvariant() is ".css" or ".js";

    public static void Save(string packDir, string relative, string text)
    {
        string name = Path.GetFileName(relative);
        if (relative != "custom.css" && (relative != "effects/" + name || !IsEffect(name) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))))
            throw new ArgumentException("请选择 custom.css，或在 effects 目录中创建 CSS / JS 文件。");
        string file = Path.Combine(packDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        AtomicWrite(file, text);
    }

    internal static void AtomicWrite(string path, string text)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }

    private static IEnumerable<KeyValuePair<string,string>> Ordered(IReadOnlyDictionary<string,string> files, string suffix)
        => files.Where(f => f.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Key.Equals("effects/steam-overrides.css", StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f.Key, StringComparer.OrdinalIgnoreCase);

    public static string Css(IReadOnlyDictionary<string,string> files)
        => string.Join("\n", Ordered(files, ".css").Select(f => f.Value));

    private const string Policy = """
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; base-uri 'none'; form-action 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data: blob:; font-src data:; frame-src 'self' about:">
        """;

    // Pass source as JSON string literals, never as unescaped markup or host script.
    private static string Style(string css) =>
        $"<script>document.head.appendChild(document.createElement('style')).textContent={JsonSerializer.Serialize(css)};</script>";

    public static string Frame(IReadOnlyDictionary<string,string> files)
    {
        var scripts = Ordered(files, ".js").Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToArray();
        if (scripts.Length == 0) return "";
        string code = string.Join("\n", scripts.Select(f =>
            $"<script>{{const node=document.createElement('script'); node.textContent={JsonSerializer.Serialize(f.Value + "\n//# sourceURL=" + Uri.EscapeDataString(f.Key))};document.body.appendChild(node);}}</script>"));
        return $$"""
            <!doctype html><html class="smh-effects"><head><meta charset="utf-8">{{Policy}}
            {{Style(Css(files))}}
            <style>html,body{color-scheme:normal!important;margin:0;width:100%;height:100%;overflow:hidden;background:transparent!important}</style>
            </head><body><script>
            function report(message){parent.postMessage({type:'smh-effect-error',message:String(message)},'*')}
            addEventListener('error',e=>report((e.filename||'JS')+' : '+e.lineno+' '+e.message));
            addEventListener('unhandledrejection',e=>report(e.reason));
            </script>{{code}}</body></html>
            """;
    }

    public static string PreviewMarkup(IReadOnlyDictionary<string,string> files)
    {
        string markup = Style(Css(files));
        string frame = Frame(files);
        if (frame.Length == 0) return markup;
        return markup + $$"""
            <script>
            addEventListener('message', e=>{
              if(e.source!==document.getElementById('smh-effects')?.contentWindow || e.data?.type!=='smh-effect-error')return;
              let box=document.getElementById('error');box.hidden=false;box.textContent=String(e.data.message).slice(0,500);
            });
            </script>
            <iframe sandbox="allow-scripts" inert id="smh-effects" style="color-scheme:normal!important;position:fixed;inset:0;width:100%;height:100%;border:0;pointer-events:none;z-index:100" srcdoc="{{WebUtility.HtmlEncode(frame)}}"></iframe>
            """;
    }

    public static string PreviewTemplate(string packDir, ThemeConfigData cfg, string image)
    {
        if (cfg.overridesOnly) image = "";
        string customTheme = Path.Combine(packDir, "theme.css");
        string theme = File.Exists(customTheme) ? File.ReadAllText(customTheme) : PackExporter.Asset("theme.css");
        string bg = "linear-gradient(135deg,#194a5c,#121e30 50%,#294358)";
        if (File.Exists(image) && image.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            if (new FileInfo(image).Length < 360000)
                bg = "url(data:image/svg+xml;base64," + Convert.ToBase64String(File.ReadAllBytes(image)) + ")";
        }
        else if (File.Exists(image) && !PackExporter.VideoExts.Contains(Path.GetExtension(image).ToLowerInvariant()))
        {
            try
            {
                using var stream = File.OpenRead(image);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 850;
                bmp.StreamSource = stream;
                bmp.EndInit();
                var encoder = new JpegBitmapEncoder { QualityLevel = 78 };
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var output = new MemoryStream();
                encoder.Save(output);
                if (output.Length < 360000) bg = "url(data:image/jpeg;base64," + Convert.ToBase64String(output.ToArray()) + ")";
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException) { }
        }
        string variables = PackExporter.BuildVariablesCss(cfg, bg, "none", "none", "none", "none", "none");
        if (cfg.overridesOnly)
        {
            variables = ":root { --smh-accent: #1a9fff; color-scheme:dark }";
            theme = "body { background:#1b2838 } header,nav { background:#171d25 } aside { background:#222b35 }";
        }
        return $$"""
            <!doctype html><html class="smh-enabled smh-main {{(!cfg.overridesOnly && cfg.transparentSidebar ? "smh-transparent-sidebar" : "")}}">
            <head><meta charset="utf-8">{{Policy}}
            <style>
              body{margin:0;color:#eef3fb;font:13px/1.6 "Microsoft YaHei UI";overflow:hidden}
              header,nav,aside,main{padding:16px;box-sizing:border-box}
              nav{font-size:17px;font-weight:bold;padding-top:0;display:flex;gap:16px}
              nav>div>div{position:relative}nav>div>div[data-smh-accent-text]:after{content:"";position:absolute;left:0;bottom:-3px;width:100%;height:2px;background:currentColor}
              b,nav [data-smh-accent-text]{color:var(--smh-accent)}
              .preview-page{height:calc(100vh - 96px);padding:24px 16px}.preview-page~section{display:none}
              .preview-page h2{margin:0 0 8px}.preview-page p{color:#b2c5d5}
              .preview-page div{height:12px;margin:16px 0;background:#a3cfef20;border-radius:3px}
              .preview-page div:nth-last-child(2){width:73%}.preview-page div:last-child{width:47%}
              section{display:grid;grid-template-columns:32% 1fr;height:calc(100vh - 96px)}
              aside{line-height:2.6;color:#dae5ec}article{background:#17283888;margin-top:14px;padding:16px}
              .cover{height:125px;background:linear-gradient(130deg,#31747580,#1e254257);border-bottom:3px solid var(--smh-accent)}
              #error{position:fixed;bottom:0;left:0;right:0;background:#642f38;color:white;padding:10px;z-index:1000;overflow-wrap:anywhere}
            </style>{{Style(variables + theme)}}</head>
            <body>{{(cfg.overridesOnly ? "" : "<div id=\"smh-bg-layer\"></div>")}}<header data-smh-surface="glass">Steam　 查看　 好友　 游戏　 帮助</header>
            <nav data-smh-surface="glass"><!--NAVIGATION--></nav>
            <!--PAGE-->
            <section><aside data-smh-surface="sidebar">主页<br>最近玩过<br><b>▸ 示例游戏 A</b><br>　示例游戏 B<br>　示例游戏 C</aside>
            <main data-smh-surface="maincontent">最新动态<article class="cover">版本更新</article><article>最近游戏</article></main></section>
            <div id="error" hidden></div><!--EFFECTS--></body></html>
            """;
    }
}
