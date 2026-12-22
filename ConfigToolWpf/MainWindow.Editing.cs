using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace SteamMhConfigTool;

public partial class MainWindow
{
    private readonly DispatcherTimer _editTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };
    private EffectsEditor? _effects;
    private SteamImport? _sync;
    private bool _publishing;
    private bool _updating;
    private ReleaseInfo? _availableUpdate;
    private string _syncedState = "";
    private string _previewState = "";
    private DateTime? _restartForClient;
    private DateTime _nextClientCheck;

    private void UpdateEditingControls()
    {
        bool editable = !_publishing && _sync == null;
        DraftCommands.IsEnabled = DraftNameBar.IsEnabled = CmbPack.IsEnabled = editable;
        if (_sync != null) DraftNameBar.Visibility = Visibility.Collapsed;
        BtnSteamFolder.IsEnabled = editable;
        BtnUninstall.IsEnabled = BtnImport.IsEnabled = editable;
        BtnDeletePack.IsEnabled = editable;
        BtnSave.IsEnabled = BtnReset.IsEnabled = !_publishing;
        CmbRunMode.IsEnabled = BtnApplyMode.IsEnabled = BtnCreateShortcut.IsEnabled = !_publishing;
        InstallSyncBanner.Visibility = _sync != null ? Visibility.Visible : Visibility.Collapsed;
        BtnStopSyncBanner.IsEnabled = !_publishing;
        BtnAbout.IsEnabled = !_publishing;
        ChkSync.IsEnabled = BtnExport.IsEnabled = !_publishing;
        ChkSync.IsChecked = _sync != null;

        string? syncTip = _sync != null ? "请先关闭右上角「实时同步」后再操作" : null;
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(CmbPack, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(BtnDraftMenu, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(BtnImport, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(BtnSteamFolder, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(BtnUninstall, true);
        CmbPack.ToolTip = syncTip ?? "切换当前编辑的本地草稿";
        BtnDraftMenu.ToolTip = syncTip ?? "新建、复制、导入或删除草稿";
        BtnImport.ToolTip = syncTip ?? "将当前草稿加入 Steam，保留其他已安装主题";
        BtnSteamFolder.ToolTip = syncTip ?? "选择导出模板和快速导入目标";
        BtnUninstall.ToolTip = syncTip ?? "移除 Steam 中的单个或全部美化包";

        _effects?.SetSyncStatus(_sync != null, _restartForClient != null, _publishing);
        _editTimer.IsEnabled = IsEditing || _sync != null;
        RefreshTemplateStatus();
    }

    private string EffectTemplate() => EffectFiles.PreviewTemplate(_activePackDir, _cfg,
        PackExporter.ResolveMedia(_themeRootDir, _activePackDir, _cfg.mainBackground));

    private bool IsEditing => EditorHost.Visibility == Visibility.Visible;

    private void BtnEffects_Click(object sender, RoutedEventArgs e) => SwitchEditor(true);
    private void BtnAppearance_Click(object sender, RoutedEventArgs e) => SwitchEditor(false);

    private void BtnNavInstall_Click(object sender, RoutedEventArgs e)
    {
        EditorHost.Visibility = Visibility.Collapsed;
        AppearancePanel.Visibility = BtnReset.Visibility = Visibility.Collapsed;
        InstallPanel.Visibility = Visibility.Visible;
        StopPreviewVideo();
        SetActiveNav(BtnNavInstall);
        BtnSave.Content = "保存草稿   Ctrl+S";
        UpdateLiveFollowTimer();
        UpdateEditingControls();
        RefreshTemplateStatus();
        RefreshModeStatus();
        RememberPage("install");
    }

    // ==================== Remembered UI preferences ====================

    private void SavePrefs() => _prefs.Save(_themeRootDir);

    private void RememberPage(string page)
    {
        if (!_prefsReady || _prefs.lastPage == page) return;
        _prefs.lastPage = page;
        SavePrefs();
    }

    private void RememberSync()
    {
        if (!_prefsReady) return;
        bool on = _sync != null;
        if (_prefs.autoSync == on) return;
        _prefs.autoSync = on;
        SavePrefs();
    }

    private void ApplyStoredPreferences()
    {
        ColorPresets.IsExpanded = _prefs.colorExpanded;
        BlurPresets.IsExpanded = _prefs.blurExpanded;
        OptionsSection.IsExpanded = _prefs.optionsExpanded;
        bool prevInit = _isInitializing;
        _isInitializing = true;
        ChkUseLiveCapture.IsChecked = _prefs.useLiveCapture;
        ChkFollowWindowSwitch.IsChecked = _prefs.followWindowSwitch;
        _isInitializing = prevInit;
        _prefsReady = true;
    }

    private void Section_ExpandedChanged(object sender, RoutedEventArgs e)
    {
        if (!_prefsReady || !ReferenceEquals(e.OriginalSource, sender)) return;
        _prefs.colorExpanded = ColorPresets.IsExpanded;
        _prefs.blurExpanded = BlurPresets.IsExpanded;
        _prefs.optionsExpanded = OptionsSection.IsExpanded;
        SavePrefs();
    }

    // Runs once the window is shown: reopen the last page, live preview and real-time sync.
    private async Task RestoreSessionAsync()
    {
        try
        {
            if (_prefs.lastPage == "effects") SwitchEditor(true);
            else if (_prefs.lastPage == "install") BtnNavInstall_Click(this, new RoutedEventArgs());
            // Finish resuming live sync first so Steam isn't mid-reload while capturing live preview.
            if (_prefs.autoSync && _sync == null && !_publishing) await StartImport(true, resume: true);
            UpdateLiveFollowTimer();
            if (_prefs.lastPage == "appearance" && ChkUseLiveCapture.IsChecked == true)
                await RefreshLiveSteamPreviewAsync(allowAutoOpen: false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Prefs", "Failed to restore previous session", ex);
        }
    }

    private void SetActiveNav(System.Windows.Controls.Button active)
    {
        foreach (var nav in new[] { BtnAppearance, BtnEffects, BtnNavInstall })
            nav.Style = (Style)FindResource(nav == active ? "NavBtnActive" : "NavBtn");
    }

    private void SetUpdateBadge(Version? version)
    {
        bool has = version != null && version > AppUpdater.CurrentVersion();
        BtnAbout.Content = has ? $"关于 · 新版 v{version!.ToString(3)}" : "关于";
        BtnMore.Content = has ? "有新版本  ⋯" : "⋯";
        BtnMore.Style = (Style)FindResource(has ? "PrimaryBtn" : "FlatBtn");
    }

    private void ReleaseEditor()
    {
        _effects?.Dispose();
        _effects = null;
        EditorHost.Content = null;
    }

    // Keep the same controls and undo history when moving between the two pages.
    private void SwitchEditor(bool editing)
    {
        if (editing)
        {
            try
            {
                string state = JsonSerializer.Serialize(_cfg);
                if (_effects == null)
                {
                    _effects = new EffectsEditor(_activePackDir, EffectTemplate(), _steamDir);
                    _effects.SetOriginalMode(_cfg.overridesOnly);
                    _effects.SetFriendsMode(_cfg.themeFriends);
                    _effects.OriginalModeChanged += enabled => ChkOriginal.IsChecked = enabled;
                    _effects.FriendsModeChanged += enabled => ChkThemeFriends.IsChecked = enabled;
                    _effects.SyncRequested += async () =>
                    {
                        if (!_publishing && _sync == null) await StartImport(true);
                        RememberSync();
                    };
                    _effects.SetAutoSave(_prefs.effectsAutoSave);
                    _effects.AutoSaveToggled += enabled =>
                    {
                        _prefs.effectsAutoSave = enabled;
                        SavePrefs();
                    };
                    EditorHost.Content = _effects;
                    if (_cfg.overridesOnly) _effects.ShowOriginalStyles();
                }
                else if (state != _previewState) _effects.SetPreviewHtml(EffectTemplate());
                _previewState = state;
                StopPreviewVideo();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Editor", "Failed to load EffectsEditor", ex);
                TxtStatus.Text = $"无法载入效果编辑器：{ex.Message}";
                editing = false;
            }
        }
        EditorHost.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        AppearancePanel.Visibility = BtnReset.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        InstallPanel.Visibility = Visibility.Collapsed;
        SetActiveNav(editing ? BtnEffects : BtnAppearance);
        BtnSave.Content = editing ? "全部保存   Ctrl+S" : "保存草稿   Ctrl+S";
        if (!editing)
        {
            UpdatePreview(markEdited: false);
            if (ChkUseLiveCapture.IsChecked == true && _capturedRealUi == null && !_liveAttempted)
                _ = RefreshLiveSteamPreviewAsync(allowAutoOpen: false);
        }
        UpdateLiveFollowTimer();
        UpdateEditingControls();
        RememberPage(editing ? "effects" : "appearance");
    }

    private bool TrySaveAll()
    {
        if (_effects?.SaveAll() == false)
        {
            TxtStatus.Text = "效果文件没有全部保存，请检查编辑器中的提示。";
            SwitchEditor(true);
            return false;
        }
        return TrySaveDraft();
    }

    private string SyncState(string config)
    {
        // Include file names so adding a file, even with an old timestamp, is noticed.
        var paths = new List<string> { Path.Combine(_activePackDir, "theme.css"), Path.Combine(_activePackDir, "custom.css") };
        string dir = Path.Combine(_activePackDir, "effects");
        if (Directory.Exists(dir)) paths.AddRange(Directory.EnumerateFiles(dir)
            .Where(file => Path.GetExtension(file).ToLowerInvariant() is ".css" or ".js").Order());
        foreach (string setting in new[] { _cfg.mainBackground, _cfg.storeBackground, _cfg.friendsBackground, _cfg.chatBackground,
                     _cfg.loginBackground, _cfg.loadingBackground, _cfg.loadingAnimMedia, _cfg.settingsBackground, _cfg.overlayBackground })
        {
            string path = PackExporter.ResolveMedia(_themeRootDir, _activePackDir, setting);
            if (path.Length > 0) paths.Add(path);
        }
        return config + string.Join("|", paths.Select(path => path + ":" + File.GetLastWriteTimeUtc(path).Ticks));
    }

    private async void EditTimer_Tick(object? sender, EventArgs e)
    {
        if (_publishing || !IsEnabled) return;
        try
        {
            if (_restartForClient != null && DateTime.UtcNow >= _nextClientCheck)
            {
                _nextClientCheck = DateTime.UtcNow.AddSeconds(2);
                if (SteamWindowMirror.ClientStartTime(_steamDir) != _restartForClient)
                {
                    _restartForClient = null;
                    _effects?.SetSyncStatus(_sync != null, false);
                    if (TxtStatus.Text.StartsWith("已更新加载文件")) TxtStatus.Text = "上次导入的效果将在 Steam 启动时加载。";
                }
            }
            string state = JsonSerializer.Serialize(_cfg);
            if (IsEditing && _effects != null && state != _previewState)
            {
                _previewState = state;
                _effects.SetPreviewHtml(EffectTemplate());
            }
            if (_sync != null && (DateTime.UtcNow - _lastEditUtc).TotalMilliseconds >= 650 && SyncState(state) != _syncedState)
                await PublishDraft(_sync);
        }
        catch (Exception ex) { StopWithError(ex); }
    }

    private void BtnUninstall_Click(object sender, RoutedEventArgs e)
    {
        if (_sync != null || _publishing) return;
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html")))
            BtnChooseSteam_Click(sender, e);
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))) return;
        if (new UninstallWindow(_steamDir, _themeRootDir) { Owner = this }.ShowDialog() == true)
            TxtStatus.Text = "已更新 Steam 中的美化包，本地草稿保留。";
    }

    private string SelectedRunModeTag()
        => (CmbRunMode.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "static";

    private string ModeDescription(string tag, bool dllInstalled)
    {
        string state = string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))
            ? "未定位 Steam 目录"
            : (dllInstalled ? "当前 Steam：已启用方案 A（version.dll）" : "当前 Steam：方案 B（零 DLL）");
        string desc = tag == "dll"
            ? "随 Steam 启动与退出、零多余后台软件；无需专用快捷方式，不改 Steam 原版 index.html，官方启动与更新校验均不失效，同时支持社区与商店。"
            : "零 DLL 文件，仅美化 Steam 客户端本地界面与全部下拉菜单，社区/商店保持原版深色网页。";
        string activeTag = dllInstalled ? "dll" : "static";
        string pending = (!string.IsNullOrEmpty(_steamDir) && tag != activeTag) ? "  [待点击应用模式]" : "";
        return $"{state}{pending}  ·  {desc}";
    }

    private void RefreshModeStatus()
    {
        bool dllInstalled = !string.IsNullOrEmpty(_steamDir) && File.Exists(Path.Combine(_steamDir, "version.dll"));
        bool prevInit = _isInitializing;
        _isInitializing = true;
        CmbRunMode.SelectedIndex = dllInstalled ? 0 : 1;
        _isInitializing = prevInit;
        TxtModeDesc.Text = ModeDescription(dllInstalled ? "dll" : "static", dllInstalled);
    }

    private void CmbRunMode_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        bool dllInstalled = !string.IsNullOrEmpty(_steamDir) && File.Exists(Path.Combine(_steamDir, "version.dll"));
        TxtModeDesc.Text = ModeDescription(SelectedRunModeTag(), dllInstalled);
    }

    private async void BtnStopSyncBanner_Click(object sender, RoutedEventArgs e)
    {
        await StopSync();
        RememberSync();
    }

    private async void BtnApplyMode_Click(object sender, RoutedEventArgs e)
    {
        if (_publishing) return;
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html")))
        {
            BtnChooseSteam_Click(sender, e);
            if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))) return;
        }

        string tag = SelectedRunModeTag();
        bool enableDll = tag == "dll";
        bool wasSyncing = _sync != null;
        string targetDll = Path.Combine(_steamDir, "version.dll");
        if (enableDll && !ModePatchManager.HasAvailableVersionDll())
        {
            TxtStatus.Text = "未找到自带的 version.dll，请先运行 build.ps1 编译或将其放到程序同目录。";
            System.Windows.MessageBox.Show(this, TxtStatus.Text, "缺少 version.dll",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool steamRunning = await Task.Run(() => ModePatchManager.IsSteamRunning(_steamDir));
        bool needsDllUpdate = await Task.Run(() => ModePatchManager.NeedsDllUpdate(_steamDir, enableDll));
        bool needsLoaderUpdate = await Task.Run(() => ModePatchManager.NeedsLoaderAssetsUpdate(_steamDir));
        bool needsUpdate = needsDllUpdate || needsLoaderUpdate;
        if (!needsUpdate)
        {
            if (steamRunning && _restartForClient != null)
            {
                var restartAnswer = System.Windows.MessageBox.Show(this,
                    "当前 version.dll 与加载脚本已为最新版本，但检测到 Steam 尚未重启加载新文件。\n\n是否现在自动关闭并重启 Steam？",
                    "重启 Steam 生效",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (restartAnswer == MessageBoxResult.Yes)
                {
                    _publishing = true;
                    UpdateEditingControls();
                    try
                    {
                        TxtStatus.Text = "正在关闭 Steam…";
                        bool closed = await ModePatchManager.ShutdownSteamAsync(_steamDir);
                        if (!closed)
                        {
                            TxtStatus.Text = "未能自动关闭 Steam，请手动右键托盘完全退出后再启动。";
                            return;
                        }
                        TxtStatus.Text = "正在重新启动 Steam…";
                        ModePatchManager.LaunchSteam(_steamDir, noVerifyFiles: !enableDll);
                        _restartForClient = null;
                        TxtStatus.Text = "已重启 Steam，最新美化脚本已生效。";
                    }
                    finally
                    {
                        _publishing = false;
                        UpdateEditingControls();
                    }
                    RefreshModeStatus();
                    return;
                }
            }
            TxtStatus.Text = enableDll
                ? "当前 Steam 已是方案 A（version.dll 与加载脚本均为最新版本），无需重复应用。如刚更新软件，请完整退出并重启一次 Steam。"
                : "当前 Steam 已是方案 B（零 DLL，加载脚本为最新版本），无需重复应用。";
            RefreshModeStatus();
            return;
        }
        string restartNote = steamRunning
            ? "检测到 Steam 正在运行，确认后将自动关闭 Steam、应用模式并重新启动 Steam（若正在游戏中请先保存进度或点「否」）。"
            : "切换完成后直接启动 Steam 即可生效。";
        if (wasSyncing) restartNote += "\n（当前已开启实时同步，切换期间将自动暂停并在完成后恢复）";
        string title = enableDll ? "切换到方案 A（version.dll 模式）" : "切换到方案 B（零 DLL 补丁模式）";
        string body = enableDll
            ? $"将在 Steam 目录写入/更新 version.dll：\n{targetDll}\n\n" +
              "说明：version.dll 随 Steam 启动与退出，不额外常驻后台软件；无需专用快捷方式，不改 Steam 原版 index.html，官方启动与更新校验均不失效，同时支持社区与商店。\n\n" +
              restartNote + "\n\n继续吗？"
            : $"将备份并移除 Steam 目录中的 version.dll：\n{targetDll}\n\n" +
              "说明：方案 B（零 DLL 补丁模式）仅美化 Steam 客户端本地界面与全部下拉菜单，社区与商店保持 Steam 原版深色网页。\n\n" +
              restartNote + "\n\n继续吗？";
        bool timerWasOn = _editTimer.IsEnabled;
        _editTimer.IsEnabled = false;
        MessageBoxResult confirm;
        try { confirm = System.Windows.MessageBox.Show(this, body, title, MessageBoxButton.YesNo, MessageBoxImage.Question); }
        finally { _editTimer.IsEnabled = timerWasOn && (IsEditing || _sync != null); }
        if (confirm != MessageBoxResult.Yes || _publishing) return;

        if (wasSyncing && !await StopSync()) return;

        bool appliedOk = false;
        string appliedStatus = "";
        _publishing = true;
        UpdateEditingControls();
        try
        {
            if (steamRunning)
            {
                TxtStatus.Text = "正在关闭 Steam…";
                bool stopped = await ModePatchManager.ShutdownSteamAsync(_steamDir);
                if (!stopped)
                {
                    TxtStatus.Text = "未能完全关闭 Steam，已取消切换以避免文件冲突。若 Steam 以管理员权限运行，请手动退出后再试。";
                    System.Windows.MessageBox.Show(this, TxtStatus.Text, "请先退出 Steam",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            var applied = await Task.Run(() =>
                ModePatchManager.ApplyRunMode(_steamDir, _themeRootDir, enableDll: enableDll, throwOnOverwriteLock: true));

            if (steamRunning)
            {
                TxtStatus.Text = "正在重新启动 Steam…";
                ModePatchManager.LaunchSteam(_steamDir, noVerifyFiles: !enableDll);
                _restartForClient = null;
                TxtStatus.Text = $"{applied.Note}，已自动重启 Steam。";
            }
            else
            {
                TxtStatus.Text = enableDll
                    ? $"{applied.Note}。无需专用快捷方式，直接从官方 Steam 启动即可生效（含商店与社区）。"
                    : $"{applied.Note}。";
            }
            appliedStatus = TxtStatus.Text;
            appliedOk = true;
            RefreshModeStatus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Mode", "ApplyRunMode blocked by locked Steam files", ex);
            TxtStatus.Text = enableDll
                ? @"无法写入 Steam\version.dll：Steam 正在运行占用该文件。请先右键托盘完全退出 Steam，再点击一次「应用模式」。"
                : @"无法移除 Steam\version.dll：Steam 正在运行占用该文件。请先右键托盘完全退出 Steam，再点击一次「应用模式」。";
            System.Windows.MessageBox.Show(this, TxtStatus.Text, "请先退出 Steam",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Mode", "BtnApplyMode_Click failed", ex);
            TxtStatus.Text = $"切换模式失败：{ex.Message}";
        }
        finally
        {
            _publishing = false;
            UpdateEditingControls();
        }

        if (appliedOk && wasSyncing && _sync == null && !_publishing)
        {
            await StartImport(true, resume: true);
            if (_sync != null) TxtStatus.Text = appliedStatus + " · 实时同步已恢复";
            else RememberSync();
        }
        else if (!appliedOk && wasSyncing && _sync == null)
        {
            RememberSync();
        }
    }

    private void BtnCreateShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (_publishing) return;
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steam.exe")))
        {
            BtnChooseSteam_Click(sender, e);
            if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steam.exe"))) return;
        }
        try
        {
            string lnk = ModePatchManager.CreateDesktopShortcut(_steamDir);
            TxtStatus.Text = $"已创建桌面快捷方式：{lnk}（附带 -noverifyfiles）";
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Mode", "CreateDesktopShortcut failed", ex);
            TxtStatus.Text = $"创建桌面快捷方式失败：{ex.Message}";
        }
    }

    private void BtnLogs_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        new LogViewerWindow(_steamDir) { Owner = this }.ShowDialog();
    }

    private async void BtnAbout_Click(object sender, RoutedEventArgs e)
    {
        CloseMenus();
        if (_publishing) return;
        var about = new AboutWindow(_availableUpdate, beforeUpgradeClose: TrySaveAll, showUpdater: true, steamDir: _steamDir) { Owner = this };
        about.ShowDialog();
        _availableUpdate = about.AvailableUpdate;
        SetUpdateBadge(_availableUpdate?.Version);
        if (about.UpgradeLaunched && !string.IsNullOrEmpty(about.DownloadedInstallerPath))
        {
            // Flush and stop live sync cleanly BEFORE launching the NSIS installer so the exe isn't locked.
            if (_sync != null && !await StopSync()) return;
            if (!TrySaveDraft()) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(about.DownloadedInstallerPath) { UseShellExecute = true });
                Close();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Updater", "Failed to launch downloaded installer", ex);
                TxtStatus.Text = $"启动安装程序失败：{ex.Message}";
            }
        }
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (_updating) return;
        _updating = true;
        UpdateEditingControls();

        try
        {
            var res = await AppUpdater.CheckAsync();
            if (!res.HasUpdate || res.Latest == null)
            {
                _availableUpdate = null;
                SetUpdateBadge(null);
                return;
            }

            var latest = res.Latest;
            _availableUpdate = latest;
            SetUpdateBadge(latest.Version);
            TxtStatus.Text = $"发现新版本 v{latest.Version.ToString(3)}（当前 v{res.CurrentVersion.ToString(3)}），点击右上角「⋯ → 关于」可在线更新。";
        }
        catch (Exception ex)
        {
            // Silent startup check never interrupts editing.
            AppLogger.Warn("Updater", "Silent startup update check failed", ex);
        }
        finally
        {
            _updating = false;
            UpdateEditingControls();
        }
    }

    private async void BtnImport_Click(object sender, RoutedEventArgs e) => await StartImport(false);

    private async void ChkSync_Click(object sender, RoutedEventArgs e)
    {
        if (ChkSync.IsChecked == true) await StartImport(true);
        else await StopSync();
        RememberSync();
    }

    private async Task<bool> StopSync()
    {
        try
        {
            if (_sync == null) return true;
            ReadUiIntoConfig();
            if (SyncState(JsonSerializer.Serialize(_cfg)) != _syncedState)
                await PublishDraft(_sync);
            if (_sync == null) return false;
            _sync = null;
            _lastLiveFingerprint = "";
            UpdateEditingControls();
            TxtStatus.Text = "实时同步已关闭。Steam 保留最后一次导入的效果。";
            return true;
        }
        catch (Exception ex) { StopWithError(ex); return false; }
    }

    private async Task StartImport(bool continuous, bool resume = false)
    {
        if (_publishing) return;
        try
        {
            if ((string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))) && !resume)
                BtnChooseSteam_Click(this, new RoutedEventArgs());
            if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html")))
            {
                if (resume) TxtStatus.Text = "未找到 Steam 目录，已跳过自动开启实时同步。";
                return;
            }
            string title = continuous ? "开启实时同步" : "快速导入 Steam";
            string note = continuous ? "后续调整和已保存的效果会自动写入，停止同步后保留最后的效果。" : "只更新这一次。";
            bool dllMode = File.Exists(Path.Combine(_steamDir, "version.dll"));
            bool installEntry = !dllMode && !ModePatchManager.HasEntry(_steamDir);
            if (resume && installEntry)
            {
                // Never modify Steam's index.html without an explicit confirmation.
                TxtStatus.Text = "Steam 还没有美化入口，为安全起见未自动开启实时同步，请手动勾选一次。";
                return;
            }
            string scope = dllMode
                ? @"当前为方案 A（version.dll 模式）：无需修改 Steam 原版 index.html，直接从官方 Steam 启动即可生效。"
                : installEntry
                    ? @"当前没有美化入口。继续会备份并修改 steamui\index.html，添加一条加载标签。若要保留原文件，请选「否」并使用独立样式导出。"
                    : @"已有美化入口。只写入 steamui\steam_mh_static，不修改 Steam 的 index.html 和原版 CSS、JS。";
            string shortcutNote = dllMode || File.Exists(ModePatchManager.DefaultShortcutPath())
                ? ""
                : "\n若桌面缺少「Steam (美化版)」快捷方式，将自动创建（附带 -noverifyfiles）。";
            if (!resume)
            {
                bool timerWasOn = _editTimer.IsEnabled;
                _editTimer.IsEnabled = false;
                MessageBoxResult answer;
                try
                {
                    answer = System.Windows.MessageBox.Show(this,
                        $"将「{_activePackName}」导入 {_steamDir}，同名主题会更新，其他主题保留。{note}\n\n" +
                        scope + shortcutNote + "\n首次安装或升级后需重启一次 Steam。\n\n继续吗？",
                        installEntry ? "安装美化入口并导入？" : title, MessageBoxButton.YesNo,
                        installEntry ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No);
                }
                finally { _editTimer.IsEnabled = timerWasOn && (IsEditing || _sync != null); }
                if (answer != MessageBoxResult.Yes || _publishing) return;
            }
            if (!TrySaveAll()) return;
            var session = new SteamImport(_steamDir, _themeRootDir, _activePackName, installEntry, activateOnSteam: true);
            if (continuous) _sync = session;
            await PublishDraft(session, isOneShotImport: !continuous);
            if (!resume && !dllMode &&
                session.Backup.Length > 0 &&
                File.Exists(Path.Combine(_steamDir, "steam.exe")) &&
                !File.Exists(ModePatchManager.DefaultShortcutPath()))
            {
                try
                {
                    ModePatchManager.CreateDesktopShortcut(_steamDir);
                    TxtStatus.Text += " · 已在桌面创建「Steam (美化版)」快捷方式";
                }
                catch { /* Non-fatal: user can also click 「创建桌面快捷方式」 manually. */ }
            }
        }
        catch (Exception ex) { StopWithError(ex, isOneShotImport: !continuous); }
        finally { UpdateEditingControls(); }
    }

    private async Task PublishDraft(SteamImport session, bool isOneShotImport = false)
    {
        if (!TrySaveDraft()) { _sync = null; RememberSync(); UpdateEditingControls(); return; }
        _publishing = true;
        UpdateEditingControls();
        try
        {
            var snapshot = JsonSerializer.Deserialize<ThemeConfigData>(_savedState)!;
            _syncedState = SyncState(_savedState);
            bool first = session.Backup.Length == 0;
            var running = SteamWindowMirror.ClientStartTime(_steamDir);
            if (_restartForClient != null && running != _restartForClient) _restartForClient = null;
            await Task.Run(() => session.Publish(snapshot));
            if (first && session.LoaderChanged) _restartForClient = running;
            _lastLiveFingerprint = "";
            TxtStatus.Text = _restartForClient != null
                ? "已更新加载文件。请完整退出并重开一次 Steam，加载新菜单和效果。"
                : $"已同步「{_activePackName}」  {DateTime.Now:HH:mm:ss}   ·   备份在 {session.Backup}";
            if (ChkUseLiveCapture.IsChecked == true && AppearancePanel.Visibility == Visibility.Visible && WindowState != WindowState.Minimized)
            {
                _nextAutoLiveUtc = DateTime.UtcNow.AddMilliseconds(750);
                UpdateLiveFollowTimer();
            }
        }
        catch (Exception ex) { StopWithError(ex, isOneShotImport); }
        finally
        {
            _publishing = false;
            UpdateEditingControls();
        }
    }

    private void StopWithError(Exception ex, bool isOneShotImport = false)
    {
        AppLogger.Error("Sync", isOneShotImport ? "Quick import failed" : "StopWithError triggered", ex);
        if (!isOneShotImport)
        {
            _sync = null;
            RememberSync();
        }
        TxtStatus.Text = isOneShotImport ? $"导入失败：{ex.Message}" : $"同步已停止：{ex.Message}";
        _effects?.ShowSyncError(TxtStatus.Text);
        UpdateEditingControls();
        if (isOneShotImport)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "快速导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
