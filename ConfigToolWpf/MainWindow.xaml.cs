using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfDragDropEffects = System.Windows.DragDropEffects;
using WpfDataFormats = System.Windows.DataFormats;

namespace SteamMhConfigTool;

public sealed class ThemeConfigData
{
    public bool overridesOnly { get; set; }
    public bool enabled { get; set; } = true;
    public string preset { get; set; } = "cyber-teal";
    public string mainBackground { get; set; } = "default_backdrop.svg";
    public string storeBackground { get; set; } = "";
    public string friendsBackground { get; set; } = "";
    public string chatBackground { get; set; } = "";
    public string loginBackground { get; set; } = "";
    public string loadingBackground { get; set; } = "";
    public string settingsBackground { get; set; } = "";
    public string overlayBackground { get; set; } = "";
    public string bgPosition { get; set; } = "center center";
    public string accentColor { get; set; } = "#39c5bb";
    public string accentHover { get; set; } = "#5de2d8";
    public int globalDarkness { get; set; } = 14;
    public int mainBgBlurPx { get; set; } = 0;
    public int gameListBlurPx { get; set; } = 4;
    public int sidebarOpacity { get; set; } = 34;
    public int mainContentBlurPx { get; set; } = 10;
    public int mainContentDarkness { get; set; } = 38;
    public int? headerOpacity { get; set; }
    public int? headerBlurPx { get; set; }
    public int borderGlowOpacity { get; set; } = 28;
    public int panelRadiusPx { get; set; } = 6;
    public int storeOpacity { get; set; } = 72;
    public int? storeBgDarkness { get; set; }
    public int? storeBgBlurPx { get; set; }
    public int? storeHeaderOpacity { get; set; }
    public int? storeBlurPx { get; set; }
    public int? friendsBgDarkness { get; set; }
    public int? friendsBgBlurPx { get; set; }
    public int? friendsHeaderOpacity { get; set; }
    public int? friendsPanelOpacity { get; set; }
    public int? friendsBlurPx { get; set; }
    public int? chatBgDarkness { get; set; }
    public int? chatBgBlurPx { get; set; }
    public int? chatHeaderOpacity { get; set; }
    public int? chatPanelOpacity { get; set; }
    public int? chatBlurPx { get; set; }
    public int? chatInputOpacity { get; set; }
    public int? chatMsgOpacity { get; set; }
    public int? chatMsgBlurPx { get; set; }
    public int? loginBgDarkness { get; set; }
    public int? loginBgBlurPx { get; set; }
    public int? loginPanelOpacity { get; set; }
    public int? loginPanelBlurPx { get; set; }
    public int? loginInputOpacity { get; set; }
    public int? loadingBgDarkness { get; set; }
    public int? loadingBgBlurPx { get; set; }
    public string loadingAnimType { get; set; } = "default"; // "default"|"ring"|"pulse"|"dots"|"bars"|"orbit"|"custom"
    public string loadingAnimMedia { get; set; } = "";
    public int loadingAnimSizePx { get; set; } = 72;
    public int loadingAnimSpeedMs { get; set; } = 1200;
    public string loadingAnimColor { get; set; } = "";
    public bool loadingAnimGlobal { get; set; } = true;
    public Dictionary<string, List<ViewportScrim>>? pageScrims { get; set; }
    public int? settingsBgDarkness { get; set; }
    public int? settingsBgBlurPx { get; set; }
    public int? settingsSidebarOpacity { get; set; }
    public int? settingsPanelOpacity { get; set; }
    public int? settingsBlurPx { get; set; }
    public int? overlayBgDarkness { get; set; }
    public int? overlayBgBlurPx { get; set; }
    public int? overlayPanelOpacity { get; set; }
    public int? overlayBlurPx { get; set; }
    public int? overlayBarOpacity { get; set; }
    public string fontFamily { get; set; } = "Microsoft YaHei UI, Segoe UI, sans-serif";
    public int fontSize { get; set; } = 14;
    public bool themeFriends { get; set; } = true;
    public bool themeStore { get; set; } = false;
    public bool hideWhatsNew { get; set; } = false;
    public bool transparentSidebar { get; set; } = true;

    public int EffectiveHeaderOpacity() => Math.Clamp(headerOpacity ?? Math.Min(88, Math.Clamp(sidebarOpacity, 0, 90) + 16), 0, 90);
    public int EffectiveHeaderBlurPx() => Math.Clamp(headerBlurPx ?? gameListBlurPx, 0, 30);
    public int EffectiveStoreBgDarkness() => Math.Clamp(storeBgDarkness ?? globalDarkness, 0, 85);
    public int EffectiveStoreBgBlurPx() => Math.Clamp(storeBgBlurPx ?? 0, 0, 20);
    public int EffectiveStoreHeaderOpacity() => Math.Clamp(storeHeaderOpacity ?? Math.Min(95, Math.Clamp(storeOpacity, 0, 95) + 8), 0, 95);
    public int EffectiveStoreBlurPx() => Math.Clamp(storeBlurPx ?? mainContentBlurPx, 0, 30);
    public int EffectiveFriendsBgDarkness() => Math.Clamp(friendsBgDarkness ?? globalDarkness, 0, 85);
    public int EffectiveFriendsBgBlurPx() => Math.Clamp(friendsBgBlurPx ?? 0, 0, 20);
    public int EffectiveFriendsHeaderOpacity() => Math.Clamp(friendsHeaderOpacity ?? EffectiveHeaderOpacity(), 0, 90);
    public int EffectiveFriendsPanelOpacity() => Math.Clamp(friendsPanelOpacity ?? mainContentDarkness, 0, 90);
    public int EffectiveFriendsBlurPx() => Math.Clamp(friendsBlurPx ?? mainContentBlurPx, 0, 30);
    public int EffectiveChatBgDarkness() => Math.Clamp(chatBgDarkness ?? EffectiveFriendsBgDarkness(), 0, 85);
    public int EffectiveChatBgBlurPx() => Math.Clamp(chatBgBlurPx ?? 0, 0, 20);
    public int EffectiveChatHeaderOpacity() => Math.Clamp(chatHeaderOpacity ?? EffectiveFriendsHeaderOpacity(), 0, 90);
    public int EffectiveChatPanelOpacity() => Math.Clamp(chatPanelOpacity ?? EffectiveFriendsPanelOpacity(), 0, 90);
    public int EffectiveChatBlurPx() => Math.Clamp(chatBlurPx ?? EffectiveFriendsBlurPx(), 0, 30);
    public int EffectiveChatInputOpacity() => Math.Clamp(chatInputOpacity ?? 52, 0, 95);
    public int EffectiveChatMsgOpacity() => Math.Clamp(chatMsgOpacity ?? 42, 0, 95);
    public int EffectiveChatMsgBlurPx() => Math.Clamp(chatMsgBlurPx ?? 8, 0, 24);
    public int EffectiveLoginBgDarkness() => Math.Clamp(loginBgDarkness ?? globalDarkness, 0, 85);
    public int EffectiveLoginBgBlurPx() => Math.Clamp(loginBgBlurPx ?? 0, 0, 20);
    public int EffectiveLoginPanelOpacity() => Math.Clamp(loginPanelOpacity ?? 0, 0, 90);
    public int EffectiveLoginPanelBlurPx() => Math.Clamp(loginPanelBlurPx ?? 0, 0, 30);
    public int EffectiveLoginInputOpacity() => Math.Clamp(loginInputOpacity ?? 52, 0, 95);
    public int EffectiveLoadingBgDarkness() => Math.Clamp(loadingBgDarkness ?? EffectiveLoginBgDarkness(), 0, 85);
    public int EffectiveLoadingBgBlurPx() => Math.Clamp(loadingBgBlurPx ?? EffectiveLoginBgBlurPx(), 0, 20);
    public string EffectiveLoadingAnimColor()
    {
        string c = (loadingAnimColor ?? "").Trim();
        return (c.Length == 7 && c.StartsWith('#') && c.Skip(1).All(Uri.IsHexDigit)) ? c : accentColor;
    }
    public List<ViewportScrim> GetPageScrims(string page)
    {
        if (pageScrims == null || string.IsNullOrWhiteSpace(page)) return new();
        foreach (var kv in pageScrims)
        {
            if (string.Equals(kv.Key, page, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                return kv.Value.Select(s => s.Clone()).ToList();
        }
        return new();
    }
    public void SetPageScrims(string page, List<ViewportScrim> scrims)
    {
        if (string.IsNullOrWhiteSpace(page)) return;
        string key = page.ToLowerInvariant();
        pageScrims ??= new(StringComparer.OrdinalIgnoreCase);
        var existingKey = pageScrims.Keys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (existingKey != null && existingKey != key) pageScrims.Remove(existingKey);
        if (scrims == null || scrims.Count == 0) pageScrims.Remove(key);
        else pageScrims[key] = scrims.Select(s => s.Clone()).ToList();
    }
    public int EffectiveSettingsBgDarkness() => Math.Clamp(settingsBgDarkness ?? globalDarkness, 0, 85);
    public int EffectiveSettingsBgBlurPx() => Math.Clamp(settingsBgBlurPx ?? 0, 0, 20);
    public int EffectiveSettingsSidebarOpacity() => Math.Clamp(settingsSidebarOpacity ?? sidebarOpacity, 0, 90);
    public int EffectiveSettingsPanelOpacity() => Math.Clamp(settingsPanelOpacity ?? mainContentDarkness, 0, 90);
    public int EffectiveSettingsBlurPx() => Math.Clamp(settingsBlurPx ?? mainContentBlurPx, 0, 30);
    public int EffectiveOverlayBgDarkness() => Math.Clamp(overlayBgDarkness ?? globalDarkness, 0, 85);
    public int EffectiveOverlayBgBlurPx() => Math.Clamp(overlayBgBlurPx ?? 0, 0, 20);
    public int EffectiveOverlayPanelOpacity() => Math.Clamp(overlayPanelOpacity ?? mainContentDarkness, 0, 90);
    public int EffectiveOverlayBlurPx() => Math.Clamp(overlayBlurPx ?? mainContentBlurPx, 0, 30);
    public int EffectiveOverlayBarOpacity() => Math.Clamp(overlayBarOpacity ?? EffectiveHeaderOpacity(), 0, 90);
}

public partial class MainWindow : Window
{
    private string _steamDir;
    private readonly string _themeRootDir;
    private readonly string _packsRootDir;
    private string _activePackName = "";
    private string _activePackDir = "";
    private string _savedState = "";
    private ThemeConfigData _cfg = new();
    private bool _isInitializing = true;
    private string _activePage = "main";
    private BitmapImage? _capturedRealUi;
    private bool _capturedRealUiOpaque;
    private BitmapImage? _simTemplateImage;
    private bool _simTemplateHasAlpha;
    private DateTime _simMenuClosedUtc;
    private readonly System.Windows.Threading.DispatcherTimer _liveFollowTimer = new() { Interval = TimeSpan.FromMilliseconds(1100) };
    private bool _liveInFlight;
    private bool _followInFlight;
    private string _lastLiveFingerprint = "";
    private string _lastObservedSteamKey = "";
    private string _preferredChatTitle = "";
    private DateTime _nextAutoLiveUtc;
    private string _playingVideoPath = "";
    private string _failedVideoPath = "";
    private string _cachedBgPath = "";
    private long _cachedBgWriteTicks;
    private BitmapImage? _cachedBgBitmap;
    private string _cachedBgMeta = "";
    private DateTime _lastEditUtc;
    private bool _importingMedia;
    private int _liveSeq;
    private CancellationTokenSource? _liveCts;
    private bool _liveAttempted;
    private DateTime _draftMenuClosedUtc;
    private DateTime _moreMenuClosedUtc;
    private readonly AppPreferences _prefs;
    private bool _prefsReady;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }
        catch { }
    }

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SteamBackdrop"), ModePatchManager.DetectSteamDir(AppContext.BaseDirectory)) { }

    public MainWindow(string workspace, string steamDir)
    {
        InitializeComponent();
        Title += $"  v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        _steamDir = steamDir;
        _themeRootDir = workspace;
        _packsRootDir = Path.Combine(_themeRootDir, "packs");
        _prefs = AppPreferences.Load(_themeRootDir);
        string selected = PackWorkspace.Initialize(_themeRootDir, _steamDir);
        RefreshPackComboBox(selected);
        OpenDraft(_activePackName);
        RefreshTemplateStatus();
        RefreshModeStatus();
        ApplyStoredPreferences();
        // Align the right edge of the "more" menu with its button so it stays inside the window.
        MoreMenuPopup.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
            [new System.Windows.Controls.Primitives.CustomPopupPlacement(
                new System.Windows.Point(targetSize.Width - popupSize.Width, targetSize.Height),
                System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)];
        DraftMenuPopup.Closed += (_, _) => _draftMenuClosedUtc = DateTime.UtcNow;
        MoreMenuPopup.Closed += (_, _) => _moreMenuClosedUtc = DateTime.UtcNow;
        SimTemplatePopup.Closed += (_, _) => _simMenuClosedUtc = DateTime.UtcNow;
        _editTimer.Tick += EditTimer_Tick;
        _liveFollowTimer.Tick += LiveFollowTimer_Tick;
        Loaded += async (_, _) => await RestoreSessionAsync();
        Loaded += async (_, _) => await CheckForUpdatesAsync(silent: true);
        bool closingAfterSync = false;
        Closing += async (_, e) =>
        {
            if (!IsEnabled || _publishing)
            {
                e.Cancel = true;
                TxtStatus.Text = "正在写入或处理文件，请稍候完成后再关闭窗口。";
                return;
            }
            if (!closingAfterSync && _effects?.ConfirmClose() == false) { e.Cancel = true; return; }
            closingAfterSync = false;
            if (_sync != null)
            {
                // Flush pending editor saves even when closing before the next timer tick.
                e.Cancel = true;
                IsEnabled = false;
                try
                {
                    if (!await StopSync()) return;
                    await Dispatcher.InvokeAsync(() => { IsEnabled = true; closingAfterSync = true; Close(); });
                }
                finally { IsEnabled = true; }
                return;
            }
            if (!TrySaveDraft())
                e.Cancel = System.Windows.MessageBox.Show(this, TxtStatus.Text + "\n要放弃未保存的更改并退出吗？",
                    "草稿未保存", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes;
        };
        Closed += (_, _) => { _editTimer.Stop(); _liveFollowTimer.Stop(); _liveCts?.Cancel(); _liveCts?.Dispose(); ReleaseEditor(); StopPreviewVideo(); };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
                StopPreviewVideo();
            else if (AppearancePanel.Visibility == Visibility.Visible && !_cfg.overridesOnly)
                UpdatePreview(markEdited: false);
            UpdateLiveFollowTimer();
        };
    }

