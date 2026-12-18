using System.Windows;

namespace SteamMhConfigTool;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => string.Equals(a, "--launch-steam", StringComparison.OrdinalIgnoreCase)))
        {
            ModePatchManager.HandleLaunchSteamCli();
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
        var win = new MainWindow();
        MainWindow = win;
        win.Show();
    }
}
