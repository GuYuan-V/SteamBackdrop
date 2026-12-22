using System.Windows;
using CheckBox = System.Windows.Controls.CheckBox;

namespace SteamMhConfigTool;

public partial class ExportWindow : Window
{
    public bool IncludeEntry => Entry.IsChecked == true;
    public bool IncludeInstaller => Installer.IsChecked == true;
    private void Entry_Click(object sender, RoutedEventArgs e) =>
        FormatHint.Text = IncludeEntry
            ? @"包含 steamui\index.html。仅用于同版本 Steam，复制前先退出并备份原页面。覆盖后会修改 Steam 入口文件。"
            : IncludeInstaller
                ? @"默认仅导出 steamui\steam_mh_static，推荐运行「美化包安装器.exe」合并导入（不会覆盖已有主题）。"
                : @"仅导出 steamui\steam_mh_static 与安装说明.txt（未附带安装器），请按说明手动合并或使用制作器「快速导入 Steam」。";
    public string[] SelectedPacks => Choices.Children.OfType<CheckBox>()
        .Where(box => box.IsChecked == true).Select(box => (string)box.Tag).ToArray();

    public ExportWindow(IEnumerable<string> names, string current)
    {
        InitializeComponent();
        foreach (var name in names.OrderByDescending(name => name == current))
        {
            bool primary = name == current;
            var box = new CheckBox {
                Tag = name,
                Content = new System.Windows.Controls.TextBlock
                {
                    Text = primary ? $"{name}    ·    默认" : name,
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                ToolTip = name, IsChecked = primary, IsEnabled = !primary, Margin = new Thickness(0, 6, 0, 6)
            };
            box.Click += (_, _) => UpdateCount();
            Choices.Children.Add(box);
        }
        UpdateCount();
    }

    private void UpdateCount() => Confirm.Content = $"选择导出位置…（{SelectedPacks.Length} 款）";

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var box in Choices.Children.OfType<CheckBox>()) box.IsChecked = true;
        UpdateCount();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
