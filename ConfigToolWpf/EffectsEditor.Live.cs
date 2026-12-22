using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SteamMhConfigTool;

public partial class EffectsEditor
{
    private string _steamDir;
    private Window? _owner;
    private readonly DispatcherTimer _windowTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private SteamWindowMirror? _mirror;
    private List<SteamWindowInfo> _windows = [];
    private SteamView _target;
    private SteamPage? _page;
    private bool _linkingPage;
    private string _pageNotice = "";
    private bool _listing, _refreshingWindows, _pendingRefresh, _pendingRequestOpen, _startingMock, _syncing, _restart;
    private int _refreshGen;
    private bool IsLive => ViewMode.SelectedIndex == 0;

    private async void Editor_Loaded(object sender, RoutedEventArgs e)
    {
        if (_closed || _owner != null) return;
        _owner = Window.GetWindow(this);
        if (_owner == null) return;
        _owner.StateChanged += OwnerStateChanged;
        string steamDir = _steamDir;
        int gen = _refreshGen;
        List<SteamWindowInfo> initial;
        try { initial = await Task.Run(() => SteamWindowMirror.ListWindows(steamDir)); }
        catch { initial = []; }
        if (_closed || gen != _refreshGen || !string.Equals(steamDir, _steamDir, StringComparison.OrdinalIgnoreCase)) return;
        if (ViewMode.SelectedIndex < 0)
        {
            _windows = initial;
            ViewMode.SelectedIndex = initial.Count > 0 ? 0 : 1;
        }
    }

    private void OwnerStateChanged(object? sender, EventArgs e) => UpdatePreviewMode();

