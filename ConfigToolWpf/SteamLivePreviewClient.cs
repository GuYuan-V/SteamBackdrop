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
            catch (Exception ex)
            {
                AppLogger.Warn("LivePreview", $"CDP probe failed on port={p}", ex);
            }
        }
        return (0, null);
    }

    private static string? GetAutoOpenUri(string pageKey)
    {
        return pageKey switch
        {
            "main"     => "steam://open/games",
            "store"    => "steam://open/store",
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

    private static (string? mainWs, string? friendsWs, string? storeWs, string? targetWs) FindTargets(JsonDocument doc, string pageKey)
    {
        string? mainWs = null;
        string? friendsWs = null;
        string? storeWs = null;
        string? targetWs = null;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("type", out var tp) || tp.GetString() != "page") continue;
            string title = item.TryGetProperty("title", out var tt) ? (tt.GetString() ?? "") : "";
            string url = item.TryGetProperty("url", out var uu) ? (uu.GetString() ?? "") : "";
            string wsUrl = item.TryGetProperty("webSocketDebuggerUrl", out var ws) ? (ws.GetString() ?? "") : "";
            if (string.IsNullOrEmpty(wsUrl)) continue;

            string low = title.ToLowerInvariant();
            string urlLow = url.ToLowerInvariant();
            if (title == "Steam") mainWs ??= wsUrl;
            if (title.Contains("好友列表") || low.Contains("friends list")) friendsWs ??= wsUrl;
            if (urlLow.StartsWith("https://store.steampowered.com", StringComparison.Ordinal))
                storeWs = wsUrl;
            else if (storeWs == null && urlLow.StartsWith("https://steamcommunity.com", StringComparison.Ordinal))
                storeWs = wsUrl;

            if (targetWs == null && MatchesPageKey(title, low, pageKey))
            {
                targetWs = wsUrl;
            }
        }
        if (pageKey == "store") targetWs = storeWs;
        return (mainWs, friendsWs, storeWs, targetWs);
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
        AppLogger.Info("LivePreview", $"CaptureAsync connected port={port} pageKey={pageKey} isHtmlMode={isHtmlMode} tryPixel={tryPixelCapture} allowAutoOpen={allowAutoOpen}");

        try
        {
            var (mainWs, friendsWs, storeWs, targetWs) = FindTargets(listDoc, pageKey);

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
                        (mainWs, friendsWs, storeWs, targetWs) = FindTargets(listDoc, pageKey);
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
                    "store"   => "未检测到已打开的商店/社区页面，请先在 Steam 切换到商店或社区",
                    "login"   => "当前已登录，无法在不退出账号时自动弹出登录框（显示模拟预览）",
                    "overlay" => "当前未运行游戏，无法自动弹出游戏内覆盖层（显示模拟预览）",
                    "chat"    => "未检测到已打开的独立聊天窗，请先点开任意好友对话再点「拉取实机」",
                    _         => snap.GameNames.Count > 0
                        ? "该窗口未打开，已使用你的真实 Steam 数据模拟预览"
                        : "该 Steam 窗口当前未打开，显示模拟预览"
                };
                return snap;
            }

            // Stage B: Real pixel capture (transparent when themed background layer is active)
            if (tryPixelCapture)
            {
                bool transparentTarget = true;
                if (pageKey == "store")
                {
                    string? hasBg = await EvalStringAsync(targetWs,
                        "document.documentElement.classList.contains('smh-store-bg') ? '1' : '0'", 900);
                    transparentTarget = hasBg == "1";
                }

                var bmp = await TryCapturePngAsync(targetWs, transparentTarget);

                // If capture timed out (window minimized/hidden) and auto-open is allowed, wake window & retry once!
                if (bmp == null && allowAutoOpen)
                {
                    string? wakeUri = GetAutoOpenUri(pageKey);
                    if (wakeUri != null && TryInvokeSteamUri(wakeUri))
                    {
                        snap.AutoOpenedWindow = true;
                        await Task.Delay(750);
                        bmp = await TryCapturePngAsync(targetWs, transparentTarget);
                    }
                }

                if (bmp != null)
                {
                    bool compositedStore = false;
                    if (pageKey == "main" && mainWs != null && storeWs != null)
                    {
                        var merged = await TryCompositeStoreIntoMainAsync(mainWs, storeWs, bmp);
                        if (merged != null)
                        {
                            bmp = merged;
                            compositedStore = true;
                        }
                    }

                    snap.TransparentUiImage = bmp;
                    string label = pageKey == "store"
                        ? (transparentTarget ? "商店/社区实机画面（透明叠加）" : "商店/社区实机画面（原版背景）")
                        : (compositedStore ? "Steam 主界面 + 商店/社区画面" : "Steam 实机界面");
                    snap.StatusNote = snap.AutoOpenedWindow
                        ? $"已自动唤起并拉取 {label} ({bmp.PixelWidth}×{bmp.PixelHeight})"
                        : $"已拉取当前 {label} ({bmp.PixelWidth}×{bmp.PixelHeight})";
                    AppLogger.Info("LivePreview", $"CaptureAsync ok pageKey={pageKey} composited={compositedStore} size={bmp.PixelWidth}x{bmp.PixelHeight}");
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

    private static async Task<BitmapImage?> TryCompositeStoreIntoMainAsync(string mainWs, string storeWs, BitmapImage mainBmp)
    {
        try
        {
            // Check whether the main window shows the Store/Community URL bar and measure the embedded slot.
            string? mainJson = await EvalStringAsync(mainWs, @"(() => {
              const text = document.body ? document.body.innerText : '';
              const hasWebUrl = /https:\/\/(?:store\.steampowered\.com|steamcommunity\.com)/i.test(text);
              let top = 96;
              let bottom = window.innerHeight - 44;
              for (const el of document.querySelectorAll('div, span')) {
                if (el.childElementCount !== 0) continue;
                const t = (el.textContent || '').trim();
                if (/^https:\/\/(?:store\.steampowered\.com|steamcommunity\.com)/i.test(t)) {
                  const r = el.getBoundingClientRect();
                  if (r.height > 8 && r.bottom > 50 && r.bottom < 160) {
                    top = Math.round(r.bottom + 6);
                    break;
                  }
                }
              }
              return JSON.stringify({ hasWebUrl, vw: window.innerWidth, vh: window.innerHeight, top, bottom, dpr: window.devicePixelRatio || 1 });
            })()", 900);
            if (string.IsNullOrEmpty(mainJson)) return null;

            using var meta = JsonDocument.Parse(mainJson);
            var root = meta.RootElement;
            bool hasWebUrl = root.TryGetProperty("hasWebUrl", out var hwu) && hwu.GetBoolean();
            int mainVw = root.GetProperty("vw").GetInt32();
            int topCss = root.GetProperty("top").GetInt32();
            int bottomCss = root.GetProperty("bottom").GetInt32();
            double dpr = root.GetProperty("dpr").GetDouble();
            if (!hasWebUrl) return null;

            string? hasBg = await EvalStringAsync(storeWs,
                "document.documentElement.classList.contains('smh-store-bg') ? '1' : '0'", 900);
            bool storeTransparent = hasBg == "1";

            var storeBmp = await TryCapturePngAsync(storeWs, storeTransparent);
            if (storeBmp == null) return null;

            int topPx = Math.Clamp((int)Math.Round(topCss * dpr), 0, mainBmp.PixelHeight - 50);
            int slotH = Math.Clamp((int)Math.Round((bottomCss - topCss) * dpr), 50, mainBmp.PixelHeight - topPx);
            if (mainVw <= 0) return null;

            using var mainMs = EncodeBitmapToStream(mainBmp);
            using var storeMs = EncodeBitmapToStream(storeBmp);
            using var mainDrawing = new System.Drawing.Bitmap(mainMs);
            using var storeDrawing = new System.Drawing.Bitmap(storeMs);
            using var combined = new System.Drawing.Bitmap(mainBmp.PixelWidth, mainBmp.PixelHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(combined))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                // Draw Store/Community into the center slot first, then overlay Steam's top/bottom bars on top.
                g.DrawImage(storeDrawing, new System.Drawing.Rectangle(0, topPx, mainBmp.PixelWidth, slotH));
                g.DrawImage(mainDrawing, new System.Drawing.Rectangle(0, 0, mainBmp.PixelWidth, mainBmp.PixelHeight));
            }
            return DrawingBitmapToBitmapImage(combined);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("LivePreview", "TryCompositeStoreIntoMainAsync failed", ex);
            return null;
        }
    }

    private static MemoryStream EncodeBitmapToStream(BitmapImage bmp)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        var ms = new MemoryStream();
        enc.Save(ms);
        ms.Position = 0;
        return ms;
    }

    private static BitmapImage DrawingBitmapToBitmapImage(System.Drawing.Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var outBmp = new BitmapImage();
        outBmp.BeginInit();
        outBmp.CacheOption = BitmapCacheOption.OnLoad;
        outBmp.StreamSource = ms;
        outBmp.EndInit();
        outBmp.Freeze();
        return outBmp;
    }

    private static async Task<BitmapImage?> TryCapturePngAsync(string wsUrl, bool transparentBg)
    {
        using var ws = new ClientWebSocket();
        using var cts = new CancellationTokenSource(4000);
        bool hidBg = false;
        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
            if (transparentBg)
            {
                await SendAndWaitAsync(ws, 1, "Emulation.setDefaultBackgroundColorOverride",
                    new { color = new { r = 0, g = 0, b = 0, a = 0 } }, cts.Token);
                await SendAndWaitAsync(ws, 2, "Runtime.evaluate",
                    new { expression = "var b=document.getElementById('smh-bg-layer'); if(b){b.style.visibility='hidden';}" }, cts.Token);
                hidBg = true;
            }

            using var capCts = new CancellationTokenSource(3200);
            var capDoc = await SendAndWaitAsync(ws, 3, "Page.captureScreenshot",
                new { format = "png" }, capCts.Token);

            if (hidBg)
            {
                await RestoreBgSafeAsync(ws);
                hidBg = false;
            }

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
        catch (Exception ex)
        {
            AppLogger.Warn("LivePreview", $"TryCapturePngAsync failed transparent={transparentBg}", ex);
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

    public static async Task<string?> TryCollectRuntimeLogsAsync(string? steamDir, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(steamDir)) return null;
        var ports = new List<int>();
        foreach (string portFile in new[]
        {
            Path.Combine(steamDir, "steam_mh", "cdp_port.txt"),
            Path.Combine(steamDir, "steamui", "steam_mh_static", "cdp_port.txt")
        })
        {
            try
            {
                if (File.Exists(portFile) && int.TryParse(File.ReadAllText(portFile).Trim(), out int p) &&
                    p > 0 && p <= 65535 && !ports.Contains(p))
                {
                    ports.Add(p);
                }
            }
            catch { }
        }
        if (!ports.Contains(8080)) ports.Add(8080);

        foreach (int p in ports)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var httpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                httpCts.CancelAfter(800);
                string json = await LocalHttp.GetStringAsync($"http://127.0.0.1:{p}/json/list", httpCts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                string? sharedWs = null;
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (!item.TryGetProperty("type", out var tp) || tp.GetString() != "page") continue;
                    string title = item.TryGetProperty("title", out var tt) ? (tt.GetString() ?? "") : "";
                    if (string.Equals(title, "SharedJSContext", StringComparison.OrdinalIgnoreCase))
                    {
                        sharedWs = item.TryGetProperty("webSocketDebuggerUrl", out var ws) ? ws.GetString() : null;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(sharedWs)) continue;

                const string expr = @"(() => {
                  const status = window.__steamMhDllStatus || '方案 B（零 DLL）';
                  const rev = window.__steamMhStorePayload?.rev || '';
                  const logs = typeof window.__steamMhGetLogs === 'function' ? window.__steamMhGetLogs().join('\n') : '';
                  return 'DLLStatus: ' + status + '\nStorePayloadRev: ' + rev + '\n---\n' + logs;
                })()";
                string? text = await EvalStringAsync(sharedWs, expr, 800).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(text)) return text;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("LogExport", $"Live Steam JS log probe skipped on port={p}", ex);
            }
        }
        return null;
    }
}
