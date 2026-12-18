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

public sealed class ActivePackData
{
    public string activePack { get; set; } = "Default-Teal";
    public bool enabled { get; set; } = true;
    public string mode { get; set; } = "dll"; // "dll" or "html-patch"
    public string patchedClstamp { get; set; } = "";
}

public sealed class ThemeConfigData
{
    public bool enabled { get; set; } = true;
    public string preset { get; set; } = "cyber-teal";
    public string mainBackground { get; set; } = "default_backdrop.svg";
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
    public string fontFamily { get; set; } = "Microsoft YaHei UI, Segoe UI, sans-serif";
    public int fontSize { get; set; } = 14;
    public bool themeFriends { get; set; } = true;
    public bool themeStore { get; set; } = false;
    public bool hideWhatsNew { get; set; } = false;
    public bool transparentSidebar { get; set; } = true;
}

public partial class MainWindow : Window
{
    private readonly string _exeDir;
    private string _steamDir = "";
    private string _themeRootDir = "";     // <SteamDir>\steam_mh
    private string _packsRootDir = "";     // <SteamDir>\steam_mh\packs
    private string _activePackName = "Default-Teal";
    private string _activePackDir = "";    // <SteamDir>\steam_mh\packs\<PackName>
    private ActivePackData _activeMeta = new();
    private ThemeConfigData _cfg = new();
    private bool _isInitializing = true;
    private string _activePage = "main";
    private BitmapImage? _capturedRealUi;
    private bool _isPullingLive = false;
    private string _playingVideoPath = "";

    private static readonly string[] VideoExts = { ".mp4", ".webm", ".mov", ".m4v", ".ogv" };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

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

