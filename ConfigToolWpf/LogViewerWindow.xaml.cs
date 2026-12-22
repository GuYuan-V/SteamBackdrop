using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace SteamMhConfigTool;

public partial class LogViewerWindow : Window
{
    private const int MaxTailBytes = 256 * 1024;
    private readonly string _steamDir;
    private readonly string _logDir;
    private bool _isInitializing = true;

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

    public LogViewerWindow(string? steamDir = null, string? overrideLogDir = null, string initialSource = "app")
    {
        InitializeComponent();
        _steamDir = !string.IsNullOrWhiteSpace(steamDir)
            ? steamDir!
            : ModePatchManager.DetectSteamDir(AppContext.BaseDirectory);
        _logDir = string.IsNullOrWhiteSpace(overrideLogDir) ? AppLogger.LogDir : overrideLogDir!;

        SelectSourceTag(initialSource);
        _isInitializing = false;
        LoadSelectedSourceSync();
    }

    private void SelectSourceTag(string tag)
    {
        for (int i = 0; i < CmbLogSource.Items.Count; i++)
        {
            if (CmbLogSource.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                CmbLogSource.SelectedIndex = i;
                return;
            }
        }
        CmbLogSource.SelectedIndex = 0;
    }

    private string CurrentTag()
        => (CmbLogSource.SelectedItem as ComboBoxItem)?.Tag as string ?? "app";

    internal static (string Content, long FileBytes, bool Truncated) ReadTailUtf8(string path, int maxBytes = MaxTailBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long total = fs.Length;
        bool truncated = total > maxBytes;
        int toRead = (int)Math.Min(total, maxBytes);
        if (truncated)
            fs.Seek(total - toRead, SeekOrigin.Begin);
        byte[] buf = new byte[toRead];
        int offset = 0;
        while (offset < toRead)
        {
            int n = fs.Read(buf, offset, toRead - offset);
            if (n <= 0) break;
            offset += n;
        }
        string text = Encoding.UTF8.GetString(buf, 0, offset);
        if (truncated)
        {
            int nl = text.IndexOf('\n');
            if (nl >= 0 && nl + 1 < text.Length) text = text[(nl + 1)..];
            text = "…（仅显示最后 256 KB，完整内容请点「打开目录」查看）\n" + text;
        }
        return (text, total, truncated);
    }

    private void LoadSelectedSourceSync()
    {
        string tag = CurrentTag();
        if (tag == "steam_js")
        {
            _ = LoadLiveSteamJsAsync();
            return;
        }
        ApplyFileSource(tag);
    }

    private void ApplyFileSource(string tag)
    {
        string path;
        string emptyHint;
        switch (tag)
        {
            case "installer":
                path = Path.Combine(_logDir, "installer.log");
                emptyHint = "尚未使用「美化包安装器.exe」，暂无安装器日志。\n" +
                            $"预期位置：{path}";
                break;
            case "steam_disk":
                path = AppLogger.FindSteamLogPath(_steamDir);
                emptyHint = "未找到方案 A（version.dll）的磁盘日志文件。\n" +
                            "预期位置：<Steam目录>\\steamui\\steam_mh_static\\steam_mh.log 或 <Steam目录>\\steam_mh\\steam_mh.log\n" +
                            "若使用方案 B 或想看实时加载日志，可在来源中选择「Steam 实时 JS 日志」或在 Steam 顶部点击「美化包 → 日志」。";
                break;
            default:
                path = Path.Combine(_logDir, "app.log");
                emptyHint = $"暂无软件日志文件。\n预期位置：{path}";
                break;
        }

        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            TxtLogPath.Text = string.IsNullOrEmpty(path) ? "未检测到 Steam 磁盘日志" : path;
            TxtLogContent.Text = emptyHint;
            TxtStatus.Text = "文件不存在或尚未生成。";
            return;
        }