    private void EditorVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Visibility reaches this editor before the child preview has a screen rectangle.
        if (IsVisible && IsLive && _owner != null)
            Dispatcher.InvokeAsync(UpdatePreviewMode, DispatcherPriority.Loaded);
        else UpdatePreviewMode();
    }

    private void ViewMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        UpdatePreviewMode();
        if (IsLive && _page != null && _windowTimer.IsEnabled) NavigatePage(_page);
    }

    private void UpdatePreviewMode()
    {
        if (_closed || _owner == null || ViewMode.SelectedIndex < 0) return;
        bool active = IsVisible && _owner.WindowState != WindowState.Minimized;
        _windowTimer.IsEnabled = active && IsLive;
        if (!active || !IsLive) DropMirror();
        if ((!active || IsLive) && _ready)
        {
            try { Preview.CoreWebView2?.Navigate("about:blank"); }
            catch { _ready = false; }
        }
        if (!active) return;

        Sources.Visibility = LiveFooter.Visibility = LiveArea.Visibility = IsLive ? Visibility.Visible : Visibility.Collapsed;
        MockLabel.Visibility = MockHint.Visibility = MockArea.Visibility = IsLive ? Visibility.Collapsed : Visibility.Visible;
        if (IsLive)
        {
            UpdateLiveHint();
            RefreshWindows();
        }
        else if (_ready) RenderPreview();
        else if (!_startingMock) InitializeMock();
    }

    private void DropMirror()
    {
        _mirror?.Dispose();
        _mirror = null;
    }

    private void SetPage(SteamPage? page, bool selectStyles = false)
    {
        bool changed = _page != page;
        _linkingPage = true;
        try
        {
            if (changed) _pageNotice = "";
            _page = page;
            PagePicker.SelectedItem = PagePicker.Items.OfType<ComboBoxItem>().First(i => (string?)i.Tag == page?.Key);
            if (selectStyles) _styles?.SelectPage(page);
        }
        finally { _linkingPage = false; }
        if (changed && !IsLive) RenderPreview();
    }

    private void PagePicker_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_linkingPage || _closed) return;
        var page = SteamPage.Find((PagePicker.SelectedItem as ComboBoxItem)?.Tag as string);
        if (page != null && _styles == null)
        {
            _styles = CreatePane();
            _ = _styles.ReloadAsync();
        }
        SetPage(page, selectStyles: true);
        _target = page == null ? SteamView.Any : SteamView.Library;
        RefreshWindows(requestOpen: page != null);
    }

    private void NavigatePage(SteamPage page)
    {
        // Windows only reports the main HWND. A successful URI request is not proof of a page load.
        _pageNotice = SteamLivePreviewClient.TryOpenPage(_steamDir, page)
            ? $"已请求打开「{page.Title}」。若未跳转，请在 Steam 中手动打开。"
            : $"未能请求「{page.Title}」。请确认所选的 Steam 已启动，再点刷新。";
        UpdateLiveHint();
    }

    private void FollowShortcut(string? shortcut)
    {
        if (_linkingPage) return;
        SetPage(SteamPage.Find(shortcut));
        _target = _page != null ? SteamView.Library : shortcut switch
        {
            ".friendlist" => SteamView.Friends,
            ".chat" => SteamView.Chat,
            "Settings" => SteamView.Settings,
            ".LibraryDisplaySize" or "--library-playsection-" or "--library-collection-" => SteamView.Library,
            _ => SteamView.Any
        };
        RefreshWindows(requestOpen: true);
    }

    private async void RefreshWindows(bool requestOpen = false)
    {
        if (!IsLive || _closed || !_windowTimer.IsEnabled) return;
        if (_refreshingWindows)
        {
            _pendingRefresh = true;
            _pendingRequestOpen |= requestOpen;
            return;
        }
        _refreshingWindows = true;
        try
        {
            string steamDir = _steamDir;
            int gen = _refreshGen;
            var found = await Task.Run(() => SteamWindowMirror.ListWindows(steamDir));
            if (!IsLive || _closed || !_windowTimer.IsEnabled || gen != _refreshGen ||
                !string.Equals(steamDir, _steamDir, StringComparison.OrdinalIgnoreCase)) return;
            IntPtr previous = Sources.SelectedItem is ComboBoxItem { Tag: IntPtr handle } ? handle : IntPtr.Zero;
            // A shortcut may change while the list of HWNDs stays exactly the same.
            var selected = SteamWindowInfo.Choose(found, previous, _target);
            if (!Sources.IsDropDownOpen)
            {
                _listing = true;
                try
                {
                    if (!_windows.SequenceEqual(found))
                    {
                        _windows = found;
                        Sources.Items.Clear();
                        foreach (var w in found)
                        {
                            string label = w.View == SteamView.Library ? "Steam 主窗口" : w.Title;
                            if (w.Minimized) label += "（已最小化）";
                            Sources.Items.Add(new ComboBoxItem { Content = label, ToolTip = label, Tag = w.Handle });
                        }
                    }
                    Sources.SelectedIndex = selected == null ? -1 : found.IndexOf(selected);
                }
                finally { _listing = false; }
            }
            ShowWindowPreview();
            if (requestOpen)
            {
                if (_page != null) NavigatePage(_page);
                else if (selected is not { Minimized: false }) SteamLivePreviewClient.TryOpenWindow(_steamDir, _target);
            }
        }
        catch (Exception ex)
        {
            Unavailable(ex.Message);
        }
        finally
        {
            _refreshingWindows = false;
            if (_pendingRefresh && IsLive && !_closed && _windowTimer.IsEnabled)
            {
                bool openNext = _pendingRequestOpen;
                _pendingRefresh = false;
                _pendingRequestOpen = false;
                RefreshWindows(openNext);
            }
            else
            {
                _pendingRefresh = false;
                _pendingRequestOpen = false;
            }
        }
    }

    private void Sources_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_listing || Sources.SelectedIndex < 0) return;
        // A manual choice takes precedence, including on the next timer tick.
        SetPage(null, selectStyles: true);
        _target = SteamView.Any;
        ShowWindowPreview();
    }
    private void LiveArea_SizeChanged(object sender, SizeChangedEventArgs e) => _mirror?.UpdateBounds();

    private void ShowWindowPreview()
    {
        if (_listing || _closed || _owner == null || !_windowTimer.IsEnabled) return;
        UpdateLiveHint();
        if (Sources.SelectedItem is not ComboBoxItem { Tag: IntPtr handle })
        {
            Unavailable(_target switch
            {
                SteamView.Friends => "等待好友列表。请在 Steam 右下角打开「好友与聊天」，或点刷新重试。窗口出现后会自动显示。",
                SteamView.Chat => "请在 Steam 打开独立聊天窗口。若窗口只显示昵称或有多个会话，请从上方列表选择。",
                SteamView.Settings => "等待 Steam 设置。请在 Steam 中打开设置，或点刷新重试。",
                SteamView.Library => "等待 Steam 主窗口。请打开 Steam，或点刷新重试。",
                _ => "没有可见的 Steam 窗口。请打开 Steam 主窗口、好友列表或独立聊天窗口。"
            });
            return;
        }
        try
        {
            _mirror ??= new SteamWindowMirror(_owner, LiveArea, _steamDir);
            _mirror.Show(handle);
            LivePlaceholder.Text = "";
            PreviewState.Text = _restart ? "待重启 Steam" : _syncing ? "文件同步中" : "画面只读";
        }
        catch (Exception ex) { Unavailable(ex.Message); }
    }

    private void Unavailable(string message)
    {
        DropMirror();
        PreviewState.Text = "等待窗口";
        LivePlaceholder.Text = message;
    }

    public event Action? SyncRequested;
    public event Action<bool>? FriendsModeChanged;

    private void EnableSync_Click(object sender, RoutedEventArgs e) => SyncRequested?.Invoke();
    private void FriendsMode_Click(object sender, RoutedEventArgs e) =>
        FriendsModeChanged?.Invoke(FriendsMode.IsChecked == true);

    public void SetFriendsMode(bool enabled)
    {
        FriendsMode.IsChecked = enabled;
        UpdateLiveHint();
    }

    public void SetSyncStatus(bool enabled, bool restart, bool busy = false)
    {
        _syncing = enabled;
        _restart = restart;
        EnableSync.IsEnabled = !busy;
        if (IsLive && _mirror != null)
            PreviewState.Text = _restart ? "待重启 Steam" : _syncing ? "文件同步中" : "画面只读";
        UpdateLiveHint();
    }

    public void ShowSyncError(string message) => Status.Text = message;

    private void UpdateLiveHint()
    {
        var view = Sources.SelectedIndex >= 0 && Sources.SelectedIndex < _windows.Count
            ? _windows[Sources.SelectedIndex].View : _target;
        bool friends = view is SteamView.Friends or SteamView.Chat;
        FriendsMode.Visibility = friends ? Visibility.Visible : Visibility.Collapsed;
        EnableSync.Visibility = _syncing ? Visibility.Collapsed : Visibility.Visible;
        string hint = _restart
            ? "已更新加载文件。请完整退出并重开 Steam，才能加载新版效果。"
            : friends && FriendsMode.IsChecked != true
                ? "好友与聊天的样式已关闭。勾选上方选项后才能应用到这个窗口。"
                : _page?.IsWeb == true
                    ? "客户端导航和控件可编辑，内嵌网页正文仅供预览。"
                    : _syncing
                        ? "已开启实时同步。修改原版属性后点「插入覆盖规则」，保存后自动写入 Steam。"
                        : "当前只显示 Steam 画面。开启实时同步后，已保存的修改才会自动写入 Steam。";
        LiveHint.Text = _pageNotice.Length == 0 ? hint : _pageNotice + " " + hint;
    }
}
