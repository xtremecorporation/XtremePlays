using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace XtremePlays.App.Services;

public sealed record AudioEndpointInfo(string Id, string Name, string Direction, string State)
{
    public bool IsVirtualCable =>
        Name.Contains("virtual", StringComparison.OrdinalIgnoreCase) ||
        Name.Contains("cable", StringComparison.OrdinalIgnoreCase) ||
        Name.Contains("vb-audio", StringComparison.OrdinalIgnoreCase) ||
        Name.Contains("voicemeeter", StringComparison.OrdinalIgnoreCase);
    public override string ToString() => Name;
}

public static class AudioEndpointDiscovery
{
    public static string? GetDefaultEndpointId(DataFlow direction, Role role)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoint = enumerator.GetDefaultAudioEndpoint(direction, role);
            return endpoint.ID;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { return null; }
    }

    public static Task<IReadOnlyList<AudioEndpointInfo>> DiscoverAsync(CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<AudioEndpointInfo>>(() =>
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);
            var result = new List<AudioEndpointInfo>();
            foreach (var endpoint in endpoints)
            {
                using (endpoint)
                    result.Add(new AudioEndpointInfo(endpoint.ID, endpoint.FriendlyName,
                        endpoint.DataFlow.ToString(), endpoint.State.ToString()));
            }
            return result.OrderBy(e => e.Direction)
                .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }, ct);
}

/// <summary>Device hotplug watcher. NAudio's IMMNotificationClient is
/// internal, so this polls the active endpoint set every 5 seconds and
/// raises Changed when it differs — unplug during sharing therefore
/// produces a status message instead of silent failure.</summary>
public sealed class AudioDeviceWatcher : IDisposable
{
    private readonly Timer _timer;
    private string _signature = string.Empty;
    public event EventHandler? Changed;

    public AudioDeviceWatcher()
    {
        _signature = Signature();
        _timer = new Timer(_ =>
        {
            var current = Signature();
            if (current != _signature)
            {
                _signature = current;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    private static string Signature()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);
            var ids = new List<string>();
            foreach (var endpoint in endpoints)
            {
                using (endpoint) ids.Add(endpoint.ID);
            }
            ids.Sort(StringComparer.Ordinal);
            return string.Join("|", ids);
        }
        catch { return string.Empty; }
    }

    public void Dispose() => _timer.Dispose();
}
