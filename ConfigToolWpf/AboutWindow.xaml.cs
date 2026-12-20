using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;

namespace SteamMhConfigTool;

public partial class AboutWindow : Window
{
    private readonly Func<bool>? _beforeUpgradeClose;
    private ReleaseInfo? _availableUpdate;
    private bool _checking;

    public bool UpgradeLaunched { get; private set; }
    public ReleaseInfo? AvailableUpdate => _availableUpdate;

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

    public AboutWindow(ReleaseInfo? knownUpdate = null, Func<bool>? beforeUpgradeClose = null, bool showUpdater = true)
    {
        InitializeComponent();
        _availableUpdate = knownUpdate;
        _beforeUpgradeClose = beforeUpgradeClose;

        string current = AppUpdater.CurrentVersion().ToString(3);
        TxtVersion.Text = current;
        ImgWechat.Source = LoadEmbeddedImage("Backdrop.sponsor_wechat.png");
        ImgAlipay.Source = LoadEmbeddedImage("Backdrop.sponsor_alipay.png");

        if (!showUpdater)
        {
            VersionPanel.Visibility = Visibility.Collapsed;
            BtnCheckUpdate.Visibility = Visibility.Collapsed;
            TxtUpdateStatus.Visibility = Visibility.Collapsed;
            TxtAboutTagline.Visibility = Visibility.Visible;
            return;
        }

        if (_availableUpdate != null && _availableUpdate.Version > AppUpdater.CurrentVersion())
        {
            BtnCheckUpdate.Content = $"↑  更新至 v{_availableUpdate.Version.ToString(3)}";
            TxtUpdateStatus.Text = $"发现新版本 v{_availableUpdate.Version.ToString(3)}（当前 v{current}）。";
        }
    }

    internal static BitmapImage? LoadEmbeddedImage(string resourceName)
    {
        using var stream = typeof(AboutWindow).Assembly.GetManifestResourceStream(resourceName);
        if (stream == null) return null;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = stream;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch { }
        e.Handled = true;
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_checking) return;
        _checking = true;
        BtnCheckUpdate.IsEnabled = false;
        TxtUpdateStatus.Text = "正在检查更新…";

        try
        {
            var res = _availableUpdate != null
                ? new UpdateCheckResult(AppUpdater.CurrentVersion(), _availableUpdate, _availableUpdate.Version > AppUpdater.CurrentVersion())
                : await AppUpdater.CheckAsync();

            if (!res.HasUpdate || res.Latest == null)
            {
                _availableUpdate = null;
                BtnCheckUpdate.Content = "↑  检查更新";
                TxtUpdateStatus.Text = $"当前已是最新版本 v{res.CurrentVersion.ToString(3)}。";
                return;
            }

            var latest = res.Latest;
            _availableUpdate = latest;
            BtnCheckUpdate.Content = $"↑  更新至 v{latest.Version.ToString(3)}";
            TxtUpdateStatus.Text = $"发现新版本 v{latest.Version.ToString(3)}（当前 v{res.CurrentVersion.ToString(3)}）。";

            string notes = string.IsNullOrWhiteSpace(latest.Notes) ? "（详见 GitHub Releases 页面）" : latest.Notes.Trim();
            if (notes.Length > 700) notes = notes[..700] + "\n…";
            var answer = System.Windows.MessageBox.Show(this,
                $"发现新版本：v{latest.Version.ToString(3)}（当前 v{res.CurrentVersion.ToString(3)}）\n\n" +
                $"{notes}\n\n" +
                "是否立即下载安装包、校验 SHA-256 并启动升级？（草稿和已导入美化包会保留）",
                "发现新版本", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes) return;

            if (_beforeUpgradeClose != null && !_beforeUpgradeClose()) return;

            TxtUpdateStatus.Text = $"正在下载 v{latest.Version.ToString(3)}…";
            var progress = new Progress<double>(pct =>
                Dispatcher.InvokeAsync(() => TxtUpdateStatus.Text = $"正在下载 v{latest.Version.ToString(3)}… {pct:0}%"));
            string downloadDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SteamBackdrop", "updates");
            string installerPath = await AppUpdater.DownloadAndVerifyAsync(latest, downloadDir, progress);
            TxtUpdateStatus.Text = "下载并校验完成，正在启动安装程序…";
            Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            UpgradeLaunched = true;
            Close();
        }
        catch (Exception ex)
        {
            TxtUpdateStatus.Text = $"检查/下载更新失败：{ex.Message}";
            if (System.Windows.MessageBox.Show(this,
                $"在线更新失败：{ex.Message}\n\n是否打开 GitHub Releases 页面手动下载？",
                "更新失败", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                try
                {
                    string url = _availableUpdate?.ReleaseUrl ?? AppUpdater.LatestReleasePageUrl;
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch { }
            }
        }
        finally
        {
            _checking = false;
            BtnCheckUpdate.IsEnabled = true;
        }
    }
}
