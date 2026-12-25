using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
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
                            "https://xtcorp.pro.bd/products/x-treme-plays/uninstall")
                        { UseShellExecute = true });
                    }
                    catch { /* never block uninstall */ }
                })
                .Run();
        }
        catch (Exception ex) { CrashLog.Write("VelopackStartup", ex); }

        RemoveDuplicateVelopackUninstallEntry();

        using var single = SingleInstanceCoordinator.TryAcquireOrActivate();
        if (single is null) { CrashLog.Step("Another instance is running; exiting"); return; }

        var app = new App();
        app.InitializeComponent();
        single.StartListening(app.Dispatcher, () => app.MainWindow as ShellWindow);
        CrashLog.Step("Starting WPF");
        app.Run();
    }

    /// <summary>When installed through the classic Inno Setup wizard,
    /// that wizard's uninstaller (with options) is the registered one.
    /// Velopack also registers its own entry on install/update, which
    /// would show a duplicate in Windows Settings, so remove Velopack's
    /// entry when the Inno uninstaller sits beside the launcher.
    /// Installs without the Inno uninstaller keep Velopack's entry.</summary>
    private static void RemoveDuplicateVelopackUninstallEntry()
    {
        try
        {
            var root = Directory.GetParent(AppContext.BaseDirectory)?.FullName;
            if (root is null || !File.Exists(Path.Combine(root, "unins000.exe")))
                return;
            Registry.CurrentUser.DeleteSubKeyTree(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\XtremePlays",
                throwOnMissingSubKey: false);
        }
        catch { /* never block startup over a registry tidy-up */ }
    }
}
