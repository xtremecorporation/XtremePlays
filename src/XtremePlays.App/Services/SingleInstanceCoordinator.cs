using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using XtremePlays.App.Views;

namespace XtremePlays.App.Services;

/// <summary>One instance per Windows user session. A second launch signals
/// the first to show its window (or mini pill) and exits.</summary>
public sealed class SingleInstanceCoordinator : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private RegisteredWaitHandle? _waitHandle;

    private SingleInstanceCoordinator(Mutex mutex, EventWaitHandle activateEvent)
    {
        _mutex = mutex;
        _activateEvent = activateEvent;
    }

    public static SingleInstanceCoordinator? TryAcquireOrActivate()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..16];
        var mutex = new Mutex(initiallyOwned: true, $@"Local\XtremePlays-{hash}", out var createdNew);
        var activate = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\XtremePlays-Activate-{hash}");
        if (!createdNew)
        {
            try { activate.Set(); } catch { }
            activate.Dispose();
            mutex.Dispose();
            return null;
        }
        return new SingleInstanceCoordinator(mutex, activate);
    }

    public void StartListening(Dispatcher dispatcher, Func<ShellWindow?> windowProvider)
    {
        _waitHandle = ThreadPool.RegisterWaitForSingleObject(_activateEvent, (_, _) =>
            dispatcher.BeginInvoke(() =>
            {
                if (windowProvider() is { } window) window.RestoreFromTrayOrMini();
            }), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _waitHandle?.Unregister(null);
        _activateEvent.Dispose();
        try { _mutex.ReleaseMutex(); } catch { }
        _mutex.Dispose();
    }
}
