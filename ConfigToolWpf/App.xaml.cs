using System.Windows;

namespace SteamMhConfigTool;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if (e.Args.FirstOrDefault() == "--uninstall")
            {
                var target = e.Args.Length == 2 ? e.Args[1] : ModePatchManager.DetectSteamDir(AppContext.BaseDirectory);
                var workspace = System.IO.Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "SteamBackdrop");
                var dialog = new UninstallWindow(target, workspace);
                MainWindow = dialog;
                dialog.ShowDialog();
                return;
            }
            MainWindow = new MainWindow();
            MainWindow.Show();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(ex.Message, "无法打开美化包制作器", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}
