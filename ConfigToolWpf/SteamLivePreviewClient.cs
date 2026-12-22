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
    public bool OpaqueCapture { get; set; }
    public bool Unchanged { get; set; }
    public string PageFingerprint { get; set; } = "";
    public string StatusNote { get; set; } = "";
    public BitmapImage? TransparentUiImage { get; set; }
    public string UserName { get; set; } = "";
    public List<string> GameNames { get; set; } = new();
    public List<string> FriendLines { get; set; } = new();
}

public sealed record ActiveSteamFocus(string PageKey, string ObservedKey, string WindowTitle, bool Connected);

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

    private static List<int> ReadRecordedDllPorts(string steamOrThemeDir)
    {
        var entries = new List<(int port, DateTime mtime)>();
        var dirs = new List<string>();
        try
        {
            // Support both Steam root dir and legacy <steamDir>\steam_mh passed by callers.
            string leaf = Path.GetFileName(steamOrThemeDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.Equals(leaf, "steam_mh", StringComparison.OrdinalIgnoreCase))
            {
                string? parent = Path.GetDirectoryName(steamOrThemeDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrEmpty(parent))
                    dirs.Add(Path.Combine(parent, "steamui", "steam_mh_static"));
                dirs.Add(steamOrThemeDir);
            }
            else
            {
                dirs.Add(Path.Combine(steamOrThemeDir, "steamui", "steam_mh_static"));
                dirs.Add(Path.Combine(steamOrThemeDir, "steam_mh"));
                dirs.Add(steamOrThemeDir);
            }
        }
        catch { }

        foreach (string dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string portFile = Path.Combine(dir, "cdp_port.txt");
                if (File.Exists(portFile))
                {
                    using var fs = new FileStream(portFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs);
                    string txt = sr.ReadToEnd().Trim();
                    if (int.TryParse(txt, out int p) && p > 0 && p <= 65535)
                        entries.Add((p, File.GetLastWriteTimeUtc(portFile)));
                }
                string logFile = Path.Combine(dir, "steam_mh.log");
                if (File.Exists(logFile))
                {
                    using var fs = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length > 256 * 1024) fs.Seek(-256 * 1024, SeekOrigin.End);
                    using var sr = new StreamReader(fs);
                    string content = sr.ReadToEnd();
                    var matches = Regex.Matches(content, @"(?:port=|127\.0\.0\.1:)(\d+)");
                    if (matches.Count > 0 && int.TryParse(matches[^1].Groups[1].Value, out int lp) && lp > 0 && lp <= 65535)
                        entries.Add((lp, File.GetLastWriteTimeUtc(logFile)));
                }
            }
            catch { }
        }

        return entries
            .OrderByDescending(e => e.mtime)
            .Select(e => e.port)
            .Distinct()
            .ToList();
    }

    private static async Task<(int port, JsonDocument? listDoc)> ProbeActiveCdpAsync(string themeRootDir, bool isHtmlMode, CancellationToken ct = default)
    {
        var candidates = new List<int>();
        var recorded = ReadRecordedDllPorts(themeRootDir);

        if (isHtmlMode)
        {
            candidates.Add(8080); // Steam official .cef-enable-remote-debugging port
            foreach (int rp in recorded)
                if (rp != 8080) candidates.Add(rp);
        }
        else
        {
            foreach (int rp in recorded) candidates.Add(rp);
            if (!candidates.Contains(8080)) candidates.Add(8080);
        }

        foreach (int p in candidates)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                string json = await LocalHttp.GetStringAsync($"http://127.0.0.1:{p}/json/list", ct);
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

    internal static bool IsMenuTitle(string title, string low) =>
        title is "SharedJSContext" or "Steam Client WebHelper" ||
        low.StartsWith("devtools", StringComparison.Ordinal) ||
        low.Contains("supernav") ||
        low.Contains("root menu") ||
        low.Contains("account menu") ||
        low.Contains("notifications menu") ||
        low.Contains("contextmenu");

    public static bool IsFriendsListTitle(string title, string low)
    {
        string trimmed = title.Trim();
        string trimmedLow = low.Trim();
        return trimmed is "好友" || trimmedLow == "friends" ||
               title.Contains("好友列表", StringComparison.Ordinal) ||
               title.Contains("好友名單", StringComparison.Ordinal) ||
               title.Contains("好友与聊天", StringComparison.Ordinal) ||
               title.Contains("好友與聊天", StringComparison.Ordinal) ||
               low.Contains("friends list", StringComparison.Ordinal) ||
               low.Contains("friends & chat", StringComparison.Ordinal);
    }

    internal static bool IsLoginTitle(string title, string low) =>
        title.Contains("登录", StringComparison.Ordinal) ||
        title.Contains("登入", StringComparison.Ordinal) ||
        title.Contains("谁要玩", StringComparison.Ordinal) ||
        title.Contains("选择帐户", StringComparison.Ordinal) ||
        title.Contains("选择账户", StringComparison.Ordinal) ||
        title.Contains("切换帐户", StringComparison.Ordinal) ||
        title.Contains("切换账户", StringComparison.Ordinal) ||
        low.Contains("sign in", StringComparison.Ordinal) ||
        low.Contains("login", StringComparison.Ordinal) ||
        low.Contains("who's playing", StringComparison.Ordinal) ||
        low.Contains("choose account", StringComparison.Ordinal) ||
        low.Contains("switch account", StringComparison.Ordinal);

    internal static bool IsSettingsTitle(string title, string low) =>
        title.Contains("设置", StringComparison.Ordinal) ||
        title.Contains("設定", StringComparison.Ordinal) ||
        title.Contains("属性", StringComparison.Ordinal) ||
        low.Contains("settings", StringComparison.Ordinal) ||
        low.Contains("properties", StringComparison.Ordinal);

    internal static bool IsOverlayTitle(string title, string low) =>
        low.Contains("sp overlay", StringComparison.Ordinal) ||
        low.Contains("overlay", StringComparison.Ordinal);

    public static bool IsChatTitle(string title, string low) =>
        !IsMenuTitle(title, low) &&
        !IsFriendsListTitle(title, low) &&
        (title.Contains("聊天", StringComparison.Ordinal) || low.Contains("chat", StringComparison.Ordinal));

    private static (string? sharedWs, string? mainWs, string? friendsWs, string? storeWs, string? targetWs,
                    List<(string url, string wsUrl)> webTargets,
                    List<(string title, string url, string wsUrl)> pageTargets) FindTargets(JsonDocument doc, string pageKey)
    {
        string? sharedWs = null;
        string? mainWs = null;
        string? friendsWs = null;
        string? storeWs = null;
        string? targetWs = null;
        var webTargets = new List<(string url, string wsUrl)>();
        var pageTargets = new List<(string title, string url, string wsUrl)>();

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("type", out var tp) || tp.GetString() != "page") continue;
            string title = item.TryGetProperty("title", out var tt) ? (tt.GetString() ?? "") : "";
            string url = item.TryGetProperty("url", out var uu) ? (uu.GetString() ?? "") : "";
            string wsUrl = item.TryGetProperty("webSocketDebuggerUrl", out var ws) ? (ws.GetString() ?? "") : "";
            if (string.IsNullOrEmpty(wsUrl)) continue;

            pageTargets.Add((title, url, wsUrl));
            string low = title.ToLowerInvariant();
            string urlLow = url.ToLowerInvariant();
            if (string.Equals(title, "SharedJSContext", StringComparison.OrdinalIgnoreCase)) sharedWs ??= wsUrl;
            if (title == "Steam") mainWs ??= wsUrl;
            if (!IsMenuTitle(title, low) && IsFriendsListTitle(title, low)) friendsWs ??= wsUrl;
            if (urlLow.StartsWith("https://store.steampowered.com", StringComparison.Ordinal) ||
                urlLow.StartsWith("https://steamcommunity.com", StringComparison.Ordinal))
            {
                webTargets.Add((url, wsUrl));
                storeWs ??= wsUrl;
            }

            if (targetWs == null && MatchesPageKey(title, low, pageKey))
            {
                targetWs = wsUrl;
            }
        }
        if (pageKey == "store") targetWs = storeWs;
        return (sharedWs, mainWs, friendsWs, storeWs, targetWs, webTargets, pageTargets);
    }

    private sealed record ChatPopupCandidate(string Name, string Title, bool IsFriendsWin, bool InTabSetPopup, bool HasChatDom, bool HasFriendsDom, bool Focused, bool Hidden);

    private static async Task<List<ChatPopupCandidate>> QuerySharedChatPopupsAsync(string sharedWs)
    {
        var list = new List<ChatPopupCandidate>();
        const string expr = @"(() => {
          try {
            const pm = window.g_PopupManager;
            if (!pm || !pm.m_mapPopups) return '[]';
            const root = window.g_FriendsUIApp?.m_UIStore?.m_mapChatBrowserContexts?.get('ROOT');
            const friendsWin = root?.m_FriendsListWindow || null;
            const tabSetPopups = new Set();
            if (root?.m_mapTabSetToPopup) {
              root.m_mapTabSetToPopup.forEach(p => { if (p) tabSetPopups.add(p); });
            }
            const out = [];
            pm.m_mapPopups.forEach((p, k) => {
              const w = p?.m_popup || p?.window;
              const d = w?.document;
              if (!d) return;
              const name = String(p.m_strName || k || '');
              const title = String(d.title || p.m_strTitle || '');
              const isFriendsWin = !!(friendsWin && (p === friendsWin || w === friendsWin || (friendsWin.m_popup && w === friendsWin.m_popup)));
              const inTabSetPopup = tabSetPopups.has(p) || (w && [...tabSetPopups].some(tp => tp === w || tp?.m_popup === w || tp?.popup?.GetWindow?.() === w));
              const hasChatDom = !!d.querySelector('.chatWindow, .ChatTabs, .chatHistoryScroll, .chatDialogs, .chatEntry');
              const hasFriendsDom = !!d.querySelector('.friendlist, .friendListHeaderContainer');
              let focused = false;
              try { focused = !!d.hasFocus?.(); } catch (_) {}
              out.push({ name, title, isFriendsWin, inTabSetPopup, hasChatDom, hasFriendsDom, focused, hidden: !!d.hidden });
            });
            return JSON.stringify(out);
          } catch (_) { return '[]'; }
        })()";
        string? raw = await EvalStringAsync(sharedWs, expr, 650).ConfigureAwait(false);
        if (string.IsNullOrEmpty(raw)) return list;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                list.Add(new ChatPopupCandidate(
                    el.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "",
                    el.TryGetProperty("title", out var t) ? (t.GetString() ?? "") : "",
                    el.TryGetProperty("isFriendsWin", out var fw) && fw.GetBoolean(),
                    el.TryGetProperty("inTabSetPopup", out var ts) && ts.GetBoolean(),
                    el.TryGetProperty("hasChatDom", out var hc) && hc.GetBoolean(),
                    el.TryGetProperty("hasFriendsDom", out var hf) && hf.GetBoolean(),
                    el.TryGetProperty("focused", out var fo) && fo.GetBoolean(),
                    el.TryGetProperty("hidden", out var hi) && hi.GetBoolean()));
            }
        }
        catch { }
        return list;
    }

    private static bool IsStandaloneChatPopup(ChatPopupCandidate c)
    {
        if (c.IsFriendsWin) return false;
        string lowTitle = c.Title.ToLowerInvariant();
        string lowName = c.Name.ToLowerInvariant();
        if (IsMenuTitle(c.Title, lowTitle) || IsFriendsListTitle(c.Title, lowTitle) ||
            IsSettingsTitle(c.Title, lowTitle) || IsLoginTitle(c.Title, lowTitle) || IsOverlayTitle(c.Title, lowTitle))
            return false;
        if (c.Title == "Steam" || Regex.IsMatch(c.Name, @"^(SP Desktop|MainWindow)(?:_uid\d+)?$", RegexOptions.IgnoreCase))
            return false;
        if (c.InTabSetPopup || Regex.IsMatch(lowName, @"^chat")) return true;
        return c.HasChatDom && !c.HasFriendsDom;
    }

    private static async Task<(string? wsUrl, string? label, bool isDockedFallback)> ResolveChatTargetAsync(
        string? sharedWs,
        string? mainWs,
        string? friendsWs,
        List<(string title, string url, string wsUrl)> pageTargets,
        string? preferredChatTitle,
        CancellationToken ct)
    {
        var excludedWs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(mainWs)) excludedWs.Add(mainWs);
        if (!string.IsNullOrEmpty(friendsWs)) excludedWs.Add(friendsWs);

        // Priority 1: Inspect Steam's SharedJSContext popup manager for standalone chat popups.
        if (!string.IsNullOrEmpty(sharedWs) && !ct.IsCancellationRequested)
        {
            var popups = await QuerySharedChatPopupsAsync(sharedWs).ConfigureAwait(false);
            var standalones = popups.Where(IsStandaloneChatPopup).ToList();
            if (standalones.Count > 0)
            {
                var ordered = standalones
                    .OrderByDescending(c => !string.IsNullOrEmpty(preferredChatTitle) && string.Equals(c.Title, preferredChatTitle, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(c => c.Focused)
                    .ThenBy(c => c.Hidden)
                    .ToList();
                foreach (var c in ordered)
                {
                    var match = pageTargets.FirstOrDefault(t =>
                        !excludedWs.Contains(t.wsUrl) &&
                        t.url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) &&
                        !IsMenuTitle(t.title, t.title.ToLowerInvariant()) &&
                        !IsFriendsListTitle(t.title, t.title.ToLowerInvariant()) &&
                        string.Equals(t.title, c.Title, StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrEmpty(match.wsUrl))
                    {
                        return (match.wsUrl, c.Title, false);
                    }
                }
            }
        }

        // Priority 2: Direct CDP DOM probe on non-menu about:blank candidate windows.
        var directCandidates = pageTargets
            .Where(t => !excludedWs.Contains(t.wsUrl) &&
                        t.url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase))
            .Where(t =>
            {
                string low = t.title.ToLowerInvariant();
                return !IsMenuTitle(t.title, low) &&
                       !IsFriendsListTitle(t.title, low) &&
                       !IsLoginTitle(t.title, low) &&
                       !IsSettingsTitle(t.title, low) &&
                       !IsOverlayTitle(t.title, low) &&
                       t.title != "Steam";
            })
            .OrderByDescending(t => !string.IsNullOrEmpty(preferredChatTitle) && string.Equals(t.title, preferredChatTitle, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var t in directCandidates)
        {
            if (ct.IsCancellationRequested) break;
            const string probeExpr = @"(() => {
              const name = String(window.name || '');
              const cls = String(document.documentElement?.className || '');
              const hasChat = !!document.querySelector('.chatWindow, .ChatTabs, .chatHistoryScroll, .chatDialogs, .chatEntry');
              const hasFriends = !!document.querySelector('.friendlist, .friendListHeaderContainer');
              if (/^chat/i.test(name) || cls.includes('smh-chat') || (hasChat && !hasFriends)) return '1';
              return '0';
            })()";
            if (await EvalStringAsync(t.wsUrl, probeExpr, 500).ConfigureAwait(false) == "1")
            {
                return (t.wsUrl, t.title, false);
            }
        }

        // Priority 3: Docked chat fallback ONLY when the Friends window actively shows an open chat pane.
        if (!string.IsNullOrEmpty(friendsWs) && !ct.IsCancellationRequested)
        {
            const string dockedExpr = @"(() => {
              const els = document.querySelectorAll('.chatHistoryScroll, .chatEntry, .chatDialogs');
              for (const el of els) {
                const r = el.getBoundingClientRect();
                if (r.width > 120 && r.height > 80) return '1';
              }
              return '0';
            })()";
            if (await EvalStringAsync(friendsWs, dockedExpr, 500).ConfigureAwait(false) == "1")
            {
                return (friendsWs, "内嵌聊天窗口", true);
            }
        }

        return (null, null, false);
    }

    public static async Task<ActiveSteamFocus?> DetectActivePageAsync(string steamDir, bool isHtmlMode, CancellationToken ct = default)
    {
        var windows = SteamWindowMirror.ListWindowsInZOrder(steamDir);
        var topWin = windows.FirstOrDefault(w => !w.Minimized);
        if (topWin == null) return null;

        string title = topWin.Title;
        string low = title.ToLowerInvariant();
        var (port, listDoc) = await ProbeActiveCdpAsync(steamDir, isHtmlMode, ct).ConfigureAwait(false);
        bool connected = port > 0 && listDoc != null;

        try
        {
            string? pageKey = null;
            if (!connected)
            {
                if (title == "Steam") pageKey = "main";
                else if (IsLoginTitle(title, low)) pageKey = "login";
                else if (IsSettingsTitle(title, low)) pageKey = "settings";
                else if (IsOverlayTitle(title, low)) pageKey = "overlay";
                else if (IsFriendsListTitle(title, low)) pageKey = "friends";
                else if (IsChatTitle(title, low)) pageKey = "chat";
            }
            else
            {
                var (sharedWs, mainWs, _, _, _, webTargets, pageTargets) = FindTargets(listDoc!, "main");
                if (title == "Steam")
                {
                    if (!string.IsNullOrEmpty(mainWs))
                    {
                        const string mainStateExpr = @"(() => {
                          if (document.documentElement?.classList?.contains('smh-loading-active')) return 'loading';
                          for (const el of document.querySelectorAll('div, span, input')) {
                            if (el.childElementCount !== 0) continue;
                            const r = el.getBoundingClientRect();
                            if (r.height < 8 || r.bottom < 45 || r.bottom > 165 || r.width < 80) continue;
                            const t = (el.tagName === 'INPUT' ? el.value : (el.textContent || '')).trim();
                            if (/^https:\/\/(?:store\.steampowered\.com|steamcommunity\.com)/i.test(t)) return 'store';
                          }
                          return 'main';
                        })()";
                        string? state = await EvalStringAsync(mainWs, mainStateExpr, 550).ConfigureAwait(false);
                        pageKey = state switch
                        {
                            "loading" => "loading",
                            "store" when webTargets.Count > 0 => "store",
                            _ => "main"
                        };
                    }
                    else
                    {
                        pageKey = "main";
                    }
                }
                else if (IsLoginTitle(title, low))
                {
                    var loginTarget = pageTargets.FirstOrDefault(t => IsLoginTitle(t.title, t.title.ToLowerInvariant()));
                    if (!string.IsNullOrEmpty(loginTarget.wsUrl))
                    {
                        string? isLoading = await EvalStringAsync(loginTarget.wsUrl,
                            "document.documentElement?.classList?.contains('smh-loading-active') ? '1' : '0'", 450).ConfigureAwait(false);
                        pageKey = isLoading == "1" ? "loading" : "login";
                    }
                    else
                    {
                        pageKey = "login";
                    }
                }
                else if (IsSettingsTitle(title, low)) pageKey = "settings";
                else if (IsOverlayTitle(title, low)) pageKey = "overlay";
                else if (IsFriendsListTitle(title, low)) pageKey = "friends";
                else if (IsChatTitle(title, low)) pageKey = "chat";
                else
                {
                    bool confirmedChat = false;
                    if (!string.IsNullOrEmpty(sharedWs))
                    {
                        var popups = await QuerySharedChatPopupsAsync(sharedWs).ConfigureAwait(false);
                        confirmedChat = popups.Any(p => IsStandaloneChatPopup(p) && string.Equals(p.Title, title, StringComparison.OrdinalIgnoreCase));
                    }
                    if (!confirmedChat)
                    {
                        var match = pageTargets.FirstOrDefault(t =>
                            t.url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(t.title, title, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrEmpty(match.wsUrl))
                        {
                            const string chatProbeExpr = @"(() => {
                              const name = String(window.name || '');
                              const cls = String(document.documentElement?.className || '');
                              const hasChat = !!document.querySelector('.chatWindow, .ChatTabs, .chatHistoryScroll, .chatDialogs, .chatEntry');
                              const hasFriends = !!document.querySelector('.friendlist, .friendListHeaderContainer');
                              return (/^chat/i.test(name) || cls.includes('smh-chat') || (hasChat && !hasFriends)) ? '1' : '0';
                            })()";
                            confirmedChat = await EvalStringAsync(match.wsUrl, chatProbeExpr, 450).ConfigureAwait(false) == "1";
                        }
                    }
                    if (confirmedChat) pageKey = "chat";
                }
            }

            if (pageKey == null) return null;
            return new ActiveSteamFocus(pageKey, $"{topWin.Handle.ToInt64()}:{pageKey}", title, connected);
        }
        finally
        {
            listDoc?.Dispose();
        }
    }

    public static async Task<LiveSteamSnapshot> CaptureAsync(
        string themeRootDir,
        string pageKey,
        bool isHtmlMode,
        bool tryPixelCapture,
        bool allowAutoOpen,
        CancellationToken ct = default,
        bool opaqueCapture = false,
        string? previousFingerprint = null,
        bool skipMetadataPull = false,
        bool silentLog = false,
        string? preferredChatTitle = null)
    {
        var snap = new LiveSteamSnapshot();
        var (port, listDoc) = await ProbeActiveCdpAsync(themeRootDir, isHtmlMode, ct);

        if (port <= 0 || listDoc == null)
        {
            var procs = Process.GetProcessesByName("steam");
            bool steamRunning = procs.Length > 0;
            foreach (var pr in procs) pr.Dispose();
            snap.StatusNote = (isHtmlMode && steamRunning)
                ? "当前 Steam 没有可用的实机预览连接，已使用模拟预览，不影响导出。"
                : "Steam 未运行或尚未就绪，当前显示模拟预览";
            return snap;
        }

        snap.Connected = true;
        if (!silentLog)
            AppLogger.Info("LivePreview", $"CaptureAsync connected port={port} pageKey={pageKey} isHtmlMode={isHtmlMode} tryPixel={tryPixelCapture} allowAutoOpen={allowAutoOpen} opaque={opaqueCapture}");

        try
        {
            var (sharedWs, mainWs, friendsWs, storeWs, targetWs, webTargets, pageTargets) = FindTargets(listDoc, pageKey);
            string? resolvedChatLabel = null;
            bool chatDockedFallback = false;

            if (pageKey == "loading")
            {
                var loginTarget = pageTargets.FirstOrDefault(t => IsLoginTitle(t.title, t.title.ToLowerInvariant()));
                targetWs = !string.IsNullOrEmpty(loginTarget.wsUrl) ? loginTarget.wsUrl : mainWs;
            }
            else if (pageKey == "chat")
            {
                var chatRes = await ResolveChatTargetAsync(sharedWs, mainWs, friendsWs, pageTargets, preferredChatTitle, ct).ConfigureAwait(false);
                targetWs = chatRes.wsUrl;
                resolvedChatLabel = chatRes.label;
                chatDockedFallback = chatRes.isDockedFallback;
            }

            // If target window isn't open yet and auto-open is enabled, open it via steam:// URI!
            if (targetWs == null && allowAutoOpen && tryPixelCapture)
            {
                string? openUri = GetAutoOpenUri(pageKey);
                if (openUri != null && TryInvokeSteamUri(openUri))
                {
                    snap.AutoOpenedWindow = true;
                    await Task.Delay(950, ct);
                    listDoc.Dispose();
                    (_, listDoc) = await ProbeActiveCdpAsync(themeRootDir, isHtmlMode, ct);
                    if (listDoc != null)
                    {
                        (sharedWs, mainWs, friendsWs, storeWs, targetWs, webTargets, pageTargets) = FindTargets(listDoc, pageKey);
                        if (pageKey == "chat")
                        {
                            var chatRes = await ResolveChatTargetAsync(sharedWs, mainWs, friendsWs, pageTargets, preferredChatTitle, ct).ConfigureAwait(false);
                            targetWs = chatRes.wsUrl;
                            resolvedChatLabel = chatRes.label;
                            chatDockedFallback = chatRes.isDockedFallback;
                        }
                    }
                }
            }

            // Stage A: Instant real data pull (<50ms, works even when Steam is minimized)
            if (!skipMetadataPull)
            {
                if (mainWs != null) await PullRealLibraryInfoAsync(mainWs, snap);
                if (friendsWs != null) await PullRealFriendsInfoAsync(friendsWs, snap);
            }

            if (targetWs == null)
            {
                snap.StatusNote = pageKey switch
                {
                    "store"   => "未检测到已打开的商店/社区页面，请先在 Steam 切换到商店或社区",
                    "login"   => "当前已登录，无法在不退出账号时自动弹出登录框（显示模拟预览）",
                    "overlay" => "当前未运行游戏，无法自动弹出游戏内覆盖层（显示模拟预览）",
                    "chat"    => "未检测到已打开的独立聊天窗（请先双击任意好友打开对话；若是内嵌聊天模式，请先点开对话标签）",
                    _         => snap.GameNames.Count > 0
                        ? "该窗口未打开，已使用你的真实 Steam 数据模拟预览"
                        : "该 Steam 窗口当前未打开，显示模拟预览"
                };
                return snap;
            }

            // Stage B: Real pixel capture (opaque when live sync is active to avoid blinking Steam's wallpaper)
            if (tryPixelCapture)
            {
                string fp = await GetPageFingerprintAsync(targetWs, webTargets, pageKey);
                snap.PageFingerprint = fp;
                if (!opaqueCapture && !string.IsNullOrEmpty(previousFingerprint) &&
                    !string.IsNullOrEmpty(fp) && fp == previousFingerprint)
                {
                    snap.Unchanged = true;
                    return snap;
                }

                bool transparentTarget = !opaqueCapture;
                if (transparentTarget && pageKey == "store")
                {
                    string? hasBg = await EvalStringAsync(targetWs,
                        "document.documentElement.classList.contains('smh-store-bg') ? '1' : '0'", 900);
                    transparentTarget = hasBg == "1";
                }

                var bmp = await TryCapturePngAsync(targetWs, transparentTarget, ct);

                // If capture timed out (window minimized/hidden) and auto-open is allowed, wake window & retry once!
                if (bmp == null && allowAutoOpen && !ct.IsCancellationRequested)
                {
                    string? wakeUri = GetAutoOpenUri(pageKey);
                    if (wakeUri != null && TryInvokeSteamUri(wakeUri))
                    {
                        snap.AutoOpenedWindow = true;
                        await Task.Delay(750, ct);
                        bmp = await TryCapturePngAsync(targetWs, transparentTarget, ct);
                    }
                }

                if (bmp != null)
                {
                    bool compositedStore = false;
                    if (pageKey == "main" && mainWs != null && webTargets.Count > 0 && !ct.IsCancellationRequested)
                    {
                        var merged = await TryCompositeStoreIntoMainAsync(mainWs, webTargets, bmp, opaqueCapture, ct);
                        if (merged != null)
                        {
                            bmp = merged;
                            compositedStore = true;
                        }
                    }

                    snap.TransparentUiImage = bmp;
                    snap.OpaqueCapture = !transparentTarget;
                    string label = pageKey switch
                    {
                        "store" => transparentTarget ? "商店/社区实机画面（透明叠加）" : (opaqueCapture ? "商店/社区实机画面（实时合成）" : "商店/社区实机画面（原版背景）"),
                        "chat"  => chatDockedFallback
                            ? "内嵌聊天窗口（好友列表合并模式）"
                            : (!string.IsNullOrEmpty(resolvedChatLabel) ? $"聊天窗口「{resolvedChatLabel}」" : "Steam 聊天窗口"),
                        _       => compositedStore ? "Steam 主界面 + 商店/社区画面" : (opaqueCapture ? "Steam 实机画面（实时合成）" : "Steam 实机界面")
                    };
                    snap.StatusNote = snap.AutoOpenedWindow
                        ? $"已自动唤起并拉取 {label} ({bmp.PixelWidth}×{bmp.PixelHeight})"
                        : $"已拉取当前 {label} ({bmp.PixelWidth}×{bmp.PixelHeight})";
                    if (!silentLog)
                        AppLogger.Info("LivePreview", $"CaptureAsync ok pageKey={pageKey} composited={compositedStore} opaque={snap.OpaqueCapture} size={bmp.PixelWidth}x{bmp.PixelHeight}");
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

    private static async Task<string> GetPageFingerprintAsync(string targetWs, List<(string url, string wsUrl)> webTargets, string pageKey)
    {
        const string expr = @"(() => {
          try {
            const de = document.documentElement;
            const b = document.body;
            const txt = (b && b.innerText ? b.innerText : '').replace(/\s+/g, ' ').slice(0, 180);
            return location.href + '|' + window.innerWidth + 'x' + window.innerHeight + '|' +
                   Math.round(window.scrollY || 0) + '|' + document.title + '|' +
                   (de ? (de.getAttribute('data-smh-rev') || '') : '') + '|' + txt;
          } catch (e) { return ''; }
        })()";
        string fp = await EvalStringAsync(targetWs, expr, 650) ?? "";
        if (pageKey == "main" && webTargets.Count > 0)
        {
            fp += "|web:" + string.Join(",", webTargets.Select(w => w.url));
        }
        return fp;
    }

    public static bool MatchesPageKey(string title, string low, string pageKey)
    {
        if (IsMenuTitle(title, low)) return false;
        return pageKey switch
        {
            "main"     => title == "Steam",
            "friends"  => IsFriendsListTitle(title, low),
            "chat"     => IsChatTitle(title, low),
            "login"    => IsLoginTitle(title, low),
            "settings" => IsSettingsTitle(title, low),
            "overlay"  => IsOverlayTitle(title, low),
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

    private static async Task<BitmapImage?> TryCompositeStoreIntoMainAsync(
        string mainWs, List<(string url, string wsUrl)> webTargets, BitmapImage mainBmp, bool opaqueCapture = false, CancellationToken ct = default, bool hideChromeForTemplate = false)
    {
        try
        {
            if (mainBmp.PixelHeight <= 100 || mainBmp.PixelWidth <= 100 || webTargets.Count == 0) return null;

            // Only inspect Steam's upper URL bar region (avoid false-positives from Library news text).
            string? mainJson = await EvalStringAsync(mainWs, @"(() => {
              let urlText = '';
              let top = 96;
              let bottom = window.innerHeight - 44;
              for (const el of document.querySelectorAll('div, span, input')) {
                if (el.childElementCount !== 0) continue;
                const r = el.getBoundingClientRect();
                if (r.height < 8 || r.bottom < 45 || r.bottom > 165 || r.width < 80) continue;
                const t = (el.tagName === 'INPUT' ? el.value : (el.textContent || '')).trim();
                if (/^https:\/\/(?:store\.steampowered\.com|steamcommunity\.com)/i.test(t)) {
                  urlText = t;
                  top = Math.round(r.bottom + 6);
                  break;
                }
              }
              return JSON.stringify({ urlText, vw: window.innerWidth, vh: window.innerHeight, top, bottom });
            })()", 900);
            if (string.IsNullOrEmpty(mainJson)) return null;

            using var meta = JsonDocument.Parse(mainJson);
            var root = meta.RootElement;
            string urlText = root.TryGetProperty("urlText", out var ut) ? (ut.GetString() ?? "") : "";
            int mainVw = root.GetProperty("vw").GetInt32();
            int mainVh = root.GetProperty("vh").GetInt32();
            int topCss = root.GetProperty("top").GetInt32();
            int bottomCss = root.GetProperty("bottom").GetInt32();
            if (string.IsNullOrEmpty(urlText) || mainVw <= 0 || mainVh <= 0) return null;

            // Match the exact tab displayed in Steam's URL bar.
            string? storeWs = null;
            string urlLow = urlText.ToLowerInvariant();
            foreach (var wt in webTargets)
            {
                if (string.Equals(wt.url, urlText, StringComparison.OrdinalIgnoreCase) ||
                    wt.url.StartsWith(urlText, StringComparison.OrdinalIgnoreCase))
                {
                    storeWs = wt.wsUrl;
                    break;
                }
            }
            if (storeWs == null)
            {
                string wantHost = urlLow.Contains("steamcommunity.com") ? "steamcommunity.com" : "store.steampowered.com";
                storeWs = webTargets.FirstOrDefault(w => w.url.Contains(wantHost, StringComparison.OrdinalIgnoreCase)).wsUrl;
            }
            if (string.IsNullOrEmpty(storeWs)) return null;

            bool storeTransparent = false;
            if (!opaqueCapture)
            {
                if (hideChromeForTemplate)
                {
                    storeTransparent = true;
                }
                else
                {
                    string? hasBg = await EvalStringAsync(storeWs,
                        "document.documentElement.classList.contains('smh-store-bg') ? '1' : '0'", 900);
                    storeTransparent = hasBg == "1";
                }
            }

            var storeBmp = await TryCapturePngAsync(storeWs, storeTransparent, ct, hideChromeForTemplate: hideChromeForTemplate);
            if (storeBmp == null) return null;

            double scaleY = mainBmp.PixelHeight / (double)mainVh;
            int topPx = Math.Clamp((int)Math.Round(topCss * scaleY), 0, mainBmp.PixelHeight - 50);
            int slotH = Math.Clamp((int)Math.Round((bottomCss - topCss) * scaleY), 50, mainBmp.PixelHeight - topPx);

            using var mainMs = EncodeBitmapToStream(mainBmp);
            using var storeMs = EncodeBitmapToStream(storeBmp);
            using var mainDrawing = new System.Drawing.Bitmap(mainMs);
            using var storeDrawing = new System.Drawing.Bitmap(storeMs);
            using var combined = new System.Drawing.Bitmap(mainBmp.PixelWidth, mainBmp.PixelHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(combined))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                if (opaqueCapture)
                {
                    // Opaque main capture already contains Steam's live wallpaper, so draw Store/Community ON TOP in the center slot.
                    g.DrawImage(mainDrawing, new System.Drawing.Rectangle(0, 0, mainBmp.PixelWidth, mainBmp.PixelHeight));
                    g.DrawImage(storeDrawing, new System.Drawing.Rectangle(0, topPx, mainBmp.PixelWidth, slotH));
                }
                else
                {
                    // Transparent main capture lets us draw Store/Community into the center slot first, then overlay Steam's top/bottom bars.
                    g.DrawImage(storeDrawing, new System.Drawing.Rectangle(0, topPx, mainBmp.PixelWidth, slotH));
                    g.DrawImage(mainDrawing, new System.Drawing.Rectangle(0, 0, mainBmp.PixelWidth, mainBmp.PixelHeight));
                }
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

    private static async Task<BitmapImage?> TryCapturePngAsync(
        string wsUrl, bool transparentBg, CancellationToken ct = default,
        bool hideChromeForTemplate = false, bool hideLoadersForTemplate = false)
    {
        using var ws = new ClientWebSocket();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(4000);
        bool hidBg = false;
        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
            if (transparentBg)
            {
                // Mark before sending so a timeout mid-response still triggers recovery.
                hidBg = true;
                using var _1 = await SendAndWaitAsync(ws, 1, "Emulation.setDefaultBackgroundColorOverride",
                    new { color = new { r = 0, g = 0, b = 0, a = 0 } }, cts.Token);
                string hideSel = hideChromeForTemplate
                    ? "#steam-mh-switcher,#steam-mh-tweaker,#steam-mh-log-viewer,#smh-effects"
                    : "";
                if (hideLoadersForTemplate)
                {
                    string ldrSel = ".smh-loader-custom,img[alt=\"Steam Spinner\"],.SteamLogoThrobber,.WaitingForInterFaceReadyThrobber,.largeThrobber,.mediumThrobber,.SVGIcon_Throbber,svg[class*=\"Throbber\"]";
                    hideSel = string.IsNullOrEmpty(hideSel) ? ldrSel : (hideSel + "," + ldrSel);
                }
                string hideExpr = "(function(){"
                    + "var t=String(Date.now());"
                    + "var b=document.getElementById('smh-bg-layer'); if(b){b.dataset.smhCap=t; b.style.visibility='hidden';}"
                    + (hideChromeForTemplate
                        ? "var de=document.documentElement;"
                          + "if(de&&(!de.classList.contains('smh-enabled')||(de.classList.contains('smh-store')&&!de.classList.contains('smh-store-bg')))){"
                          + "  var st=document.getElementById('__smh-cap-clear');"
                          + "  if(!st&&document.head){st=document.createElement('style');st.id='__smh-cap-clear';"
                          + "    st.textContent='html,body,.responsive_page_frame,.responsive_page_content,.page_content_ctn,.home_page_body_ctn,.home_page_content,.home_page_gutter,.home_ctn,.game_page_background,.responsive_page_template_content,.page_background_holder,.apphub_background,.community_home_content,.workshop_home_content_inner{background:transparent!important;background-color:transparent!important;background-image:none!important;}';"
                          + "    document.head.appendChild(st);}"
                          + "}"
                        : "")
                    + (!string.IsNullOrEmpty(hideSel)
                        ? "var els=document.querySelectorAll(" + JsonSerializer.Serialize(hideSel) + ");"
                          + "for(var i=0;i<els.length;i++){var el=els[i];if(el.closest&&el.closest('.STV_Logo'))continue;"
                          + "if(!el.dataset.smhCapHid){el.dataset.smhCapPrevVis=el.style.visibility||'';}el.dataset.smhCapHid=t;el.style.visibility='hidden';}"
                        : "")
                    + "setTimeout(function(){"
                    + "  var bb=document.getElementById('smh-bg-layer'); if(bb&&bb.dataset.smhCap===t){delete bb.dataset.smhCap; bb.style.visibility='';}"
                    + "  var st2=document.getElementById('__smh-cap-clear'); if(st2) st2.remove();"
                    + "  var hs=document.querySelectorAll('[data-smh-cap-hid]');"
                    + "  for(var j=0;j<hs.length;j++){if(hs[j].dataset.smhCapHid===t){hs[j].style.visibility=hs[j].dataset.smhCapPrevVis||'';delete hs[j].dataset.smhCapHid;delete hs[j].dataset.smhCapPrevVis;}}"
                    + "}, 6000);"
                    + "})();";
                using var _2 = await SendAndWaitAsync(ws, 2, "Runtime.evaluate",
                    new { expression = hideExpr }, cts.Token);
            }

            using var capCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            capCts.CancelAfter(5000);
            using var capDoc = await SendAndWaitAsync(ws, 3, "Page.captureScreenshot",
                new { format = "png", optimizeForSpeed = true, fromSurface = true }, capCts.Token);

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
            if (hidBg)
            {
                if (ws.State == WebSocketState.Open)
                {
                    await RestoreBgSafeAsync(ws);
                }
                else
                {
                    // Cancelled ReceiveAsync transitions ManagedWebSocket to Aborted; reopen briefly to restore wallpaper.
                    await RestoreBgOnNewSocketAsync(wsUrl);
                }
            }
        }
        return null;
    }

    private static async Task RestoreBgOnNewSocketAsync(string wsUrl)
    {
        try
        {
            using var fresh = new ClientWebSocket();
            using var cts = new CancellationTokenSource(2000);
            await fresh.ConnectAsync(new Uri(wsUrl), cts.Token);
            await RestoreBgSafeAsync(fresh);
        }
        catch { }
    }

    private static async Task RestoreBgSafeAsync(ClientWebSocket ws)
    {
        try
        {
            using var restoreCts = new CancellationTokenSource(1200);
            const string restoreExpr = "(function(){"
                + "var b=document.getElementById('smh-bg-layer'); if(b){delete b.dataset.smhCap; b.style.visibility='';}"
                + "var st=document.getElementById('__smh-cap-clear'); if(st) st.remove();"
                + "var hs=document.querySelectorAll('[data-smh-cap-hid]');"
                + "for(var i=0;i<hs.length;i++){hs[i].style.visibility=hs[i].dataset.smhCapPrevVis||'';delete hs[i].dataset.smhCapHid;delete hs[i].dataset.smhCapPrevVis;}"
                + "})();";
            using var _1 = await SendAndWaitAsync(ws, 4, "Runtime.evaluate",
                new { expression = restoreExpr }, restoreCts.Token);
            using var _2 = await SendAndWaitAsync(ws, 5, "Emulation.setDefaultBackgroundColorOverride", new { }, restoreCts.Token);
        }
        catch { }
    }

    public static async Task<(BitmapImage? Image, string StatusNote)> CaptureTransparentTemplateAsync(
        string steamDir, string pageKey, bool isHtmlMode, bool allowAutoOpen,
        CancellationToken ct = default, string? preferredChatTitle = null)
    {
        var (port, listDoc) = await ProbeActiveCdpAsync(steamDir, isHtmlMode, ct).ConfigureAwait(false);
        if (port <= 0 || listDoc == null)
        {
            return (null, "Steam 未运行或尚未就绪，请先打开 Steam 后重试截取");
        }

        try
        {
            var (sharedWs, mainWs, friendsWs, storeWs, targetWs, webTargets, pageTargets) = FindTargets(listDoc, pageKey);
            if (pageKey == "loading")
            {
                var loginTarget = pageTargets.FirstOrDefault(t => IsLoginTitle(t.title, t.title.ToLowerInvariant()));
                targetWs = !string.IsNullOrEmpty(loginTarget.wsUrl) ? loginTarget.wsUrl : mainWs;
            }
            else if (pageKey == "chat")
            {
                var chatRes = await ResolveChatTargetAsync(sharedWs, mainWs, friendsWs, pageTargets, preferredChatTitle, ct).ConfigureAwait(false);
                targetWs = chatRes.wsUrl;
            }

            if (targetWs == null && allowAutoOpen)
            {
                string? openUri = GetAutoOpenUri(pageKey);
                if (openUri != null && TryInvokeSteamUri(openUri))
                {
                    await Task.Delay(950, ct).ConfigureAwait(false);
                    listDoc.Dispose();
                    (_, listDoc) = await ProbeActiveCdpAsync(steamDir, isHtmlMode, ct).ConfigureAwait(false);
                    if (listDoc != null)
                    {
                        (sharedWs, mainWs, friendsWs, storeWs, targetWs, webTargets, pageTargets) = FindTargets(listDoc, pageKey);
                        if (pageKey == "chat")
                        {
                            var chatRes = await ResolveChatTargetAsync(sharedWs, mainWs, friendsWs, pageTargets, preferredChatTitle, ct).ConfigureAwait(false);
                            targetWs = chatRes.wsUrl;
                        }
                    }
                }
            }

            if (targetWs == null)
            {
                return (null, pageKey switch
                {
                    "store" => "未检测到已打开的商店/社区页面，请先在 Steam 切换到商店或社区",
                    "login" => "当前已登录，未检测到登录窗口（也可从本地导入截图）",
                    "overlay" => "未检测到游戏内覆盖层，请先在游戏中按 Shift+Tab 后再截取",
                    "chat" => "未检测到已打开的聊天窗口，请先打开一个好友对话",
                    _ => "未检测到已打开的对应 Steam 窗口"
                });
            }

            var bmp = await TryCapturePngAsync(
                targetWs, transparentBg: true, ct,
                hideChromeForTemplate: true, hideLoadersForTemplate: pageKey == "loading").ConfigureAwait(false);

            if (bmp == null && allowAutoOpen && !ct.IsCancellationRequested)
            {
                string? wakeUri = GetAutoOpenUri(pageKey);
                if (wakeUri != null && TryInvokeSteamUri(wakeUri))
                {
                    await Task.Delay(750, ct).ConfigureAwait(false);
                    bmp = await TryCapturePngAsync(
                        targetWs, transparentBg: true, ct,
                        hideChromeForTemplate: true, hideLoadersForTemplate: pageKey == "loading").ConfigureAwait(false);
                }
            }

            if (bmp == null)
                return (null, "截取失败（窗口可能最小化或被遮挡），请唤起对应窗口后重试");

            if (pageKey == "main" && mainWs != null && webTargets.Count > 0 && !ct.IsCancellationRequested)
            {
                var merged = await TryCompositeStoreIntoMainAsync(mainWs, webTargets, bmp, opaqueCapture: false, ct, hideChromeForTemplate: true).ConfigureAwait(false);
                if (merged != null) bmp = merged;
            }

            return (bmp, $"已截取透明真实界面模拟图 ({bmp.PixelWidth}×{bmp.PixelHeight})");
        }
        finally
        {
            listDoc?.Dispose();
        }
    }

    public static async Task<Dictionary<string, BitmapImage>> CaptureAllOpenTemplatesAsync(
        string steamDir, bool isHtmlMode, CancellationToken ct = default)
    {
        var results = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);
        var (port, listDoc) = await ProbeActiveCdpAsync(steamDir, isHtmlMode, ct).ConfigureAwait(false);
        if (port <= 0 || listDoc == null) return results;

        try
        {
            var (_, mainWs, _, _, _, webTargets, pageTargets) = FindTargets(listDoc, "main");
            foreach (var t in pageTargets)
            {
                if (ct.IsCancellationRequested) break;
                string low = t.title.ToLowerInvariant();
                string urlLow = t.url.ToLowerInvariant();
                if (IsMenuTitle(t.title, low)) continue;

                string? key = null;
                if (urlLow.StartsWith("https://store.steampowered.com", StringComparison.Ordinal) ||
                    urlLow.StartsWith("https://steamcommunity.com", StringComparison.Ordinal))
                {
                    key = "store";
                }
                else if (IsLoginTitle(t.title, low))
                {
                    string? isLoading = await EvalStringAsync(t.wsUrl,
                        "((document.documentElement && document.documentElement.classList.contains('smh-loading-active')) || !document.querySelector('form')) ? '1' : '0'", 500).ConfigureAwait(false);
                    key = isLoading == "1" ? "loading" : "login";
                }
                else if (IsOverlayTitle(t.title, low)) key = "overlay";
                else if (IsSettingsTitle(t.title, low)) key = "settings";
                else if (IsFriendsListTitle(t.title, low)) key = "friends";
                else if (IsChatTitle(t.title, low)) key = "chat";
                else if (t.title == "Steam") key = "main";

                if (key == null || results.ContainsKey(key)) continue;
                var bmp = await TryCapturePngAsync(
                    t.wsUrl, transparentBg: true, ct,
                    hideChromeForTemplate: true, hideLoadersForTemplate: key == "loading").ConfigureAwait(false);
                if (bmp == null) continue;
                if (key == "main" && mainWs != null && webTargets.Count > 0 && !ct.IsCancellationRequested)
                {
                    var merged = await TryCompositeStoreIntoMainAsync(mainWs, webTargets, bmp, opaqueCapture: false, ct, hideChromeForTemplate: true).ConfigureAwait(false);
                    if (merged != null) bmp = merged;
                }
                results[key] = bmp;
            }
        }
        finally
        {
            listDoc?.Dispose();
        }
        return results;
    }

    private static async Task<string?> EvalStringAsync(string wsUrl, string expression, int timeoutMs)
    {
        using var ws = new ClientWebSocket();
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
            using var doc = await SendAndWaitAsync(ws, 1, "Runtime.evaluate",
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

            var doc = JsonDocument.Parse(ms.ToArray());
            if (doc.RootElement.TryGetProperty("id", out var idProp) &&
                idProp.ValueKind == JsonValueKind.Number &&
                idProp.TryGetInt32(out int msgId) &&
                msgId == id)
            {
                return doc;
            }
            doc.Dispose();
        }
        return null;
    }

    private static async Task<string?> FindSharedJsContextWsAsync(string? steamDir, CancellationToken ct = default)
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
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (!item.TryGetProperty("type", out var tp) || tp.GetString() != "page") continue;
                    string title = item.TryGetProperty("title", out var tt) ? (tt.GetString() ?? "") : "";
                    if (string.Equals(title, "SharedJSContext", StringComparison.OrdinalIgnoreCase))
                    {
                        string? ws = item.TryGetProperty("webSocketDebuggerUrl", out var wsEl) ? wsEl.GetString() : null;
                        if (!string.IsNullOrEmpty(ws)) return ws;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("LogExport", $"Live Steam JS log probe skipped on port={p}", ex);
            }
        }
        return null;
    }

    public static async Task<string?> TryCollectRuntimeLogsAsync(string? steamDir, CancellationToken ct = default)
    {
        string? sharedWs = await FindSharedJsContextWsAsync(steamDir, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(sharedWs)) return null;
        try
        {
            const string expr = @"(() => {
              const status = window.__steamMhDllStatus || '方案 B（零 DLL）';
              const rev = window.__steamMhStorePayload?.rev || '';
              const logs = typeof window.__steamMhGetLogs === 'function' ? window.__steamMhGetLogs().join('\n') : '';
              return 'DLLStatus: ' + status + '\nStorePayloadRev: ' + rev + '\n---\n' + logs;
            })()";
            string? text = await EvalStringAsync(sharedWs, expr, 800).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("LogExport", "Live Steam JS log read failed", ex);
            return null;
        }
    }

    public static async Task<bool> TryClearRuntimeLogsAsync(string? steamDir, CancellationToken ct = default)
    {
        string? sharedWs = await FindSharedJsContextWsAsync(steamDir, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(sharedWs)) return false;
        try
        {
            const string expr = @"(() => { if (typeof window.__steamMhClearLogs === 'function') { window.__steamMhClearLogs(); return 'ok'; } return ''; })()";
            string? res = await EvalStringAsync(sharedWs, expr, 800).ConfigureAwait(false);
            return res == "ok";
        }
        catch (Exception ex)
        {
            AppLogger.Warn("LogExport", "Live Steam JS log clear failed", ex);
            return false;
        }
    }
}
