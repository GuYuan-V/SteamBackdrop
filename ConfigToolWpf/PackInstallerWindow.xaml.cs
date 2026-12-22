using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;

namespace SteamMhConfigTool;

public partial class PackInstallerWindow : Window
{
    private readonly string _packageDir;
    private readonly string _workspace;
    private readonly PackageSummary? _summary;
    private string _steamDir;
    private bool _isInitializing = true;
    private bool _modeInitialized;
    private bool _busy;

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
            AppLogger.Info("InstallerUI",
                $"Init pkg={_packageDir} steam={_steamDir} packs=[{string.Join(",", _summary.PackNames)}] default='{_summary.DefaultPack}' " +
                $"hasBundledDll={ModePatchManager.HasAvailableVersionDll(_packageDir)} " +
                $"steamHasDll={(!string.IsNullOrEmpty(_steamDir) && File.Exists(Path.Combine(_steamDir, "version.dll")))} " +
                $"steamHasEntry={(!string.IsNullOrEmpty(_steamDir) && ModePatchManager.HasEntry(_steamDir))}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("InstallerUI", $"InspectPackage failed pkg={_packageDir}", ex);
            TxtPackList.Text = $"无法读取美化包：{ex.Message}";
            BtnInstall.IsEnabled = false;
            TxtStatus.Text = "请把本程序放在导出的美化包目录（包含 steamui\\steam_mh_static）内运行。";
        }

