using System.Diagnostics;
using System.Windows;
using Velopack;
using XtremePlays.App.Services;
using XtremePlays.App.Views;

namespace XtremePlays.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        AppPaths.Initialize(args);
        CrashLog.Step("Program.Main start");
        try
        {
            var installed = UpdateService.IsInstalledApp();
            CrashLog.Step($"Velopack installed={installed}");
            VelopackApp.Build()
                .SetAutoApplyOnStartup(installed && !AppPaths.IsPortable)
                // Goodbye page: Velopack runs this fast hook during
                // uninstall (30s limit, then exit) — just open the
                // browser and return, no UI work here.
                .OnBeforeUninstallFastCallback(_ =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(
                            "https://xtcorp.pro.bd/products/x-treme-plays")
                        { UseShellExecute = true });
                    }
                    catch { /* never block uninstall */ }
                })
                .Run();
        }
        catch (Exception ex) { CrashLog.Write("VelopackStartup", ex); }

        using var single = SingleInstanceCoordinator.TryAcquireOrActivate();
        if (single is null) { CrashLog.Step("Another instance is running; exiting"); return; }

        var app = new App();
        app.InitializeComponent();
        single.StartListening(app.Dispatcher, () => app.MainWindow as ShellWindow);
        CrashLog.Step("Starting WPF");
        app.Run();
    }
}