    private void StopPreviewVideo()
    {
        if (!string.IsNullOrEmpty(_playingVideoPath))
        {
            try
            {
                PreviewBgVideo.Stop();
                PreviewBgVideo.Source = null;
            }
            catch { }
            _playingVideoPath = "";
        }
        PreviewBgVideo.Visibility = Visibility.Collapsed;
    }

    private void RefreshTemplateStatus()
    {
        TxtSteamTarget.Text = File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))
            ? $"Steam  ·  {_steamDir}     " + (_sync == null
                ? "本地编辑中。快速导入或开启实时同步后才会写入 Steam。"
                : $"正在同步「{_activePackName}」的参数、背景和已保存的 CSS / JS。")
            : @"未找到 Steam。可编辑草稿、导出独立样式包，查看原版样式或快速导入前请选择 Steam 根目录。";
    }

    private void BtnChooseSteam_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = @"选择包含 steamui\index.html 的 Steam 根目录" };
        if (picker.ShowDialog(this) != true) return;
        if (!File.Exists(Path.Combine(picker.FolderName, "steamui", "index.html")))
        {
            TxtStatus.Text = @"所选目录缺少 steamui\index.html，请重新选择 Steam 根目录。";
            return;
        }
        if (!string.Equals(_steamDir, picker.FolderName, StringComparison.OrdinalIgnoreCase))
        {
            _restartForClient = null;
            _capturedRealUi = null;
            _capturedRealUiOpaque = false;
            _lastLiveFingerprint = "";
            _liveAttempted = false;
        }
        _steamDir = picker.FolderName;
        _effects?.SetSteamDirectory(_steamDir);
        RefreshTemplateStatus();
        RefreshModeStatus();
    }

    private void RefreshPackComboBox(string selectName)
    {
        bool prevInit = _isInitializing;
        _isInitializing = true;

        var dirs = Directory.GetDirectories(_packsRootDir)
            .Where(dir => File.Exists(Path.Combine(dir, "config.json")))
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        CmbPack.Items.Clear();
        int selIdx = 0;
        for (int i = 0; i < dirs.Count; i++)
        {
            CmbPack.Items.Add(dirs[i]);
            if (string.Equals(dirs[i], selectName, StringComparison.OrdinalIgnoreCase))
            {
                selIdx = i;
            }
        }

        if (dirs.Count > 0)
        {
            CmbPack.SelectedIndex = selIdx;
            _activePackName = dirs[selIdx]!;
            _activePackDir = Path.Combine(_packsRootDir, _activePackName);
        }
        else
        {
            throw new InvalidDataException("未找到有效的草稿配置，请检查草稿目录中的 config.json。");
        }

        _isInitializing = prevInit;
    }

    private void OpenDraft(string name)
    {
        string dir = Path.Combine(_packsRootDir, name);
        _cfg = PackExporter.ReadConfig(dir);
        ReleaseEditor();
        DraftNameBar.Visibility = Visibility.Collapsed;
        _activePackName = name;
        _activePackDir = dir;
        _cachedBgPath = "";
        _cachedBgWriteTicks = 0;
        _cachedBgBitmap = null;
        _cachedBgMeta = "";
        ReloadSimTemplateForActivePage();
        SyncUiFromConfig();
        UpdatePreview();
        _savedState = JsonSerializer.Serialize(_cfg);
        TxtStatus.Text = $"正在编辑「{name}」。导出多个草稿后，可在 Steam 主窗口切换。";
        if (IsEditing) SwitchEditor(true);
    }

    private void UpdatePageParamsPanel()
    {
        BlurPresets.Header = _activePage switch
        {
            "store"    => "当前页面 · 商店 / 社区",
            "friends"  => "当前页面 · 好友列表",
            "chat"     => "当前页面 · 聊天窗口",
            "login"    => "当前页面 · 登录界面",
            "loading"  => "当前页面 · 登录加载页",
            "settings" => "当前页面 · 设置与属性",
            "overlay"  => "当前页面 · 游戏内覆盖层",
            _          => "当前页面 · 主界面 / 游戏库"
        };
        PageParamsMain.Visibility     = _activePage == "main"     ? Visibility.Visible : Visibility.Collapsed;
        PageParamsStore.Visibility    = _activePage == "store"    ? Visibility.Visible : Visibility.Collapsed;
        PageParamsFriends.Visibility  = _activePage == "friends"  ? Visibility.Visible : Visibility.Collapsed;
        PageParamsChat.Visibility     = _activePage == "chat"     ? Visibility.Visible : Visibility.Collapsed;
        PageParamsLogin.Visibility    = _activePage == "login"    ? Visibility.Visible : Visibility.Collapsed;
        PageParamsLoading.Visibility  = _activePage == "loading"  ? Visibility.Visible : Visibility.Collapsed;
        PageParamsSettings.Visibility = _activePage == "settings" ? Visibility.Visible : Visibility.Collapsed;
        PageParamsOverlay.Visibility  = _activePage == "overlay"  ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncUiFromConfig()
    {
        _isInitializing = true;
        TxtAccentHex.Text = _cfg.accentColor;
        SldBorderGlow.Value = Math.Clamp(_cfg.borderGlowOpacity, 0, 100);
        SldPanelRadius.Value = Math.Clamp(_cfg.panelRadiusPx, 0, 16);
        TxtFontFamily.Text = _cfg.fontFamily;
        SldFontSize.Value = Math.Clamp(_cfg.fontSize, 11, 20);

        SldGlobalDark.Value = Math.Clamp(_cfg.globalDarkness, 0, 85);
        SldMainBgBlur.Value = Math.Clamp(_cfg.mainBgBlurPx, 0, 20);
        SldHeaderAlpha.Value = _cfg.EffectiveHeaderOpacity();
        SldHeaderBlur.Value = _cfg.EffectiveHeaderBlurPx();
        SldGameListBlur.Value = Math.Clamp(_cfg.gameListBlurPx, 0, 30);
        SldSidebarAlpha.Value = Math.Clamp(_cfg.sidebarOpacity, 0, 90);
        SldMainBlur.Value = Math.Clamp(_cfg.mainContentBlurPx, 0, 30);
        SldMainDark.Value = Math.Clamp(_cfg.mainContentDarkness, 0, 90);
        ChkTransparentSidebar.IsChecked = _cfg.transparentSidebar;
        ChkHideWhatsNew.IsChecked = _cfg.hideWhatsNew;

        ChkThemeStore.IsChecked = _cfg.themeStore;
        SldStoreBgDark.Value = _cfg.EffectiveStoreBgDarkness();
        SldStoreBgBlur.Value = _cfg.EffectiveStoreBgBlurPx();
        SldStoreHeaderAlpha.Value = _cfg.EffectiveStoreHeaderOpacity();
        SldStoreAlpha.Value = Math.Clamp(_cfg.storeOpacity, 0, 95);
        SldStoreBlur.Value = _cfg.EffectiveStoreBlurPx();

        ChkThemeFriends.IsChecked = _cfg.themeFriends;
        ChkThemeFriendsChat.IsChecked = _cfg.themeFriends;
        SldFriendsBgDark.Value = _cfg.EffectiveFriendsBgDarkness();
        SldFriendsBgBlur.Value = _cfg.EffectiveFriendsBgBlurPx();
        SldFriendsHeaderAlpha.Value = _cfg.EffectiveFriendsHeaderOpacity();
        SldFriendsPanelAlpha.Value = _cfg.EffectiveFriendsPanelOpacity();
        SldFriendsBlur.Value = _cfg.EffectiveFriendsBlurPx();

        SldChatBgDark.Value = _cfg.EffectiveChatBgDarkness();
        SldChatBgBlur.Value = _cfg.EffectiveChatBgBlurPx();
        SldChatHeaderAlpha.Value = _cfg.EffectiveChatHeaderOpacity();
        SldChatPanelAlpha.Value = _cfg.EffectiveChatPanelOpacity();
        SldChatBlur.Value = _cfg.EffectiveChatBlurPx();
        SldChatInputAlpha.Value = _cfg.EffectiveChatInputOpacity();
        SldChatMsgAlpha.Value = _cfg.EffectiveChatMsgOpacity();
        SldChatMsgBlur.Value = _cfg.EffectiveChatMsgBlurPx();

        SldLoginBgDark.Value = _cfg.EffectiveLoginBgDarkness();
        SldLoginBgBlur.Value = _cfg.EffectiveLoginBgBlurPx();
        SldLoginPanelAlpha.Value = _cfg.EffectiveLoginPanelOpacity();
        SldLoginPanelBlur.Value = _cfg.EffectiveLoginPanelBlurPx();
        SldLoginInputAlpha.Value = _cfg.EffectiveLoginInputOpacity();

        SldLoadingBgDark.Value = _cfg.EffectiveLoadingBgDarkness();
        SldLoadingBgBlur.Value = _cfg.EffectiveLoadingBgBlurPx();
        SldLoadingAnimSize.Value = Math.Clamp(_cfg.loadingAnimSizePx, 32, 240);
        SldLoadingAnimSpeed.Value = Math.Clamp(_cfg.loadingAnimSpeedMs, 400, 3000);
        TxtLoadingAnimColor.Text = _cfg.loadingAnimColor ?? "";
        ChkLoadingAnimGlobal.IsChecked = _cfg.loadingAnimGlobal;
        int animIdx = 0;
        for (int i = 0; i < CmbLoadingAnimType.Items.Count; i++)
        {
            if (CmbLoadingAnimType.Items[i] is ComboBoxItem ci &&
                string.Equals(ci.Tag as string, _cfg.loadingAnimType, StringComparison.OrdinalIgnoreCase))
            {
                animIdx = i;
                break;
            }
        }
        CmbLoadingAnimType.SelectedIndex = animIdx;
        TxtLoadingAnimFile.Text = string.IsNullOrWhiteSpace(_cfg.loadingAnimMedia)
            ? "支持 GIF / WebP / PNG / SVG / MP4 / WebM"
            : _cfg.loadingAnimMedia;

        SldSettingsBgDark.Value = _cfg.EffectiveSettingsBgDarkness();
        SldSettingsBgBlur.Value = _cfg.EffectiveSettingsBgBlurPx();
        SldSettingsSidebarAlpha.Value = _cfg.EffectiveSettingsSidebarOpacity();
        SldSettingsPanelAlpha.Value = _cfg.EffectiveSettingsPanelOpacity();
        SldSettingsBlur.Value = _cfg.EffectiveSettingsBlurPx();

        SldOverlayBgDark.Value = _cfg.EffectiveOverlayBgDarkness();
        SldOverlayBgBlur.Value = _cfg.EffectiveOverlayBgBlurPx();
        SldOverlayPanelAlpha.Value = _cfg.EffectiveOverlayPanelOpacity();
        SldOverlayBlur.Value = _cfg.EffectiveOverlayBlurPx();
        SldOverlayBarAlpha.Value = _cfg.EffectiveOverlayBarOpacity();

        ChkOriginal.IsChecked = _cfg.overridesOnly;

        int posIdx = 0;
        for (int i = 0; i < CmbBgPosition.Items.Count; i++)
        {
            if (CmbBgPosition.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, _cfg.bgPosition, StringComparison.OrdinalIgnoreCase))
            {
                posIdx = i;
                break;
            }
        }
        CmbBgPosition.SelectedIndex = posIdx;

        int presetIdx = 0;
        for (int i = 0; i < CmbPreset.Items.Count; i++)
        {
            if (CmbPreset.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, _cfg.preset, StringComparison.OrdinalIgnoreCase))
            {
                presetIdx = i;
                break;
            }
        }
        CmbPreset.SelectedIndex = presetIdx;
        if (CmbTargetPage.SelectedIndex < 0) CmbTargetPage.SelectedIndex = 0;
        UpdatePageParamsPanel();
        _isInitializing = false;
    }

    private void ReadUiIntoConfig()
    {
        _cfg.enabled = true;
        string hex = (TxtAccentHex.Text ?? "#39c5bb").Trim();
        if (!hex.StartsWith('#') || hex.Length != 7 || !hex.Skip(1).All(Uri.IsHexDigit)) hex = "#39c5bb";
        if (_cfg.accentColor != hex) _cfg.accentHover = LightenHex(hex);
        _cfg.accentColor = hex;
        _cfg.borderGlowOpacity = (int)Math.Round(SldBorderGlow.Value);
        _cfg.panelRadiusPx = (int)Math.Round(SldPanelRadius.Value);
        _cfg.fontFamily = string.IsNullOrWhiteSpace(TxtFontFamily.Text)
            ? "Microsoft YaHei UI, Segoe UI, sans-serif"
            : TxtFontFamily.Text.Trim();
        _cfg.fontSize = (int)Math.Round(SldFontSize.Value);
        _cfg.themeFriends = ChkThemeFriends.IsChecked == true;
        _cfg.themeStore = ChkThemeStore.IsChecked == true;
        _cfg.transparentSidebar = ChkTransparentSidebar.IsChecked == true;
        _cfg.hideWhatsNew = ChkHideWhatsNew.IsChecked == true;
        _cfg.overridesOnly = ChkOriginal.IsChecked == true;
        _cfg.loadingAnimGlobal = ChkLoadingAnimGlobal.IsChecked == true;
        string lCol = (TxtLoadingAnimColor.Text ?? "").Trim();
        _cfg.loadingAnimColor = (lCol.Length == 7 && lCol.StartsWith('#') && lCol.Skip(1).All(Uri.IsHexDigit)) ? lCol : "";
        if (CmbLoadingAnimType.SelectedItem is ComboBoxItem ai && ai.Tag is string aTag)
            _cfg.loadingAnimType = aTag;
        if (CmbBgPosition.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _cfg.bgPosition = tag;
        }
    }

    private void ApplyActivePageSliderToConfig(object sender)
    {
        if (ReferenceEquals(sender, SldGlobalDark)) _cfg.globalDarkness = (int)Math.Round(SldGlobalDark.Value);
        else if (ReferenceEquals(sender, SldMainBgBlur)) _cfg.mainBgBlurPx = (int)Math.Round(SldMainBgBlur.Value);
        else if (ReferenceEquals(sender, SldHeaderAlpha)) _cfg.headerOpacity = (int)Math.Round(SldHeaderAlpha.Value);
        else if (ReferenceEquals(sender, SldHeaderBlur)) _cfg.headerBlurPx = (int)Math.Round(SldHeaderBlur.Value);
        else if (ReferenceEquals(sender, SldGameListBlur)) _cfg.gameListBlurPx = (int)Math.Round(SldGameListBlur.Value);
        else if (ReferenceEquals(sender, SldSidebarAlpha)) _cfg.sidebarOpacity = (int)Math.Round(SldSidebarAlpha.Value);
        else if (ReferenceEquals(sender, SldMainBlur)) _cfg.mainContentBlurPx = (int)Math.Round(SldMainBlur.Value);
        else if (ReferenceEquals(sender, SldMainDark)) _cfg.mainContentDarkness = (int)Math.Round(SldMainDark.Value);
        else if (ReferenceEquals(sender, SldStoreBgDark)) _cfg.storeBgDarkness = (int)Math.Round(SldStoreBgDark.Value);
        else if (ReferenceEquals(sender, SldStoreBgBlur)) _cfg.storeBgBlurPx = (int)Math.Round(SldStoreBgBlur.Value);
        else if (ReferenceEquals(sender, SldStoreHeaderAlpha)) _cfg.storeHeaderOpacity = (int)Math.Round(SldStoreHeaderAlpha.Value);
        else if (ReferenceEquals(sender, SldStoreAlpha)) _cfg.storeOpacity = (int)Math.Round(SldStoreAlpha.Value);
        else if (ReferenceEquals(sender, SldStoreBlur)) _cfg.storeBlurPx = (int)Math.Round(SldStoreBlur.Value);
        else if (ReferenceEquals(sender, SldFriendsBgDark)) _cfg.friendsBgDarkness = (int)Math.Round(SldFriendsBgDark.Value);
        else if (ReferenceEquals(sender, SldFriendsBgBlur)) _cfg.friendsBgBlurPx = (int)Math.Round(SldFriendsBgBlur.Value);
        else if (ReferenceEquals(sender, SldFriendsHeaderAlpha)) _cfg.friendsHeaderOpacity = (int)Math.Round(SldFriendsHeaderAlpha.Value);
        else if (ReferenceEquals(sender, SldFriendsPanelAlpha)) _cfg.friendsPanelOpacity = (int)Math.Round(SldFriendsPanelAlpha.Value);
        else if (ReferenceEquals(sender, SldFriendsBlur)) _cfg.friendsBlurPx = (int)Math.Round(SldFriendsBlur.Value);
        else if (ReferenceEquals(sender, SldChatBgDark)) _cfg.chatBgDarkness = (int)Math.Round(SldChatBgDark.Value);
        else if (ReferenceEquals(sender, SldChatBgBlur)) _cfg.chatBgBlurPx = (int)Math.Round(SldChatBgBlur.Value);
        else if (ReferenceEquals(sender, SldChatHeaderAlpha)) _cfg.chatHeaderOpacity = (int)Math.Round(SldChatHeaderAlpha.Value);
        else if (ReferenceEquals(sender, SldChatPanelAlpha)) _cfg.chatPanelOpacity = (int)Math.Round(SldChatPanelAlpha.Value);
        else if (ReferenceEquals(sender, SldChatBlur)) _cfg.chatBlurPx = (int)Math.Round(SldChatBlur.Value);
        else if (ReferenceEquals(sender, SldChatInputAlpha)) _cfg.chatInputOpacity = (int)Math.Round(SldChatInputAlpha.Value);
        else if (ReferenceEquals(sender, SldChatMsgAlpha)) _cfg.chatMsgOpacity = (int)Math.Round(SldChatMsgAlpha.Value);
        else if (ReferenceEquals(sender, SldChatMsgBlur)) _cfg.chatMsgBlurPx = (int)Math.Round(SldChatMsgBlur.Value);
        else if (ReferenceEquals(sender, SldLoginBgDark)) _cfg.loginBgDarkness = (int)Math.Round(SldLoginBgDark.Value);
        else if (ReferenceEquals(sender, SldLoginBgBlur)) _cfg.loginBgBlurPx = (int)Math.Round(SldLoginBgBlur.Value);
        else if (ReferenceEquals(sender, SldLoginPanelAlpha)) _cfg.loginPanelOpacity = (int)Math.Round(SldLoginPanelAlpha.Value);
        else if (ReferenceEquals(sender, SldLoginPanelBlur)) _cfg.loginPanelBlurPx = (int)Math.Round(SldLoginPanelBlur.Value);
        else if (ReferenceEquals(sender, SldLoginInputAlpha)) _cfg.loginInputOpacity = (int)Math.Round(SldLoginInputAlpha.Value);
        else if (ReferenceEquals(sender, SldLoadingBgDark)) _cfg.loadingBgDarkness = (int)Math.Round(SldLoadingBgDark.Value);
        else if (ReferenceEquals(sender, SldLoadingBgBlur)) _cfg.loadingBgBlurPx = (int)Math.Round(SldLoadingBgBlur.Value);
        else if (ReferenceEquals(sender, SldLoadingAnimSize)) _cfg.loadingAnimSizePx = (int)Math.Round(SldLoadingAnimSize.Value);
        else if (ReferenceEquals(sender, SldLoadingAnimSpeed)) _cfg.loadingAnimSpeedMs = (int)Math.Round(SldLoadingAnimSpeed.Value);
        else if (ReferenceEquals(sender, SldSettingsBgDark)) _cfg.settingsBgDarkness = (int)Math.Round(SldSettingsBgDark.Value);
        else if (ReferenceEquals(sender, SldSettingsBgBlur)) _cfg.settingsBgBlurPx = (int)Math.Round(SldSettingsBgBlur.Value);
        else if (ReferenceEquals(sender, SldSettingsSidebarAlpha)) _cfg.settingsSidebarOpacity = (int)Math.Round(SldSettingsSidebarAlpha.Value);
        else if (ReferenceEquals(sender, SldSettingsPanelAlpha)) _cfg.settingsPanelOpacity = (int)Math.Round(SldSettingsPanelAlpha.Value);
        else if (ReferenceEquals(sender, SldSettingsBlur)) _cfg.settingsBlurPx = (int)Math.Round(SldSettingsBlur.Value);
        else if (ReferenceEquals(sender, SldOverlayBgDark)) _cfg.overlayBgDarkness = (int)Math.Round(SldOverlayBgDark.Value);
        else if (ReferenceEquals(sender, SldOverlayBgBlur)) _cfg.overlayBgBlurPx = (int)Math.Round(SldOverlayBgBlur.Value);
        else if (ReferenceEquals(sender, SldOverlayPanelAlpha)) _cfg.overlayPanelOpacity = (int)Math.Round(SldOverlayPanelAlpha.Value);
        else if (ReferenceEquals(sender, SldOverlayBlur)) _cfg.overlayBlurPx = (int)Math.Round(SldOverlayBlur.Value);
        else if (ReferenceEquals(sender, SldOverlayBarAlpha)) _cfg.overlayBarOpacity = (int)Math.Round(SldOverlayBarAlpha.Value);
        else if (ReferenceEquals(sender, SldBorderGlow)) _cfg.borderGlowOpacity = (int)Math.Round(SldBorderGlow.Value);
        else if (ReferenceEquals(sender, SldPanelRadius)) _cfg.panelRadiusPx = (int)Math.Round(SldPanelRadius.Value);
        else if (ReferenceEquals(sender, SldFontSize)) _cfg.fontSize = (int)Math.Round(SldFontSize.Value);
    }

    private static void ApplyBlurLayer(UIElement blurBg, System.Windows.Media.Effects.BlurEffect effect, double radius, bool allowBlur)
    {
        bool enable = allowBlur && radius > 0.1;
        blurBg.Visibility = enable ? Visibility.Visible : Visibility.Collapsed;
        effect.Radius = enable ? radius : 0;
    }

    private void UpdatePreview(bool markEdited = true)
    {
        if (_isInitializing) return;
        if (markEdited) _lastEditUtc = DateTime.UtcNow;
        ReadUiIntoConfig();
        _effects?.SetOriginalMode(_cfg.overridesOnly);
        _effects?.SetFriendsMode(_cfg.themeFriends);
        foreach (var section in new UIElement[] { ColorPresetsBody, WallpaperControls,
                     PageParamsMain, PageParamsFriends, PageParamsChat, PageParamsLogin, PageParamsLoading,
                     PageParamsSettings, PageParamsOverlay, BtnResetPageParams,
                     TxtFontFamily, SldFontSize })
        {
            section.IsEnabled = !_cfg.overridesOnly;
        }
        // Keep ChkThemeStore enabled in overridesOnly mode so custom CSS can still target Store/Community.
        StoreAlphaPanel.IsEnabled = !_cfg.overridesOnly && _cfg.themeStore;
        FriendsParamsControls.IsEnabled = !_cfg.overridesOnly && _cfg.themeFriends;
        ChatParamsControls.IsEnabled = !_cfg.overridesOnly && _cfg.themeFriends;
        if (_cfg.overridesOnly)
        {
            TxtBgInfo.Text = "基于 Steam 原版，只应用自定义 CSS 和 JS。壁纸与配色预设已暂停。";
            PreviewWallpaperSource.Visibility = Visibility.Hidden;
            StopPreviewVideo();
        }
        else PreviewWallpaperSource.Visibility = Visibility.Visible;

        (string slotVal, string modeLabel) = _activePage switch
        {
            "store"    => (_cfg.storeBackground, "商店/社区背景"),
            "friends"  => (_cfg.friendsBackground, "好友列表背景"),
            "chat"     => (!string.IsNullOrWhiteSpace(_cfg.chatBackground) ? _cfg.chatBackground : _cfg.friendsBackground, "聊天窗口背景"),
            "login"    => (_cfg.loginBackground, "登录界面背景"),
            "loading"  => (!string.IsNullOrWhiteSpace(_cfg.loadingBackground) ? _cfg.loadingBackground : _cfg.loginBackground, "登录加载页背景"),
            "settings" => (_cfg.settingsBackground, "设置弹窗背景"),
            "overlay"  => (_cfg.overlayBackground, "覆盖层背景"),
            _          => (_cfg.mainBackground, "主界面背景")
        };
        bool inherited = _activePage != "main" && string.IsNullOrWhiteSpace(slotVal);
        string bgSetting = inherited ? _cfg.mainBackground : slotVal;
        string fullPath = PackExporter.ResolveMedia(_themeRootDir, _activePackDir, bgSetting);
        string inheritNote = inherited ? "（跟随主背景）" : "";
        string ext = string.IsNullOrEmpty(fullPath) ? "" : Path.GetExtension(fullPath).ToLowerInvariant();
        bool isVideo = PackExporter.VideoExts.Contains(ext);

        LblBorderGlow.Text = $"{_cfg.borderGlowOpacity}%";
        LblPanelRadius.Text = $"{_cfg.panelRadiusPx} px";
        LblFontSize.Text = $"{_cfg.fontSize} px";
        LblGlobalDark.Text = $"{_cfg.globalDarkness}%";
        LblMainBgBlur.Text = $"{_cfg.mainBgBlurPx} px";
        LblHeaderAlpha.Text = $"{_cfg.EffectiveHeaderOpacity()}%";
        LblHeaderBlur.Text = $"{_cfg.EffectiveHeaderBlurPx()} px";
        LblGameListBlur.Text = $"{_cfg.gameListBlurPx} px";
        LblSidebarAlpha.Text = $"{_cfg.sidebarOpacity}%";
        LblMainBlur.Text = $"{_cfg.mainContentBlurPx} px";
        LblMainDark.Text = $"{_cfg.mainContentDarkness}%";
        LblStoreBgDark.Text = $"{_cfg.EffectiveStoreBgDarkness()}%";
        LblStoreBgBlur.Text = $"{_cfg.EffectiveStoreBgBlurPx()} px";
        LblStoreHeaderAlpha.Text = $"{_cfg.EffectiveStoreHeaderOpacity()}%";
        LblStoreAlpha.Text = $"{_cfg.storeOpacity}%";
        LblStoreBlur.Text = $"{_cfg.EffectiveStoreBlurPx()} px";
        LblFriendsBgDark.Text = $"{_cfg.EffectiveFriendsBgDarkness()}%";
        LblFriendsBgBlur.Text = $"{_cfg.EffectiveFriendsBgBlurPx()} px";
        LblFriendsHeaderAlpha.Text = $"{_cfg.EffectiveFriendsHeaderOpacity()}%";
        LblFriendsPanelAlpha.Text = $"{_cfg.EffectiveFriendsPanelOpacity()}%";
        LblFriendsBlur.Text = $"{_cfg.EffectiveFriendsBlurPx()} px";
        LblChatBgDark.Text = $"{_cfg.EffectiveChatBgDarkness()}%";
        LblChatBgBlur.Text = $"{_cfg.EffectiveChatBgBlurPx()} px";
        LblChatHeaderAlpha.Text = $"{_cfg.EffectiveChatHeaderOpacity()}%";
        LblChatPanelAlpha.Text = $"{_cfg.EffectiveChatPanelOpacity()}%";
        LblChatBlur.Text = $"{_cfg.EffectiveChatBlurPx()} px";
        LblChatInputAlpha.Text = $"{_cfg.EffectiveChatInputOpacity()}%";
        LblChatMsgAlpha.Text = $"{_cfg.EffectiveChatMsgOpacity()}%";
        LblChatMsgBlur.Text = $"{_cfg.EffectiveChatMsgBlurPx()} px";
        LblLoginBgDark.Text = $"{_cfg.EffectiveLoginBgDarkness()}%";
        LblLoginBgBlur.Text = $"{_cfg.EffectiveLoginBgBlurPx()} px";
        LblLoginPanelAlpha.Text = $"{_cfg.EffectiveLoginPanelOpacity()}%";
        LblLoginPanelBlur.Text = $"{_cfg.EffectiveLoginPanelBlurPx()} px";
        LblLoginInputAlpha.Text = $"{_cfg.EffectiveLoginInputOpacity()}%";
        LblLoadingBgDark.Text = $"{_cfg.EffectiveLoadingBgDarkness()}%";
        LblLoadingBgBlur.Text = $"{_cfg.EffectiveLoadingBgBlurPx()} px";
        LblLoadingAnimSize.Text = $"{Math.Clamp(_cfg.loadingAnimSizePx, 32, 240)} px";
        LblLoadingAnimSpeed.Text = $"{Math.Clamp(_cfg.loadingAnimSpeedMs, 400, 3000)} ms";
        LoadingCustomAnimPanel.Visibility = string.Equals(_cfg.loadingAnimType, "custom", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;
        LoadingAnimSpeedPanel.Visibility = _cfg.loadingAnimType is "default" or "custom"
            ? Visibility.Collapsed : Visibility.Visible;
        LoadingAnimColorSwatch.Background = new SolidColorBrush(ParseColor(_cfg.EffectiveLoadingAnimColor(), MediaColor.FromRgb(57, 197, 187)));
        LblSettingsBgDark.Text = $"{_cfg.EffectiveSettingsBgDarkness()}%";
        LblSettingsBgBlur.Text = $"{_cfg.EffectiveSettingsBgBlurPx()} px";
        LblSettingsSidebarAlpha.Text = $"{_cfg.EffectiveSettingsSidebarOpacity()}%";
        LblSettingsPanelAlpha.Text = $"{_cfg.EffectiveSettingsPanelOpacity()}%";
        LblSettingsBlur.Text = $"{_cfg.EffectiveSettingsBlurPx()} px";
        LblOverlayBgDark.Text = $"{_cfg.EffectiveOverlayBgDarkness()}%";
        LblOverlayBgBlur.Text = $"{_cfg.EffectiveOverlayBgBlurPx()} px";
        LblOverlayPanelAlpha.Text = $"{_cfg.EffectiveOverlayPanelOpacity()}%";
        LblOverlayBlur.Text = $"{_cfg.EffectiveOverlayBlurPx()} px";
        LblOverlayBarAlpha.Text = $"{_cfg.EffectiveOverlayBarOpacity()}%";

        MediaColor accent = _cfg.overridesOnly ? MediaColor.FromRgb(26, 159, 255)
            : ParseColor(_cfg.accentColor, MediaColor.FromRgb(57, 197, 187));
        var accentBrush = new SolidColorBrush(accent);
        byte borderA = (byte)Math.Round(Math.Clamp(_cfg.borderGlowOpacity, 0, 100) * 2.55);
        AccentSwatch.Background = accentBrush;
        MiniActiveTabText.Foreground = accentBrush;
        MiniActiveTabLine.Background = accentBrush;
        MiniFriendsStatus.Foreground = accentBrush;
        MiniChatBubbleSelf.Background = new SolidColorBrush(MediaColor.FromArgb(95, accent.R, accent.G, accent.B));
        MiniLoginBtn.Background = new SolidColorBrush(MediaColor.FromArgb(220, accent.R, accent.G, accent.B));
        MiniSettingsActive.Foreground = accentBrush;
        MiniOverlayProg.Background = accentBrush;
        MiniSelectedGame.Background = new SolidColorBrush(MediaColor.FromArgb(60, accent.R, accent.G, accent.B));
        MiniScrollbarThumb.Background = new SolidColorBrush(MediaColor.FromArgb(165, accent.R, accent.G, accent.B));
        MiniTopBar.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(borderA, accent.R, accent.G, accent.B));
        MiniSidebarTint.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(borderA, accent.R, accent.G, accent.B));

        bool original = _cfg.overridesOnly;
        int pageBgDark = _activePage switch
        {
            "store"    => _cfg.EffectiveStoreBgDarkness(),
            "friends"  => _cfg.EffectiveFriendsBgDarkness(),
            "chat"     => _cfg.EffectiveChatBgDarkness(),
            "login"    => _cfg.EffectiveLoginBgDarkness(),
            "loading"  => _cfg.EffectiveLoadingBgDarkness(),
            "settings" => _cfg.EffectiveSettingsBgDarkness(),
            "overlay"  => _cfg.EffectiveOverlayBgDarkness(),
            _          => _cfg.globalDarkness
        };
        int pageBgBlur = _activePage switch
        {
            "store"    => _cfg.EffectiveStoreBgBlurPx(),
            "friends"  => _cfg.EffectiveFriendsBgBlurPx(),
            "chat"     => _cfg.EffectiveChatBgBlurPx(),
            "login"    => _cfg.EffectiveLoginBgBlurPx(),
            "loading"  => _cfg.EffectiveLoadingBgBlurPx(),
            "settings" => _cfg.EffectiveSettingsBgBlurPx(),
            "overlay"  => _cfg.EffectiveOverlayBgBlurPx(),
            _          => _cfg.mainBgBlurPx
        };
        PreviewGlobalScrim.Opacity = original ? 0 : pageBgDark / 100.0;
        PreviewBgBlurEffect.Radius = (original || isVideo) ? 0 : pageBgBlur;

        byte sbA = (byte)Math.Round((_cfg.transparentSidebar ? _cfg.sidebarOpacity : 88) * 2.55);
        MiniSidebarTint.Background = new SolidColorBrush(original ? MediaColor.FromRgb(34, 43, 53) : MediaColor.FromArgb(sbA, 8, 13, 20));

        var mcBrush = (int pct) => new SolidColorBrush(original ? MediaColor.FromRgb(27, 40, 56) : MediaColor.FromArgb((byte)Math.Round(Math.Clamp(pct, 0, 95) * 2.55), 8, 13, 20));
        MiniMainTint.Background = mcBrush(_activePage == "store" ? (_cfg.themeStore ? _cfg.storeOpacity : 92) : _cfg.mainContentDarkness);
        MiniFriendsTint.Background = mcBrush(_cfg.EffectiveFriendsPanelOpacity());
        MiniChatTint.Background = mcBrush(_cfg.EffectiveChatPanelOpacity());
        var chatCardBrush = new SolidColorBrush(original
            ? MediaColor.FromArgb(44, 255, 255, 255)
            : MediaColor.FromArgb((byte)Math.Round(Math.Clamp(_cfg.EffectiveChatMsgOpacity(), 0, 95) * 2.55), 8, 13, 20));
        MiniChatDatePill.Background = chatCardBrush;
        MiniChatBubbleOther.Background = chatCardBrush;
        MiniChatBubbleSelf.Background = original
            ? new SolidColorBrush(MediaColor.FromArgb(68, accent.R, accent.G, accent.B))
            : chatCardBrush;
        MiniLoginTint.Background = mcBrush(_cfg.EffectiveLoginPanelOpacity());
        MiniSettingsTint.Background = mcBrush(_cfg.EffectiveSettingsPanelOpacity());
        MiniOverlayTint.Background = mcBrush(_cfg.EffectiveOverlayPanelOpacity());

        // Live transparent Steam UI overlay (preferred) or persisted real Steam screenshot template
        bool showLivePixelOverlay = (ChkUseLiveCapture.IsChecked == true) && (_capturedRealUi != null);
        bool showSimTemplate = !showLivePixelOverlay && (_simTemplateImage != null);
        bool showRealPixelOverlay = showLivePixelOverlay || showSimTemplate;
        bool realOverlayOpaque = showLivePixelOverlay ? _capturedRealUiOpaque : !_simTemplateHasAlpha;

        LiveRealUiLayer.Visibility = showRealPixelOverlay ? Visibility.Visible : Visibility.Collapsed;
        if (showRealPixelOverlay)
        {
            LiveRealUiImage.Source = showLivePixelOverlay ? _capturedRealUi : _simTemplateImage;
            LiveRealUiImage.Opacity = (showSimTemplate && !_simTemplateHasAlpha) ? 0.82 : 1.0;
            LiveRealTint.Opacity = (original || realOverlayOpaque || _activePage == "loading")
                ? 0
                : _activePage switch
                {
                    "store"    => _cfg.themeStore ? Math.Clamp(_cfg.storeOpacity / 220.0, 0.0, 0.45) : 0,
                    "friends"  => Math.Clamp(_cfg.EffectiveFriendsPanelOpacity() / 220.0, 0.0, 0.45),
                    "chat"     => Math.Clamp(_cfg.EffectiveChatPanelOpacity() / 220.0, 0.0, 0.45),
                    "login"    => Math.Clamp(_cfg.EffectiveLoginPanelOpacity() / 220.0, 0.0, 0.45),
                    "settings" => Math.Clamp(_cfg.EffectiveSettingsPanelOpacity() / 220.0, 0.0, 0.45),
                    "overlay"  => Math.Clamp(_cfg.EffectiveOverlayPanelOpacity() / 220.0, 0.0, 0.45),
                    _          => Math.Clamp(_cfg.mainContentDarkness / 220.0, 0.0, 0.45)
                };
        }

        bool showMainUi = !showRealPixelOverlay && (_activePage == "main" || _activePage == "store");
        bool showFriendsUi = !showRealPixelOverlay && _activePage == "friends";
        bool showChatUi = !showRealPixelOverlay && _activePage == "chat";
        bool showLoginUi = !showRealPixelOverlay && _activePage == "login";
        bool showLoadingUi = !showLivePixelOverlay && _activePage == "loading";
        bool showSettingsUi = !showRealPixelOverlay && _activePage == "settings";
        bool showOverlayUi = !showRealPixelOverlay && _activePage == "overlay";
        MiniLoaderText.Visibility = showSimTemplate ? Visibility.Collapsed : Visibility.Visible;
        MiniLoaderSubText.Visibility = showSimTemplate ? Visibility.Collapsed : Visibility.Visible;

        if (!showLivePixelOverlay && !_liveInFlight && ChkUseLiveCapture.IsChecked != true)
        {
            TxtLiveHint.Text = showSimTemplate
                ? "模拟预览：真实 Steam 截图底图（点「模拟底图 ▾」可重截或切换）"
                : "模拟预览：内置示意布局（点「模拟底图 ▾ → 截取」可用真实 Steam 界面模拟）";
        }

        // Disable VisualBrush + BlurEffect when playing a live video (prevents WPF render-thread stalls)
        // and on hidden preview panels. Translucent tint layers still overlay video smoothly.
        bool allowBlur = !original && !isVideo && !IsEditing;
        double activeBlurPx = _activePage switch
        {
            "store"    => _cfg.themeStore ? _cfg.EffectiveStoreBlurPx() : 0,
            "friends"  => _cfg.EffectiveFriendsBlurPx(),
            "chat"     => _cfg.EffectiveChatBlurPx(),
            "login"    => _cfg.EffectiveLoginPanelBlurPx(),
            "settings" => _cfg.EffectiveSettingsBlurPx(),
            "overlay"  => _cfg.EffectiveOverlayBlurPx(),
            _          => _cfg.mainContentBlurPx
        };
        double blur = original ? 0 : activeBlurPx * 1.15;
        ApplyBlurLayer(MiniSidebarBlurBg, MiniSidebarBlurEffect, _cfg.transparentSidebar ? _cfg.gameListBlurPx * 1.15 : 0, allowBlur && showMainUi);
        ApplyBlurLayer(MiniMainBlurBg, MiniMainBlurEffect, blur, allowBlur && showMainUi);
        ApplyBlurLayer(MiniFriendsBlurBg, MiniFriendsBlurEffect, blur, allowBlur && showFriendsUi);
        ApplyBlurLayer(MiniChatBlurBg, MiniChatBlurEffect, blur, allowBlur && showChatUi);
        ApplyBlurLayer(MiniLoginBlurBg, MiniLoginBlurEffect, blur, allowBlur && showLoginUi);
        ApplyBlurLayer(MiniSettingsBlurBg, MiniSettingsBlurEffect, blur, allowBlur && showSettingsUi);
        double liveRadius = (realOverlayOpaque || (_activePage == "store" && !_cfg.themeStore) || _activePage == "loading")
            ? 0
            : activeBlurPx * 0.85;
        ApplyBlurLayer(LiveRealBlurBg, LiveRealBlurEffect, liveRadius, allowBlur && showRealPixelOverlay && !realOverlayOpaque);

        int hdPct = _activePage switch
        {
            "store"   => _cfg.EffectiveStoreHeaderOpacity(),
            "friends" => _cfg.EffectiveFriendsHeaderOpacity(),
            "chat"    => _cfg.EffectiveChatHeaderOpacity(),
            "overlay" => _cfg.EffectiveOverlayBarOpacity(),
            _         => _cfg.EffectiveHeaderOpacity()
        };
        byte hdA = (byte)Math.Round(Math.Clamp(hdPct, 0, 95) * 2.55);
        MiniTopBar.Background = MiniBottomBar.Background = new SolidColorBrush(
            original ? MediaColor.FromRgb(23, 29, 37) : MediaColor.FromArgb(hdA, 8, 13, 20));

        MiniWhatsNewShelf.Visibility = !original && _cfg.hideWhatsNew ? Visibility.Collapsed : Visibility.Visible;

        MiniMainUi.Visibility     = showMainUi     ? Visibility.Visible : Visibility.Collapsed;
        MiniFriendsUi.Visibility  = showFriendsUi  ? Visibility.Visible : Visibility.Collapsed;
        MiniChatUi.Visibility     = showChatUi     ? Visibility.Visible : Visibility.Collapsed;
        MiniLoginUi.Visibility    = showLoginUi    ? Visibility.Visible : Visibility.Collapsed;
        MiniLoadingUi.Visibility  = showLoadingUi  ? Visibility.Visible : Visibility.Collapsed;
        MiniSettingsUi.Visibility = showSettingsUi ? Visibility.Visible : Visibility.Collapsed;
        MiniOverlayUi.Visibility  = showOverlayUi  ? Visibility.Visible : Visibility.Collapsed;
        if (showLoadingUi) UpdateMiniLoadingPreview();
        RenderMainPreviewScrims();

        if (_cfg.overridesOnly || AppearancePanel.Visibility != Visibility.Visible) return;
        switch (_cfg.bgPosition)
        {
            case "left center":
                PreviewBgImage.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                PreviewBgImage.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                PreviewBgVideo.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                PreviewBgVideo.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                break;
            case "right center":
                PreviewBgImage.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
                PreviewBgImage.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                PreviewBgVideo.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
                PreviewBgVideo.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                break;
            case "center top":
                PreviewBgImage.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                PreviewBgImage.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                PreviewBgVideo.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                PreviewBgVideo.VerticalAlignment = System.Windows.VerticalAlignment.Top;
                break;
            default:
                PreviewBgImage.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                PreviewBgImage.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                PreviewBgVideo.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                PreviewBgVideo.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                break;
        }

        if (isVideo && !string.IsNullOrEmpty(fullPath))
        {
            _cachedBgBitmap = null;
            PreviewBgImage.Source = null;
            PreviewBgImage.Visibility = Visibility.Collapsed;
            if (string.Equals(_failedVideoPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                PreviewBgVideo.Visibility = Visibility.Collapsed;
                DefaultVectorBg.Visibility = Visibility.Visible;
            }
            else
            {
                DefaultVectorBg.Visibility = Visibility.Collapsed;
                PreviewBgVideo.Visibility = Visibility.Visible;

                if (!string.Equals(_playingVideoPath, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    _playingVideoPath = fullPath;
                    try
                    {
                        PreviewBgVideo.Stop();
                        PreviewBgVideo.Source = new Uri(fullPath, UriKind.Absolute);
                        PreviewBgVideo.Play();
                    }
                    catch
                    {
                        _failedVideoPath = fullPath;
                        PreviewBgVideo.Visibility = Visibility.Collapsed;
                        DefaultVectorBg.Visibility = Visibility.Visible;
                    }
                }
            }
            if (!string.Equals(_cachedBgPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                _cachedBgPath = fullPath;
                _cachedBgWriteTicks = 0;
                try
                {
                    var fi = new FileInfo(fullPath);
                    double mb = fi.Length / (1024.0 * 1024.0);
                    _cachedBgMeta = $"({mb:F1} MB)";
                }
                catch { _cachedBgMeta = ""; }
            }
            TxtBgInfo.Text = $"{modeLabel}：[动态视频] {bgSetting} {_cachedBgMeta}{inheritNote}";
        }
        else if (string.IsNullOrWhiteSpace(bgSetting) || fullPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            StopPreviewVideo();
            _cachedBgPath = "";
            _cachedBgWriteTicks = 0;
            _cachedBgBitmap = null;
            _cachedBgMeta = "";
            PreviewBgImage.Source = null;
            PreviewBgImage.Visibility = Visibility.Collapsed;
            DefaultVectorBg.Visibility = Visibility.Visible;
            TxtBgInfo.Text = string.IsNullOrWhiteSpace(bgSetting)
                ? $"{modeLabel}：默认赛博背景"
                : $"{modeLabel}：{bgSetting}{inheritNote}";
        }
        else if (!string.IsNullOrEmpty(fullPath))
        {
            StopPreviewVideo();
            try
            {
                long ticks = File.GetLastWriteTimeUtc(fullPath).Ticks;
                if (_cachedBgBitmap == null ||
                    !string.Equals(_cachedBgPath, fullPath, StringComparison.OrdinalIgnoreCase) ||
                    _cachedBgWriteTicks != ticks)
                {
                    var fi = new FileInfo(fullPath);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                    if (fi.Length > 1024 * 1024) bmp.DecodePixelWidth = 1280;
                    bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();

                    _cachedBgPath = fullPath;
                    _cachedBgWriteTicks = ticks;
                    _cachedBgBitmap = bmp;
                    _cachedBgMeta = $"({bmp.PixelWidth}×{bmp.PixelHeight})";
                }

                PreviewBgImage.Source = _cachedBgBitmap;
                PreviewBgImage.Visibility = Visibility.Visible;
                DefaultVectorBg.Visibility = Visibility.Collapsed;
                string animTag = (ext == ".gif" || ext == ".webp") ? "[动态图] " : "";
                TxtBgInfo.Text = $"{modeLabel}：{animTag}{bgSetting} {_cachedBgMeta}{inheritNote}";
            }
            catch
            {
                _cachedBgPath = "";
                _cachedBgWriteTicks = 0;
                _cachedBgBitmap = null;
                _cachedBgMeta = "";
                PreviewBgImage.Source = null;
                PreviewBgImage.Visibility = Visibility.Collapsed;
                DefaultVectorBg.Visibility = Visibility.Visible;
                TxtBgInfo.Text = $"{modeLabel}：{bgSetting}（由 Steam 渲染）{inheritNote}";
            }
        }
        else
        {
            StopPreviewVideo();
            _cachedBgPath = "";
            _cachedBgWriteTicks = 0;
            _cachedBgBitmap = null;
            _cachedBgMeta = "";
            PreviewBgImage.Source = null;
            PreviewBgImage.Visibility = Visibility.Collapsed;
            DefaultVectorBg.Visibility = Visibility.Visible;
            TxtBgInfo.Text = $"{modeLabel}：找不到文件 {bgSetting}";
        }
    }

    private void UpdateLiveFollowTimer()
    {
        bool active = (ChkUseLiveCapture.IsChecked == true || ChkFollowWindowSwitch.IsChecked == true) &&
                      AppearancePanel.Visibility == Visibility.Visible &&
                      WindowState != WindowState.Minimized;
        if (active && !_liveFollowTimer.IsEnabled) _liveFollowTimer.Start();
        else if (!active && _liveFollowTimer.IsEnabled) _liveFollowTimer.Stop();
    }

    private void SwitchTargetPageFromFollow(string pageKey, string windowTitle)
    {
        ComboBoxItem? match = null;
        foreach (object item in CmbTargetPage.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, pageKey, StringComparison.OrdinalIgnoreCase))
            {
                match = cbi;
                break;
            }
        }
        if (match == null) return;

        bool prevInit = _isInitializing;
        _isInitializing = true;
        try
        {
            CmbTargetPage.SelectedItem = match;
            _activePage = pageKey;
            _capturedRealUi = null;
            _capturedRealUiOpaque = false;
            _lastLiveFingerprint = "";
            ReloadSimTemplateForActivePage();
            BtnClearBg.Content = _activePage == "main" ? "恢复默认图" : "跟随主背景";
            UpdatePageParamsPanel();
            UpdatePreview(markEdited: false);
            string displayLabel = pageKey switch
            {
                "main"     => "主界面 / 游戏库",
                "store"    => "商店 / 社区",
                "friends"  => "好友列表",
                "chat"     => string.IsNullOrWhiteSpace(windowTitle) ? "聊天窗口" : $"聊天窗口（{windowTitle}）",
                "login"    => "登录界面",
                "loading"  => "登录加载页",
                "settings" => "设置与属性弹窗",
                "overlay"  => "游戏内覆盖层",
                _          => pageKey
            };
            TxtLiveHint.Text = $"已随 Steam 切换至：{displayLabel}";
        }
        finally
        {
            _isInitializing = prevInit;
        }
    }

    private async Task<bool> RunWindowFollowCheckAsync(bool forceSwitch)
    {
        if (_followInFlight || _publishing || !IsEnabled) return false;
        _followInFlight = true;
        try
        {
            bool isHtmlMode = !File.Exists(Path.Combine(_steamDir, "version.dll"));
            var focus = await SteamLivePreviewClient.DetectActivePageAsync(_steamDir, isHtmlMode);
            if (focus == null) return false;
            if (ChkFollowWindowSwitch.IsChecked != true || AppearancePanel.Visibility != Visibility.Visible || WindowState == WindowState.Minimized)
                return false;

            if (focus.PageKey == "chat" && !string.IsNullOrWhiteSpace(focus.WindowTitle))
                _preferredChatTitle = focus.WindowTitle;

            if (!forceSwitch && string.IsNullOrEmpty(_lastObservedSteamKey))
            {
                _lastObservedSteamKey = focus.ObservedKey;
                return false;
            }

            if (forceSwitch || focus.ObservedKey != _lastObservedSteamKey)
            {
                _lastObservedSteamKey = focus.ObservedKey;
                if (focus.PageKey != _activePage)
                {
                    SwitchTargetPageFromFollow(focus.PageKey, focus.WindowTitle);
                    return true;
                }
            }
            return false;
        }
        catch { return false; }
        finally { _followInFlight = false; }
    }

    private async void LiveFollowTimer_Tick(object? sender, EventArgs e)
    {
        if (_liveInFlight || _publishing || !IsEnabled) return;
        if ((ChkUseLiveCapture.IsChecked != true && ChkFollowWindowSwitch.IsChecked != true) ||
            AppearancePanel.Visibility != Visibility.Visible || WindowState == WindowState.Minimized)
        {
            UpdateLiveFollowTimer();
            return;
        }

        if (ChkFollowWindowSwitch.IsChecked == true)
        {
            bool switched = await RunWindowFollowCheckAsync(forceSwitch: false);
            if (switched)
            {
                if (ChkUseLiveCapture.IsChecked == true)
                    await RefreshLiveSteamPreviewAsync(allowAutoOpen: false, isAutoFollow: true);
                return;
            }
        }

        if (ChkUseLiveCapture.IsChecked != true) return;
        if (DateTime.UtcNow < _nextAutoLiveUtc) return;
        if ((DateTime.UtcNow - _lastEditUtc).TotalMilliseconds < 700) return;
        await RefreshLiveSteamPreviewAsync(allowAutoOpen: false, isAutoFollow: true);
    }

    private async Task RefreshLiveSteamPreviewAsync(bool allowAutoOpen, bool isAutoFollow = false)
    {
        if (isAutoFollow && _liveInFlight) return;

        CancellationToken ct;
        int seq;
        if (isAutoFollow)
        {
            _liveCts?.Dispose();
            _liveCts = new CancellationTokenSource();
            ct = _liveCts.Token;
            seq = ++_liveSeq;
        }
        else
        {
            _liveCts?.Cancel();
            _liveCts?.Dispose();
            _liveCts = new CancellationTokenSource();
            ct = _liveCts.Token;
            seq = ++_liveSeq;
            _lastLiveFingerprint = "";
            BtnPullLive.IsEnabled = false;
            TxtLiveHint.Text = allowAutoOpen ? "正在唤起并拉取 Steam 实机界面..." : "正在拉取 Steam 实机界面...";
        }

        string targetPage = _activePage;
        bool opaqueCapture = _sync != null && !_cfg.overridesOnly;
        string? prevFp = isAutoFollow ? _lastLiveFingerprint : null;
        _liveAttempted = true;
        _liveInFlight = true;

        try
        {
            var snap = await SteamLivePreviewClient.CaptureAsync(_steamDir, targetPage,
                !File.Exists(Path.Combine(_steamDir, "version.dll")),
                ChkUseLiveCapture.IsChecked == true, allowAutoOpen, ct,
                opaqueCapture: opaqueCapture,
                previousFingerprint: prevFp,
                skipMetadataPull: isAutoFollow && _capturedRealUi != null,
                silentLog: isAutoFollow,
                preferredChatTitle: _preferredChatTitle);

            if (seq != _liveSeq || targetPage != _activePage || ChkUseLiveCapture.IsChecked != true)
                return;

            if (!snap.Connected)
            {
                if (isAutoFollow)
                {
                    _nextAutoLiveUtc = DateTime.UtcNow.AddSeconds(4);
                }
                else
                {
                    _capturedRealUi = null;
                    _capturedRealUiOpaque = false;
                    TxtLiveHint.Text = snap.StatusNote;
                    UpdatePreview(markEdited: false);
                }
                return;
            }

            if (snap.Unchanged)
            {
                TxtLiveHint.Text = $"实时跟随中（{DateTime.Now:HH:mm:ss}）";
                return;
            }

            if (!isAutoFollow || snap.TransparentUiImage != null)
            {
                _capturedRealUi = snap.TransparentUiImage;
                _capturedRealUiOpaque = snap.OpaqueCapture;
                if (!snap.OpaqueCapture && snap.TransparentUiImage != null)
                {
                    try
                    {
                        RealUiTemplateStore.SaveTemplate(_themeRootDir, targetPage, snap.TransparentUiImage);
                        ReloadSimTemplateForActivePage();
                    }
                    catch { }
                }
            }
            if (!string.IsNullOrEmpty(snap.PageFingerprint))
                _lastLiveFingerprint = snap.PageFingerprint;

            if (snap.UserName.Length > 0)
            {
                MiniProfileTabText.Text = snap.UserName;
            }
            if (snap.GameNames.Count > 0)
            {
                MiniGameCountLabel.Text = $"— 你的游戏 ({snap.GameNames.Count}+)";
                var items = new[] { MiniGameItem0, MiniGameItem1, MiniGameItem2, MiniGameItem3, MiniGameItem4, MiniGameItem5 };
                for (int i = 0; i < items.Length; i++)
                {
                    if (i < snap.GameNames.Count)
                    {
                        items[i].Text = (i == 0 ? "▸ " : "   ") + snap.GameNames[i];
                        items[i].Visibility = Visibility.Visible;
                    }
                    else
                    {
                        items[i].Visibility = Visibility.Collapsed;
                    }
                }
            }
            if (snap.FriendLines.Count > 0)
            {
                MiniFriendsCountText.Text = $"在线好友 ({snap.FriendLines.Count})";
                var fItems = new[] { MiniFriendItem0, MiniFriendItem1, MiniFriendItem2 };
                for (int i = 0; i < fItems.Length; i++)
                {
                    if (i < snap.FriendLines.Count)
                    {
                        fItems[i].Text = "● " + snap.FriendLines[i];
                        fItems[i].Visibility = Visibility.Visible;
                    }
                    else
                    {
                        fItems[i].Visibility = Visibility.Collapsed;
                    }
                }
            }

            TxtLiveHint.Text = isAutoFollow && snap.TransparentUiImage != null
                ? $"{snap.StatusNote} · 实时跟随 {DateTime.Now:HH:mm:ss}"
                : snap.StatusNote;
            UpdatePreview(markEdited: false);

            // Bring ConfigTool back to foreground if we auto-opened a Steam window
            if (snap.AutoOpenedWindow)
            {
                Activate();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!isAutoFollow)
            {
                AppLogger.Warn("LivePreview", $"RefreshLiveSteamPreviewAsync failed page={targetPage}", ex);
                if (seq == _liveSeq) TxtLiveHint.Text = "拉取实机界面失败，使用模拟预览";
            }
            else
            {
                _nextAutoLiveUtc = DateTime.UtcNow.AddSeconds(3);
            }
        }
        finally
        {
            if (seq == _liveSeq)
            {
                _liveInFlight = false;
                if (!isAutoFollow) BtnPullLive.IsEnabled = true;
            }
        }
    }

    private async Task ImportWallpaperFileAsync(string sourcePath)
    {
        if (_importingMedia || string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return;

        if (!PackExporter.IsMedia(sourcePath))
        {
            TxtStatus.Text = "请选择支持的图片或视频文件。";
            return;
        }
        _importingMedia = true;
        string targetPackDir = _activePackDir;
        string targetPage = _activePage;
        WallpaperControls.IsEnabled = false;
        CmbPack.IsEnabled = false;
        CmbTargetPage.IsEnabled = false;
        TxtStatus.Text = "正在导入壁纸/视频…";
        string fileName;
        string targetDir = Path.Combine(targetPackDir, "backgrounds");
        try
        {
            fileName = await Task.Run(() => PackWorkspace.ImportMedia(sourcePath, targetDir));
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"导入失败：{ex.Message}";
            return;
        }
        finally
        {
            _importingMedia = false;
            WallpaperControls.IsEnabled = !_cfg.overridesOnly;
            CmbPack.IsEnabled = !_publishing && _sync == null;
            CmbTargetPage.IsEnabled = true;
        }

        if (!string.Equals(targetPackDir, _activePackDir, StringComparison.OrdinalIgnoreCase)) return;

        _failedVideoPath = "";
        _cachedBgPath = "";
        _cachedBgWriteTicks = 0;
        _cachedBgBitmap = null;
        _cachedBgMeta = "";

        switch (targetPage)
        {
            case "store":    _cfg.storeBackground = fileName; break;
            case "friends":  _cfg.friendsBackground = fileName; break;
            case "chat":     _cfg.chatBackground = fileName; break;
            case "login":    _cfg.loginBackground = fileName; break;
            case "loading":  _cfg.loadingBackground = fileName; break;
            case "settings": _cfg.settingsBackground = fileName; break;
            case "overlay":  _cfg.overlayBackground = fileName; break;
            default:         _cfg.mainBackground = fileName; break;
        }

        UpdatePreview();
        TxtStatus.Text = $"已载入 {fileName}，导出时会自动保存草稿。";
    }

    private bool TrySaveDraft()
    {
        try
        {
            ReadUiIntoConfig();
            var state = JsonSerializer.Serialize(_cfg);
            if (state != _savedState)
            {
                PackWorkspace.Save(_activePackDir, _cfg);
                _savedState = state;
            }
            File.WriteAllText(Path.Combine(_themeRootDir, "last-pack.txt"), _activePackName);
            return true;
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"保存失败：{ex.Message}";
            return false;
        }
    }

    private bool _cloneDraft;

    private void StartDraft(bool clone)
    {
        CloseMenus();
        _cloneDraft = clone;
        DraftNameBar.Visibility = Visibility.Visible;
        DraftAction.Text = clone ? "复制当前草稿" : "新建草稿";
        DraftName.Text = clone ? _activePackName + "-副本" : "My-Theme";
        NewDraftOriginal.Visibility = clone ? Visibility.Collapsed : Visibility.Visible;
        NewDraftOriginal.IsChecked = IsEditing || _cfg.overridesOnly;
        _ = Dispatcher.InvokeAsync(() =>
        {
            DraftName.Focus();
            DraftName.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CancelDraft_Click(object sender, RoutedEventArgs e) => DraftNameBar.Visibility = Visibility.Collapsed;

    private void DraftName_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) CreateDraft_Click(sender, e);
        else if (e.Key == System.Windows.Input.Key.Escape) CancelDraft_Click(sender, e);
        else return;
        e.Handled = true;
    }

    private void Main_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.S ||
            System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control) return;
        e.Handled = true;
        if (_publishing) return;
        BtnSave_Click(sender, e);
    }
    // ==================== EVENT HANDLERS ====================

    private void OnSettingChanged(object sender, RoutedEventArgs e) => UpdatePreview();
    private void ChkThemeFriends_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool val = (sender as System.Windows.Controls.CheckBox)?.IsChecked == true;
        _isInitializing = true;
        ChkThemeFriends.IsChecked = val;
        ChkThemeFriendsChat.IsChecked = val;
        _isInitializing = false;
        UpdatePreview();
    }
    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        ApplyActivePageSliderToConfig(sender);
        UpdatePreview();
    }
    private void BtnResetPageParams_Click(object sender, RoutedEventArgs e)
    {
        switch (_activePage)
        {
            case "store":
                _cfg.storeBgDarkness = null; _cfg.storeBgBlurPx = null;
                _cfg.storeHeaderOpacity = null; _cfg.storeOpacity = 72; _cfg.storeBlurPx = null;
                break;
            case "friends":
                _cfg.friendsBgDarkness = null; _cfg.friendsBgBlurPx = null;
                _cfg.friendsHeaderOpacity = null; _cfg.friendsPanelOpacity = null; _cfg.friendsBlurPx = null;
                break;
            case "chat":
                _cfg.chatBgDarkness = null; _cfg.chatBgBlurPx = null;
                _cfg.chatHeaderOpacity = null; _cfg.chatPanelOpacity = null; _cfg.chatBlurPx = null; _cfg.chatInputOpacity = null;
                _cfg.chatMsgOpacity = null; _cfg.chatMsgBlurPx = null;
                break;
            case "login":
                _cfg.loginBgDarkness = null; _cfg.loginBgBlurPx = null;
                _cfg.loginPanelOpacity = null; _cfg.loginPanelBlurPx = null; _cfg.loginInputOpacity = null;
                break;
            case "loading":
                _cfg.loadingBgDarkness = null; _cfg.loadingBgBlurPx = null;
                _cfg.loadingAnimType = "default"; _cfg.loadingAnimMedia = "";
                _cfg.loadingAnimSizePx = 72; _cfg.loadingAnimSpeedMs = 1200;
                _cfg.loadingAnimColor = ""; _cfg.loadingAnimGlobal = true;
                break;
            case "settings":
                _cfg.settingsBgDarkness = null; _cfg.settingsBgBlurPx = null;
                _cfg.settingsSidebarOpacity = null; _cfg.settingsPanelOpacity = null; _cfg.settingsBlurPx = null;
                break;
            case "overlay":
                _cfg.overlayBgDarkness = null; _cfg.overlayBgBlurPx = null;
                _cfg.overlayPanelOpacity = null; _cfg.overlayBlurPx = null; _cfg.overlayBarOpacity = null;
                break;
            default:
                _cfg.globalDarkness = 14; _cfg.mainBgBlurPx = 0;
                _cfg.headerOpacity = null; _cfg.headerBlurPx = null;
                _cfg.gameListBlurPx = 4; _cfg.sidebarOpacity = 34;
                _cfg.mainContentBlurPx = 10; _cfg.mainContentDarkness = 38;
                break;
        }
        SyncUiFromConfig();
        UpdatePreview();
        TxtStatus.Text = "已重置当前页面的外观参数。";
    }
    private void CmbBgPosition_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();

    private void TxtAccentHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInitializing && TxtAccentHex.Text.Trim().Length == 7 && TxtAccentHex.Text.StartsWith('#'))
        {
            UpdatePreview();
        }
    }

    private void CmbPack_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbPack.SelectedItem is not string name || string.IsNullOrWhiteSpace(name)) return;
        if (TrySaveAll())
        {
            try { OpenDraft(name); return; }
            catch (Exception ex) { TxtStatus.Text = ex.Message; }
        }
        RefreshPackComboBox(_activePackName);
    }

    private void BtnNewPack_Click(object sender, RoutedEventArgs e) => StartDraft(false);
    private void BtnClonePack_Click(object sender, RoutedEventArgs e) => StartDraft(true);

    private void BtnDraftMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_publishing || _sync != null) return;
        if ((DateTime.UtcNow - _draftMenuClosedUtc).TotalMilliseconds < 200) return;
        DraftMenuPopup.IsOpen = !DraftMenuPopup.IsOpen;
    }

    private void BtnMore_Click(object sender, RoutedEventArgs e)
    {
        if ((DateTime.UtcNow - _moreMenuClosedUtc).TotalMilliseconds < 200) return;
        MoreMenuPopup.IsOpen = !MoreMenuPopup.IsOpen;
    }

    // Close a popup menu after any of its items has been clicked.
    private void Menu_ItemClick(object sender, RoutedEventArgs e) => CloseMenus();

    private void CloseMenus()
    {
        DraftMenuPopup.IsOpen = false;
        MoreMenuPopup.IsOpen = false;
        SimTemplatePopup.IsOpen = false;
    }

    private void ReloadSimTemplateForActivePage()
    {
        (_simTemplateImage, _simTemplateHasAlpha) = RealUiTemplateStore.LoadTemplate(_themeRootDir, _activePage);
    }

    private void BtnSimTemplate_Click(object sender, RoutedEventArgs e)
    {
        if ((DateTime.UtcNow - _simMenuClosedUtc).TotalMilliseconds < 200) return;
        SimTemplatePopup.IsOpen = !SimTemplatePopup.IsOpen;
    }

    private async void BtnCaptureSimCurrent_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        string page = _activePage;
        BtnSimTemplate.IsEnabled = false;
        TxtLiveHint.Text = "正在截取当前 Steam 透明真实界面作为模拟底图…";
        try
        {
            bool isHtmlMode = !File.Exists(Path.Combine(_steamDir, "version.dll"));
            var (img, note) = await SteamLivePreviewClient.CaptureTransparentTemplateAsync(
                _steamDir, page, isHtmlMode, allowAutoOpen: true, preferredChatTitle: _preferredChatTitle);
            if (img != null)
            {
                RealUiTemplateStore.SaveTemplate(_themeRootDir, page, img);
                if (page == _activePage) ReloadSimTemplateForActivePage();
                UpdatePreview(markEdited: false);
                TxtLiveHint.Text = (ChkUseLiveCapture.IsChecked == true && _capturedRealUi != null)
                    ? $"{note}（已保存，关闭「实机画面」即可查看模拟底图）"
                    : note;
            }
            else
            {
                TxtLiveHint.Text = note;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SimTemplate", $"Capture current failed page={page}", ex);
            TxtLiveHint.Text = $"截取模拟底图失败：{ex.Message}";
        }
        finally
        {
            BtnSimTemplate.IsEnabled = true;
        }
    }

    private async void BtnCaptureSimAll_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        BtnSimTemplate.IsEnabled = false;
        TxtLiveHint.Text = "正在截取所有已打开的 Steam 界面…";
        try
        {
            bool isHtmlMode = !File.Exists(Path.Combine(_steamDir, "version.dll"));
            var map = await SteamLivePreviewClient.CaptureAllOpenTemplatesAsync(_steamDir, isHtmlMode);
            if (map.Count == 0)
            {
                TxtLiveHint.Text = "未截取到已打开的 Steam 界面，请确认 Steam 正在运行且未最小化。";
                return;
            }
            foreach (var kv in map)
            {
                RealUiTemplateStore.SaveTemplate(_themeRootDir, kv.Key, kv.Value);
            }
            ReloadSimTemplateForActivePage();
            UpdatePreview(markEdited: false);
            var labels = map.Keys.Select(k => k switch
            {
                "main" => "库",
                "store" => "商店/社区",
                "friends" => "好友",
                "chat" => "聊天",
                "login" => "登录",
                "loading" => "加载",
                "settings" => "设置",
                "overlay" => "覆盖层",
                _ => k
            });
            TxtLiveHint.Text = $"已截取并保存 {map.Count} 个真实模拟底图：{string.Join("、", labels)}";
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SimTemplate", "Capture all failed", ex);
            TxtLiveHint.Text = $"批量截取失败：{ex.Message}";
        }
        finally
        {
            BtnSimTemplate.IsEnabled = true;
        }
    }

    private void BtnImportSimTemplate_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入真实 Steam 界面截图作为模拟底图",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            RealUiTemplateStore.ImportImageAsTemplate(_themeRootDir, _activePage, dlg.FileName);
            ReloadSimTemplateForActivePage();
            UpdatePreview(markEdited: false);
            TxtLiveHint.Text = $"已导入真实模拟底图：{Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SimTemplate", $"Import failed file={dlg.FileName}", ex);
            TxtLiveHint.Text = $"导入模拟底图失败：{ex.Message}";
        }
    }

    private void BtnClearSimTemplate_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        bool deleted = RealUiTemplateStore.DeleteTemplate(_themeRootDir, _activePage);
        ReloadSimTemplateForActivePage();
        UpdatePreview(markEdited: false);
        TxtLiveHint.Text = deleted
            ? "已清除当前页面的真实模拟底图，恢复内置示意布局。"
            : "当前页面未保存真实模拟底图。";
    }

    private async void ImportDraftFolder_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        var picker = new OpenFolderDialog
        {
            Title = "选择美化包文件夹（包含 bundle.json、steamui\\steam_mh_static 或 config.json）"
        };
        if (picker.ShowDialog(this) != true) return;
        await RunImportDraftAsync(picker.FolderName);
    }

    private async void ImportDraftFile_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择美化包压缩包或清单文件",
            Filter = "美化包 (*.zip;bundle.json;config.json)|*.zip;bundle.json;config.json|ZIP 压缩包 (*.zip)|*.zip|清单文件 (bundle.json;config.json)|bundle.json;config.json|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        await RunImportDraftAsync(dlg.FileName);
    }

    private async void ImportDraftFromSteam_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html")))
            BtnChooseSteam_Click(sender, e);
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))) return;
        string bundle = Path.Combine(_steamDir, "steamui", "steam_mh_static", "bundle.json");
        if (!File.Exists(bundle))
        {
            TxtStatus.Text = @"当前 Steam 目录未找到已安装的美化包清单（steamui\steam_mh_static\bundle.json）。";
            System.Windows.MessageBox.Show(this, TxtStatus.Text, "无法导入", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await RunImportDraftAsync(bundle);
    }

    private async Task RunImportDraftAsync(string sourcePath)
    {
        if (_publishing || _sync != null) return;
        if (!TrySaveAll()) return;

        IsEnabled = false;
        TxtStatus.Text = "正在导入美化包到本地草稿…";
        try
        {
            var res = await Task.Run(() => DraftImporter.ImportFromPath(sourcePath, _themeRootDir));
            RefreshPackComboBox(res.PrimaryName);
            OpenDraft(res.PrimaryName);
            TxtStatus.Text = res.ImportedNames.Length == 1
                ? $"已导入为本地草稿「{res.PrimaryName}」，现在可以自由修改。"
                : $"已导入 {res.ImportedNames.Length} 个本地草稿：{string.Join("、", res.ImportedNames)}（当前编辑「{res.PrimaryName}」）。";
        }
        catch (Exception ex)
        {
            AppLogger.Error("DraftImport", $"UI import failed source={sourcePath}", ex);
            TxtStatus.Text = $"导入草稿失败：{ex.Message}";
            System.Windows.MessageBox.Show(this, ex.Message, "导入美化包失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsEnabled = true;
            UpdateEditingControls();
        }
    }

    private async void BtnDeletePack_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        if (_publishing || _sync != null) return;
        var drafts = Directory.GetDirectories(_packsRootDir)
            .Where(dir => File.Exists(Path.Combine(dir, "config.json")))
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();
        if (drafts.Count <= 1)
        {
            TxtStatus.Text = "至少需要保留一个本地草稿，无法删除最后一个。";
            return;
        }
        if (System.Windows.MessageBox.Show(this,
            $"确定删除本地草稿「{_activePackName}」吗？\n此操作只删除草稿目录，不会影响已导出或已安装到 Steam 的主题。",
            "删除草稿", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        string toDelete = _activePackDir;
        string deletedName = _activePackName;
        bool wasEditing = IsEditing;
        IsEnabled = false;
        try
        {
            ReleaseEditor();
            StopPreviewVideo();
            PreviewBgImage.Source = null;
            _cachedBgBitmap = null;
            _cachedBgPath = "";
            if (Directory.Exists(toDelete)) await Task.Run(() => Directory.Delete(toDelete, true));
            string next = drafts.First(n => !string.Equals(n, deletedName, StringComparison.OrdinalIgnoreCase))!;
            RefreshPackComboBox(next);
            OpenDraft(_activePackName);
            File.WriteAllText(Path.Combine(_themeRootDir, "last-pack.txt"), _activePackName);
            TxtStatus.Text = $"已删除草稿「{deletedName}」，当前编辑「{_activePackName}」。";
        }
        catch (Exception ex)
        {
            AppLogger.Error("Draft", $"Delete draft failed dir={toDelete}", ex);
            TxtStatus.Text = $"删除草稿失败：{ex.Message}";
            if (!File.Exists(Path.Combine(toDelete, "config.json")))
            {
                var surviving = Directory.GetDirectories(_packsRootDir)
                    .Where(d => File.Exists(Path.Combine(d, "config.json")))
                    .Select(Path.GetFileName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                if (surviving != null) { RefreshPackComboBox(surviving); OpenDraft(surviving); }
            }
            else if (wasEditing)
            {
                SwitchEditor(true);
            }
        }
        finally
        {
            IsEnabled = true;
            UpdateEditingControls();
        }
    }

    private async void CreateDraft_Click(object sender, RoutedEventArgs e)
    {
        if (_publishing || _sync != null) return;
        string name = DraftName.Text.Trim();
        if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith('.') || name.Length > 100)
        {
            TxtStatus.Text = "请输入有效的草稿名称，最多 100 个字符，末尾不能有句点。";
            return;
        }
        if (!TrySaveAll()) return;
        string dir = Path.Combine(_packsRootDir, name);
        if (Directory.Exists(dir))
        {
            TxtStatus.Text = $"草稿「{name}」已存在。";
            return;
        }
        bool clone = _cloneDraft;
        bool originalOnly = NewDraftOriginal.IsChecked == true;
        string srcDir = _activePackDir;
        IsEnabled = false;
        if (clone) TxtStatus.Text = "正在复制草稿与媒体文件…";
        try
        {
            if (clone) await Task.Run(() => PackWorkspace.CopyPack(_themeRootDir, srcDir, dir));
            else PackWorkspace.Create(dir, new() { overridesOnly = originalOnly });
            OpenDraft(name);
            RefreshPackComboBox(name);
        }
        catch (Exception ex)
        {
            if (clone) { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
            TxtStatus.Text = $"创建失败：{ex.Message}";
        }
        finally
        {
            IsEnabled = true;
            UpdateEditingControls();
        }
    }

    private void BtnOpenPacksDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_packsRootDir);
            Process.Start(new ProcessStartInfo { FileName = _packsRootDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("UI", "BtnOpenPacksDir_Click failed", ex);
            TxtStatus.Text = $"打开草稿目录失败：{ex.Message}";
        }
    }

    private async void CmbTargetPage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbTargetPage.SelectedItem is ComboBoxItem item && item.Tag is string page)
        {
            _activePage = page;
            _capturedRealUi = null;
            _capturedRealUiOpaque = false;
            _lastLiveFingerprint = "";
            ReloadSimTemplateForActivePage();
            BtnClearBg.Content = _activePage == "main" ? "恢复默认图" : "跟随主背景";
            UpdatePageParamsPanel();
            UpdatePreview(markEdited: false);
            UpdateLiveFollowTimer();
            if (ChkUseLiveCapture.IsChecked == true) await RefreshLiveSteamPreviewAsync(allowAutoOpen: true);
        }
    }

    private async void BtnPullLive_Click(object sender, RoutedEventArgs e)
    {
        if (ChkUseLiveCapture.IsChecked != true)
        {
            bool prevInit = _isInitializing;
            _isInitializing = true;
            ChkUseLiveCapture.IsChecked = true;
            _isInitializing = prevInit;
            if (_prefsReady) { _prefs.useLiveCapture = true; SavePrefs(); }
        }
        UpdateLiveFollowTimer();
        await RefreshLiveSteamPreviewAsync(allowAutoOpen: true);
    }

    private async void ChkFollowWindowSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool enabled = ChkFollowWindowSwitch.IsChecked == true;
        if (_prefsReady)
        {
            _prefs.followWindowSwitch = enabled;
            SavePrefs();
        }
        _lastObservedSteamKey = "";
        UpdateLiveFollowTimer();
        if (enabled)
        {
            bool switched = await RunWindowFollowCheckAsync(forceSwitch: true);
            if (switched && ChkUseLiveCapture.IsChecked == true)
                await RefreshLiveSteamPreviewAsync(allowAutoOpen: false, isAutoFollow: true);
        }
    }

    private async void ChkUseLiveCapture_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (_prefsReady)
        {
            _prefs.useLiveCapture = ChkUseLiveCapture.IsChecked == true;
            SavePrefs();
        }
        UpdateLiveFollowTimer();
        if (ChkUseLiveCapture.IsChecked == true)
        {
            _lastLiveFingerprint = "";
            await RefreshLiveSteamPreviewAsync(allowAutoOpen: _capturedRealUi == null);
        }
        else
        {
            _liveCts?.Cancel();
            UpdatePreview(markEdited: false);
        }
    }

    private void PreviewBgVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        try
        {
            PreviewBgVideo.Position = TimeSpan.Zero;
            PreviewBgVideo.Play();
        }
        catch { }
    }

    private void PreviewBgVideo_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        // WebM/AV1 may not have Windows Media Foundation codec for WPF preview,
        // while Steam's Chromium decodes MP4/WebM/VP9/AV1 natively!
        _failedVideoPath = _playingVideoPath;
        PreviewBgVideo.Visibility = Visibility.Collapsed;
        DefaultVectorBg.Visibility = Visibility.Visible;
        TxtLiveHint.Text = "该视频格式（如 WebM/VP9）将由 Steam 内核原生硬解循环播放";
    }

    private void BtnEditImage_Click(object sender, RoutedEventArgs e)
    {
        if (_publishing) return;
        string slotVal = _activePage switch
        {
            "store"    => _cfg.storeBackground,
            "friends"  => _cfg.friendsBackground,
            "chat"     => !string.IsNullOrWhiteSpace(_cfg.chatBackground) ? _cfg.chatBackground : _cfg.friendsBackground,
            "login"    => _cfg.loginBackground,
            "loading"  => !string.IsNullOrWhiteSpace(_cfg.loadingBackground) ? _cfg.loadingBackground : _cfg.loginBackground,
            "settings" => _cfg.settingsBackground,
            "overlay"  => _cfg.overlayBackground,
            _          => _cfg.mainBackground
        };
        string bgSetting = (_activePage != "main" && string.IsNullOrWhiteSpace(slotVal)) ? _cfg.mainBackground : slotVal;
        string fullPath = PackExporter.ResolveMedia(_themeRootDir, _activePackDir, bgSetting);
        try
        {
            var editor = new ImageEditorWindow(
                string.IsNullOrEmpty(fullPath) ? null : fullPath,
                _activePackDir, _activePage,
                transparentGuide: (!_capturedRealUiOpaque && _capturedRealUi != null)
                    ? _capturedRealUi
                    : (_simTemplateHasAlpha ? _simTemplateImage : null),
                steamDir: _steamDir,
                bgPosition: _cfg.bgPosition,
                pageScrims: _cfg.GetPageScrims(_activePage),
                themeRootDir: _themeRootDir) { Owner = this };
            if (editor.ShowDialog() == true)
            {
                _cfg.SetPageScrims(_activePage, editor.SavedPageScrims);
                if (editor.ImagePixelsModified && !string.IsNullOrEmpty(editor.SavedFileName))
                {
                    _failedVideoPath = "";
                    _cachedBgPath = "";
                    _cachedBgWriteTicks = 0;
                    _cachedBgBitmap = null;
                    _cachedBgMeta = "";
                    switch (_activePage)
                    {
                        case "store":    _cfg.storeBackground = editor.SavedFileName; break;
                        case "friends":  _cfg.friendsBackground = editor.SavedFileName; break;
                        case "chat":     _cfg.chatBackground = editor.SavedFileName; break;
                        case "login":    _cfg.loginBackground = editor.SavedFileName; break;
                        case "loading":  _cfg.loadingBackground = editor.SavedFileName; break;
                        case "settings": _cfg.settingsBackground = editor.SavedFileName; break;
                        case "overlay":  _cfg.overlayBackground = editor.SavedFileName; break;
                        default:         _cfg.mainBackground = editor.SavedFileName; break;
                    }
                    TxtStatus.Text = $"已应用编辑后的背景图片与窗口遮罩（{editor.SavedPageScrims.Count} 个遮罩，{editor.SavedFileName}）。";
                }
                else
                {
                    TxtStatus.Text = $"已保存当前页面的窗口自适应遮罩（共 {editor.SavedPageScrims.Count} 个，动态视频与静态图通用）。";
                }
                UpdatePreview();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("ImageEditor", $"Failed to open ImageEditorWindow for {fullPath}", ex);
            System.Windows.MessageBox.Show(this, $"无法打开背景编辑器：{ex.Message}", "背景编辑器", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PreviewScrimLayer_SizeChanged(object sender, SizeChangedEventArgs e) => RenderMainPreviewScrims();

    private void RenderMainPreviewScrims()
    {
        if (PreviewScrimLayer == null) return;
        PreviewScrimLayer.Children.Clear();
        if (_cfg.overridesOnly) return;
        double cw = PreviewScrimLayer.ActualWidth;
        double ch = PreviewScrimLayer.ActualHeight;
        if (cw <= 2 || ch <= 2) return;
        var scrims = _cfg.GetPageScrims(_activePage);
        if (scrims.Count == 0 && _activePage == "loading") scrims = _cfg.GetPageScrims("login");
        foreach (var s in scrims)
        {
            if (s.opacity <= 0 && s.backdropBlurPx <= 0) continue;
            double scale = cw / Math.Max(1.0, s.refW > 0 ? s.refW : 1280);
            var col = ParseColor(s.colorHex, MediaColor.FromRgb(8, 13, 20));
            byte a = (byte)Math.Clamp(Math.Round(Math.Clamp(s.opacity, 0, 100) * 2.55), 0, 255);
            var fill = new SolidColorBrush(MediaColor.FromArgb(a, col.R, col.G, col.B));
            double x = s.x * cw, y = s.y * ch, w = Math.Max(2, s.w * cw), h = Math.Max(2, s.h * ch);
            FrameworkElement el = string.Equals(s.shape, "ellipse", StringComparison.OrdinalIgnoreCase)
                ? new System.Windows.Shapes.Ellipse { Width = w, Height = h, Fill = fill, IsHitTestVisible = false }
                : new Border { Width = w, Height = h, Background = fill, CornerRadius = new CornerRadius(Math.Max(0, s.cornerRadiusPx * scale)), IsHitTestVisible = false };
            if (s.featherPx > 0)
                el.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = Math.Max(0.5, s.featherPx * 0.55 * scale) };
            Canvas.SetLeft(el, x);
            Canvas.SetTop(el, y);
            PreviewScrimLayer.Children.Add(el);
        }
    }

    private void UpdateMiniLoadingPreview()
    {
        if (MiniLoaderVisual == null || MiniLoaderImage == null) return;
        MiniLoaderVisual.Children.Clear();
        MiniLoaderImage.Source = null;
        MiniLoaderImage.Visibility = Visibility.Collapsed;
        var accent = ParseColor(_cfg.EffectiveLoadingAnimColor(), MediaColor.FromRgb(57, 197, 187));
        var brush = new SolidColorBrush(accent);
        var softBrush = new SolidColorBrush(MediaColor.FromArgb(65, accent.R, accent.G, accent.B));
        string type = (_cfg.loadingAnimType ?? "default").ToLowerInvariant();
        double sz = Math.Clamp(_cfg.loadingAnimSizePx * 0.72, 28, 86);

        if (type == "custom" && !string.IsNullOrWhiteSpace(_cfg.loadingAnimMedia))
        {
            string path = PackExporter.ResolveMedia(_themeRootDir, _activePackDir, _cfg.loadingAnimMedia);
            string ext = string.IsNullOrEmpty(path) ? "" : Path.GetExtension(path).ToLowerInvariant();
            if (!string.IsNullOrEmpty(path) && ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp")
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    MiniLoaderImage.Source = bmp;
                    MiniLoaderImage.Width = sz;
                    MiniLoaderImage.Height = sz;
                    MiniLoaderImage.Visibility = Visibility.Visible;
                    return;
                }
                catch { }
            }
            var tag = new Border
            {
                Width = sz, Height = sz, CornerRadius = new CornerRadius(6),
                Background = softBrush, BorderBrush = brush, BorderThickness = new Thickness(1.5),
                Child = new TextBlock { Text = "自定义\n动画", FontSize = 10, Foreground = brush, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = System.Windows.HorizontalAlignment.Center }
            };
            MiniLoaderVisual.Children.Add(tag);
            return;
        }

        switch (type)
        {
            case "ring":
                MiniLoaderVisual.Children.Add(new System.Windows.Shapes.Ellipse { Width = sz, Height = sz, Stroke = softBrush, StrokeThickness = 4 });
                MiniLoaderVisual.Children.Add(new System.Windows.Shapes.Ellipse { Width = sz * 0.72, Height = sz * 0.72, Stroke = brush, StrokeThickness = 3.5, StrokeDashArray = [8, 5] });
                break;
            case "pulse":
                MiniLoaderVisual.Children.Add(new System.Windows.Shapes.Ellipse { Width = sz, Height = sz, Fill = softBrush });
                MiniLoaderVisual.Children.Add(new System.Windows.Shapes.Ellipse { Width = sz * 0.52, Height = sz * 0.52, Fill = brush });
                break;
            case "dots":
            {
                var sp = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
                for (int i = 0; i < 3; i++)
                    sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = 11, Height = 11, Fill = brush, Opacity = i == 1 ? 1.0 : 0.65, Margin = new Thickness(5, i == 1 ? -6 : 6, 5, 0) });
                MiniLoaderVisual.Children.Add(sp);
                break;
            }
            case "bars":
            {
                var sp = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
                double[] hs = [18, 34, 46, 30, 20];
                foreach (double h in hs)
                    sp.Children.Add(new Border { Width = 6, Height = h, CornerRadius = new CornerRadius(3), Background = brush, Margin = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center });
                MiniLoaderVisual.Children.Add(sp);
                break;
            }
            case "orbit":
                MiniLoaderVisual.Children.Add(new System.Windows.Shapes.Ellipse { Width = sz, Height = sz, Stroke = softBrush, StrokeThickness = 1.5 });
                MiniLoaderVisual.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = brush, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, 0, 0) });
                MiniLoaderVisual.Children.Add(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = brush, Opacity = 0.7, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, -2, 0) });
                break;
            default:
                MiniLoaderVisual.Children.Add(new System.Windows.Shapes.Ellipse { Width = sz * 0.78, Height = sz * 0.78, Stroke = softBrush, StrokeThickness = 3.5 });
                MiniLoaderVisual.Children.Add(new TextBlock { Text = "S", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = brush, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                break;
        }
    }

    private void CmbLoadingAnimType_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        UpdatePreview();
    }

    private async void BtnChooseLoadingAnim_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择自定义加载动画文件",
            Filter = "动画与图片 (*.gif;*.webp;*.png;*.svg;*.mp4;*.webm)|*.gif;*.webp;*.png;*.jpg;*.svg;*.mp4;*.webm|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            string imported = await Task.Run(() => PackWorkspace.ImportMedia(dlg.FileName, Path.Combine(_activePackDir, "backgrounds")));
            _cfg.loadingAnimMedia = imported;
            _cfg.loadingAnimType = "custom";
            TxtLoadingAnimFile.Text = imported;
            UpdatePreview();
            TxtStatus.Text = $"已载入自定义加载动画：{imported}";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"导入加载动画失败：{ex.Message}";
        }
    }

    private void BtnClearLoadingAnim_Click(object sender, RoutedEventArgs e)
    {
        _cfg.loadingAnimMedia = "";
        TxtLoadingAnimFile.Text = "支持 GIF / WebP / PNG / SVG / MP4 / WebM";
        UpdatePreview();
    }

    private void TxtLoadingAnimColor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInitializing && IsLoaded && (TxtLoadingAnimColor.Text.Trim().Length == 0 || (TxtLoadingAnimColor.Text.Trim().Length == 7 && TxtLoadingAnimColor.Text.StartsWith('#'))))
            UpdatePreview();
    }

    private void BtnPickLoadingAnimColor_Click(object sender, RoutedEventArgs e)
    {
        var cur = ParseColor(_cfg.EffectiveLoadingAnimColor(), MediaColor.FromRgb(57, 197, 187));
        using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B) };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            TxtLoadingAnimColor.Text = $"#{dlg.Color.R:x2}{dlg.Color.G:x2}{dlg.Color.B:x2}";
            UpdatePreview();
        }
    }

    private void BtnResetLoadingAnimColor_Click(object sender, RoutedEventArgs e)
    {
        TxtLoadingAnimColor.Text = "";
        UpdatePreview();
    }

    private async void BtnChooseBg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择静态壁纸或动态视频",
            Filter = "图片与动态视频 (*.mp4;*.webm;*.mov;*.gif;*.webp;*.png;*.jpg;*.jpeg;*.svg)|*.mp4;*.webm;*.mov;*.m4v;*.gif;*.webp;*.png;*.jpg;*.jpeg;*.bmp;*.svg|动态视频 (*.mp4;*.webm;*.mov;*.m4v)|*.mp4;*.webm;*.mov;*.m4v|动态/静态图片 (*.gif;*.webp;*.png;*.jpg;*.jpeg;*.bmp;*.svg)|*.gif;*.webp;*.png;*.jpg;*.jpeg;*.bmp;*.svg|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            await ImportWallpaperFileAsync(dlg.FileName);
        }
    }

    private void BtnClearBg_Click(object sender, RoutedEventArgs e)
    {
        switch (_activePage)
        {
            case "store":    _cfg.storeBackground = ""; break;
            case "friends":  _cfg.friendsBackground = ""; break;
            case "chat":     _cfg.chatBackground = ""; break;
            case "login":    _cfg.loginBackground = ""; break;
            case "loading":  _cfg.loadingBackground = ""; break;
            case "settings": _cfg.settingsBackground = ""; break;
            case "overlay":  _cfg.overlayBackground = ""; break;
            default:         _cfg.mainBackground = "default_backdrop.svg"; break;
        }
        UpdatePreview();
    }

    private void BtnOpenBgDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = Path.Combine(_activePackDir, "backgrounds");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("UI", "BtnOpenBgDir_Click failed", ex);
            TxtStatus.Text = $"打开壁纸目录失败：{ex.Message}";
        }
    }

    private void CmbPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbPreset.SelectedItem is not ComboBoxItem item || item.Tag is not string id) return;
        _cfg.preset = id;
        (string accent, int gDark, int glBlur, int sbAlpha, int mcBlur, int mcDark) = id switch
        {
            "cyber-blue"      => ("#00b4d8", 16, 4, 34, 10, 40),
            "sakura-pink"     => ("#ff75a0", 12, 3, 30, 12, 34),
            "midnight-violet" => ("#a855f7", 18, 5, 36, 12, 42),
            "amber-gold"      => ("#f59e0b", 16, 4, 34, 10, 40),
            _                 => ("#39c5bb", 14, 4, 34, 10, 38)
        };
        _isInitializing = true;
        TxtAccentHex.Text = accent;
        SldGlobalDark.Value = gDark;
        SldGameListBlur.Value = glBlur;
        SldSidebarAlpha.Value = sbAlpha;
        SldMainBlur.Value = mcBlur;
        SldMainDark.Value = mcDark;
        _isInitializing = false;
        UpdatePreview();
    }

    private void BtnPickColor_Click(object sender, RoutedEventArgs e)
    {
        var current = ParseColor(TxtAccentHex.Text, MediaColor.FromRgb(57, 197, 187));
        using var dlg = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B)
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            TxtAccentHex.Text = $"#{dlg.Color.R:x2}{dlg.Color.G:x2}{dlg.Color.B:x2}";
            UpdatePreview();
        }
    }

    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        if (_publishing) return;
        if (System.Windows.MessageBox.Show(this,
            $"确定将「{_activePackName}」的外观参数、壁纸与选项恢复为默认值吗？",
            "恢复默认", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        _cfg = new ThemeConfigData();
        _failedVideoPath = "";
        SyncUiFromConfig();
        UpdatePreview();
        TxtStatus.Text = $"已恢复「{_activePackName}」默认参数。";
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_publishing) return;
        if (TrySaveAll()) TxtStatus.Text = $"已在本机保存草稿「{_activePackName}」。";
    }

    private async void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (_publishing) return;
        if (!TrySaveAll()) return;

        var dialog = new ExportWindow(CmbPack.Items.Cast<string>(), _activePackName) { Owner = this };
        if (dialog.ShowDialog() != true || _publishing) return;
        bool includeEntry = dialog.IncludeEntry;
        bool includeInstaller = dialog.IncludeInstaller;
        if (includeEntry && (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))))
            BtnChooseSteam_Click(sender, e);
        if (includeEntry && (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html")))) return;
        var picker = new OpenFolderDialog { Title = "选择导出位置，制作器将在此新建一个文件夹" };
        if (picker.ShowDialog(this) != true || _publishing) return;

        string folder;
        IsEnabled = false;
        TxtStatus.Text = "正在打包样式与媒体…";
        try
        {
            var names = dialog.SelectedPacks;
            string destination = picker.FolderName;
            folder = await Task.Run(() => PackExporter.Export(_steamDir, _themeRootDir, names, _activePackName, destination, includeEntry, includeInstaller, includeGuide: true));
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"导出失败：{ex.Message}";
            System.Windows.MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally { IsEnabled = true; }

        TxtStatus.Text = includeEntry
            ? $"已导出含入口的美化包，仅适用于同版本 Steam。位置：{folder}"
            : $"已导出独立样式包，适用于已有美化入口的 Steam。位置：{folder}";
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch { /* The full path remains available in the status tooltip. */ }
    }

    private static bool IsEffectSource(string path) => Path.GetExtension(path).ToLowerInvariant() is ".css" or ".js";

    private void Window_DragOver(object sender, WpfDragEventArgs e)
    {
        // Text dragging and selection inside the code editor stay with WPF.
        if (e.Data.GetData(WpfDataFormats.FileDrop) is not string[] files) return;
        bool acceptPackage = !_publishing && _sync == null && files.Length > 0 && DraftImporter.CanAcceptDropPath(files[0]);
        bool accept = acceptPackage || files.Any(IsEffectSource) || (!_cfg.overridesOnly && files.Any(PackExporter.IsMedia));
        e.Effects = accept ? WpfDragDropEffects.Copy : WpfDragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, WpfDragEventArgs e)
    {
        if (e.Data.GetData(WpfDataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        e.Handled = true;
        if (!_publishing && _sync == null && DraftImporter.CanAcceptDropPath(files[0]))
        {
            await RunImportDraftAsync(files[0]);
            return;
        }
        if (files.Any(IsEffectSource))
        {
            SwitchEditor(true);
            _effects?.AddFiles(files);
        }
        else if (!_cfg.overridesOnly && files.FirstOrDefault(PackExporter.IsMedia) is string mediaFile)
            await ImportWallpaperFileAsync(mediaFile);
    }
    private static MediaColor ParseColor(string hex, MediaColor fallback)
    {
        try
        {
            if (MediaColorConverter.ConvertFromString(hex) is MediaColor c) return c;
        }
        catch { }
        return fallback;
    }

    private static string LightenHex(string hex)
    {
        var c = ParseColor(hex, MediaColor.FromRgb(57, 197, 187));
        byte r = (byte)Math.Min(255, c.R + 30);
        byte g = (byte)Math.Min(255, c.G + 30);
        byte b = (byte)Math.Min(255, c.B + 30);
        return $"#{r:x2}{g:x2}{b:x2}";
    }
}
