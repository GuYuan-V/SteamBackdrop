using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using TextBox = System.Windows.Controls.TextBox;

namespace SteamMhConfigTool;

public partial class EffectsEditor : System.Windows.Controls.UserControl, IDisposable
{
    private sealed class Document(string path, TextBox editor)
    {
        public string Path { get; } = path;
        public TextBox Editor { get; } = editor;
        public string? Saved { get; set; }
        public bool Dirty => Editor.Text != Saved;
        public ListBoxItem Row { get; } = new() { ToolTip = path };
        public TabItem Tab { get; } = new() { Content = editor, ToolTip = path };
        public TextBlock Label { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
        public TextBlock FileName { get; } = new() { TextTrimming = TextTrimming.CharacterEllipsis };

        public void Refresh()
        {
            Label.Text = System.IO.Path.GetFileName(Path) + (Dirty ? "  ●" : "");
            FileName.Text = Label.Text;
        }
    }

    private readonly string _packDir;
    private readonly Dictionary<string, Document> _docs = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(360) };
    private string _previewHtml;
    private string _previewUri = "";
    private bool _ready;
    private bool _closed;

    private StyleBrowserPane? _styles, _pasted;
    private string? _lastPaste;

    public EffectsEditor(string packDir, string previewHtml, string steamDir)
    {
        InitializeComponent();
        _packDir = packDir;
        _steamDir = steamDir;
        _previewHtml = previewHtml;
        foreach (var page in SteamPage.All)
            PagePicker.Items.Add(new ComboBoxItem { Content = page.Title, Tag = page.Key });
        SetPage(null);
        _windowTimer.Tick += (_, _) => RefreshWindows();
        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            if (AutoSave.IsChecked == true && _docs.Values.Any(d => d.Dirty)) SaveAll(automatic: true);
            RenderPreview();
        };
        foreach (var (path, text) in EffectFiles.Load(packDir)) AddDocument(path, text, false);
        FileList.SelectedIndex = 0;
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _delay.Stop();
        _windowTimer.Stop();
        if (_owner != null) _owner.StateChanged -= OwnerStateChanged;
        DropMirror();
        _styles?.Dispose();
        _pasted?.Dispose();
        Preview.Dispose();
    }

    public void SetSteamDirectory(string directory)
    {
        if (StringComparer.OrdinalIgnoreCase.Equals(_steamDir, directory)) return;
        _steamDir = directory;
        _refreshGen++;
        DropMirror();
        _target = SteamView.Any;
        SetPage(null);
        _windows.Clear();
        Sources.Items.Clear();
        if (IsLive) RefreshWindows();
        bool reading = _styles != null && StyleHost.Content == _styles && StyleHost.Visibility == Visibility.Visible;
        _styles?.Dispose();
        _styles = null;
        if (reading) ShowOriginalStyles();
    }

    public void SetPreviewHtml(string previewHtml)
    {
        if (_previewHtml == previewHtml || _closed) return;
        _previewHtml = previewHtml;
        SchedulePreview();
    }

    private async void InitializeMock()
    {
        try
        {
            _startingMock = true;
            PreviewState.Text = "启动中…";
            Preview.Visibility = Visibility.Visible;
            PreviewUnavailable.Text = "";
            Preview.CreationProperties ??= new CoreWebView2CreationProperties {
                UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SteamBackdrop", "EffectsPreview"),
                IsInPrivateModeEnabled = true
            };
            await Preview.EnsureCoreWebView2Async();
            if (_closed) return;
            var view = Preview.CoreWebView2;
            var settings = view.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.IsWebMessageEnabled = false;
            settings.AreDefaultScriptDialogsEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            view.NavigationStarting += (_, args) => args.Cancel = args.Uri != _previewUri && args.Uri != "about:blank";
            view.FrameNavigationStarting += (_, args) => args.Cancel = args.Uri is not ("about:srcdoc" or "about:blank");
            view.NewWindowRequested += (_, args) => args.Handled = true;
            view.DownloadStarting += (_, args) => args.Cancel = true;
            view.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            view.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            view.WebResourceRequested += (_, args) =>
            {
                if (!args.Request.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                    args.Request.Uri is not ("about:blank" or "about:srcdoc"))
                    args.Response = view.Environment.CreateWebResourceResponse(Stream.Null, 403, "Offline preview", "");
            };
            view.NavigationCompleted += (_, args) =>
            {
                if (_closed || IsLive || !IsVisible || args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                PreviewState.Text = args.IsSuccess ? "模拟预览" : "加载失败";
            };
            view.ProcessFailed += (_, args) =>
            {
                AppLogger.Warn("EffectsEditor", $"WebView2 ProcessFailed kind={args.ProcessFailedKind}");
                _ready = false;
                if (!_closed && !IsLive)
                {
                    PreviewState.Text = "预览进程异常";
                    PreviewUnavailable.Text = "本地模拟预览进程已退出，请点击「刷新」重试。";
                    Preview.Visibility = Visibility.Collapsed;
                }
            };
            _ready = true;
            RenderPreview();
        }
        catch (Exception ex)
        {
            if (_closed) return;
            Preview.Visibility = Visibility.Collapsed;
            if (!IsLive) PreviewState.Text = "预览不可用";
            PreviewUnavailable.Text = $"无法启动 WebView2，仍可编辑和保存文件。\n{ex.Message}";
        }
        finally { _startingMock = false; }
    }

    private void SchedulePreview()
    {
        _delay.Stop();
        _delay.Start();
    }

    private void RenderPreview()
    {
        if (!_ready || _closed || IsLive || !IsVisible || _owner?.WindowState == WindowState.Minimized) return;
        try
        {
            var files = _docs.ToDictionary(p => p.Key, p => p.Value.Editor.Text, StringComparer.OrdinalIgnoreCase);
            string page = _page != null && _page.Key != "page.library"
                ? $"<main class=\"preview-page\" data-smh-surface=\"maincontent\"><h2>{_page.Title}</h2>" +
                  "<p>导航样式示例 · 切换到 Steam 实机查看页面内容</p><div></div><div></div><div></div></main>"
                : "";
            string html = _previewHtml
                .Replace("<!--NAVIGATION-->", SteamNavigationStyles.PreviewTabs(_styles?.NavigationRules, _page?.Tab ?? 2))
                .Replace("<!--PAGE-->", page)
                .Replace("<!--EFFECTS-->", EffectFiles.PreviewMarkup(files));
            PreviewState.Text = "更新中…";
            // NavigateToString reports the generated HTML as a data URI on NavigationStarting.
            _previewUri = "data:text/html;charset=utf-8;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(html));
            Preview.NavigateToString(html);
        }
        catch (Exception ex)
        {
            PreviewState.Text = "更新失败";
            Status.Text = $"无法刷新预览。{ex.Message}";
        }
    }

    public event Action<bool>? OriginalModeChanged;

    public void SetOriginalMode(bool enabled) => OriginalMode.IsChecked = enabled;

    private void OriginalMode_Click(object sender, RoutedEventArgs e)
    {
        OriginalModeChanged?.Invoke(OriginalMode.IsChecked == true);
        Status.Text = OriginalMode.IsChecked == true
            ? "保留 Steam 原版布局，仅应用自定义 CSS 和 JS。"
            : "已恢复壁纸和主题预设，覆盖文件仍然生效。";
    }

    private void ShowCode()
    {
        StyleHost.Visibility = Visibility.Collapsed;
        CodePanel.Visibility = CursorLocation.Visibility = Visibility.Visible;
        BtnCode.Style = (Style)FindResource("PrimaryBtn");
        BtnStyles.Style = BtnPaste.Style = (Style)FindResource("FlatBtn");
        Status.Text = "所有文件一起生效。按 Ctrl+S 保存，或勾选自动保存。";
    }

    private void Code_Click(object sender, RoutedEventArgs e) => ShowCode();

    private StyleBrowserPane CreatePane(string? css = null)
    {
        var pane = new StyleBrowserPane(_steamDir, css);
        pane.BackRequested += ShowCode;
        pane.InsertRequested += OpenOverrides;
        if (css == null)
        {
            pane.ShortcutChanged += FollowShortcut;
            pane.NavigationLoaded += () => { if (!IsLive) SchedulePreview(); };
        }
        return pane;
    }

    private void ShowStyles(StyleBrowserPane pane)
    {
        NewFileBar.Visibility = CodePanel.Visibility = CursorLocation.Visibility = Visibility.Collapsed;
        StyleHost.Content = pane;
        StyleHost.Visibility = Visibility.Visible;
        BtnCode.Style = BtnStyles.Style = BtnPaste.Style = (Style)FindResource("FlatBtn");
        (pane == _styles ? BtnStyles : BtnPaste).Style = (Style)FindResource("PrimaryBtn");
        Status.Text = pane == _styles
            ? "原版样式只读。修改属性后点「插入覆盖规则」写入草稿，刷新只重读样式和预览。"
            : "已载入粘贴的选取样式。修改属性后点「插入覆盖规则」写入草稿。";
    }

    public void ShowOriginalStyles()
    {
        try
        {
            ShowStyles(_styles ??= CreatePane());
            if (_page != null) SetPage(_page, selectStyles: true);
        }
        catch (Exception ex) { Status.Text = $"无法查看原版样式：{ex.Message}"; }
    }

    private void BrowseStyles_Click(object sender, RoutedEventArgs e) => ShowOriginalStyles();

    private void PasteStyles_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // This explicit paste is the only clipboard read. Treat the text as CSS, never as markup.
            string css = System.Windows.Clipboard.GetText();
            if (_pasted == null || _lastPaste != css)
            {
                var pane = CreatePane(css);
                _pasted?.Dispose();
                _pasted = pane;
                _lastPaste = css;
            }
            ShowStyles(_pasted);
        }
        catch (Exception ex)
        {
            Status.Text = $"无法粘贴样式：{ex.Message}";
            MessageBox.Show(Window.GetWindow(this),
                $"无法读取或解析剪贴板中的样式：\n{ex.Message}\n\n请先在 Steam 主窗口点「美化包 → 选取样式」，点击目标元素后点「复制为 CSS」或「复制规则」。",
                "粘贴选取样式", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OpenOverrides_Click(object sender, RoutedEventArgs e) => OpenOverrides("");

    private void OpenOverrides(string rule)
    {
        ShowCode();
        const string path = "effects/steam-overrides.css";
        if (!_docs.TryGetValue(path, out var doc))
        {
            AddDocument(path, "/* 在这里粘贴或修改 CSS 规则，Steam 原版样式文件保持不变。 */\n", true);
            doc = _docs[path];
        }
        FileList.SelectedItem = doc.Row;
        FileList.ScrollIntoView(doc.Row);
        if (rule.Length > 0) doc.Editor.AppendText("\n" + rule.Trim() + "\n");
        doc.Editor.CaretIndex = doc.Editor.Text.Length;
        doc.Editor.ScrollToEnd();
        doc.Editor.Focus();
        Status.Text = rule.Length > 0 ? "已将选中的属性添加到独立覆盖文件，按 Ctrl+S 保存。"
            : "在此按 Ctrl+V 粘贴从 Steam 选取的规则，然后修改属性值。";
    }

    private void AddDocument(string path, string text, bool isNew)
    {
        // Keep one editor per file so tab switches preserve selection, scroll position and undo.
        var editor = new TextBox { Style = (Style)FindResource("Code"), Text = text };
        var doc = new Document(path, editor) { Saved = isNew ? null : editor.Text };
        _docs.Add(path, doc);
        doc.Row.Tag = doc.Tab.Tag = doc;
        doc.Row.Content = doc.FileName;
        var header = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var close = new Button {
            Content = "×", Style = (Style)FindResource("FlatBtn"), Padding = new Thickness(4, 0, 4, 1),
            Margin = new Thickness(7, 0, 0, 0), ToolTip = "关闭标签，保留文件和未保存的修改"
        };
        close.Click += (_, _) =>
        {
            if (Tabs.Items.Count > 1) Tabs.Items.Remove(doc.Tab);
            else Status.Text = "已是最后一个标签。关闭标签不会停用文件。";
        };
        header.Children.Add(doc.Label);
        header.Children.Add(close);
        doc.Tab.Header = header;
        doc.Refresh();
        editor.TextChanged += (_, _) =>
        {
            doc.Refresh();
            Status.Text = IsLive ? (_syncing ? "已修改，保存后将同步到 Steam。" : "只读实机画面。开启上方「实时同步」后可查看修改效果。")
                : "本地预览会自动更新。";
            SchedulePreview();
        };
        editor.SelectionChanged += (_, _) => UpdatePosition(editor);
        FileList.Items.Add(doc.Row);
        if (isNew)
        {
            FileList.SelectedItem = doc.Row;
            FileList.ScrollIntoView(doc.Row);
            SchedulePreview();
        }
    }

    private void UpdatePosition(TextBox editor)
    {
        int row = editor.GetLineIndexFromCharacterIndex(editor.CaretIndex);
        if (row >= 0) CursorLocation.Text = $"行 {row + 1}    列 {editor.CaretIndex - editor.GetCharacterIndexFromLineIndex(row) + 1}";
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FileList.SelectedItem is not ListBoxItem { Tag: Document doc }) return;
        if (!Tabs.Items.Contains(doc.Tab)) Tabs.Items.Add(doc.Tab);
        Tabs.SelectedItem = doc.Tab;
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem is not TabItem { Tag: Document doc }) return;
        FileList.SelectedItem = doc.Row;
        Dispatcher.InvokeAsync(() =>
        {
            if (_closed || !CodePanel.IsVisible || Tabs.SelectedItem != doc.Tab) return;
            doc.Tab.BringIntoView();
            doc.Editor.Focus();
            UpdatePosition(doc.Editor);
        }, DispatcherPriority.Loaded);
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        ShowCode();
        Ext.Text = (string)((Button)sender).Tag;
        NewFileName.Text = Path.GetFileNameWithoutExtension(UniqueName(Ext.Text == ".css" ? "style" : "animation", Ext.Text));
        NewFileBar.Visibility = Visibility.Visible;
        NewFileName.Focus();
        NewFileName.SelectAll();
    }

    private void NewFileName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Create_Click(sender, e);
        if (e.Key == Key.Escape) Cancel_Click(sender, e);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => NewFileBar.Visibility = Visibility.Collapsed;

    private string UniqueName(string stem, string ext)
    {
        string path = $"effects/{stem}{ext}";
        for (int n = 2; _docs.ContainsKey(path) || Path.Exists(Path.Combine(_packDir, path)); n++)
            path = $"effects/{stem}-{n}{ext}";
        return path;
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        string name = NewFileName.Text.Trim();
        if (name.EndsWith(Ext.Text, StringComparison.OrdinalIgnoreCase)) name = name[..^Ext.Text.Length];
        if (string.IsNullOrWhiteSpace(name) || name.Length > 96 || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            Status.Text = "请输入有效的文件名，最多 96 个字符。";
            return;
        }
        string path = $"effects/{name}{Ext.Text}";
        if (_docs.ContainsKey(path) || File.Exists(Path.Combine(_packDir, path)))
        {
            Status.Text = $"「{path}」已存在，请换个名称。";
            return;
        }
        NewFileBar.Visibility = Visibility.Collapsed;
        AddDocument(path, "", true);
        Status.Text = $"已新建「{path}」。可以开始编写效果。";
    }

    private void Example_Click(object sender, RoutedEventArgs e)
    {
        NewFileBar.Visibility = Visibility.Collapsed;
        AddDocument(UniqueName("glow", ".css"), """
            /* 为壁纸叠加蓝紫渐变，光点只显示在独立效果层。 */
            html.smh-enabled #smh-bg-layer::before {
              content: "";
              position: absolute;
              inset: 0;
              background: linear-gradient(145deg, #36f9da55, transparent 55%, #8a62ef66);
            }
            .smh-effects .glow {
              position: absolute;
              border-radius: 50%;
              background: #b1fff3;
              box-shadow: 0 0 12px #4eeedd;
            }
            """, true);
        AddDocument(UniqueName("glow", ".js"), """
            // 调整数量和周期，观察右侧的光点变化。
            for (let i = 0; i < 34; i++) {
              const dot = document.createElement('i');
              dot.className = 'glow';
              const size = 2 + Math.random() * 4;
              dot.style.width = dot.style.height = size + 'px';
              dot.style.left = Math.random() * 100 + '%';
              document.body.append(dot);
              dot.animate([
                { transform: 'translateY(100vh)', opacity: 0 },
                { opacity: 0.85, offset: 0.5 },
                { transform: 'translateY(-10vh)', opacity: 0 }
              ], {
                delay: -Math.random() * 12000,
                duration: 6000 + Math.random() * 6000,
                iterations: Infinity
              });
            }
            """, true);
        Status.Text = "已添加渐变 CSS 和上浮光点 JS，按 Ctrl+S 保存两个文件。";
    }

    private void PickHelp_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(Window.GetWindow(this),
            "1. 商店 / 社区网页元素：\n" +
            "   启用方案 A（version.dll）并重开 Steam 后，在 Steam 主窗口顶部点「美化包 → 选取样式」，直接移到商店/社区页单击即可选取；复制后回这里点「粘贴选取样式」逐项修改。\n\n" +
            "2. 下拉菜单 / 悬停态（一点击就收起的元素）：\n" +
            "   开启「选取样式」后，先把鼠标停在目标元素上，直接按 F2 冻结捕获（不会触发点击关闭菜单）；要改悬停效果可在选择器末尾加 :hover。\n\n" +
            "3. 还是找不到 / 无法选中时：\n" +
            "   - 客户端界面：点顶部「原版样式」，按区域或关键词搜索 Steam 原版 CSS；\n" +
            "   - 商店 / 社区网页：点左侧「商店/社区模板」，直接编辑常用选择器（作用域前缀 html.smh-enabled.smh-store）；\n" +
            "   - 商店/社区背景透明：切回「外观设置」调低「右侧主内容暗度」即可看到壁纸透出。",
            "选取不到样式怎么办？",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void StoreTemplate_Click(object sender, RoutedEventArgs e)
    {
        ShowCode();
        NewFileBar.Visibility = Visibility.Collapsed;
        string path = UniqueName("store-community", ".css");
        AddDocument(path, """
            /* 商店与社区网页常用样式模板（仅方案 A / version.dll 生效）
             * 提示：商店/社区受浏览器跨域限制，所有规则均需以 html.smh-enabled.smh-store 开头。
             */

            /* 1. 页面背景与壁纸层（在「外观设置」里换图并调低主内容暗度即可看到透出） */
            html.smh-enabled.smh-store #smh-bg-layer {
              background-image: var(--smh-bg-main) !important;
            }
            html.smh-enabled.smh-store,
            html.smh-enabled.smh-store body,
            html.smh-enabled.smh-store .responsive_page_frame,
            html.smh-enabled.smh-store .responsive_page_content,
            html.smh-enabled.smh-store .home_page_body_ctn,
            html.smh-enabled.smh-store .home_page_content,
            html.smh-enabled.smh-store .page_background_holder {
              background: transparent !important;
              background-image: none !important;
            }

            /* 2. 顶部导航与页脚 */
            html.smh-enabled.smh-store #global_header,
            html.smh-enabled.smh-store .store_nav,
            html.smh-enabled.smh-store #footer {
              /* background: rgba(15, 23, 42, 0.72) !important; */
              /* backdrop-filter: blur(12px) !important; */
            }

            /* 3. 卡片、列表与创意工坊面板 */
            html.smh-enabled.smh-store .home_ctn,
            html.smh-enabled.smh-store .tab_item,
            html.smh-enabled.smh-store .apphub_Card,
            html.smh-enabled.smh-store .detailBox,
            html.smh-enabled.smh-store .panel {
              /* background: rgba(15, 23, 42, 0.65) !important; */
              /* border-radius: 6px !important; */
            }

            /* 4. 链接与悬停态（取消注释并修改颜色） */
            html.smh-enabled.smh-store a:hover {
              /* color: var(--smh-accent-hover) !important; */
            }
            """, true);
        Status.Text = $"已新建「{path}」。取消注释修改属性并按 Ctrl+S 保存（需方案 A 生效）。";
    }

    public bool SaveAll(bool automatic = false)
    {
        try
        {
            foreach (var doc in _docs.Values.Where(d => d.Dirty))
            {
                string file = Path.Combine(_packDir, doc.Path);
                if (File.Exists(file) && File.ReadAllText(file) != doc.Saved)
                {
                    AutoSave.IsChecked = false;
                    if (MessageBox.Show(Window.GetWindow(this), $"磁盘上的「{doc.Path}」已更改。要用编辑器中的内容覆盖吗？", "文件有外部修改",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                        return false;
                }
                EffectFiles.Save(_packDir, doc.Path, doc.Editor.Text);
                doc.Saved = doc.Editor.Text;
                doc.Refresh();
            }
            if (CodePanel.Visibility == Visibility.Visible)
                Status.Text = automatic
                    ? (_syncing ? "已自动保存，正在同步到 Steam。" : "已自动保存。")
                    : (_syncing ? "效果文件已保存，正在同步到 Steam。" : "效果文件已保存。开启实时同步后，Steam 将自动更新。");
            return true;
        }
        catch (Exception ex)
        {
            AutoSave.IsChecked = false;
            Status.Text = $"保存失败。{ex.Message}";
            return false;
        }
    }

    public bool ConfirmClose()
    {
        if (!_docs.Values.Any(d => d.Dirty)) return true;
        _delay.Stop();
        if (AutoSave.IsChecked == true) return SaveAll();
        var response = MessageBox.Show(Window.GetWindow(this), "要保存所有效果文件的修改吗？", "尚有未保存的文件",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return response == MessageBoxResult.No || (response == MessageBoxResult.Yes && SaveAll());
    }

    private void AutoSave_Checked(object sender, RoutedEventArgs e) => SchedulePreview();

    // Raised only for user clicks, so automatic unchecking after an error is not remembered.
    public event Action<bool>? AutoSaveToggled;
    private void AutoSave_Click(object sender, RoutedEventArgs e) => AutoSaveToggled?.Invoke(AutoSave.IsChecked == true);
    public void SetAutoSave(bool enabled) => AutoSave.IsChecked = enabled;
    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || ViewMode.SelectedIndex < 0) return;
        if (IsLive)
        {
            DropMirror();
            RefreshWindows(requestOpen: true);
        }
        else if (!_ready && !_startingMock) InitializeMock();
        else RenderPreview();
        if (_styles != null && StyleHost.Visibility == Visibility.Visible && StyleHost.Content == _styles)
        {
            BtnRefresh.IsEnabled = false;
            try { await _styles.ReloadAsync(); }
            finally { if (!_closed) BtnRefresh.IsEnabled = true; }
        }
    }
}