        try
        {
            var (content, bytes, truncated) = ReadTailUtf8(path);
            TxtLogPath.Text = path;
            TxtLogContent.Text = string.IsNullOrEmpty(content) ? "（日志文件为空）" : content;
            TxtLogContent.ScrollToEnd();
            var mtime = File.GetLastWriteTime(path);
            TxtStatus.Text = $"大小：{FormatBytes(bytes)}  ·  更新：{mtime:yyyy-MM-dd HH:mm:ss}" +
                             (truncated ? "  ·  已截取尾部 256 KB" : "");
        }
        catch (Exception ex)
        {
            TxtLogPath.Text = path;
            TxtLogContent.Text = $"读取日志失败：{ex.Message}";
            TxtStatus.Text = "读取失败。";
        }
    }

    private int _liveLogSeq;

    private async Task LoadLiveSteamJsAsync()
    {
        int seq = ++_liveLogSeq;
        TxtLogPath.Text = "正在从运行中的 Steam SharedJSContext 读取实时日志…";
        TxtLogContent.Text = "";
        TxtStatus.Text = "正在连接 Steam…";
        BtnRefresh.IsEnabled = false;
        BtnClear.IsEnabled = false;
        try
        {
            string? text = await SteamLivePreviewClient.TryCollectRuntimeLogsAsync(_steamDir);
            if (seq != _liveLogSeq || CurrentTag() != "steam_js") return;
            if (string.IsNullOrWhiteSpace(text))
            {
                TxtLogPath.Text = "Steam 调试端口未响应或未运行";
                TxtLogContent.Text = "未连接到运行中的 Steam 调试端口，暂无实时 JS 日志。\n" +
                                     "也可直接在 Steam 主窗口顶部点击「美化包 → 日志」查看。";
                TxtStatus.Text = "未获取到实时日志。";
            }
            else
            {
                TxtLogPath.Text = $"已实时采集自 Steam SharedJSContext（{_steamDir}）";
                TxtLogContent.Text = text;
                TxtLogContent.ScrollToEnd();
                TxtStatus.Text = $"已拉取实时 JS 日志（{text.Length} 字符，{DateTime.Now:HH:mm:ss}）。";
            }
        }
        catch (Exception ex)
        {
            if (seq != _liveLogSeq || CurrentTag() != "steam_js") return;
            TxtLogPath.Text = "实时采集失败";
            TxtLogContent.Text = $"采集 Steam 实时 JS 日志失败：{ex.Message}";
            TxtStatus.Text = "采集失败。";
        }
        finally
        {
            if (seq == _liveLogSeq)
            {
                BtnRefresh.IsEnabled = true;
                BtnClear.IsEnabled = true;
            }
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.00} MB";
    }

    private void CmbLogSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        LoadSelectedSourceSync();
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => LoadSelectedSourceSync();

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(TxtLogContent.Text ?? "");
            TxtStatus.Text = "已复制当前日志内容到剪贴板。";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"复制失败：{ex.Message}";
        }
    }

    private async void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        string tag = CurrentTag();
        string label = tag switch
        {
            "installer" => "安装器日志 (installer.log)",
            "steam_disk" => "Steam 磁盘日志 (steam_mh.log)",
            "steam_js" => "Steam 实时 JS 日志",
            _ => "软件日志 (app.log)"
        };
        var confirm = System.Windows.MessageBox.Show(
            this,
            $"确定要清空「{label}」吗？\n此操作不可撤销。",
            "清空日志",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        if (tag == "steam_js")
        {
            BtnClear.IsEnabled = false;
            try
            {
                bool ok = await SteamLivePreviewClient.TryClearRuntimeLogsAsync(_steamDir);
                await LoadLiveSteamJsAsync();
                TxtStatus.Text = ok ? "已清空 Steam 实时 JS 日志。" : "未连接到运行中的 Steam，无法清空实时 JS 日志。";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = $"清空实时 JS 日志失败：{ex.Message}";
            }
            finally
            {
                BtnClear.IsEnabled = true;
            }
            return;
        }

        try
        {
            if (tag == "steam_disk")
            {
                bool cleared = AppLogger.ClearSteamLog(_steamDir);
                ApplyFileSource(tag);
                TxtStatus.Text = cleared ? "已清空 Steam 磁盘日志。" : "暂无可清空的 Steam 磁盘日志。";
            }
            else
            {
                string fileName = tag == "installer" ? "installer.log" : "app.log";
                bool cleared = AppLogger.ClearLogFile(_logDir, fileName);
                ApplyFileSource(tag);
                TxtStatus.Text = cleared ? $"已清空 {label}。" : "暂无可清空的日志文件。";
            }
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"清空失败：{ex.Message}";
        }
    }

    private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
    {
        string tag = CurrentTag();
        if (tag == "steam_disk")
        {
            string steamLog = AppLogger.FindSteamLogPath(_steamDir);
            if (!string.IsNullOrEmpty(steamLog))
            {
                AppLogger.RevealFileInExplorer(steamLog);
                return;
            }
            TxtStatus.Text = "未找到方案 A 的 Steam 磁盘日志文件。";
            return;
        }
        string targetFile = Path.Combine(_logDir, tag == "installer" ? "installer.log" : "app.log");
        if (File.Exists(targetFile))
        {
            AppLogger.RevealFileInExplorer(targetFile);
            return;
        }
        try
        {
            Directory.CreateDirectory(_logDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = _logDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"打开日志目录失败：{ex.Message}";
        }
    }

    private async void BtnExportZip_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出诊断日志包",
            Filter = "ZIP 诊断日志包 (*.zip)|*.zip",
            DefaultExt = ".zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            FileName = AppLogger.DefaultDiagnosticZipName()
        };
        if (dlg.ShowDialog(this) != true) return;

        BtnExportZip.IsEnabled = false;
        TxtStatus.Text = "正在导出诊断日志包…";
        try
        {
            var res = await AppLogger.ExportDiagnosticZipAsync(
                dlg.FileName, _steamDir, packageDir: null, sourceLabel: "LogViewer", overrideLogDir: _logDir);
            string liveNote = res.IncludedLiveSteamJs ? "已包含 Steam 实时 JS 日志" : "未连上运行中的 Steam（已导出全部本地日志）";
            TxtStatus.Text = $"已导出诊断日志包：{res.ZipPath}（{res.FileCount} 个文件）。";
            if (System.Windows.MessageBox.Show(this,
                $"诊断日志包已导出：\n{res.ZipPath}\n\n共打包 {res.FileCount} 个文件（{liveNote}）。\n\n是否在资源管理器中打开所在位置？",
                "导出日志完成", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes) == MessageBoxResult.Yes)
            {
                AppLogger.RevealFileInExplorer(res.ZipPath);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("LogViewer", "BtnExportZip_Click failed", ex);
            TxtStatus.Text = $"导出失败：{ex.Message}";
            System.Windows.MessageBox.Show(this, $"导出诊断日志包失败：{ex.Message}", "导出失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            BtnExportZip.IsEnabled = true;
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
