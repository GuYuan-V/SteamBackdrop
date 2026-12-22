using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace SteamMhConfigTool;

public partial class StyleBrowserPane : System.Windows.Controls.UserControl, IDisposable
{
    private readonly string _steamDir;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(175) };
    private List<SteamStyleRule> _rules = [];
    private Dictionary<int, List<SteamStyleRule>> _navigation = [];
    private SteamPage? _page;
    private readonly List<(SteamDeclaration Original, CheckBox Include, TextBox Value)> _rows = [];
    private readonly Dictionary<SteamStyleRule, (bool Include, string Value)[]> _edits = [];
    private readonly Dictionary<SteamStyleRule, string> _inserted = [];
    private SteamStyleRule? _selected;
    private bool _initialized;
    private bool _disposed;
    private readonly bool _pasted;
    private readonly bool _singlePastedRule;
    private Task? _reading;

    public event Action<string>? InsertRequested;
    public event Action? BackRequested;
    public event Action<string?>? ShortcutChanged;
    internal event Action? NavigationLoaded;
    internal List<SteamStyleRule>? NavigationRules => _navigation.GetValueOrDefault(1);

    public StyleBrowserPane(string steamDir, string? pastedCss = null)
    {
        InitializeComponent();
        _steamDir = steamDir;
        SourcePath.ToolTip = Path.Combine(steamDir, "steamui", "css");
        if (pastedCss == null)
        {
            int index = 3; // Keep friends and chat beside the common-area prompt.
            foreach (var page in SteamPage.All)
                Shortcuts.Items.Insert(index++, new ComboBoxItem { Content = page.Title, Tag = page.Key });
        }
        if (pastedCss != null)
        {
            _pasted = true;
            if (pastedCss.Length > 512 * 1024)
                throw new InvalidDataException("内容过长。请在 Steam 里选择单个控件并点「复制为 CSS」。");
            _rules = SteamStyleReader.Parse(SteamStyleReader.PickerSource, pastedCss);
            if (_rules.Count == 0)
                throw new InvalidDataException("请先在 Steam 里点「美化包 → 选取样式」，选中控件后点「复制为 CSS」。");
            SourcePath.Text = "粘贴的规则 · 只读";
            SourcePath.ToolTip = "只修改想覆盖的属性，其余属性跟随 Steam。";
            Shortcuts.Visibility = Files.Visibility = Visibility.Collapsed;
            _singlePastedRule = _rules.Count == 1;
            if (_singlePastedRule)
            {
                ListColumn.MinWidth = 0;
                ListColumn.Width = DividerColumn.Width = new GridLength(0);
                RuleList.Visibility = Visibility.Collapsed;
                Placeholder.Text = "筛选当前规则中的属性名或原值";
                Query.ToolTip = "筛选属性不会取消已勾选的项目。";
            }
        }
        _delay.Tick += (_, _) => Search();
        Important.Click += (_, _) => UpdateSelection();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _delay.Stop();
        _lifetime.Cancel();
        _lifetime.Dispose();
        InsertRequested = null;
        BackRequested = null;
        ShortcutChanged = null;
        NavigationLoaded = null;
        Matches.SelectionChanged -= Matches_SelectionChanged;
        Matches.ItemsSource = null;
        _selected = null;
        Properties.Children.Clear();
        _rules.Clear();
        _navigation.Clear();
        _edits.Clear();
        _inserted.Clear();
        _rows.Clear();
    }

    private async void Pane_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized || _disposed) return;
        Query.Focus();
        await ReloadAsync();
    }

    public async Task ReloadAsync()
    {
        if (_disposed) return;
        _initialized = true;
        if (_pasted)
        {
            if (Files.Items.Count == 0)
            {
                Files.Items.Add("Steam 选取样式");
                Files.SelectedIndex = 0;
                Search();
            }
            return;
        }
        // A refresh during initial loading shares its read. Never race two directory snapshots.
        if (_reading is not { IsCompleted: false }) _reading = ReadSourceAsync();
        await _reading;
    }

    private async Task ReadSourceAsync()
    {
        var token = _lifetime.Token;
        SourcePath.Text = "正在读取样式…";
        try
        {
            var (loaded, navigation) = await Task.Run(() =>
            {
                var raw = SteamStyleReader.Read(_steamDir, token);
                var nav = SteamPage.All.DistinctBy(p => p.Tab).ToDictionary(p => p.Tab,
                    p => SteamNavigationStyles.ForTab(raw, p.Tab, p.TabName));
                return (raw, nav);
            }, token);
            if (token.IsCancellationRequested) return;
            if (loaded.Count == 0 && _rules.Count != 0)
                throw new InvalidDataException("本次没有读到任何 CSS 规则。");
            // Read the current controls after the await so changes made during loading survive.
            string? file = Files.SelectedIndex > 0 ? Files.SelectedItem as string : null;
            var selected = _selected;
            SaveSelection();
            ReuseUnchangedRules(loaded, navigation);
            _selected = null;
            Matches.ItemsSource = null;
            _rules = loaded;
            _navigation = navigation;
            Files.Items.Clear();
            Files.Items.Add("全部来源文件");
            foreach (string name in _rules.Select(r => r.FileName).Distinct()) Files.Items.Add(name);
            Files.SelectedIndex = file == null ? 0 : Math.Max(0, Files.Items.IndexOf(file));
            Search(selected);
            SourcePath.Text = $"原版只读 · {DateTime.Now:HH:mm:ss}";
            SourcePath.ToolTip = Path.Combine(_steamDir, "steamui", "css");
            NavigationLoaded?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_disposed) return;
            SourcePath.Text = "读取失败";
            SourcePath.ToolTip = ex.Message;
            if (_rules.Count == 0)
            {
                Count.Text = "无法读取 Steam 样式";
                Empty.Text = ex.Message;
                Empty.Visibility = Visibility.Visible;
            }
            else Hint.Text = "刷新失败，已保留原来的规则和修改。悬停在「读取失败」上查看原因。";
        }
    }

    private void ReuseUnchangedRules(List<SteamStyleRule> loaded, Dictionary<int, List<SteamStyleRule>> navigation)
    {
        // Only track touched rules, keeping identical duplicates in stylesheet order.
        var keys = _edits.Keys.Concat(_inserted.Keys).Select(r => r.SearchText).ToHashSet();
        if (_selected != null) keys.Add(_selected.SearchText);
        if (keys.Count == 0) return;
        var previous = _rules.Concat(_navigation.Values.SelectMany(group => group)).Where(r => keys.Contains(r.SearchText))
            .GroupBy(r => r.SearchText).ToDictionary(g => g.Key, g => new Queue<SteamStyleRule>(g));
        var retained = new HashSet<SteamStyleRule>();
        foreach (var group in navigation.Values.Append(loaded))
        {
            for (int i = 0; i < group.Count; i++)
            {
                var rule = group[i];
                if (!previous.TryGetValue(rule.SearchText, out var matches) || !matches.TryDequeue(out var old)) continue;
                if (old.FileName != rule.FileName || !old.Scopes.SequenceEqual(rule.Scopes) ||
                    !old.Declarations.SequenceEqual(rule.Declarations)) continue;
                group[i] = old;
                retained.Add(old);
            }
        }
        foreach (var old in _edits.Keys.Except(retained).ToArray()) _edits.Remove(old);
        foreach (var old in _inserted.Keys.Except(retained).ToArray()) _inserted.Remove(old);
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        if (_page == null && sender == Query && Shortcuts.SelectedItem is ComboBoxItem { Tag: string term } && term != Query.Text)
            Shortcuts.SelectedIndex = 0;
        if (_rules.Count == 0) return;
        _delay.Stop();
        _delay.Start();
    }

    internal void SelectPage(SteamPage? page)
    {
        if (_disposed || _pasted || _page == page) return;
        Shortcuts.SelectedItem = Shortcuts.Items.OfType<ComboBoxItem>().First(i => (string?)i.Tag == page?.Key);
    }

    private void Shortcut_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_disposed || Query == null) return;
        string? term = (Shortcuts.SelectedItem as ComboBoxItem)?.Tag as string;
        bool wasPage = _page != null;
        _page = SteamPage.Find(term);
        Placeholder.Text = _page == null ? "查找类名、选择器、属性、值或文件" : $"在「{_page.Title}」相关规则中搜索";
        PageScope.Visibility = _page == null ? Visibility.Collapsed : Visibility.Visible;
        if (_page != null)
            PageScope.Text = _page.IsWeb
                ? $"可改客户端「{_page.TabName}」导航项和相关控件。内嵌网页正文仅供预览。"
                : $"显示「{_page.TabName}」导航项和{_page.Title}相关控件。";
        if (term != null)
        {
            Query.Text = _page == null ? term : "";
            if (Files.Items.Count != 0) Files.SelectedIndex = 0;
            Search();
        }
        else if (wasPage || (e.RemovedItems.Count > 0 && e.RemovedItems[0] is ComboBoxItem { Tag: string old } && Query.Text == old))
        {
            // Selecting "常用区域" clears the preset. Typing a custom query must keep that text.
            Query.Clear();
            Search();
        }
        ShortcutChanged?.Invoke(term);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        Shortcuts.SelectedIndex = 0;
        Query.Clear();
        if (Files.Items.Count != 0) Files.SelectedIndex = 0;
        Search();
        Query.Focus();
    }

    private void Search(SteamStyleRule? preferred = null)
    {
        _delay.Stop();
        if (_disposed || Files.Items.Count == 0) return;
        string? file = Files.SelectedIndex > 0 ? Files.SelectedItem as string : null;
        string search = Query.Text.Trim();
        // A copied class attribute often contains multiple utility classes from unrelated rules.
        var attribute = Regex.Match(search, """\bclass(?:Name)?\s*=\s*["']([^"']+)["']""", RegexOptions.IgnoreCase);
        string[] terms = (attribute.Success ? attribute.Groups[1].Value : search)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (_singlePastedRule)
        {
            if (_selected == null)
            {
                Matches.ItemsSource = _rules;
                Matches.SelectedIndex = 0;
            }
            int visible = 0;
            for (int i = 0; i < _rows.Count; i++)
            {
                var prop = _rows[i].Original;
                bool show = terms.All(t => prop.Name.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                    prop.Value.Contains(t, StringComparison.OrdinalIgnoreCase));
                Properties.Children[i].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show) visible++;
            }
            SourceFile.Text = $"{visible} / {_rows.Count} 项属性";
            Scroller.ScrollToTop();
            return;
        }
        bool Contains(SteamStyleRule rule, string term) => rule.SearchText.Contains(term, StringComparison.OrdinalIgnoreCase);
        IEnumerable<SteamStyleRule> scope = _rules;
        if (_page is { } page)
        {
            var controls = _rules.Where(r => page.Terms.Any(t => Contains(r, t)));
            scope = (_navigation.GetValueOrDefault(page.Tab) ?? []).Concat(controls);
        }
        if (file != null) scope = scope.Where(rule => rule.FileName == file);
        var matches = scope.Where(rule => terms.All(term => Contains(rule, term))).ToList();
        if (matches.Count == 0 && terms.Length > 1)
            matches = scope.Where(rule => terms.Any(term =>
                rule.Selector.Contains("." + term.TrimStart('.'), StringComparison.OrdinalIgnoreCase))).ToList();
        if (terms.Length > 0)
            matches = matches.OrderByDescending(rule => rule.Selector.Equals(search, StringComparison.OrdinalIgnoreCase) ||
                rule.Selector.Equals("." + search, StringComparison.OrdinalIgnoreCase)).ToList();

        Count.Text = _page == null ? $"规则   {matches.Count:N0} / {_rules.Count:N0}" : $"{_page.Title}   {matches.Count:N0} 条";
        Empty.Text = _rules.Count == 0 ? "此目录没有可用的 CSS 规则。" : "没有匹配的规则，请换个关键词。";
        if (_page != null && terms.Length == 0 && file == null && _rules.Count != 0)
            Empty.Text = "当前客户端没有识别到相关规则。可用「美化包 → 选取样式」点选客户端控件。";
        Empty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Matches.ItemsSource = matches;
        if (matches.Count == 0) return;
        int index = preferred == null ? 0 : matches.IndexOf(preferred);
        if (index < 0 && preferred != null)
        {
            // When Steam changed the declarations, show the new rule without importing stale edits.
            index = matches.FindIndex(r => r.FileName == preferred.FileName && r.Scopes.SequenceEqual(preferred.Scopes));
        }
        Matches.SelectedIndex = Math.Max(0, index);
        Matches.ScrollIntoView(Matches.SelectedItem);
    }

    private void Matches_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SaveSelection();
        _selected = Matches.SelectedItem as SteamStyleRule;
        ShowSelection();
    }

    private void SaveSelection()
    {
        if (_selected != null && _rows.Any(row => row.Include.IsChecked == true || row.Value.Text != row.Original.Value))
            _edits[_selected] = _rows.Select(row => (row.Include.IsChecked == true, row.Value.Text)).ToArray();
        else if (_selected != null) _edits.Remove(_selected);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_selected != null) _edits.Remove(_selected);
        ShowSelection();
        if (_singlePastedRule) Search();
    }

    private void ShowSelection()
    {
        _rows.Clear();
        Properties.Children.Clear();
        Scroller.ScrollToTop();
        Original.Text = _selected?.Format(_selected.Declarations, false, false) ?? "";
        Original.ScrollToHome();
        SourceFile.Text = _selected?.FileName ?? "";
        if (_selected != null)
        {
            const int MaxImmediateRows = 120;
            _edits.TryGetValue(_selected, out var edits);
            int total = _selected.Declarations.Length;
            int limit = _singlePastedRule || total <= MaxImmediateRows ? total : MaxImmediateRows;
            for (int i = 0; i < limit; i++)
            {
                AddDeclarationRow(i, _selected.Declarations[i], edits);
            }
            if (total > limit)
            {
                var moreBtn = new System.Windows.Controls.Button
                {
                    Content = $"仅显示前 {limit} 项（共 {total} 项），点此展开全部",
                    Style = (Style)FindResource("FlatBtn"),
                    Margin = new Thickness(0, 6, 4, 4),
                    Padding = new Thickness(8, 4, 8, 4)
                };
                moreBtn.Click += (_, _) =>
                {
                    Properties.Children.Remove(moreBtn);
                    for (int i = limit; i < total; i++)
                        AddDeclarationRow(i, _selected.Declarations[i], edits);
                };
                Properties.Children.Add(moreBtn);
            }
        }
        UpdateSelection();
    }

    private void AddDeclarationRow(int i, SteamDeclaration prop, (bool Include, string Value)[]? edits)
    {
        var row = new Grid { Margin = new Thickness(0, 1, 4, 2) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(0.45, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(0.55, GridUnitType.Star) });
        var check = new CheckBox {
            Content = new TextBlock { Text = prop.Name, TextTrimming = TextTrimming.CharacterEllipsis },
            IsChecked = edits?[i].Include == true, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0), ToolTip = prop.Name
        };
        var input = new TextBox { Text = edits?[i].Value ?? prop.Value, ToolTip = $"原值  {prop.Value}", Padding = new Thickness(5, 3, 5, 3) };
        _rows.Add((prop, check, input));
        check.Checked += (_, _) => UpdateSelection();
        check.Unchecked += (_, _) => UpdateSelection();
        input.TextChanged += (_, _) => { check.IsChecked = true; UpdateSelection(); };
        Grid.SetColumn(input, 1);
        row.Children.Add(check);
        row.Children.Add(input);
        Properties.Children.Add(row);
    }

    private void UpdateSelection()
    {
        int count = _rows.Count(row => row.Include.IsChecked == true);
        bool valid = _rows.All(row => row.Include.IsChecked != true || !string.IsNullOrWhiteSpace(row.Value.Text));
        Insert.IsEnabled = count > 0 && valid;
        Hint.Text = !valid ? "请填写选中属性的新值。" : count == 0
            ? "修改时自动勾选，点击插入后才会写入草稿。"
            : _selected != null && _inserted.TryGetValue(_selected, out var inserted) && inserted == CurrentCss()
                ? $"已插入本条规则的 {count} 项属性。"
                : $"已选 {count} 项，点「插入覆盖规则」才会写入草稿。";
    }

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (_disposed || !Insert.IsEnabled || _selected == null || InsertRequested == null) return;
        var rule = _selected;
        string css = CurrentCss();
        InsertRequested.Invoke(css);
        if (_disposed) return;
        _inserted[rule] = css;
        UpdateSelection();
    }

    private string CurrentCss()
    {
        var selected = _rows.Where(row => row.Include.IsChecked == true)
            .Select(row => new SteamDeclaration(row.Original.Name, row.Value.Text));
        return _selected!.Format(selected, true, Important.IsChecked == true);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();
}
