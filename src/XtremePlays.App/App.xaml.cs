using System.Windows;
using System.Windows.Threading;
using XtremePlays.App.Services;
using XtremePlays.App.Views;

namespace XtremePlays.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            CrashLog.Write("AppDomain", args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, args) => { CrashLog.Write("UnobservedTask", args.Exception); args.SetObserved(); };
        var shell = new ShellWindow();
        MainWindow = shell;
        shell.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLog.Write("Dispatcher", e.Exception);
        // Keep the app alive for recoverable UI errors; the log has the detail.
        e.Handled = true;
        if (MainWindow is ShellWindow shell)
            shell.ShowToast("Something went wrong and was logged. The app kept running.");
    }
}