    public MainWindow()
    {
        InitializeComponent();
        _exeDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        ResolveSteamDirectories();
        EnsureDefaultPacksAndMigration();
        LoadPackListAndActivePack();
        LoadConfig();
        SyncUiFromConfig();
        RefreshModeStatusBanner();
        _isInitializing = false;
        UpdatePreview();

        Loaded += async (_, _) => await RefreshLiveSteamPreviewAsync(allowAutoOpen: false);
        Closed += (_, _) => StopPreviewVideo();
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

    private void ResolveSteamDirectories()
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
                if (File.Exists(Path.Combine(p, "steam.exe")))
                {
                    _steamDir = p;
                }
            }
        }
        catch { }

        if (!string.IsNullOrEmpty(_steamDir))
        {
            _themeRootDir = Path.Combine(_steamDir, "steam_mh");
            bool dllInstalled = File.Exists(Path.Combine(_steamDir, "version.dll"));
            bool steamRunning = Process.GetProcessesByName("steam").Length > 0;

            if (dllInstalled)
            {
                TxtSteamTarget.Text = $"已绑定 Steam 目录: {_themeRootDir}  |  {(steamRunning ? "Steam 运行中（支持实时热更新）" : "Steam 未运行")}";
                TxtSteamTarget.Foreground = new SolidColorBrush(MediaColor.FromRgb(118, 212, 198));
                BtnDeploySteam.Visibility = Visibility.Collapsed;
            }
            else
            {
                TxtSteamTarget.Text = $"检测到 Steam: {_steamDir}（尚未部署 version.dll，可点击右侧一键安装）";
                TxtSteamTarget.Foreground = new SolidColorBrush(MediaColor.FromRgb(245, 190, 65));
                BtnDeploySteam.Visibility = Visibility.Visible;
            }
        }
        else
        {
            _themeRootDir = _exeDir;
            TxtSteamTarget.Text = $"未检测到 Steam 注册表路径，当前使用本地目录: {_themeRootDir}";
            TxtSteamTarget.Foreground = new SolidColorBrush(MediaColor.FromRgb(245, 190, 65));
        }

        _packsRootDir = Path.Combine(_themeRootDir, "packs");
        Directory.CreateDirectory(_themeRootDir);
        Directory.CreateDirectory(_packsRootDir);
        Directory.CreateDirectory(Path.Combine(_themeRootDir, "backgrounds"));
    }

    private void EnsureDefaultPacksAndMigration()
    {
        // Migrate existing single-pack root config.json & backgrounds into packs\Default-Teal if packs is empty
        if (Directory.GetDirectories(_packsRootDir).Length == 0)
        {
            string defaultDir = Path.Combine(_packsRootDir, "Default-Teal");
            Directory.CreateDirectory(defaultDir);
            Directory.CreateDirectory(Path.Combine(defaultDir, "backgrounds"));

            string legacyCfg = Path.Combine(_themeRootDir, "config.json");
            if (File.Exists(legacyCfg))
            {
                File.Copy(legacyCfg, Path.Combine(defaultDir, "config.json"), true);
            }
            else
            {
                File.WriteAllText(Path.Combine(defaultDir, "config.json"),
                    JsonSerializer.Serialize(new ThemeConfigData(), JsonOpts));
            }

            string legacyBgDir = Path.Combine(_themeRootDir, "backgrounds");
            if (Directory.Exists(legacyBgDir))
            {
                foreach (var f in Directory.GetFiles(legacyBgDir))
                {
                    File.Copy(f, Path.Combine(defaultDir, "backgrounds", Path.GetFileName(f)), true);
                }
            }
            string legacyCustom = Path.Combine(_themeRootDir, "custom.css");
            if (File.Exists(legacyCustom))
            {
                File.Copy(legacyCustom, Path.Combine(defaultDir, "custom.css"), true);
            }
        }

        // Ensure two extra starter packs exist so multi-pack switching works out of the box
        EnsureStarterPack("Cyber-Blue", new ThemeConfigData
        {
            preset = "cyber-blue",
            accentColor = "#00b4d8",
            accentHover = "#48cae4",
            globalDarkness = 16,
            gameListBlurPx = 5,
            sidebarOpacity = 36,
            mainContentBlurPx = 12,
            mainContentDarkness = 40
        });
        EnsureStarterPack("Sakura-Pink", new ThemeConfigData
        {
            preset = "sakura-pink",
            accentColor = "#ff75a0",
            accentHover = "#ff9ebb",
            globalDarkness = 12,
            gameListBlurPx = 3,
            sidebarOpacity = 30,
            mainContentBlurPx = 10,
            mainContentDarkness = 34
        });

        // Copy any bundled packs from exeDir\packs if present
        string bundledPacks = Path.Combine(_exeDir, "packs");
        if (!string.Equals(_exeDir, _themeRootDir, StringComparison.OrdinalIgnoreCase) && Directory.Exists(bundledPacks))
        {
            foreach (var srcPack in Directory.GetDirectories(bundledPacks))
            {
                string name = Path.GetFileName(srcPack);
                string dstPack = Path.Combine(_packsRootDir, name);
                if (!Directory.Exists(dstPack))
                {
                    CopyDirectoryRecursive(srcPack, dstPack);
                }
            }
        }
    }

    private void EnsureStarterPack(string name, ThemeConfigData presetCfg)
    {
        string dir = Path.Combine(_packsRootDir, name);
        if (Directory.Exists(dir)) return;
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "backgrounds"));
        File.WriteAllText(Path.Combine(dir, "config.json"), JsonSerializer.Serialize(presetCfg, JsonOpts));
        File.WriteAllText(Path.Combine(dir, "custom.css"), $"/* {name} 自定义样式 */\n");
    }

    private void LoadPackListAndActivePack()
    {
        string activeJsonPath = Path.Combine(_themeRootDir, "active.json");
        _activeMeta = new ActivePackData();
        if (File.Exists(activeJsonPath))
        {
            try
            {
                var active = JsonSerializer.Deserialize<ActivePackData>(File.ReadAllText(activeJsonPath), JsonOpts);
                if (active != null) _activeMeta = active;
            }
            catch { }
        }
        else if (!string.IsNullOrEmpty(_steamDir))
        {
            // Auto-detect initial mode from Steam folder state
            bool hasDll = File.Exists(Path.Combine(_steamDir, "version.dll"));
            var hc = ModePatchManager.CheckIndexHtmlPatch(_steamDir);
            if (!hasDll && hc.IsPatched) _activeMeta.mode = "html-patch";
        }

        string desiredPack = string.IsNullOrWhiteSpace(_activeMeta.activePack) ? "Default-Teal" : _activeMeta.activePack;
        RefreshPackComboBox(desiredPack);

        bool prevInit = _isInitializing;
        _isInitializing = true;
        CmbRunMode.SelectedIndex = string.Equals(_activeMeta.mode, "html-patch", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _isInitializing = prevInit;
    }

    private void RefreshModeStatusBanner()
    {
        if (string.IsNullOrEmpty(_steamDir))
        {
            TxtSteamTarget.Text = $"未检测到 Steam 注册表路径，当前使用本地目录: {_themeRootDir}";
            TxtSteamTarget.Foreground = new SolidColorBrush(MediaColor.FromRgb(245, 190, 65));
            BtnDeploySteam.Visibility = Visibility.Collapsed;
            BtnRepatchHtml.Visibility = Visibility.Collapsed;
            BtnCreateShortcut.Visibility = Visibility.Collapsed;
            return;
        }

        bool isHtmlMode = string.Equals(_activeMeta.mode, "html-patch", StringComparison.OrdinalIgnoreCase);
        bool steamRunning = Process.GetProcessesByName("steam").Length > 0;
        bool dllInstalled = File.Exists(Path.Combine(_steamDir, "version.dll"));

        if (isHtmlMode)
        {
            BtnDeploySteam.Visibility = Visibility.Collapsed;
            BtnCreateShortcut.Visibility = Visibility.Visible;
            var check = ModePatchManager.CheckIndexHtmlPatch(_steamDir);
            bool clChanged = !string.IsNullOrEmpty(_activeMeta.patchedClstamp) &&
                             !string.IsNullOrEmpty(check.CurrentClstamp) &&
                             _activeMeta.patchedClstamp != check.CurrentClstamp;

            if (!check.IsPatched || clChanged)
            {
                BtnRepatchHtml.Visibility = Visibility.Visible;
                TxtSteamTarget.Text = !check.IsPatched
                    ? $"[index.html 零DLL模式] 检测到 Steam 已更新或重置 index.html，补丁已失效！请点击右侧「重新打补丁」"
                    : $"[index.html 零DLL模式] 检测到 Steam 版本更新 ({_activeMeta.patchedClstamp} → {check.CurrentClstamp})，建议点击「重新打补丁」";
                TxtSteamTarget.Foreground = new SolidColorBrush(MediaColor.FromRgb(245, 190, 65));
            }
            else
            {
                BtnRepatchHtml.Visibility = Visibility.Collapsed;
                string dllWarn = dllInstalled ? "（提示：根目录仍残留 version.dll）" : "";
                TxtSteamTarget.Text = $"[index.html 零DLL模式] 补丁正常 (版本 {check.CurrentClstamp})  |  请通过桌面「Steam (美化版)」启动{dllWarn}";
                TxtSteamTarget.Foreground = new SolidColorBrush(MediaColor.FromRgb(118, 212, 198));
            }
        }
        else
        {
            BtnRepatchHtml.Visibility = Visibility.Collapsed;
            BtnCreateShortcut.Visibility = Visibility.Collapsed;
            if (dllInstalled)
            {
                BtnDeploySteam.Visibility = Visibility.Collapsed;
                TxtSteamTarget.Text = $"[DLL 代理模式] 已绑定: {_themeRootDir}  |  {(steamRunning ? "Steam 运行中（支持实时热更新与实机抓图）" : "Steam 未运行（直接双击原版 Steam 即生效）")}";
                TxtSteamTarget.Foreground = new SolidColorBrush(MediaColor.FromRgb(118, 212, 198));
            }
            else
            {
                BtnDeploySteam.Visibility = Visibility.Visible;
                TxtSteamTarget.Text = $"[DLL 代理模式] 检测到 Steam: {_steamDir}（未安装 version.dll，请点击右侧一键安装）";
                TxtSteamTarget.Foreground = new SolidColorBrush(MediaColor.FromRgb(245, 190, 65));
            }
        }
    }

    private void RefreshPackComboBox(string selectName)
    {
        bool prevInit = _isInitializing;
        _isInitializing = true;

        var dirs = Directory.GetDirectories(_packsRootDir)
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
            _activePackName = "Default-Teal";
            _activePackDir = _themeRootDir;
        }

        _isInitializing = prevInit;
    }

    private string ActivePackConfigPath => Path.Combine(_activePackDir, "config.json");

    private void LoadConfig()
    {
        _cfg = new ThemeConfigData();
        string pathToLoad = File.Exists(ActivePackConfigPath)
            ? ActivePackConfigPath
            : Path.Combine(_themeRootDir, "config.json");

        if (File.Exists(pathToLoad))
        {
            try
            {
                string json = File.ReadAllText(pathToLoad);
                var loaded = JsonSerializer.Deserialize<ThemeConfigData>(json, JsonOpts);
                if (loaded != null) _cfg = loaded;
            }
            catch { }
        }

        // Respect global enabled toggle in active.json if present
        string activePath = Path.Combine(_themeRootDir, "active.json");
        if (File.Exists(activePath))
        {
            try
            {
                var a = JsonSerializer.Deserialize<ActivePackData>(File.ReadAllText(activePath), JsonOpts);
                if (a != null) _cfg.enabled = a.enabled;
            }
            catch { }
        }
    }

    private void SyncUiFromConfig()
    {
        _isInitializing = true;
        ChkEnabled.IsChecked = _cfg.enabled;
        TxtAccentHex.Text = _cfg.accentColor;
        SldGlobalDark.Value = Math.Clamp(_cfg.globalDarkness, 0, 85);
        SldGameListBlur.Value = Math.Clamp(_cfg.gameListBlurPx, 0, 30);
        SldSidebarAlpha.Value = Math.Clamp(_cfg.sidebarOpacity, 0, 90);
        SldMainBlur.Value = Math.Clamp(_cfg.mainContentBlurPx, 0, 30);
        SldMainDark.Value = Math.Clamp(_cfg.mainContentDarkness, 0, 90);
        TxtFontFamily.Text = _cfg.fontFamily;
        ChkThemeFriends.IsChecked = _cfg.themeFriends;
        ChkTransparentSidebar.IsChecked = _cfg.transparentSidebar;
        ChkHideWhatsNew.IsChecked = _cfg.hideWhatsNew;
        ChkThemeStore.IsChecked = _cfg.themeStore;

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
        _cfg.enabled = ChkEnabled.IsChecked == true;
        string hex = (TxtAccentHex.Text ?? "#39c5bb").Trim();
        if (!hex.StartsWith('#') || hex.Length != 7) hex = "#39c5bb";
        _cfg.accentColor = hex;
        _cfg.accentHover = LightenHex(hex);
        _cfg.globalDarkness = (int)Math.Round(SldGlobalDark.Value);
        _cfg.gameListBlurPx = (int)Math.Round(SldGameListBlur.Value);
        _cfg.sidebarOpacity = (int)Math.Round(SldSidebarAlpha.Value);
        _cfg.mainContentBlurPx = (int)Math.Round(SldMainBlur.Value);
        _cfg.mainContentDarkness = (int)Math.Round(SldMainDark.Value);
        _cfg.fontFamily = string.IsNullOrWhiteSpace(TxtFontFamily.Text)
            ? "Microsoft YaHei UI, Segoe UI, sans-serif"
            : TxtFontFamily.Text.Trim();
        _cfg.themeFriends = ChkThemeFriends.IsChecked == true;
        _cfg.transparentSidebar = ChkTransparentSidebar.IsChecked == true;
        _cfg.hideWhatsNew = ChkHideWhatsNew.IsChecked == true;
        _cfg.themeStore = ChkThemeStore.IsChecked == true;
        if (CmbBgPosition.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _cfg.bgPosition = tag;
        }
    }

    private string ResolveImageFullPath(string setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return "";
        if (Path.IsPathRooted(setting) && File.Exists(setting)) return setting;

        string[] candidates =
        {
            Path.Combine(_activePackDir, "backgrounds", setting),
            Path.Combine(_activePackDir, setting),
            Path.Combine(_themeRootDir, "backgrounds", setting),
            Path.Combine(_themeRootDir, setting),
            Path.Combine(_exeDir, "backgrounds", setting)
        };
        foreach (var c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return "";
    }

    private void UpdatePreview()
    {
        if (_isInitializing) return;
        ReadUiIntoConfig();

        LblGlobalDark.Text = $"{_cfg.globalDarkness}%";
        LblGameListBlur.Text = $"{_cfg.gameListBlurPx} px";
        LblSidebarAlpha.Text = $"{_cfg.sidebarOpacity}%";
        LblMainBlur.Text = $"{_cfg.mainContentBlurPx} px";
        LblMainDark.Text = $"{_cfg.mainContentDarkness}%";

        MediaColor accent = ParseColor(_cfg.accentColor, MediaColor.FromRgb(57, 197, 187));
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

        PreviewGlobalScrim.Opacity = _cfg.globalDarkness / 100.0;

        MiniSidebarBlurEffect.Radius = _cfg.transparentSidebar ? _cfg.gameListBlurPx * 1.15 : 0;
        byte sbA = (byte)Math.Round((_cfg.transparentSidebar ? _cfg.sidebarOpacity : 88) * 2.55);
        MiniSidebarTint.Background = new SolidColorBrush(MediaColor.FromArgb(sbA, 8, 13, 20));

        MiniMainBlurEffect.Radius = _cfg.mainContentBlurPx * 1.15;
        byte mcA = (byte)Math.Round(_cfg.mainContentDarkness * 2.55);
        var mcBrush = new SolidColorBrush(MediaColor.FromArgb(mcA, 8, 13, 20));
        MiniMainTint.Background = mcBrush;

        MiniFriendsBlurEffect.Radius = _cfg.mainContentBlurPx * 1.15;
        MiniFriendsTint.Background = mcBrush;
        MiniChatBlurEffect.Radius = _cfg.mainContentBlurPx * 1.15;
        MiniChatTint.Background = mcBrush;
        MiniLoginBlurEffect.Radius = _cfg.mainContentBlurPx * 1.15;
        MiniLoginTint.Background = mcBrush;
        MiniSettingsBlurEffect.Radius = _cfg.mainContentBlurPx * 1.15;
        MiniSettingsTint.Background = mcBrush;
        MiniOverlayTint.Background = new SolidColorBrush(MediaColor.FromArgb((byte)Math.Min(210, mcA + 20), 8, 13, 20));

        // Live transparent Steam UI overlay (if captured and enabled)
        bool showRealPixelOverlay = (ChkUseLiveCapture.IsChecked == true) && (_capturedRealUi != null);
        LiveRealUiLayer.Visibility = showRealPixelOverlay ? Visibility.Visible : Visibility.Collapsed;
        if (showRealPixelOverlay)
        {
            LiveRealUiImage.Source = _capturedRealUi;
            LiveRealBlurEffect.Radius = ((_cfg.gameListBlurPx + _cfg.mainContentBlurPx) * 0.5) * 0.85;
            LiveRealTint.Opacity = Math.Clamp(_cfg.mainContentDarkness / 220.0, 0.0, 0.45);
        }

        byte hdA = (byte)Math.Round(Math.Min(88, _cfg.sidebarOpacity + 16) * 2.55);
        MiniTopBar.Background = new SolidColorBrush(MediaColor.FromArgb(hdA, 8, 13, 20));
        MiniBottomBar.Background = new SolidColorBrush(MediaColor.FromArgb(hdA, 8, 13, 20));

        MiniWhatsNewShelf.Visibility = _cfg.hideWhatsNew ? Visibility.Collapsed : Visibility.Visible;
        DisabledOverlay.Visibility = _cfg.enabled ? Visibility.Collapsed : Visibility.Visible;

        MiniMainUi.Visibility     = (!showRealPixelOverlay && _activePage == "main")     ? Visibility.Visible : Visibility.Collapsed;
        MiniFriendsUi.Visibility  = (!showRealPixelOverlay && _activePage == "friends")  ? Visibility.Visible : Visibility.Collapsed;
        MiniChatUi.Visibility     = (!showRealPixelOverlay && _activePage == "chat")     ? Visibility.Visible : Visibility.Collapsed;
        MiniLoginUi.Visibility    = (!showRealPixelOverlay && _activePage == "login")    ? Visibility.Visible : Visibility.Collapsed;
        MiniSettingsUi.Visibility = (!showRealPixelOverlay && _activePage == "settings") ? Visibility.Visible : Visibility.Collapsed;
        MiniOverlayUi.Visibility  = (!showRealPixelOverlay && _activePage == "overlay")  ? Visibility.Visible : Visibility.Collapsed;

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

        (string slotVal, string modeLabel) = _activePage switch
        {
            "friends"  => (_cfg.friendsBackground, "好友列表背景"),
            "chat"     => (!string.IsNullOrWhiteSpace(_cfg.chatBackground) ? _cfg.chatBackground : _cfg.friendsBackground, "聊天窗口背景"),
            "login"    => (_cfg.loginBackground, "登录界面背景"),
            "settings" => (_cfg.settingsBackground, "设置弹窗背景"),
            "overlay"  => (_cfg.overlayBackground, "覆盖层背景"),
            _          => (_cfg.mainBackground, "主界面背景")
        };
        bool inherited = _activePage != "main" && string.IsNullOrWhiteSpace(slotVal);
        string bgSetting = inherited ? _cfg.mainBackground : slotVal;

        string fullPath = ResolveImageFullPath(bgSetting);
        string inheritNote = inherited ? "（跟随主背景）" : "";
        string ext = string.IsNullOrEmpty(fullPath) ? "" : Path.GetExtension(fullPath).ToLowerInvariant();
        bool isVideo = VideoExts.Contains(ext);

        if (isVideo && !string.IsNullOrEmpty(fullPath))
        {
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
            var fi = new FileInfo(fullPath);
            double mb = fi.Length / (1024.0 * 1024.0);
            TxtBgInfo.Text = $"{modeLabel}：[动态视频] {bgSetting} ({mb:F1} MB){inheritNote}";
        }
        else if (string.IsNullOrWhiteSpace(bgSetting) || fullPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            StopPreviewVideo();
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
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                PreviewBgImage.Source = bmp;
                PreviewBgImage.Visibility = Visibility.Visible;
                DefaultVectorBg.Visibility = Visibility.Collapsed;
                string animTag = (ext == ".gif" || ext == ".webp") ? "[动态图] " : "";
                TxtBgInfo.Text = $"{modeLabel}：{animTag}{bgSetting} ({bmp.PixelWidth}×{bmp.PixelHeight}){inheritNote}";
            }
            catch
            {
                PreviewBgImage.Source = null;
                PreviewBgImage.Visibility = Visibility.Collapsed;
                DefaultVectorBg.Visibility = Visibility.Visible;
                TxtBgInfo.Text = $"{modeLabel}：{bgSetting}（由 Steam 渲染）{inheritNote}";
            }
        }
        else
        {
            StopPreviewVideo();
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
            bool isHtmlMode = string.Equals(_activeMeta.mode, "html-patch", StringComparison.OrdinalIgnoreCase);
            if (isHtmlMode && !string.IsNullOrEmpty(_steamDir))
            {
                ModePatchManager.EnableCefDebugFile(_steamDir);
            }

            bool wantPixel = ChkUseLiveCapture.IsChecked == true;
            var snap = await SteamLivePreviewClient.CaptureAsync(_themeRootDir, _activePage, isHtmlMode, wantPixel, allowAutoOpen);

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

    private void ImportWallpaperFile(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return;

        string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        string[] allowed = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".svg", ".mp4", ".webm", ".mov", ".m4v", ".ogv" };
        if (!allowed.Contains(ext))
        {
            TxtStatus.Text = "不支持的格式，请选择 MP4 / WebM / GIF / WebP / PNG / JPG。";
            return;
        }

        string fileName = Path.GetFileName(sourcePath);
        string packBgDir = Path.Combine(_activePackDir, "backgrounds");
        Directory.CreateDirectory(packBgDir);
        string dstPath = Path.Combine(packBgDir, fileName);

        if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(dstPath), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(sourcePath, dstPath, true);
        }

        switch (_activePage)
        {
            case "friends":  _cfg.friendsBackground = fileName; break;
            case "chat":     _cfg.chatBackground = fileName; break;
            case "login":    _cfg.loginBackground = fileName; break;
            case "settings": _cfg.settingsBackground = fileName; break;
            case "overlay":  _cfg.overlayBackground = fileName; break;
            default:         _cfg.mainBackground = fileName; break;
        }

        UpdatePreview();
        TxtStatus.Text = $"已载入到美化包 [{_activePackName}]：{fileName}（点击右下角「应用到 Steam」生效）";
    }

    private void SaveAndApply()
    {
        ReadUiIntoConfig();

        EnsureBgInPack(_cfg.mainBackground);
        EnsureBgInPack(_cfg.friendsBackground);
        EnsureBgInPack(_cfg.chatBackground);
        EnsureBgInPack(_cfg.loginBackground);
        EnsureBgInPack(_cfg.settingsBackground);
        EnsureBgInPack(_cfg.overlayBackground);

        Directory.CreateDirectory(_activePackDir);
        string cfgJson = JsonSerializer.Serialize(_cfg, JsonOpts);
        File.WriteAllText(ActivePackConfigPath, cfgJson);

        _activeMeta.activePack = _activePackName;
        _activeMeta.enabled = _cfg.enabled;

        bool isHtmlMode = string.Equals(_activeMeta.mode, "html-patch", StringComparison.OrdinalIgnoreCase);
        if (isHtmlMode && !string.IsNullOrEmpty(_steamDir))
        {
            ModePatchManager.WriteStaticBundle(_steamDir, _themeRootDir, _activePackDir, _exeDir, _cfg);
            var (ok, cl, _) = ModePatchManager.PatchIndexHtml(_steamDir);
            if (ok && !string.IsNullOrEmpty(cl)) _activeMeta.patchedClstamp = cl;
        }

        File.WriteAllText(Path.Combine(_themeRootDir, "active.json"), JsonSerializer.Serialize(_activeMeta, JsonOpts));
        RefreshModeStatusBanner();

        bool steamRunning = Process.GetProcessesByName("steam").Length > 0;
        TxtStatus.Text = steamRunning
            ? $"已应用美化包 [{_activePackName}]！Steam 将在约 1 秒内热刷新生效。"
            : $"已保存美化包 [{_activePackName}]！下次启动 Steam 自动生效。";
    }

    private void EnsureBgInPack(string bgName)
    {
        if (string.IsNullOrWhiteSpace(bgName)) return;
        string dst = Path.Combine(_activePackDir, "backgrounds", Path.GetFileName(bgName));
        if (File.Exists(dst)) return;
        string src = ResolveImageFullPath(bgName);
        if (!string.IsNullOrEmpty(src) && File.Exists(src))
        {
            Directory.CreateDirectory(Path.Combine(_activePackDir, "backgrounds"));
            File.Copy(src, dst, true);
        }
    }

    private string? PromptPackName(string title, string defaultName)
    {
        var win = new Window
        {
            Title = title,
            Width = 360,
            Height = 148,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(MediaColor.FromRgb(24, 26, 31)),
            Foreground = new SolidColorBrush(MediaColor.FromRgb(230, 233, 239)),
            FontFamily = FontFamily
        };
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = "请输入美化包名称（将作为 packs 下的目录名）：", Margin = new Thickness(0, 0, 0, 8), FontSize = 12 });
        var tb = new System.Windows.Controls.TextBox { Text = defaultName, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(tb);

        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var btnCancel = new System.Windows.Controls.Button { Content = "取消", Style = (Style)FindResource("FlatBtn"), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var btnOk = new System.Windows.Controls.Button { Content = "确定", Style = (Style)FindResource("PrimaryBtn"), IsDefault = true };
        btnOk.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        btns.Children.Add(btnCancel);
        btns.Children.Add(btnOk);
        panel.Children.Add(btns);
        win.Content = panel;

        tb.SelectAll();
        tb.Focus();
        if (win.ShowDialog() == true)
        {
            string raw = tb.Text.Trim();
            foreach (char bad in Path.GetInvalidFileNameChars()) raw = raw.Replace(bad.ToString(), "");
            return string.IsNullOrWhiteSpace(raw) ? null : raw;
        }
        return null;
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
        _activePackName = name;
        _activePackDir = Path.Combine(_packsRootDir, name);
        LoadConfig();
        SyncUiFromConfig();
        UpdatePreview();
        TxtStatus.Text = $"已切换到美化包 [{_activePackName}]（点击右下角「应用到 Steam」即可热切换）";
    }

    private void BtnNewPack_Click(object sender, RoutedEventArgs e)
    {
        string? name = PromptPackName("新建美化包", "My-Theme");
        if (string.IsNullOrEmpty(name)) return;
        string dir = Path.Combine(_packsRootDir, name);
        if (Directory.Exists(dir))
        {
            TxtStatus.Text = $"美化包 [{name}] 已存在。";
            return;
        }
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "backgrounds"));
        File.WriteAllText(Path.Combine(dir, "config.json"), JsonSerializer.Serialize(new ThemeConfigData(), JsonOpts));
        File.WriteAllText(Path.Combine(dir, "custom.css"), $"/* {name} 自定义样式 */\n");
        RefreshPackComboBox(name);
        LoadConfig();
        SyncUiFromConfig();
        UpdatePreview();
        TxtStatus.Text = $"已创建新美化包 [{name}]。";
    }

    private void BtnClonePack_Click(object sender, RoutedEventArgs e)
    {
        string? name = PromptPackName("复制当前美化包", _activePackName + "-副本");
        if (string.IsNullOrEmpty(name)) return;
        string dst = Path.Combine(_packsRootDir, name);
        if (Directory.Exists(dst))
        {
            TxtStatus.Text = $"美化包 [{name}] 已存在。";
            return;
        }
        CopyDirectoryRecursive(_activePackDir, dst);
        RefreshPackComboBox(name);
        LoadConfig();
        SyncUiFromConfig();
        UpdatePreview();
        TxtStatus.Text = $"已复制生成美化包 [{name}]。";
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
            await RefreshLiveSteamPreviewAsync(allowAutoOpen: ChkUseLiveCapture.IsChecked == true);
        }
    }

    private async void BtnPullLive_Click(object sender, RoutedEventArgs e)
    {
        await RefreshLiveSteamPreviewAsync(allowAutoOpen: true);
    }

    private async void ChkUseLiveCapture_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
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

    private void BtnChooseBg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择静态壁纸或动态视频",
            Filter = "图片与动态视频 (*.mp4;*.webm;*.mov;*.gif;*.webp;*.png;*.jpg;*.jpeg;*.svg)|*.mp4;*.webm;*.mov;*.m4v;*.gif;*.webp;*.png;*.jpg;*.jpeg;*.bmp;*.svg|动态视频 (*.mp4;*.webm;*.mov;*.m4v)|*.mp4;*.webm;*.mov;*.m4v|动态/静态图片 (*.gif;*.webp;*.png;*.jpg;*.jpeg;*.bmp;*.svg)|*.gif;*.webp;*.png;*.jpg;*.jpeg;*.bmp;*.svg|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            ImportWallpaperFile(dlg.FileName);
        }
    }

    private void BtnClearBg_Click(object sender, RoutedEventArgs e)
    {
        switch (_activePage)
        {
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
        SaveAndApply();
        TxtStatus.Text = $"已恢复美化包 [{_activePackName}] 默认参数并热生效。";
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveAndApply();
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"保存失败：{ex.Message}";
        }
    }

    private void CmbRunMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbRunMode.SelectedItem is not ComboBoxItem item || item.Tag is not string targetMode) return;
        if (string.Equals(_activeMeta.mode, targetMode, StringComparison.OrdinalIgnoreCase)) return;

        if (string.IsNullOrEmpty(_steamDir))
        {
            TxtStatus.Text = "未检测到 Steam 安装目录，无法切换模式。";
            return;
        }

        if (targetMode == "html-patch")
        {
            SwitchToHtmlPatchMode();
        }
        else
        {
            SwitchToDllMode();
        }
    }

    private void SwitchToHtmlPatchMode()
    {
        string dllPath = Path.Combine(_steamDir, "version.dll");
        bool restartNeeded = false;

        if (File.Exists(dllPath))
        {
            try
            {
                File.Delete(dllPath);
            }
            catch
            {
                var ans = System.Windows.MessageBox.Show(
                    "切换到「index.html 零DLL补丁模式」需要关闭当前 Steam 以彻底移除 version.dll，随后自动打补丁、生成桌面快捷方式并重启 Steam。\n\n是否立即执行？",
                    "切换到 index.html 零DLL模式",
                    System.Windows.MessageBoxButton.YesNo,
                    System.Windows.MessageBoxImage.Question);
                if (ans != System.Windows.MessageBoxResult.Yes)
                {
                    _isInitializing = true;
                    CmbRunMode.SelectedIndex = 0;
                    _isInitializing = false;
                    return;
                }
                ModePatchManager.StopAllSteamProcesses(_steamDir);
                try { File.Delete(dllPath); } catch { }
                restartNeeded = true;
            }
        }

        _activeMeta.mode = "html-patch";
        ReadUiIntoConfig();
        ModePatchManager.WriteStaticBundle(_steamDir, _themeRootDir, _activePackDir, _exeDir, _cfg);
        var (ok, cl, err) = ModePatchManager.PatchIndexHtml(_steamDir);
        if (!ok)
        {
            TxtStatus.Text = $"写入 index.html 补丁失败：{err}";
            return;
        }
        _activeMeta.patchedClstamp = cl;
        File.WriteAllText(Path.Combine(_themeRootDir, "active.json"), JsonSerializer.Serialize(_activeMeta, JsonOpts));

        string toolExe = Path.Combine(_themeRootDir, "ConfigTool.exe");
        if (!File.Exists(toolExe)) toolExe = Environment.ProcessPath ?? toolExe;
        var (scOk, scPath, scErr) = ModePatchManager.CreateDesktopShortcut(_steamDir, toolExe);

        RefreshModeStatusBanner();
        if (restartNeeded)
        {
            ModePatchManager.LaunchSteam(_steamDir, true);
        }

        TxtStatus.Text = scOk
            ? $"已切换为 index.html 零DLL模式！已移除 version.dll 并在桌面生成「Steam (美化版)」快捷方式。"
            : $"已切换为 index.html 零DLL模式（快捷方式创建失败：{scErr}）。";
    }

    private void SwitchToDllMode()
    {
        string[] dllSources =
        {
            Path.Combine(_themeRootDir, "loader", "version.dll"),
            Path.Combine(Directory.GetParent(_exeDir)?.FullName ?? "", "version.dll"),
            Path.Combine(_exeDir, "loader", "version.dll")
        };
        string srcDll = dllSources.FirstOrDefault(File.Exists) ?? "";
        if (string.IsNullOrEmpty(srcDll))
        {
            TxtStatus.Text = "未找到 version.dll 备份（steam_mh\\loader\\version.dll），请先运行 build.ps1 / install.ps1。";
            _isInitializing = true;
            CmbRunMode.SelectedIndex = 1;
            _isInitializing = false;
            return;
        }

        bool steamRunning = Process.GetProcessesByName("steam").Length > 0;
        bool restartSteam = false;
        if (steamRunning)
        {
            var ans = System.Windows.MessageBox.Show(
                "切回「DLL 代理模式」需要重启一次 Steam 以加载 version.dll 并还原 index.html。\n\n是否立即自动切换并重启 Steam？",
                "切换到 DLL 代理模式",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            if (ans != System.Windows.MessageBoxResult.Yes)
            {
                _isInitializing = true;
                CmbRunMode.SelectedIndex = 1;
                _isInitializing = false;
                return;
            }
            ModePatchManager.StopAllSteamProcesses(_steamDir);
            restartSteam = true;
        }

        ModePatchManager.UnpatchIndexHtml(_steamDir);
        ModePatchManager.DisableCefDebugFile(_steamDir);
        File.Copy(srcDll, Path.Combine(_steamDir, "version.dll"), true);
        _activeMeta.mode = "dll";
        File.WriteAllText(Path.Combine(_themeRootDir, "active.json"), JsonSerializer.Serialize(_activeMeta, JsonOpts));
        RefreshModeStatusBanner();

        if (restartSteam)
        {
            ModePatchManager.LaunchSteam(_steamDir, false);
        }
        TxtStatus.Text = "已切回 DLL 代理模式，index.html 已还原为原版！";
    }

    private void BtnRepatchHtml_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_steamDir)) return;
        ReadUiIntoConfig();
        ModePatchManager.WriteStaticBundle(_steamDir, _themeRootDir, _activePackDir, _exeDir, _cfg);
        var (ok, cl, err) = ModePatchManager.PatchIndexHtml(_steamDir);
        if (ok)
        {
            _activeMeta.patchedClstamp = cl;
            File.WriteAllText(Path.Combine(_themeRootDir, "active.json"), JsonSerializer.Serialize(_activeMeta, JsonOpts));
            RefreshModeStatusBanner();
            TxtStatus.Text = $"已重新应用 index.html 补丁（版本 {cl}）！若 Steam 正在运行，请通过桌面「Steam (美化版)」重启生效。";
        }
        else
        {
            TxtStatus.Text = $"重新打补丁失败：{err}";
        }
    }

    private void BtnCreateShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_steamDir)) return;
        string toolExe = Path.Combine(_themeRootDir, "ConfigTool.exe");
        if (!File.Exists(toolExe)) toolExe = Environment.ProcessPath ?? toolExe;
        var (ok, path, err) = ModePatchManager.CreateDesktopShortcut(_steamDir, toolExe);
        TxtStatus.Text = ok
            ? $"已在桌面生成快捷方式：{path}（带 Steam 更新自动检测提醒）"
            : $"创建桌面快捷方式失败：{err}";
    }

    private void BtnDeploySteam_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_steamDir)) return;
        string? parentDist = Directory.GetParent(_exeDir)?.FullName;
        string srcDll = parentDist != null ? Path.Combine(parentDist, "version.dll") : "";
        if (!File.Exists(srcDll))
        {
            TxtStatus.Text = "未在上级目录找到 version.dll，请先运行 build.ps1 或 install.ps1。";
            return;
        }
        try
        {
            File.Copy(srcDll, Path.Combine(_steamDir, "version.dll"), true);
            foreach (var f in new[] { "theme.css", "theme_runtime.js", "custom.css" })
            {
                string srcF = Path.Combine(_exeDir, f);
                if (File.Exists(srcF)) File.Copy(srcF, Path.Combine(_themeRootDir, f), true);
            }
            SaveAndApply();
            ResolveSteamDirectories();
            TxtStatus.Text = "已部署到 Steam 目录！若 Steam 正在运行请重启一次生效。";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"部署失败（若 Steam 正在运行请先关闭）：{ex.Message}";
        }
    }

    private void Window_DragOver(object sender, WpfDragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(WpfDataFormats.FileDrop)
            ? WpfDragDropEffects.Copy
            : WpfDragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, WpfDragEventArgs e)
    {
        if (e.Data.GetData(WpfDataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            ImportWallpaperFile(files[0]);
        }
    }

    private static void CopyDirectoryRecursive(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (var f in Directory.GetFiles(srcDir))
        {
            File.Copy(f, Path.Combine(dstDir, Path.GetFileName(f)), true);
        }
        foreach (var d in Directory.GetDirectories(srcDir))
        {
            CopyDirectoryRecursive(d, Path.Combine(dstDir, Path.GetFileName(d)));
        }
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
