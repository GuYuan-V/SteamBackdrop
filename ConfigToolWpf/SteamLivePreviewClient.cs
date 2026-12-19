using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace SteamMhConfigTool;

public sealed class LiveSteamSnapshot
{
    public bool Connected { get; set; }
    public bool AutoOpenedWindow { get; set; }
    public string StatusNote { get; set; } = "";
    public BitmapImage? TransparentUiImage { get; set; }
    public string UserName { get; set; } = "";
    public List<string> GameNames { get; set; } = new();
    public List<string> FriendLines { get; set; } = new();
}

public static class SteamLivePreviewClient
{
    private static readonly HttpClient LocalHttp = new(new HttpClientHandler
    {
        UseProxy = false,
        Proxy = null
    })
    {
        Timeout = TimeSpan.FromMilliseconds(1200)
    };

    private static int ReadRecordedDllPort(string themeRootDir)
    {
        try
        {
            string portFile = Path.Combine(themeRootDir, "cdp_port.txt");
            if (File.Exists(portFile))
            {
                string txt = File.ReadAllText(portFile).Trim();
                if (int.TryParse(txt, out int p) && p > 0 && p <= 65535) return p;
            }
            string logFile = Path.Combine(themeRootDir, "steam_mh.log");
            if (File.Exists(logFile))
            {
                using var fs = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                string content = sr.ReadToEnd();
                var matches = Regex.Matches(content, @"port=(\d+)");
                if (matches.Count > 0 && int.TryParse(matches[^1].Groups[1].Value, out int lp))
                {
                    return lp;
                }
            }
        }
        catch { }
        return 0;
    }

    private static async Task<(int port, JsonDocument? listDoc)> ProbeActiveCdpAsync(string themeRootDir, bool isHtmlMode)
    {
        var candidates = new List<int>();
        int recorded = ReadRecordedDllPort(themeRootDir);

        if (isHtmlMode)
        {
            candidates.Add(8080); // Steam official .cef-enable-remote-debugging port
            if (recorded > 0 && recorded != 8080) candidates.Add(recorded);
        }
        else
        {
            if (recorded > 0) candidates.Add(recorded);
            if (!candidates.Contains(8080)) candidates.Add(8080);
        }

        foreach (int p in candidates)
        {
            try
            {
                string json = await LocalHttp.GetStringAsync($"http://127.0.0.1:{p}/json/list");
                return (p, JsonDocument.Parse(json));
            }
            catch { }
        }
        return (0, null);
    }

    private static string? GetAutoOpenUri(string pageKey)
    {
        return pageKey switch
        {
            "main"     => "steam://open/games",
            "friends"  => "steam://open/friends",
            "chat"     => "steam://open/friends",
            "settings" => "steam://open/settings",
            _          => null
        };
    }

    private static bool TryInvokeSteamUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    // Only an explicit area selection or refresh can request a client window.
    // A chat must be chosen by the user in Steam.
    internal static bool TryOpenPage(string steamDir, SteamPage page) =>
        SteamPage.Find(page.Key) is { } known && SteamWindowMirror.ClientStartTime(steamDir) != null &&
        TryInvokeSteamUri(known.Uri);

    internal static bool TryOpenWindow(string steamDir, SteamView view)
    {
        string? page = view switch
        {
            SteamView.Library => "main",
            SteamView.Friends => "friends",
            SteamView.Settings => "settings",
            _ => null
        };
        return page != null && GetAutoOpenUri(page) is { } uri &&
            SteamWindowMirror.ClientStartTime(steamDir) != null && TryInvokeSteamUri(uri);
    }

