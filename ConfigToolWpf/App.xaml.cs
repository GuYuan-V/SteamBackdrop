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
            string mode = e.Args.FirstOrDefault() == "--uninstall"
                ? "uninstall"
                : e.Args.FirstOrDefault() == "--pack-installer" || File.Exists(Path.Combine(AppContext.BaseDirectory, "steamui", "steam_mh_static", "bundle.json"))
                    ? "pack-installer"
                    : "editor";
            if (mode == "pack-installer")
                AppLogger.SetActiveLogFileName("installer.log");
            AppLogger.Info("App", $"Startup v{AppUpdater.CurrentVersion().ToString(3)} mode={mode} args=[{string.Join(" ", e.Args)}] baseDir={AppContext.BaseDirectory}");

            if (e.Args.FirstOrDefault() == "--uninstall")
            {
                var target = e.Args.Length == 2 ? e.Args[1] : ModePatchManager.DetectSteamDir(AppContext.BaseDirectory);
                var workspace = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "SteamBackdrop");
                var dialog = new UninstallWindow(target, workspace);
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
