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
    /// entry -- but only when Inno's entry verifiably points at an
    /// uninstaller that exists in this install folder. The 3.0.5
    /// installer deleted its own unins000.exe (Velopack replaced the
    /// folder after Inno wrote it) and still removed Velopack's
    /// entry, leaving no working uninstaller; this guard makes that
    /// impossible from the app side too. Installs without a verified
    /// Inno uninstaller keep Velopack's entry.</summary>
    private static void RemoveDuplicateVelopackUninstallEntry()
    {
        try
        {
            var root = Directory.GetParent(AppContext.BaseDirectory)?.FullName;
            if (root is null || !InnoUninstallerVerified(root))
                return;
            Registry.CurrentUser.DeleteSubKeyTree(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\XtremePlays",
                throwOnMissingSubKey: false);
        }
        catch { /* never block startup over a registry tidy-up */ }
    }

    /// <summary>True when Inno's uninstall registry entry
    /// ({AppId}_is1, AppId from packaging/inno/XtremePlays.iss) exists,
    /// its UninstallString points at a file that exists, and that
    /// file sits in this install root beside the launcher.</summary>
    private static bool InnoUninstallerVerified(string root)
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{7E4B1C2A-9D3F-4A6E-B5C1-2F8A0D6E4B91}_is1");
        if (key?.GetValue("UninstallString") is not string uninstallString)
            return false;
        var exe = ParseUninstallExe(uninstallString);
        return exe is not null
            && File.Exists(exe)
            && string.Equals(
                Path.GetDirectoryName(exe)?.TrimEnd('\\', '/'),
                root.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
    }

    private static string? ParseUninstallExe(string uninstallString)
    {
        var value = uninstallString.Trim();
        if (value.Length == 0)
            return null;
        if (value[0] == '"')
        {
            var closing = value.IndexOf('"', 1);
            return closing > 1 ? value[1..closing] : null;
        }
        var space = value.IndexOf(' ');
        return space > 0 ? value[..space] : value;
    }
}
