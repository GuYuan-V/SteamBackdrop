using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MessageBox = System.Windows.MessageBox;

namespace SteamMhConfigTool;

public partial class UninstallWindow : Window
{
    private readonly string _steamDir;
    private readonly string _workspace;
    private readonly string? _preselectPack;
    private SteamUninstall? _installation;
    private bool _busy;

    public UninstallWindow(string steamDir, string workspace, string? preselectPack = null)
    {
        InitializeComponent();
        _steamDir = steamDir;
        _workspace = workspace;
        _preselectPack = string.IsNullOrWhiteSpace(preselectPack) ? null : preselectPack.Trim();
        TargetPath.Text = steamDir;
        Closing += (_, e) => e.Cancel = _busy;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _installation = await Task.Run(() => SteamUninstall.Inspect(_steamDir));
            if (!IsLoaded) return;
            InstalledPacks.ItemsSource = _installation.Names;
            Empty.Visibility = _installation.Names.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            string? matched = _preselectPack == null ? null :
                _installation.Names.FirstOrDefault(n => string.Equals(n, _preselectPack, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
            {
                InstalledPacks.SelectedItem = matched;
                InstalledPacks.ScrollIntoView(matched);
            }
            Status.Text = !_installation.Installed ? "此目录中没有可卸载的静态美化。"
                : _installation.Names.Length switch
                {
                    0 => "检测到静态美化文件，可选择卸载全部美化。",
                    1 => matched != null
                        ? $"当前仅安装「{matched}」。要移除它，请选择「卸载全部美化」。"
                        : "只剩最后一个主题。要移除它，请选择「卸载全部美化」。",
                    _ => matched != null
                        ? $"共 {_installation.Names.Length} 款，已为你选中「{matched}」。可点击「卸载选中主题」或「卸载全部美化」。"
                        : $"共 {_installation.Names.Length} 款。选择要卸载的主题，其他主题将保留。"
                };
            UpdateButtons();
        }
        catch (Exception ex)
        {
            Status.Text = $"无法读取安装清单。{ex.Message}";
        }
    }

    private void InstalledPacks_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        Cancel.IsEnabled = InstalledPacks.IsEnabled = !_busy;
        RemoveAll.IsEnabled = !_busy && _installation?.Installed == true;
        RemoveSelected.IsEnabled = RemoveAll.IsEnabled && _installation!.Names.Length > 1 &&
            InstalledPacks.SelectedItem is string;
    }

    private async void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledPacks.SelectedItem is string name) await RemoveAsync(name);
    }

    private async void RemoveAll_Click(object sender, RoutedEventArgs e) => await RemoveAsync(null);

    private async Task RemoveAsync(string? name)
    {
        var installation = _installation;
        if (_busy || installation?.Installed != true) return;
        if (name != null && (installation.Names.Length < 2 || !installation.Names.Contains(name))) return;

        string title = name == null ? "卸载全部美化" : "卸载选中主题";
        string scope = name == null
            ? "将从 steamui\\index.html 移除本工具的加载入口，移除 steamui\\steam_mh_static 中已识别的美化文件，" +
              "并归档 steamui\\steam_mh_bg 中可识别的旧版背景。全部已安装的静态主题都将停用。"
            : $"将从 steamui\\steam_mh_static 的清单中移除「{name}」，同时移除它独占的可识别素材。" +
              "其他主题和共享素材保留。若它是默认主题，将改用剩余的第一款。";

        bool steamRunning = name == null && await Task.Run(() => ModePatchManager.IsSteamRunning(_steamDir));
        string restartNote = steamRunning
            ? "\n\n检测到 Steam 正在运行，确认后将自动关闭 Steam，完成卸载并重新启动原版 Steam（若正在游戏中请先保存进度或点「否」）。"
            : "";

        if (MessageBox.Show(this, $"Steam 安装目录\n{_steamDir}\n\n{scope}\n\n" +
            $"操作前会备份相关文件。制作器草稿、旧版 steam_mh 目录和 DLL 会保留。{restartNote}\n\n确认继续吗？",
            title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        _busy = true;
        UpdateButtons();
        if (steamRunning)
        {
            Status.Text = "正在关闭 Steam…";
            bool closed = await ModePatchManager.ShutdownSteamAsync(_steamDir);
            if (!closed)
            {
                _busy = false;
                UpdateButtons();
                Status.Text = "未能自动关闭 Steam，请手动右键托盘完全退出后再点一次「卸载全部美化」。";
                MessageBox.Show(this, Status.Text, title + "未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        Status.Text = "正在检查并备份美化文件…";
        string backup;
        try
        {
            backup = await Task.Run(() =>
            {
                if (name == null) CheckSteamExited();
                return installation.Remove(_workspace, name);
            });
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            MessageBox.Show(this, ex.Message, title + "未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
            try
            {
                _installation = await Task.Run(() => SteamUninstall.Inspect(_steamDir));
                InstalledPacks.ItemsSource = _installation.Names;
                Empty.Visibility = _installation.Names.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
            return;
        }
        finally
        {
            _busy = false;
            UpdateButtons();
        }

        bool relaunched = false;
        if (name == null && steamRunning)
        {
            try
            {
                ModePatchManager.LaunchSteam(_steamDir, noVerifyFiles: false);
                relaunched = true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Uninstall", "Failed to relaunch Steam after full uninstall", ex);
            }
        }

        string result = name == null
            ? (relaunched ? "已卸载全部静态美化，并已自动重新启动原版 Steam。" : "已卸载静态美化。下次启动 Steam 时生效。")
            : $"已卸载「{name}」。新版菜单会自动刷新，旧版可重启 Steam 查看。";
        MessageBox.Show(this, $"{result}\n\n备份目录\n{backup}", title, MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
    }

    private void CheckSteamExited()
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_steamDir)) + Path.DirectorySeparatorChar;
        foreach (var processName in new[] { "steam", "steamwebhelper" })
        {
            var processes = Process.GetProcessesByName(processName);
            try
            {
                foreach (var process in processes)
                {
                    string? executable;
                    try { executable = process.MainModule?.FileName; }
                    catch (InvalidOperationException) when (process.HasExited) { continue; }
                    catch (Win32Exception ex)
                    {
                        if (process.HasExited) continue;
                        throw new IOException("无法确认 Steam 是否仍在运行。请完全退出 Steam 后重试。", ex);
                    }
                    if (executable == null || executable.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Steam 仍在运行，请待此目录的 Steam 完全退出后再点一次「卸载全部美化」。");
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
    }
}