    private static (string? mainWs, string? friendsWs, string? targetWs) FindTargets(JsonDocument doc, string pageKey)
    {
        string? mainWs = null;
        string? friendsWs = null;
        string? targetWs = null;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("type", out var tp) || tp.GetString() != "page") continue;
            string title = item.TryGetProperty("title", out var tt) ? (tt.GetString() ?? "") : "";
            string wsUrl = item.TryGetProperty("webSocketDebuggerUrl", out var ws) ? (ws.GetString() ?? "") : "";
            if (string.IsNullOrEmpty(wsUrl)) continue;

            string low = title.ToLowerInvariant();
            if (title == "Steam") mainWs ??= wsUrl;
            if (title.Contains("好友列表") || low.Contains("friends list")) friendsWs ??= wsUrl;

            if (targetWs == null && MatchesPageKey(title, low, pageKey))
            {
                targetWs = wsUrl;
            }
        }
        return (mainWs, friendsWs, targetWs);
    }

    public static async Task<LiveSteamSnapshot> CaptureAsync(
        string themeRootDir,
        string pageKey,
        bool isHtmlMode,
        bool tryPixelCapture,
        bool allowAutoOpen)
    {
        var snap = new LiveSteamSnapshot();
        var (port, listDoc) = await ProbeActiveCdpAsync(themeRootDir, isHtmlMode);

        if (port <= 0 || listDoc == null)
        {
            bool steamRunning = Process.GetProcessesByName("steam").Length > 0;
            snap.StatusNote = (isHtmlMode && steamRunning)
                ? "当前 Steam 没有可用的实机预览连接，已使用模拟预览，不影响导出。"
                : "Steam 未运行或尚未就绪，当前显示模拟预览";
            return snap;
        }

        snap.Connected = true;

        try
        {
            var (mainWs, friendsWs, targetWs) = FindTargets(listDoc, pageKey);

            // If target window isn't open yet and auto-open is enabled, open it via steam:// URI!
            if (targetWs == null && allowAutoOpen && tryPixelCapture)
            {
                string? openUri = GetAutoOpenUri(pageKey);
                if (openUri != null && TryInvokeSteamUri(openUri))
                {
                    snap.AutoOpenedWindow = true;
                    await Task.Delay(950);
                    listDoc.Dispose();
                    (_, listDoc) = await ProbeActiveCdpAsync(themeRootDir, isHtmlMode);
                    if (listDoc != null)
                    {
                        (mainWs, friendsWs, targetWs) = FindTargets(listDoc, pageKey);
                    }
                }
            }

            // Stage A: Instant real data pull (<50ms, works even when Steam is minimized)
            if (mainWs != null) await PullRealLibraryInfoAsync(mainWs, snap);
            if (friendsWs != null) await PullRealFriendsInfoAsync(friendsWs, snap);

            if (targetWs == null)
            {
                snap.StatusNote = pageKey switch
                {
                    "login"   => "当前已登录，无法在不退出账号时自动弹出登录框（显示模拟预览）",
                    "overlay" => "当前未运行游戏，无法自动弹出游戏内覆盖层（显示模拟预览）",
                    "chat"    => "未检测到已打开的独立聊天窗，请先点开任意好友对话再点「拉取实机」",
                    _         => snap.GameNames.Count > 0
                        ? "该窗口未打开，已使用你的真实 Steam 数据模拟预览"
                        : "该 Steam 窗口当前未打开，显示模拟预览"
                };
                return snap;
            }

            // Stage B: Real transparent pixel capture
            if (tryPixelCapture)
            {
                var bmp = await TryCaptureTransparentPngAsync(targetWs);

                // If capture timed out (window minimized/hidden) and auto-open is allowed, wake window & retry once!
                if (bmp == null && allowAutoOpen)
                {
                    string? wakeUri = GetAutoOpenUri(pageKey);
                    if (wakeUri != null && TryInvokeSteamUri(wakeUri))
                    {
                        snap.AutoOpenedWindow = true;
                        await Task.Delay(750);
                        bmp = await TryCaptureTransparentPngAsync(targetWs);
                    }
                }

                if (bmp != null)
                {
                    snap.TransparentUiImage = bmp;
                    snap.StatusNote = snap.AutoOpenedWindow
                        ? $"已自动唤起并拉取 Steam 实机界面 ({bmp.PixelWidth}×{bmp.PixelHeight})"
                        : $"已拉取当前 Steam 实机界面 ({bmp.PixelWidth}×{bmp.PixelHeight})";
                    return snap;
                }
                snap.StatusNote = "窗口最小化或被遮挡，已用真实 Steam 数据预览（点「拉取实机」可自动唤起抓图）";
            }
            else
            {
                snap.StatusNote = snap.GameNames.Count > 0
                    ? "已同步你的真实 Steam 游戏库/好友信息"
                    : "当前为模拟预览模式";
            }
        }
        finally
        {
            listDoc?.Dispose();
        }

        return snap;
    }

    private static bool MatchesPageKey(string title, string low, string pageKey)
    {
        return pageKey switch
        {
            "main"     => title == "Steam",
            "friends"  => title.Contains("好友列表") || low.Contains("friends list"),
            "chat"     => (title.Contains("聊天") || low.Contains("chat")) && !low.Contains("root menu"),
            "login"    => title.Contains("登录") || low.Contains("sign in") || low.Contains("login"),
            "settings" => title.Contains("设置") || title.Contains("属性") || low.Contains("settings") || low.Contains("properties"),
            "overlay"  => low.Contains("sp overlay") || low.Contains("overlay"),
            _          => title == "Steam"
        };
    }

    private static async Task PullRealLibraryInfoAsync(string wsUrl, LiveSteamSnapshot snap)
    {
        const string expr = @"(() => {
          const games = [];
          const seen = new Set();
          const els = document.querySelectorAll('div, span');
          for (const el of els) {
            if (el.childElementCount !== 0) continue;
            const r = el.getBoundingClientRect();
            if (r.left < 10 || r.left > 240 || r.top < 150 || r.top > 850 || r.height < 12 || r.height > 30) continue;
            const t = (el.textContent || '').trim();
            if (t.length < 2 || t.length > 42 || seen.has(t)) continue;
            if (/^[\d\s()—-]+$/.test(t)) continue;
            seen.add(t);
            games.push(t);
            if (games.length >= 10) break;
          }
          let user = '';
          for (const el of els) {
            if (el.childElementCount !== 0) continue;
            const r = el.getBoundingClientRect();
            if (r.top >= 0 && r.top <= 42 && r.left > 400) {
              const t = (el.textContent || '').trim();
              if (t.length >= 2 && t.length <= 28 && !t.includes('¥') && !t.includes('$')) { user = t; break; }
            }
          }
          return JSON.stringify({ user, games });
        })()";

        string? val = await EvalStringAsync(wsUrl, expr, 1200);
        if (string.IsNullOrEmpty(val)) return;
        try
        {
            using var doc = JsonDocument.Parse(val);
            if (doc.RootElement.TryGetProperty("user", out var u)) snap.UserName = u.GetString() ?? "";
            if (doc.RootElement.TryGetProperty("games", out var arr))
            {
                foreach (var g in arr.EnumerateArray())
                {
                    var s = g.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) snap.GameNames.Add(s);
                }
            }
        }
        catch { }
    }

    private static async Task PullRealFriendsInfoAsync(string wsUrl, LiveSteamSnapshot snap)
    {
        const string expr = @"(() => {
          const list = [];
          const seen = new Set();
          const els = document.querySelectorAll('.friendGroup .playerName, .friend .playerName, .friendListHeaderContainer .playerName');
          for (const el of els) {
            const t = (el.textContent || '').trim();
            if (t.length >= 1 && t.length <= 30 && !seen.has(t)) {
              seen.add(t);
              list.push(t);
              if (list.length >= 7) break;
            }
          }
          return JSON.stringify(list);
        })()";

        string? val = await EvalStringAsync(wsUrl, expr, 1200);
        if (string.IsNullOrEmpty(val)) return;
        try
        {
            using var doc = JsonDocument.Parse(val);
            foreach (var f in doc.RootElement.EnumerateArray())
            {
                var s = f.GetString();
                if (!string.IsNullOrWhiteSpace(s)) snap.FriendLines.Add(s);
            }
        }
        catch { }
    }

    private static async Task<BitmapImage?> TryCaptureTransparentPngAsync(string wsUrl)
    {
        using var ws = new ClientWebSocket();
        using var cts = new CancellationTokenSource(2200);
        bool hidBg = false;
        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
            await SendAndWaitAsync(ws, 1, "Emulation.setDefaultBackgroundColorOverride",
                new { color = new { r = 0, g = 0, b = 0, a = 0 } }, cts.Token);
            await SendAndWaitAsync(ws, 2, "Runtime.evaluate",
                new { expression = "var b=document.getElementById('smh-bg-layer'); if(b){b.style.visibility='hidden';}" }, cts.Token);
            hidBg = true;

            using var capCts = new CancellationTokenSource(1600);
            var capDoc = await SendAndWaitAsync(ws, 3, "Page.captureScreenshot",
                new { format = "png" }, capCts.Token);

            await RestoreBgSafeAsync(ws);
            hidBg = false;

            if (capDoc != null &&
                capDoc.RootElement.TryGetProperty("result", out var res) &&
                res.TryGetProperty("data", out var dataProp))
            {
                string? b64 = dataProp.GetString();
                if (!string.IsNullOrEmpty(b64))
                {
                    byte[] bytes = Convert.FromBase64String(b64);
                    using var ms = new MemoryStream(bytes);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
        }
        catch
        {
            if (hidBg && ws.State == WebSocketState.Open)
            {
                await RestoreBgSafeAsync(ws);
            }
        }
        return null;
    }

    private static async Task RestoreBgSafeAsync(ClientWebSocket ws)
    {
        try
        {
            using var restoreCts = new CancellationTokenSource(800);
            await SendAndWaitAsync(ws, 4, "Runtime.evaluate",
                new { expression = "var b=document.getElementById('smh-bg-layer'); if(b){b.style.visibility='';}" }, restoreCts.Token);
            await SendAndWaitAsync(ws, 5, "Emulation.setDefaultBackgroundColorOverride", new { }, restoreCts.Token);
        }
        catch { }
    }

    private static async Task<string?> EvalStringAsync(string wsUrl, string expression, int timeoutMs)
    {
        using var ws = new ClientWebSocket();
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
            var doc = await SendAndWaitAsync(ws, 1, "Runtime.evaluate",
                new { expression, returnByValue = true, silent = true }, cts.Token);
            if (doc != null &&
                doc.RootElement.TryGetProperty("result", out var r1) &&
                r1.TryGetProperty("result", out var r2) &&
                r2.TryGetProperty("value", out var val))
            {
                return val.GetString();
            }
        }
        catch { }
        return null;
    }

    private static async Task<JsonDocument?> SendAndWaitAsync(
        ClientWebSocket ws, int id, string method, object @params, CancellationToken ct)
    {
        string payload = JsonSerializer.Serialize(new { id, method, @params });
        byte[] sendBuf = Encoding.UTF8.GetBytes(payload);
        await ws.SendAsync(sendBuf, WebSocketMessageType.Text, true, ct);

        byte[] recvBuf = new byte[65536];
        using var ms = new MemoryStream();
        while (!ct.IsCancellationRequested)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(recvBuf, ct);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(recvBuf, 0, result.Count);
            } while (!result.EndOfMessage);

            string text = Encoding.UTF8.GetString(ms.ToArray());
            if (text.Contains($"\"id\":{id}", StringComparison.Ordinal))
            {
                return JsonDocument.Parse(text);
            }
        }
        return null;
    }
}
