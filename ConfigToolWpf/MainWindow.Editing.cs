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
            if (System.Windows.MessageBox.Show(this,
                $"将「{_activePackName}」导入 {_steamDir}，同名主题会更新，其他主题保留。{note}\n\n" +
                scope + "\n首次安装或升级后需重启一次 Steam。\n\n继续吗？",
                installEntry ? "安装美化入口并导入？" : title, MessageBoxButton.YesNo,
                installEntry ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!TrySaveAll()) return;
            var session = new SteamImport(_steamDir, _themeRootDir, _activePackName, installEntry);
            if (continuous) _sync = session;
            await PublishDraft(session);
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
