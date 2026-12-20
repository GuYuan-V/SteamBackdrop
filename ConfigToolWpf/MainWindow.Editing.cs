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
        BtnSteamFolder.IsEnabled = editable;
        BtnUninstall.IsEnabled = BtnImport.IsEnabled = editable;
        BtnDeletePack.IsEnabled = CmbRunMode.IsEnabled = BtnApplyMode.IsEnabled = BtnCreateShortcut.IsEnabled = editable;
        BtnCheckUpdate.IsEnabled = editable && !_updating;
        ChkSync.IsEnabled = BtnExport.IsEnabled = !_publishing;
        ChkSync.IsChecked = _sync != null;
        _effects?.SetSyncStatus(_sync != null, _restartForClient != null, _publishing);
        _editTimer.IsEnabled = IsEditing || _sync != null;
        RefreshTemplateStatus();
    }

    private string EffectTemplate() => EffectFiles.PreviewTemplate(_activePackDir, _cfg,
        PackExporter.ResolveMedia(_themeRootDir, _activePackDir, _cfg.mainBackground));

    private bool IsEditing => EditorHost.Visibility == Visibility.Visible;

    private void BtnEffects_Click(object sender, RoutedEventArgs e) => SwitchEditor(true);
    private void BtnAppearance_Click(object sender, RoutedEventArgs e) => SwitchEditor(false);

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
                TxtStatus.Text = $"无法载入效果编辑器：{ex.Message}";
                editing = false;
            }
        }
        EditorHost.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        AppearancePanel.Visibility = BtnReset.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        BtnEffects.Style = (Style)FindResource(editing ? "PrimaryBtn" : "FlatBtn");
        BtnAppearance.Style = (Style)FindResource(editing ? "FlatBtn" : "PrimaryBtn");
        BtnSave.Content = editing ? "全部保存   Ctrl+S" : "保存草稿   Ctrl+S";
        if (!editing) UpdatePreview();
        UpdateEditingControls();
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
        foreach (string setting in new[] { _cfg.mainBackground, _cfg.friendsBackground, _cfg.chatBackground,
                     _cfg.loginBackground, _cfg.settingsBackground, _cfg.overlayBackground })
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
            if (_sync != null && SyncState(state) != _syncedState)
                await PublishDraft(_sync);
        }
        catch (Exception ex) { StopWithError(ex); }
    }

    private void BtnUninstall_Click(object sender, RoutedEventArgs e)
    {
        if (_sync != null || _publishing) return;
        if (string.IsNullOrEmpty(_steamDir)) BtnChooseSteam_Click(sender, e);
        if (string.IsNullOrEmpty(_steamDir)) return;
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
            ? "随 Steam 启动与退出、零多余后台软件，可同时注入 steamcommunity.com 与 store.steampowered.com。"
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

    private static string? FindBundledVersionDll()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates = [
            Path.Combine(baseDir, "version.dll"),
            Path.Combine(baseDir, "loader", "version.dll"),
            Path.Combine(baseDir, "steam_mh", "loader", "version.dll"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "loader", "version.dll"))
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private void BtnApplyMode_Click(object sender, RoutedEventArgs e)
    {
        if (_sync != null || _publishing) return;
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html")))
        {
            BtnChooseSteam_Click(sender, e);
            if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))) return;
        }

        string tag = SelectedRunModeTag();
        string targetDll = Path.Combine(_steamDir, "version.dll");
        try
        {
            if (tag == "dll")
            {
                string? srcDll = FindBundledVersionDll();
                if (srcDll == null)
                {
                    TxtStatus.Text = "未找到自带的 version.dll，请先运行 build.ps1 编译或将其放到程序同目录。";
                    System.Windows.MessageBox.Show(this, TxtStatus.Text, "缺少 version.dll",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (System.Windows.MessageBox.Show(this,
                    $"将在 Steam 目录写入 version.dll：\n{targetDll}\n\n" +
                    "说明：version.dll 随 Steam 启动与退出，不额外常驻后台软件，可在保留零后台体验的同时把当前主题样式注入 steamcommunity.com 与 store.steampowered.com。\n\n" +
                    "切换后需完全退出并重开一次 Steam 生效。\n继续吗？",
                    "切换到方案 A（version.dll 模式）", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;

                File.Copy(srcDll, targetDll, overwrite: true);
                bool hasEntry = ModePatchManager.HasEntry(_steamDir);
                TxtStatus.Text = hasEntry
                    ? "已启用方案 A（version.dll 模式）。请完全退出并重开一次 Steam，使商店与社区生效。"
                    : "已写入 version.dll。当前尚无美化入口，请点击「快速导入 Steam」后重启 Steam。";
            }
            else
            {
                if (File.Exists(targetDll))
                {
                    if (System.Windows.MessageBox.Show(this,
                        $"将备份并移除 Steam 目录中的 version.dll：\n{targetDll}\n\n" +
                        "说明：方案 B（零 DLL 补丁模式）仅美化 Steam 客户端本地界面与全部下拉菜单，社区与商店保持 Steam 原版深色网页。\n\n" +
                        "切换后需完全退出并重开一次 Steam 生效。\n继续吗？",
                        "切换到方案 B（零 DLL 补丁模式）", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                        return;

                    string backupDir = Path.Combine(_themeRootDir, "backups");
                    Directory.CreateDirectory(backupDir);
                    File.Copy(targetDll, Path.Combine(backupDir, $"version.dll-{DateTime.Now:yyyyMMdd-HHmmss}.bak"), true);
                    File.Delete(targetDll);
                }
                TxtStatus.Text = "已切换为方案 B（零 DLL 补丁模式）。仅美化客户端与下拉菜单，商店/社区保持原版深色。";
            }
            RefreshModeStatus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TxtStatus.Text = $"无法修改 Steam\\version.dll：{ex.Message}（若 Steam 正在运行，请先完全退出 Steam 后重试）";
            System.Windows.MessageBox.Show(this, TxtStatus.Text, "切换模式失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"切换模式失败：{ex.Message}";
        }
    }

    private void BtnCreateShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (_sync != null || _publishing) return;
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
            TxtStatus.Text = $"创建桌面快捷方式失败：{ex.Message}";
        }
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _publishing || _sync != null) return;
        await CheckForUpdatesAsync(silent: false);
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (_updating) return;
        _updating = true;
        UpdateEditingControls();
        if (!silent) TxtStatus.Text = "正在检查更新…";

        try
        {
            var res = _availableUpdate != null && !silent
                ? new UpdateCheckResult(AppUpdater.CurrentVersion(), _availableUpdate, _availableUpdate.Version > AppUpdater.CurrentVersion())
                : await AppUpdater.CheckAsync();

            if (!res.HasUpdate || res.Latest == null)
            {
                _availableUpdate = null;
                BtnCheckUpdate.Content = "检查更新";
                BtnCheckUpdate.Style = (Style)FindResource("FlatBtn");
                if (!silent)
                {
                    TxtStatus.Text = $"当前已是最新版本 v{res.CurrentVersion.ToString(3)}。";
                    System.Windows.MessageBox.Show(this, TxtStatus.Text, "检查更新",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }

            var latest = res.Latest;
            _availableUpdate = latest;
            BtnCheckUpdate.Content = $"有新版 v{latest.Version.ToString(3)}";
            BtnCheckUpdate.Style = (Style)FindResource("PrimaryBtn");
            TxtStatus.Text = $"发现新版本 v{latest.Version.ToString(3)}（当前 v{res.CurrentVersion.ToString(3)}），点击右上「有新版」可在线更新。";
            if (silent) return;

            string notes = string.IsNullOrWhiteSpace(latest.Notes) ? "（详见 GitHub Releases 页面）" : latest.Notes.Trim();
            if (notes.Length > 700) notes = notes[..700] + "\n…";
            var answer = System.Windows.MessageBox.Show(this,
                $"发现新版本：v{latest.Version.ToString(3)}（当前 v{res.CurrentVersion.ToString(3)}）\n\n" +
                $"{notes}\n\n" +
                "是否立即下载安装包、校验 SHA-256 并启动升级？（草稿和已导入美化包会保留）",
                "发现新版本", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes) return;

            if (!TrySaveAll()) return;
            TxtStatus.Text = $"正在下载 v{latest.Version.ToString(3)}…";
            var progress = new Progress<double>(pct =>
                Dispatcher.InvokeAsync(() => TxtStatus.Text = $"正在下载 v{latest.Version.ToString(3)}… {pct:0}%"));
            string downloadDir = Path.Combine(_themeRootDir, "updates");
            string installerPath = await AppUpdater.DownloadAndVerifyAsync(latest, downloadDir, progress);
            TxtStatus.Text = $"下载并校验完成，正在启动安装程序…";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(installerPath) { UseShellExecute = true });
            _updating = false;
            Close();
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                TxtStatus.Text = $"检查/下载更新失败：{ex.Message}";
                if (System.Windows.MessageBox.Show(this,
                    $"在线更新失败：{ex.Message}\n\n是否打开 GitHub Releases 页面手动下载？",
                    "更新失败", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                {
                    try
                    {
                        string url = _availableUpdate?.ReleaseUrl ?? AppUpdater.LatestReleasePageUrl;
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                    }
                    catch { }
                }
            }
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
    }

    private async Task<bool> StopSync()
    {
        try
        {
            if (_sync == null) return true;
            if (SyncState(JsonSerializer.Serialize(_cfg)) != _syncedState)
                await PublishDraft(_sync);
            if (_sync == null) return false;
            _sync = null;
            UpdateEditingControls();
            TxtStatus.Text = "实时同步已关闭。Steam 保留最后一次导入的效果。";
            return true;
        }
        catch (Exception ex) { StopWithError(ex); return false; }
    }

    private async Task StartImport(bool continuous)
    {
        try
        {
            if (string.IsNullOrEmpty(_steamDir)) BtnChooseSteam_Click(this, new RoutedEventArgs());
            if (string.IsNullOrEmpty(_steamDir)) return;
            string title = continuous ? "开启实时同步" : "快速导入 Steam";
            string note = continuous ? "后续调整和已保存的效果会自动写入，停止同步后保留最后的效果。" : "只更新这一次。";
            bool installEntry = !ModePatchManager.HasEntry(_steamDir);
            string scope = installEntry
                ? @"当前没有美化入口。继续会备份并修改 steamui\index.html，添加一条加载标签。若要保留原文件，请选「否」并使用独立样式导出。"
                : @"已有美化入口。只写入 steamui\steam_mh_static，不修改 Steam 的 index.html 和原版 CSS、JS。";
            string shortcutNote = File.Exists(ModePatchManager.DefaultShortcutPath())
                ? ""
                : "\n若桌面缺少「Steam (美化版)」快捷方式，将自动创建（附带 -noverifyfiles）。";
            if (System.Windows.MessageBox.Show(this,
                $"将「{_activePackName}」导入 {_steamDir}，同名主题会更新，其他主题保留。{note}\n\n" +
                scope + shortcutNote + "\n首次安装或升级后需重启一次 Steam。\n\n继续吗？",
                installEntry ? "安装美化入口并导入？" : title, MessageBoxButton.YesNo,
                installEntry ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!TrySaveAll()) return;
            var session = new SteamImport(_steamDir, _themeRootDir, _activePackName, installEntry);
            if (continuous) _sync = session;
            await PublishDraft(session);
            if (session.Backup.Length > 0 &&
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
        catch (Exception ex) { StopWithError(ex); }
        finally { UpdateEditingControls(); }
    }

    private async Task PublishDraft(SteamImport session)
    {
        if (!TrySaveDraft()) { _sync = null; UpdateEditingControls(); return; }
        _publishing = true;
        UpdateEditingControls();
        try
        {
            var snapshot = JsonSerializer.Deserialize<ThemeConfigData>(_savedState)!;
            _syncedState = SyncState(_savedState);
            bool first = session.Backup.Length == 0;
            var running = first ? SteamWindowMirror.ClientStartTime(_steamDir) : null;
            await Task.Run(() => session.Publish(snapshot));
            if (first && session.LoaderChanged) _restartForClient = running;
            TxtStatus.Text = _restartForClient != null
                ? "已更新加载文件。请完整退出并重开一次 Steam，加载新菜单和效果。"
                : $"已同步「{_activePackName}」  {DateTime.Now:HH:mm:ss}   ·   备份在 {session.Backup}";
        }
        catch (Exception ex) { StopWithError(ex); }
        finally
        {
            _publishing = false;
            UpdateEditingControls();
        }
    }

    private void StopWithError(Exception ex)
    {
        _sync = null;
        TxtStatus.Text = $"同步已停止：{ex.Message}";
        _effects?.ShowSyncError(TxtStatus.Text);
        UpdateEditingControls();
    }
}
