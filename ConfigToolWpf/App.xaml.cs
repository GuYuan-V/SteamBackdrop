using System.IO;
using System.Windows;

namespace SteamMhConfigTool;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            AppLogger.Error("AppDomain", $"Unhandled exception (IsTerminating={args.IsTerminating})", ex);
        };
        DispatcherUnhandledException += (_, args) =>
        {
            AppLogger.Error("Dispatcher", "Unhandled UI exception", args.Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLogger.Error("Task", "Unobserved task exception", args.Exception);
        };

        base.OnStartup(e);
        try
        {
            string mode = ModePatchManager.ParseUninstallArgs(e.Args, "").IsUninstall
                ? "uninstall"
                : e.Args.FirstOrDefault() == "--pack-installer" || File.Exists(Path.Combine(AppContext.BaseDirectory, "steamui", "steam_mh_static", "bundle.json"))
                    ? "pack-installer"
                    : "editor";
            if (mode == "pack-installer")
                AppLogger.SetActiveLogFileName("installer.log");
            AppLogger.Info("App", $"Startup v{AppUpdater.CurrentVersion().ToString(3)} mode={mode} args=[{string.Join(" ", e.Args)}] baseDir={AppContext.BaseDirectory}");

            string fallbackSteam = ModePatchManager.DetectSteamDir(AppContext.BaseDirectory);
            if (string.Equals(e.Args.FirstOrDefault(), "--uninstall-steam-all", StringComparison.OrdinalIgnoreCase))
            {
                bool ok = false;
                try
                {
                    string targetSteam = e.Args.Length >= 2 && !string.IsNullOrWhiteSpace(e.Args[1]) ? e.Args[1] : fallbackSteam;
                    var ws = Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData), "SteamBackdrop");
                    ok = ModePatchManager.UninstallAllSteamArtifacts(targetSteam, ws);
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Uninstall", "Headless --uninstall-steam-all failed", ex);
                }
                Shutdown(ok ? 0 : 1);
                return;
            }
            var uninstallReq = ModePatchManager.ParseUninstallArgs(e.Args, fallbackSteam);
            if (uninstallReq.IsUninstall)
            {
                var workspace = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "SteamBackdrop");
                var dialog = new UninstallWindow(uninstallReq.SteamDir, workspace, uninstallReq.PreselectPack)
                {
                    ShowInTaskbar = true,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };
                dialog.Loaded += (_, _) => dialog.Activate();
                MainWindow = dialog;
                dialog.ShowDialog();
                return;
            }
            if (e.Args.FirstOrDefault() == "--pack-installer")
            {
                var dir = e.Args.Length >= 2 ? e.Args[1] : AppContext.BaseDirectory;
                MainWindow = new PackInstallerWindow(dir);
                MainWindow.Show();
                return;
            }
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "steamui", "steam_mh_static", "bundle.json")))
            {
                MainWindow = new PackInstallerWindow(AppContext.BaseDirectory);
                MainWindow.Show();
                return;
            }
            try { ModePatchManager.RegisterUriProtocol(); }
            catch (Exception regEx) { AppLogger.Warn("App", "RegisterUriProtocol failed", regEx); }
            MainWindow = new MainWindow();
            MainWindow.Show();
        }
        catch (Exception ex)
        {
            AppLogger.Error("App", "Startup failed", ex);
            System.Windows.MessageBox.Show(ex.Message, "无法打开美化包制作器", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLogger.Info("App", $"Exit code={e.ApplicationExitCode}");
        base.OnExit(e);
    }
}