        RefreshSteamState();
        Closing += (_, e) =>
        {
            if (_busy)
            {
                e.Cancel = true;
                TxtStatus.Text = "正在导入或切换模式，请稍候完成后再关闭窗口。";
            }
        };
        _isInitializing = false;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BtnBrowse.IsEnabled = !busy;
        ChkShortcut.IsEnabled = !busy;
        BtnExportLogs.IsEnabled = !busy;
        BtnAbout.IsEnabled = !busy;
        CmbRunMode.IsEnabled = !busy;
        if (busy)
        {
            BtnInstall.IsEnabled = BtnUninstall.IsEnabled = BtnShortcut.IsEnabled = false;
        }
        else
        {
            BtnInstall.IsEnabled = _summary != null;
            RefreshSteamState();
        }
    }

    private string SelectedRunModeTag()
        => (CmbRunMode.SelectedItem as ComboBoxItem)?.Tag as string ?? "static";

    private void UpdateModeDesc()
    {
        bool valid = !string.IsNullOrEmpty(_steamDir) && File.Exists(Path.Combine(_steamDir, "steamui", "index.html"));
        bool steamHasDll = valid && File.Exists(Path.Combine(_steamDir, "version.dll"));
        bool hasDll = ModePatchManager.HasAvailableVersionDll(_packageDir);
        string tag = SelectedRunModeTag();

        string state = !valid
            ? "未定位 Steam 目录"
            : (steamHasDll ? "当前 Steam：已启用方案 A（version.dll）" : "当前 Steam：方案 B（零 DLL）");
        if (tag == "dll")
        {
            string warn = (!steamHasDll && !hasDll)
                ? "\n注意：未检测到内置或目录中的 version.dll，请放入 loader\\version.dll 或改选方案 B。"
                : "";
            TxtModeDesc.Text = $"{state}  ·  无需专用快捷方式、不修改 Steam 原版 index.html，直接从官方 Steam 启动，更新校验不失效，同时支持商店与社区网页。{warn}";
        }
        else
        {
            TxtModeDesc.Text = $"{state}  ·  零 DLL 文件，仅美化 Steam 客户端本地界面与全部下拉菜单，社区/商店保持原版深色网页。";
        }
    }

    private void CmbRunMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        ChkShortcut.IsChecked = SelectedRunModeTag() != "dll";
        UpdateModeDesc();
        UpdateSteamStateText();
    }

    private void UpdateSteamStateText()
    {
        bool valid = !string.IsNullOrEmpty(_steamDir) && File.Exists(Path.Combine(_steamDir, "steamui", "index.html"));
        bool steamHasDll = valid && File.Exists(Path.Combine(_steamDir, "version.dll"));
        if (!valid)
        {
            TxtSteamState.Text = @"未找到有效的 Steam 目录，请点击「浏览…」选择包含 steamui\index.html 的目录。";
            return;
        }
        try
        {
            var info = SteamUninstall.Inspect(_steamDir);
            string themesText = info.Names.Length > 0 ? string.Join("、", info.Names) : "尚未导入主题";
            if (steamHasDll && info.Names.Length > 0)
                TxtSteamState.Text = $"已启用方案 A（version.dll）  ·  当前主题：{themesText}";
            else if (steamHasDll)
                TxtSteamState.Text = $"已启用方案 A（version.dll）  ·  {themesText}";
            else if (info.Installed)
                TxtSteamState.Text = $"已安装入口  ·  当前主题：{themesText}";
            else if (SelectedRunModeTag() == "dll")
                TxtSteamState.Text = "尚未安装美化包，方案 A 将写入 version.dll 与静态资源，不修改 index.html。";
            else
                TxtSteamState.Text = "尚未安装美化入口，导入时将自动备份并添加加载标签。";
        }
        catch (Exception ex)
        {
            AppLogger.Warn("InstallerUI", $"Inspect Steam state failed steam={_steamDir}", ex);
            TxtSteamState.Text = $"检测状态失败：{ex.Message}";
        }
    }

    private void RefreshSteamState()
    {
        TxtSteamDir.Text = _steamDir;
        bool valid = !string.IsNullOrEmpty(_steamDir) && File.Exists(Path.Combine(_steamDir, "steamui", "index.html"));
        bool steamHasDll = valid && File.Exists(Path.Combine(_steamDir, "version.dll"));
        if (!_modeInitialized)
        {
            bool prev = _isInitializing;
            _isInitializing = true;
            bool preferDll = steamHasDll || ModePatchManager.HasAvailableVersionDll(_packageDir);
            CmbRunMode.SelectedIndex = preferDll ? 0 : 1;
            ChkShortcut.IsChecked = !preferDll;
            _isInitializing = prev;
            _modeInitialized = true;
        }
        UpdateModeDesc();
        BtnUninstall.IsEnabled = !_busy && valid;
        BtnShortcut.IsEnabled = !_busy && valid && File.Exists(Path.Combine(_steamDir, "steam.exe"));
        UpdateSteamStateText();
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = @"选择包含 steamui\index.html 的 Steam 根目录" };
        if (picker.ShowDialog(this) != true) return;
        if (!File.Exists(Path.Combine(picker.FolderName, "steamui", "index.html")))
        {
            AppLogger.Warn("InstallerUI", $"Browse rejected folder missing steamui\\index.html: {picker.FolderName}");
            TxtStatus.Text = @"所选目录缺少 steamui\index.html，请重新选择 Steam 根目录。";
            return;
        }
        _steamDir = picker.FolderName;
        AppLogger.Info("InstallerUI", $"Selected steamDir={_steamDir}");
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

        bool enableDll = SelectedRunModeTag() == "dll";
        bool hasDll = ModePatchManager.HasAvailableVersionDll(_packageDir);
        bool steamHasDll = File.Exists(Path.Combine(_steamDir, "version.dll"));
        if (enableDll && !hasDll && !steamHasDll)
        {
            AppLogger.Warn("InstallerUI", $"Install blocked: missing version.dll (pkg={_packageDir}, steam={_steamDir})");
            TxtStatus.Text = @"未检测到内置或目录中的 version.dll，无法启用方案 A；请补齐 loader\version.dll 或改选方案 B。";
            System.Windows.MessageBox.Show(this, TxtStatus.Text, "缺少 version.dll",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool steamRunning = await Task.Run(() => ModePatchManager.IsSteamRunning(_steamDir));
        bool willChangeDll = await Task.Run(() => ModePatchManager.NeedsDllUpdate(_steamDir, enableDll, _packageDir));
        bool restartSteam = steamRunning && willChangeDll;
        string restartNote = restartSteam
            ? "\n检测到 Steam 正在运行，确认后将自动关闭 Steam、更新模式并重新启动 Steam（若正在游戏中请先保存进度或点「否」）。"
            : "";

        string modeSummary = enableDll
            ? "方案 A：version.dll 模式（完整，含社区与商店）"
            : "方案 B：零 DLL 补丁模式（仅客户端与下拉菜单）";
        bool installEntry = !enableDll && !ModePatchManager.HasEntry(_steamDir);
        string entryNote = enableDll
            ? (ModePatchManager.HasEntry(_steamDir)
                ? @"检测到先前 0-DLL 安装的 index.html 入口，切换到方案 A 将自动备份并清理旧入口，改为通过 version.dll 加载。"
                : @"方案 A（version.dll 模式）不修改 Steam 原版 index.html，无需专用快捷方式，直接从官方 Steam 启动即可。")
            : installEntry
                ? @"当前未安装美化入口，将备份并修改 steamui\index.html 添加加载标签。"
                : @"已有美化入口，仅更新 steamui\steam_mh_static，不改动 Steam 原文件。";
        if (System.Windows.MessageBox.Show(this,
            $"将以下美化包导入 {_steamDir}：\n{string.Join("、", _summary.PackNames)}\n\n" +
            $"安装模式：{modeSummary}\n" +
            "同名主题更新，其他已安装主题全部保留。\n" + entryNote + restartNote + "\n\n继续吗？",
            "一键导入 Steam", MessageBoxButton.YesNo,
            installEntry ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
        {
            AppLogger.Info("InstallerUI", "Install cancelled by user confirmation dialog");
            return;
        }

        AppLogger.Info("InstallerUI",
            $"Install start enableDll={enableDll} steamRunning={steamRunning} willChangeDll={willChangeDll} " +
            $"restartSteam={restartSteam} installEntry={installEntry} chkShortcut={ChkShortcut.IsChecked == true} " +
            $"steam={_steamDir} pkg={_packageDir}");
        SetBusy(true);
        TxtStatus.Text = restartSteam ? "正在关闭 Steam…" : "正在导入美化包…";
        try
        {
            if (restartSteam)
            {
                bool stopped = await ModePatchManager.ShutdownSteamAsync(_steamDir);
                AppLogger.Info("InstallerUI", $"ShutdownSteam finished stopped={stopped}");
                if (!stopped && willChangeDll)
                {
                    TxtStatus.Text = "未能完全关闭 Steam，已取消改动以避免文件冲突。若 Steam 以管理员权限运行，请手动退出后再试。";
                    System.Windows.MessageBox.Show(this,
                        TxtStatus.Text + "\n\n可点击右上角「导出日志…」保存排查信息。",
                        "请先退出 Steam", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            string modeNote = "";
            bool modeNeedsRestart = false;
            bool modeError = false;
            PackInstallResult result;

            // When switching A -> B, remove version.dll FIRST so a locked DLL never leaves a hybrid state with patched index.html.
            if (!enableDll && File.Exists(Path.Combine(_steamDir, "version.dll")))
            {
                try
                {
                    var preMode = await Task.Run(() =>
                        ModePatchManager.ApplyRunMode(_steamDir, _workspace, enableDll: false, extraDir: _packageDir, throwOnOverwriteLock: true));
                    modeNote = preMode.Note;
                    modeNeedsRestart = preMode.NeedsRestart;
                    AppLogger.Info("InstallerUI", $"Pre-ApplyRunMode(B) ok note={modeNote}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLogger.Warn("InstallerUI", "Pre-ApplyRunMode(B) locked while Steam running", ex);
                    TxtStatus.Text = $"无法移除 Steam\\version.dll，已取消导入以避免双模式冲突：{ex.Message}";
                    System.Windows.MessageBox.Show(this,
                        $"{TxtStatus.Text}\n\n请先右键托盘完全退出 Steam 后再重试。",
                        "请先退出 Steam", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            TxtStatus.Text = "正在导入美化包…";
            result = await Task.Run(() => PackInstaller.InstallFromFolder(_packageDir, _steamDir, _workspace, patchIndex: !enableDll));
            AppLogger.Info("InstallerUI", $"InstallFromFolder ok installed=[{string.Join(",", result.InstalledNames)}] loaderChanged={result.LoaderChanged} backup={result.BackupDir}");

            try
            {
                ModePatchManager.RegisterFallbackUriProtocolIfNeeded(_steamDir, _workspace);
            }
            catch (Exception helperEx)
            {
                AppLogger.Warn("InstallerUI", "RegisterFallbackUriProtocolIfNeeded failed", helperEx);
            }

            if (enableDll || string.IsNullOrEmpty(modeNote))
            {
                try
                {
                    var modeResult = await Task.Run(() =>
                        ModePatchManager.ApplyRunMode(_steamDir, _workspace, enableDll, extraDir: _packageDir, throwOnOverwriteLock: restartSteam));
                    modeNote = modeResult.Note;
                    modeNeedsRestart = modeResult.NeedsRestart;
                    AppLogger.Info("InstallerUI", $"ApplyRunMode ok changed={modeResult.Changed} needsRestart={modeResult.NeedsRestart} note={modeNote}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLogger.Warn("InstallerUI", "ApplyRunMode locked while Steam running", ex);
                    modeNote = $"美化包已导入，但切换模式失败（请完全退出 Steam 后重试）：{ex.Message}";
                    modeNeedsRestart = true;
                    modeError = true;
                    System.Windows.MessageBox.Show(this,
                        $"{modeNote}\n\n可点击右上角「导出日志…」一键打包日志用于排查。",
                        "切换模式未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            string shortcutMsg = "";
            if (ChkShortcut.IsChecked == true && File.Exists(Path.Combine(_steamDir, "steam.exe")))
            {
                try
                {
                    ModePatchManager.CreateDesktopShortcut(_steamDir);
                    shortcutMsg = "  ·  已创建桌面快捷方式";
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("InstallerUI", "CreateDesktopShortcut failed", ex);
                    shortcutMsg = "  ·  快捷方式创建失败（可手动点击按钮重试）";
                }
            }

            if (restartSteam && !modeError)
            {
                TxtStatus.Text = "正在重新启动 Steam…";
                ModePatchManager.LaunchSteam(_steamDir, noVerifyFiles: !enableDll);
                TxtStatus.Text = $"导入完成（{string.Join("、", result.InstalledNames)}） · {modeNote}{shortcutMsg} · 已自动重启 Steam。";
            }
            else
            {
                TxtStatus.Text = (result.LoaderChanged || modeNeedsRestart)
                    ? $"导入完成（{string.Join("、", result.InstalledNames)}） · {modeNote}{shortcutMsg}。请完全退出并重开一次 Steam 生效。"
                    : $"导入完成（{string.Join("、", result.InstalledNames)}） · {modeNote}{shortcutMsg}。Steam 正在运行时约 1 秒内热生效。";
            }
            AppLogger.Info("InstallerUI", $"Install completed restartSteam={restartSteam} modeError={modeError} modeNeedsRestart={modeNeedsRestart}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("InstallerUI", "BtnInstall_Click failed", ex);
            TxtStatus.Text = $"导入失败：{ex.Message}";
            System.Windows.MessageBox.Show(this,
                $"{ex.Message}\n\n可点击右上角「导出日志…」一键打包日志用于排查。",
                "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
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
            AppLogger.Info("InstallerUI", $"Uninstall dialog completed with changes steam={_steamDir}");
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
            AppLogger.Warn("InstallerUI", "BtnShortcut_Click failed", ex);
            TxtStatus.Text = $"创建桌面快捷方式失败：{ex.Message}";
        }
    }

    private async void BtnExportLogs_Click(object sender, RoutedEventArgs e)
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

        BtnExportLogs.IsEnabled = false;
        TxtStatus.Text = "正在导出诊断日志…";
        try
        {
            var res = await AppLogger.ExportDiagnosticZipAsync(
                dlg.FileName, _steamDir, _packageDir, sourceLabel: "PackInstaller");
            string liveNote = res.IncludedLiveSteamJs ? "已包含 Steam 实时 JS 日志" : "未连上运行中的 Steam（已导出全部本地日志）";
            TxtStatus.Text = $"已导出诊断日志包：{res.ZipPath}（共 {res.FileCount} 个文件，{liveNote}）。";
            if (System.Windows.MessageBox.Show(this,
                $"诊断日志包已导出：\n{res.ZipPath}\n\n共打包 {res.FileCount} 个文件（{liveNote}）。\n\n是否在资源管理器中打开所在位置？",
                "导出日志完成", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes) == MessageBoxResult.Yes)
            {
                AppLogger.RevealFileInExplorer(res.ZipPath);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("InstallerUI", "BtnExportLogs_Click failed", ex);
            TxtStatus.Text = $"导出日志失败：{ex.Message}";
            System.Windows.MessageBox.Show(this, $"导出诊断日志包失败：{ex.Message}", "导出失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            BtnExportLogs.IsEnabled = true;
        }
    }

    private void BtnAbout_Click(object sender, RoutedEventArgs e)
    {
        new AboutWindow(showUpdater: false, steamDir: _steamDir, packageDir: _packageDir) { Owner = this }.ShowDialog();
    }
}
