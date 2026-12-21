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
    public string settingsBackground { get; set; } = "";
    public string overlayBackground { get; set; } = "";
    public string bgPosition { get; set; } = "center center";
    public string accentColor { get; set; } = "#39c5bb";
    public string accentHover { get; set; } = "#5de2d8";
    public int globalDarkness { get; set; } = 14;
    public int gameListBlurPx { get; set; } = 4;
    public int sidebarOpacity { get; set; } = 34;
    public int mainContentBlurPx { get; set; } = 10;
    public int mainContentDarkness { get; set; } = 38;
    public int storeOpacity { get; set; } = 72;
    public string fontFamily { get; set; } = "Microsoft YaHei UI, Segoe UI, sans-serif";
    public int fontSize { get; set; } = 14;
    public bool themeFriends { get; set; } = true;
    public bool themeStore { get; set; } = false;
    public bool hideWhatsNew { get; set; } = false;
    public bool transparentSidebar { get; set; } = true;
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
    private bool _isPullingLive = false;
    private string _playingVideoPath = "";
    private string _cachedBgPath = "";
    private long _cachedBgWriteTicks;
    private BitmapImage? _cachedBgBitmap;
    private string _cachedBgMeta = "";
    private DateTime _lastEditUtc;
    private bool _importingMedia;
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
        _editTimer.Tick += EditTimer_Tick;
        Loaded += async (_, _) => await RestoreSessionAsync();
        Loaded += async (_, _) => await CheckForUpdatesAsync(silent: true);
        bool closingAfterSync = false;
        Closing += async (_, e) =>
        {
            if (!IsEnabled || _publishing) { e.Cancel = true; return; }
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
        Closed += (_, _) => { _editTimer.Stop(); ReleaseEditor(); StopPreviewVideo(); };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
                StopPreviewVideo();
            else if (AppearancePanel.Visibility == Visibility.Visible && !_cfg.overridesOnly)
                UpdatePreview();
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
        if (!string.Equals(_steamDir, picker.FolderName, StringComparison.OrdinalIgnoreCase)) _restartForClient = null;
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
        SyncUiFromConfig();
        UpdatePreview();
        _savedState = JsonSerializer.Serialize(_cfg);
        TxtStatus.Text = $"正在编辑「{name}」。导出多个草稿后，可在 Steam 主窗口切换。";
        if (IsEditing) SwitchEditor(true);
    }

    private void SyncUiFromConfig()
    {
        _isInitializing = true;
        TxtAccentHex.Text = _cfg.accentColor;
        SldGlobalDark.Value = Math.Clamp(_cfg.globalDarkness, 0, 85);
        SldGameListBlur.Value = Math.Clamp(_cfg.gameListBlurPx, 0, 30);
        SldSidebarAlpha.Value = Math.Clamp(_cfg.sidebarOpacity, 0, 90);
        SldMainBlur.Value = Math.Clamp(_cfg.mainContentBlurPx, 0, 30);
        SldMainDark.Value = Math.Clamp(_cfg.mainContentDarkness, 0, 90);
        SldStoreAlpha.Value = Math.Clamp(_cfg.storeOpacity, 0, 95);
        TxtFontFamily.Text = _cfg.fontFamily;
        ChkThemeFriends.IsChecked = _cfg.themeFriends;
        ChkThemeStore.IsChecked = _cfg.themeStore;
        ChkTransparentSidebar.IsChecked = _cfg.transparentSidebar;
        ChkHideWhatsNew.IsChecked = _cfg.hideWhatsNew;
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
        _isInitializing = false;
    }

    private void ReadUiIntoConfig()
    {
        _cfg.enabled = true;
        string hex = (TxtAccentHex.Text ?? "#39c5bb").Trim();
        if (!hex.StartsWith('#') || hex.Length != 7 || !hex.Skip(1).All(Uri.IsHexDigit)) hex = "#39c5bb";
        if (_cfg.accentColor != hex) _cfg.accentHover = LightenHex(hex);
        _cfg.accentColor = hex;
        _cfg.globalDarkness = (int)Math.Round(SldGlobalDark.Value);
        _cfg.gameListBlurPx = (int)Math.Round(SldGameListBlur.Value);
        _cfg.sidebarOpacity = (int)Math.Round(SldSidebarAlpha.Value);
        _cfg.mainContentBlurPx = (int)Math.Round(SldMainBlur.Value);
        _cfg.mainContentDarkness = (int)Math.Round(SldMainDark.Value);
        _cfg.storeOpacity = (int)Math.Round(SldStoreAlpha.Value);
        _cfg.fontFamily = string.IsNullOrWhiteSpace(TxtFontFamily.Text)
            ? "Microsoft YaHei UI, Segoe UI, sans-serif"
            : TxtFontFamily.Text.Trim();
        _cfg.themeFriends = ChkThemeFriends.IsChecked == true;
        _cfg.themeStore = ChkThemeStore.IsChecked == true;
        _cfg.transparentSidebar = ChkTransparentSidebar.IsChecked == true;
        _cfg.hideWhatsNew = ChkHideWhatsNew.IsChecked == true;
        _cfg.overridesOnly = ChkOriginal.IsChecked == true;
        if (CmbBgPosition.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _cfg.bgPosition = tag;
        }
    }

    private static void ApplyBlurLayer(UIElement blurBg, System.Windows.Media.Effects.BlurEffect effect, double radius, bool allowBlur)
    {
        bool enable = allowBlur && radius > 0.1;
        blurBg.Visibility = enable ? Visibility.Visible : Visibility.Collapsed;
        effect.Radius = enable ? radius : 0;
    }

    private void UpdatePreview()
    {
        if (_isInitializing) return;
        _lastEditUtc = DateTime.UtcNow;
        ReadUiIntoConfig();
        _effects?.SetOriginalMode(_cfg.overridesOnly);
        _effects?.SetFriendsMode(_cfg.themeFriends);
        foreach (var section in new UIElement[] { ColorPresets, BlurPresets, WallpaperControls,
                     TxtFontFamily, ChkTransparentSidebar, ChkHideWhatsNew, ChkThemeStore })
        {
            section.IsEnabled = !_cfg.overridesOnly;
            section.Opacity = _cfg.overridesOnly ? 0.5 : 1;
        }
        StoreAlphaPanel.IsEnabled = !_cfg.overridesOnly && _cfg.themeStore;
        StoreAlphaPanel.Opacity = StoreAlphaPanel.IsEnabled ? 1 : 0.45;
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

        LblGlobalDark.Text = $"{_cfg.globalDarkness}%";
        LblGameListBlur.Text = $"{_cfg.gameListBlurPx} px";
        LblSidebarAlpha.Text = $"{_cfg.sidebarOpacity}%";
        LblMainBlur.Text = $"{_cfg.mainContentBlurPx} px";
        LblMainDark.Text = $"{_cfg.mainContentDarkness}%";
        LblStoreAlpha.Text = $"{_cfg.storeOpacity}%";

        MediaColor accent = _cfg.overridesOnly ? MediaColor.FromRgb(26, 159, 255)
            : ParseColor(_cfg.accentColor, MediaColor.FromRgb(57, 197, 187));
        var accentBrush = new SolidColorBrush(accent);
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
        MiniTopBar.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(90, accent.R, accent.G, accent.B));
        MiniSidebarTint.BorderBrush = new SolidColorBrush(MediaColor.FromArgb(95, accent.R, accent.G, accent.B));

        bool original = _cfg.overridesOnly;
        PreviewGlobalScrim.Opacity = original ? 0 : _cfg.globalDarkness / 100.0;

        byte sbA = (byte)Math.Round((_cfg.transparentSidebar ? _cfg.sidebarOpacity : 88) * 2.55);
        MiniSidebarTint.Background = new SolidColorBrush(original ? MediaColor.FromRgb(34, 43, 53) : MediaColor.FromArgb(sbA, 8, 13, 20));

        double blur = original ? 0 : _cfg.mainContentBlurPx * 1.15;
        byte mcA = (byte)Math.Round((_activePage == "store" ? (_cfg.themeStore ? _cfg.storeOpacity : 92) : _cfg.mainContentDarkness) * 2.55);
        var mcBrush = new SolidColorBrush(original ? MediaColor.FromRgb(27, 40, 56) : MediaColor.FromArgb(mcA, 8, 13, 20));
        MiniMainTint.Background = mcBrush;
        MiniFriendsTint.Background = mcBrush;
        MiniChatTint.Background = mcBrush;
        MiniLoginTint.Background = mcBrush;
        MiniSettingsTint.Background = mcBrush;
        MiniOverlayTint.Background = original ? mcBrush : new SolidColorBrush(MediaColor.FromArgb((byte)Math.Min(210, mcA + 20), 8, 13, 20));

        // Live transparent Steam UI overlay (if captured and enabled)
        bool showRealPixelOverlay = (ChkUseLiveCapture.IsChecked == true) && (_capturedRealUi != null);
        LiveRealUiLayer.Visibility = showRealPixelOverlay ? Visibility.Visible : Visibility.Collapsed;
        if (showRealPixelOverlay)
        {
            LiveRealUiImage.Source = _capturedRealUi;
            LiveRealTint.Opacity = original
                ? 0
                : _activePage == "store"
                    ? (_cfg.themeStore ? Math.Clamp(_cfg.storeOpacity / 220.0, 0.0, 0.45) : 0)
                    : Math.Clamp(_cfg.mainContentDarkness / 220.0, 0.0, 0.45);
        }

        bool showMainUi = !showRealPixelOverlay && (_activePage == "main" || _activePage == "store");
        bool showFriendsUi = !showRealPixelOverlay && _activePage == "friends";
        bool showChatUi = !showRealPixelOverlay && _activePage == "chat";
        bool showLoginUi = !showRealPixelOverlay && _activePage == "login";
        bool showSettingsUi = !showRealPixelOverlay && _activePage == "settings";
        bool showOverlayUi = !showRealPixelOverlay && _activePage == "overlay";

        // Disable VisualBrush + BlurEffect when playing a live video (prevents WPF render-thread stalls)
        // and on hidden preview panels. Translucent tint layers still overlay video smoothly.
        bool allowBlur = !original && !isVideo && !IsEditing;
        ApplyBlurLayer(MiniSidebarBlurBg, MiniSidebarBlurEffect, _cfg.transparentSidebar ? _cfg.gameListBlurPx * 1.15 : 0, allowBlur && showMainUi);
        ApplyBlurLayer(MiniMainBlurBg, MiniMainBlurEffect, blur, allowBlur && showMainUi);
        ApplyBlurLayer(MiniFriendsBlurBg, MiniFriendsBlurEffect, blur, allowBlur && showFriendsUi);
        ApplyBlurLayer(MiniChatBlurBg, MiniChatBlurEffect, blur, allowBlur && showChatUi);
        ApplyBlurLayer(MiniLoginBlurBg, MiniLoginBlurEffect, blur, allowBlur && showLoginUi);
        ApplyBlurLayer(MiniSettingsBlurBg, MiniSettingsBlurEffect, blur, allowBlur && showSettingsUi);
        double liveRadius = (_activePage == "store" && !_cfg.themeStore)
            ? 0
            : ((_cfg.gameListBlurPx + _cfg.mainContentBlurPx) * 0.5) * 0.85;
        ApplyBlurLayer(LiveRealBlurBg, LiveRealBlurEffect, liveRadius, allowBlur && showRealPixelOverlay);

        byte hdA = (byte)Math.Round(Math.Min(88, _cfg.sidebarOpacity + 16) * 2.55);
        MiniTopBar.Background = MiniBottomBar.Background = new SolidColorBrush(
            original ? MediaColor.FromRgb(23, 29, 37) : MediaColor.FromArgb(hdA, 8, 13, 20));

        MiniWhatsNewShelf.Visibility = !original && _cfg.hideWhatsNew ? Visibility.Collapsed : Visibility.Visible;

        MiniMainUi.Visibility     = showMainUi     ? Visibility.Visible : Visibility.Collapsed;
        MiniFriendsUi.Visibility  = showFriendsUi  ? Visibility.Visible : Visibility.Collapsed;
        MiniChatUi.Visibility     = showChatUi     ? Visibility.Visible : Visibility.Collapsed;
        MiniLoginUi.Visibility    = showLoginUi    ? Visibility.Visible : Visibility.Collapsed;
        MiniSettingsUi.Visibility = showSettingsUi ? Visibility.Visible : Visibility.Collapsed;
        MiniOverlayUi.Visibility  = showOverlayUi  ? Visibility.Visible : Visibility.Collapsed;

        if (_cfg.overridesOnly || IsEditing) return;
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
                    DefaultVectorBg.Visibility = Visibility.Visible;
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

    private async Task RefreshLiveSteamPreviewAsync(bool allowAutoOpen)
    {
        if (_isPullingLive) return;
        _isPullingLive = true;
        BtnPullLive.IsEnabled = false;
        TxtLiveHint.Text = allowAutoOpen ? "正在唤起并拉取 Steam 实机界面..." : "正在拉取 Steam 实机界面...";

        try
        {
            string installedRoot = Path.Combine(_steamDir, "steam_mh");
            var snap = await SteamLivePreviewClient.CaptureAsync(installedRoot, _activePage,
                !File.Exists(Path.Combine(_steamDir, "version.dll")), ChkUseLiveCapture.IsChecked == true, allowAutoOpen);

            _capturedRealUi = snap.TransparentUiImage;

            if (!string.IsNullOrWhiteSpace(snap.UserName))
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
                    }
                }
            }

            TxtLiveHint.Text = snap.StatusNote;
            UpdatePreview();

            // Bring ConfigTool back to foreground if we auto-opened a Steam window
            if (snap.AutoOpenedWindow)
            {
                Activate();
            }
        }
        catch
        {
            TxtLiveHint.Text = "拉取实机界面失败，使用模拟预览";
        }
        finally
        {
            BtnPullLive.IsEnabled = true;
            _isPullingLive = false;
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
        WallpaperControls.IsEnabled = false;
        TxtStatus.Text = "正在导入壁纸/视频…";
        string fileName;
        string targetDir = Path.Combine(_activePackDir, "backgrounds");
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
        }

        _cachedBgPath = "";
        _cachedBgWriteTicks = 0;
        _cachedBgBitmap = null;
        _cachedBgMeta = "";

        switch (_activePage)
        {
            case "store":    _cfg.storeBackground = fileName; break;
            case "friends":  _cfg.friendsBackground = fileName; break;
            case "chat":     _cfg.chatBackground = fileName; break;
            case "login":    _cfg.loginBackground = fileName; break;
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
        _cloneDraft = clone;
        DraftNameBar.Visibility = Visibility.Visible;
        DraftAction.Text = clone ? "复制当前草稿" : "新建草稿";
        DraftName.Text = clone ? _activePackName + "-副本" : "My-Theme";
        NewDraftOriginal.Visibility = clone ? Visibility.Collapsed : Visibility.Visible;
        NewDraftOriginal.IsChecked = IsEditing || _cfg.overridesOnly;
        DraftName.SelectAll();
        DraftName.Focus();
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
        BtnSave_Click(sender, e);
    }
    // ==================== EVENT HANDLERS ====================

    private void OnSettingChanged(object sender, RoutedEventArgs e) => UpdatePreview();
    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdatePreview();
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
        DraftMenuPopup.IsOpen = !DraftMenuPopup.IsOpen;
    }

    private void BtnMore_Click(object sender, RoutedEventArgs e)
        => MoreMenuPopup.IsOpen = !MoreMenuPopup.IsOpen;

    // Close a popup menu after any of its items has been clicked.
    private void Menu_ItemClick(object sender, RoutedEventArgs e) => CloseMenus();

    private void CloseMenus()
    {
        DraftMenuPopup.IsOpen = false;
        MoreMenuPopup.IsOpen = false;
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
        if (string.IsNullOrEmpty(_steamDir)) BtnChooseSteam_Click(sender, e);
        if (string.IsNullOrEmpty(_steamDir)) return;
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

    private void BtnDeletePack_Click(object sender, RoutedEventArgs e)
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
        try
        {
            ReleaseEditor();
            if (Directory.Exists(toDelete)) Directory.Delete(toDelete, true);
            string next = drafts.First(n => !string.Equals(n, deletedName, StringComparison.OrdinalIgnoreCase))!;
            RefreshPackComboBox(next);
            OpenDraft(_activePackName);
            File.WriteAllText(Path.Combine(_themeRootDir, "last-pack.txt"), _activePackName);
            TxtStatus.Text = $"已删除草稿「{deletedName}」，当前编辑「{_activePackName}」。";
        }
        catch (Exception ex) { TxtStatus.Text = $"删除草稿失败：{ex.Message}"; }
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
        catch (Exception ex) { TxtStatus.Text = $"创建失败：{ex.Message}"; }
        finally
        {
            IsEnabled = true;
            UpdateEditingControls();
        }
    }

    private void BtnOpenPacksDir_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_packsRootDir);
        Process.Start(new ProcessStartInfo { FileName = _packsRootDir, UseShellExecute = true });
    }

    private async void CmbTargetPage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbTargetPage.SelectedItem is ComboBoxItem item && item.Tag is string page)
        {
            _activePage = page;
            _capturedRealUi = null;
            BtnClearBg.Content = _activePage == "main" ? "恢复默认图" : "跟随主背景";
            UpdatePreview();
            if (ChkUseLiveCapture.IsChecked == true) await RefreshLiveSteamPreviewAsync(allowAutoOpen: true);
        }
    }

    private async void BtnPullLive_Click(object sender, RoutedEventArgs e)
    {
        if (ChkUseLiveCapture.IsChecked != true) ChkUseLiveCapture.IsChecked = true;
        else await RefreshLiveSteamPreviewAsync(allowAutoOpen: true);
    }

    private async void ChkUseLiveCapture_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (_prefsReady)
        {
            _prefs.useLiveCapture = ChkUseLiveCapture.IsChecked == true;
            SavePrefs();
        }
        if (ChkUseLiveCapture.IsChecked == true && _capturedRealUi == null)
        {
            await RefreshLiveSteamPreviewAsync(allowAutoOpen: true);
        }
        else
        {
            UpdatePreview();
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
        // while Steam's Chromium 126 decodes MP4/WebM/VP9/AV1 natively!
        PreviewBgVideo.Visibility = Visibility.Collapsed;
        DefaultVectorBg.Visibility = Visibility.Visible;
        TxtLiveHint.Text = "该视频格式（如 WebM/VP9）将由 Steam 内核原生硬解循环播放";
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
            case "settings": _cfg.settingsBackground = ""; break;
            case "overlay":  _cfg.overlayBackground = ""; break;
            default:         _cfg.mainBackground = "default_backdrop.svg"; break;
        }
        UpdatePreview();
    }

    private void BtnOpenBgDir_Click(object sender, RoutedEventArgs e)
    {
        string dir = Path.Combine(_activePackDir, "backgrounds");
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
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
        _cfg = new ThemeConfigData();
        SyncUiFromConfig();
        UpdatePreview();
        TxtStatus.Text = $"已恢复「{_activePackName}」默认参数。";
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (TrySaveAll()) TxtStatus.Text = $"已在本机保存草稿「{_activePackName}」。";
    }

    private async void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (!TrySaveAll()) return;

        var dialog = new ExportWindow(CmbPack.Items.Cast<string>(), _activePackName) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        bool includeEntry = dialog.IncludeEntry;
        bool includeInstaller = dialog.IncludeInstaller;
        if (includeEntry && string.IsNullOrEmpty(_steamDir)) BtnChooseSteam_Click(sender, e);
        if (includeEntry && string.IsNullOrEmpty(_steamDir)) return;
        var picker = new OpenFolderDialog { Title = "选择导出位置，制作器将在此新建一个文件夹" };
        if (picker.ShowDialog(this) != true) return;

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
        else if (!_cfg.overridesOnly) await ImportWallpaperFileAsync(files[0]);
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
