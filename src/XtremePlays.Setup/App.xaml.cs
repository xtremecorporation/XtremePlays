using System.Windows;

namespace XtremePlays.Setup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Any(a => a.Equals("--elevated-install-components", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var driverRequested = e.Args.Any(a =>
                    a.Equals("--install-driver", StringComparison.OrdinalIgnoreCase));
                var driverReady = !driverRequested;
                if (driverRequested)
                {
                    try { driverReady = InstallerOperations.InstallDriverIfNeeded() is null; }
                    catch { driverReady = false; } // app install can still proceed
                }
                InstallerOperations.RemoveLegacyMachineInstall();
                Shutdown(driverReady ? 0 : 10);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "X-TREME PLAY'S setup",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
