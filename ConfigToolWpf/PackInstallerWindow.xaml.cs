using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace SteamMhConfigTool;

public partial class PackInstallerWindow : Window
{
    private readonly string _packageDir;
    private readonly string _workspace;
    private readonly PackageSummary? _summary;
    private string _steamDir;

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

    public PackInstallerWindow(string packageDir)
    {
        InitializeComponent();
        _packageDir = Path.GetFullPath(packageDir);
        _workspace = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamBackdrop");
        _steamDir = ModePatchManager.DetectSteamDir(_packageDir);
        TxtSteamDir.Text = _steamDir;

        try
        {
            _summary = PackInstaller.InspectPackage(_packageDir);
            TxtPackList.Text = string.Join("、", _summary.PackNames.Select(n =>
                string.Equals(n, _summary.DefaultPack, StringComparison.OrdinalIgnoreCase) ? $"{n}（默认）" : n));
        }
        catch (Exception ex)
        {
            TxtPackList.Text = $"无法读取美化包：{ex.Message}";
            BtnInstall.IsEnabled = false;
            TxtStatus.Text = "请把本程序放在导出的美化包目录（包含 steamui\\steam_mh_static）内运行。";
        }

        RefreshSteamState();
    }

    private void RefreshSteamState()
    {
        TxtSteamDir.Text = _steamDir;
        bool valid = !string.IsNullOrEmpty(_steamDir) && File.Exists(Path.Combine(_steamDir, "steamui", "index.html"));
        if (!valid)
        {
            TxtSteamState.Text = @"未找到有效的 Steam 目录，请点击「浏览…」选择包含 steamui\index.html 的目录。";
            BtnUninstall.IsEnabled = false;
            BtnShortcut.IsEnabled = false;
            return;
        }

        BtnUninstall.IsEnabled = true;
        BtnShortcut.IsEnabled = File.Exists(Path.Combine(_steamDir, "steam.exe"));
        try
        {
            var info = SteamUninstall.Inspect(_steamDir);
            TxtSteamState.Text = info.Installed
                ? $"已安装入口  ·  当前主题：{string.Join("、", info.Names)}"
                : "尚未安装美化入口，导入时将自动备份并添加加载标签。";
        }
        catch (Exception ex)
        {
            TxtSteamState.Text = $"检测状态失败：{ex.Message}";
        }
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = @"选择包含 steamui\index.html 的 Steam 根目录" };
        if (picker.ShowDialog(this) != true) return;
        if (!File.Exists(Path.Combine(picker.FolderName, "steamui", "index.html")))
        {
            TxtStatus.Text = @"所选目录缺少 steamui\index.html，请重新选择 Steam 根目录。";
            return;
        }
        _steamDir = picker.FolderName;
        RefreshSteamState();
    }

    private async void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_summary == null) return;
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html")))
        {
            BtnBrowse_Click(sender, e);
            if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))) return;
        }

        bool installEntry = !ModePatchManager.HasEntry(_steamDir);
        string entryNote = installEntry
            ? @"当前未安装美化入口，将备份并修改 steamui\index.html 添加加载标签。"
            : @"已有美化入口，仅更新 steamui\steam_mh_static，不改动 Steam 原文件。";
        if (System.Windows.MessageBox.Show(this,
            $"将以下美化包导入 {_steamDir}：\n{string.Join("、", _summary.PackNames)}\n\n" +
            "同名主题更新，其他已安装主题全部保留。\n" + entryNote + "\n\n继续吗？",
            "一键导入 Steam", MessageBoxButton.YesNo,
            installEntry ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
            return;

        BtnInstall.IsEnabled = BtnUninstall.IsEnabled = BtnShortcut.IsEnabled = false;
        TxtStatus.Text = "正在导入美化包…";
        try
        {
            var result = await Task.Run(() => PackInstaller.InstallFromFolder(_packageDir, _steamDir, _workspace));
            string shortcutMsg = "";
            if (ChkShortcut.IsChecked == true && File.Exists(Path.Combine(_steamDir, "steam.exe")))
            {
                try
                {
                    ModePatchManager.CreateDesktopShortcut(_steamDir);
                    shortcutMsg = "  ·  已创建桌面快捷方式";
                }
                catch { shortcutMsg = "  ·  快捷方式创建失败（可手动点击按钮重试）"; }
            }

            TxtStatus.Text = result.LoaderChanged
                ? $"导入完成（{string.Join("、", result.InstalledNames)}）{shortcutMsg}。请完全退出并重开一次 Steam 生效。"
                : $"导入完成（{string.Join("、", result.InstalledNames)}）{shortcutMsg}。Steam 正在运行时约 1 秒内热生效。";
            RefreshSteamState();
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"导入失败：{ex.Message}";
            System.Windows.MessageBox.Show(this, ex.Message, "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            BtnInstall.IsEnabled = _summary != null;
            RefreshSteamState();
        }
    }

    private void BtnUninstall_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html")))
        {
            BtnBrowse_Click(sender, e);
            if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steamui", "index.html"))) return;
        }
        if (new UninstallWindow(_steamDir, _workspace) { Owner = this }.ShowDialog() == true)
        {
            TxtStatus.Text = "已更新 Steam 中的美化包。";
            RefreshSteamState();
        }
    }

    private void BtnShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_steamDir) || !File.Exists(Path.Combine(_steamDir, "steam.exe")))
        {
            BtnBrowse_Click(sender, e);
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
}
