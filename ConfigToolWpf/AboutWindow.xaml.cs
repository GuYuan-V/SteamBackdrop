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
    private readonly string? _steamDir;
    private readonly string? _packageDir;
    private ReleaseInfo? _availableUpdate;
    private bool _checking;
    private bool _downloading;
    private bool _closed;
    private CancellationTokenSource? _updateCts;

    public bool UpgradeLaunched { get; private set; }
    public string? DownloadedInstallerPath { get; private set; }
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

    public AboutWindow(ReleaseInfo? knownUpdate = null, Func<bool>? beforeUpgradeClose = null, bool showUpdater = true, string? steamDir = null, string? packageDir = null)
    {
        InitializeComponent();
        _availableUpdate = knownUpdate;
        _beforeUpgradeClose = beforeUpgradeClose;
        _steamDir = steamDir;
        _packageDir = packageDir;
        Closing += (_, _) =>
        {
            _closed = true;
            _updateCts?.Cancel();
        };

        string current = AppUpdater.CurrentVersion().ToString(3);
        string buildStamp = "";
        try
        {
            if (!string.IsNullOrEmpty(Environment.ProcessPath) && File.Exists(Environment.ProcessPath))
                buildStamp = $" ({File.GetLastWriteTime(Environment.ProcessPath):yyyy-MM-dd HH:mm})";
        }
        catch { }
        TxtVersion.Text = current + buildStamp;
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
        catch (Exception ex)
        {
            AppLogger.Warn("UI", $"Failed to open link {e.Uri.AbsoluteUri}", ex);
        }
        e.Handled = true;
    }

    private void LnkAppLog_Click(object sender, RoutedEventArgs e)
    {
        AppLogger.Info("UI", "Open app log folder");
        AppLogger.OpenAppLogFolder();
    }

    private void LnkSteamLog_Click(object sender, RoutedEventArgs e)
    {
        string dir = !string.IsNullOrWhiteSpace(_steamDir)
            ? _steamDir!
            : ModePatchManager.DetectSteamDir(AppContext.BaseDirectory);
        AppLogger.Info("UI", $"Open Steam log requested steamDir={dir}");
        if (!AppLogger.OpenSteamLog(dir))
        {
            System.Windows.MessageBox.Show(this,
                "未找到方案 A（version.dll）的磁盘日志文件（steamui\\steam_mh_static\\steam_mh.log）。\n\n" +
                "若使用方案 B 或想看实时加载日志，可在 Steam 顶部点击「美化包 → 日志」。",
                "未找到 Steam 日志文件", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void LnkExportLogs_Click(object sender, RoutedEventArgs e)
    {
        string dir = !string.IsNullOrWhiteSpace(_steamDir)
            ? _steamDir!
            : ModePatchManager.DetectSteamDir(AppContext.BaseDirectory);
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出诊断日志包",
            Filter = "ZIP 诊断日志包 (*.zip)|*.zip",
            DefaultExt = ".zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            FileName = AppLogger.DefaultDiagnosticZipName()
        };
        if (dlg.ShowDialog(this) != true) return;

        LnkExportLogs.IsEnabled = false;
        try
        {
            var res = await AppLogger.ExportDiagnosticZipAsync(
                dlg.FileName, dir, packageDir: _packageDir, sourceLabel: "AboutWindow");
            string liveNote = res.IncludedLiveSteamJs ? "已包含 Steam 实时 JS 日志" : "未连上运行中的 Steam（已导出全部本地日志）";
            if (System.Windows.MessageBox.Show(this,
                $"诊断日志包已导出：\n{res.ZipPath}\n\n共打包 {res.FileCount} 个文件（{liveNote}）。\n\n是否在资源管理器中打开所在位置？",
                "导出日志完成", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes) == MessageBoxResult.Yes)
            {
                AppLogger.RevealFileInExplorer(res.ZipPath);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("UI", "LnkExportLogs_Click failed", ex);
            System.Windows.MessageBox.Show(this, $"导出诊断日志包失败：{ex.Message}", "导出失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            LnkExportLogs.IsEnabled = true;
        }
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_downloading)
        {
            _updateCts?.Cancel();
            BtnCheckUpdate.IsEnabled = false;
            TxtUpdateStatus.Text = "正在取消下载…";
            return;
        }
        if (_checking) return;
        _checking = true;
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;
        BtnCheckUpdate.IsEnabled = false;
        TxtUpdateStatus.Text = "正在检查更新…";
        bool downloadDone = false;

        try
        {
            var res = (_availableUpdate != null && !string.IsNullOrWhiteSpace(_availableUpdate.Notes))
                ? new UpdateCheckResult(AppUpdater.CurrentVersion(), _availableUpdate, _availableUpdate.Version > AppUpdater.CurrentVersion())
                : await AppUpdater.CheckAsync(ct: ct);
            if (_closed || ct.IsCancellationRequested) return;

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
            if (answer != MessageBoxResult.Yes || _closed) return;

            if (_beforeUpgradeClose != null && !_beforeUpgradeClose())
            {
                TxtUpdateStatus.Text = "保存未完成，已取消更新。";
                return;
            }

            _downloading = true;
            BtnCheckUpdate.Content = "取消下载";
            BtnCheckUpdate.IsEnabled = true;
            TxtUpdateStatus.Text = $"正在下载 v{latest.Version.ToString(3)}…";
            long lastUiTicks = 0;
            var detailProgress = new Progress<DownloadProgress>(p =>
            {
                if (downloadDone || _closed || ct.IsCancellationRequested) return;
                long now = Environment.TickCount64;
                if (p.Percent < 100 && now - lastUiTicks < 150) return;
                lastUiTicks = now;
                double gotMb = p.BytesReceived / (1024.0 * 1024.0);
                TxtUpdateStatus.Text = p.TotalBytes > 0
                    ? $"正在下载 v{latest.Version.ToString(3)}… {gotMb:F1} / {p.TotalBytes / (1024.0 * 1024.0):F1} MB ({p.Percent:0}%)"
                    : $"正在下载 v{latest.Version.ToString(3)}… {gotMb:F1} MB";
            });
            string downloadDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SteamBackdrop", "updates");
            string installerPath = await AppUpdater.DownloadAndVerifyAsync(
                latest, downloadDir, progress: null, ct: ct, detailProgress: detailProgress,
                stageChanged: msg =>
                {
                    if (!downloadDone && !_closed && !ct.IsCancellationRequested)
                        Dispatcher.InvokeAsync(() => { if (!downloadDone && !_closed) TxtUpdateStatus.Text = msg; });
                });
            downloadDone = true;
            if (_closed || ct.IsCancellationRequested) return;

            TxtUpdateStatus.Text = "下载并校验完成，正在启动安装程序…";
            DownloadedInstallerPath = installerPath;
            UpgradeLaunched = true;
            if (_beforeUpgradeClose == null)
                Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            Close();
        }
        catch (OperationCanceledException)
        {
            downloadDone = true;
            if (!_closed)
            {
                TxtUpdateStatus.Text = "已取消下载（已保留断点，下次可继续）。";
            }
        }
        catch (Exception ex)
        {
            downloadDone = true;
            AppLogger.Error("Updater", "Update check/download failed", ex);
            if (_closed) return;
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
            downloadDone = true;
            _downloading = false;
            _checking = false;
            if (!_closed)
            {
                BtnCheckUpdate.Content = _availableUpdate != null && _availableUpdate.Version > AppUpdater.CurrentVersion()
                    ? $"↑  更新至 v{_availableUpdate.Version.ToString(3)}"
                    : "↑  检查更新";
                BtnCheckUpdate.IsEnabled = true;
            }
        }
    }
}
