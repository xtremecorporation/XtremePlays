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

    /// <summary>Pick a render device the user can actually hear: the default
    /// multimedia output, unless that is a virtual cable (or the excluded
    /// call-output device), in which case the first other active non-cable
    /// render device. Caller owns/disposes the returned device.</summary>
    public static MMDevice? OpenAudibleRenderDevice(string? excludeId = null)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            MMDevice? fallback = null;
            try
            {
                var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (!IsVirtualCableName(def.FriendlyName) &&
                    !string.Equals(def.ID, excludeId, StringComparison.OrdinalIgnoreCase))
                    return def;
                if (!string.Equals(def.ID, excludeId, StringComparison.OrdinalIgnoreCase))
                    fallback = def; else def.Dispose();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
            using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            foreach (var endpoint in endpoints)
            {
                if (!IsVirtualCableName(endpoint.FriendlyName) &&
                    !string.Equals(endpoint.ID, excludeId, StringComparison.OrdinalIgnoreCase))
                {
                    fallback?.Dispose();
                    return endpoint;
                }
                endpoint.Dispose();
            }
            return fallback;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { return null; }
    }

    public static AudioEndpointInfo? ResolveAudibleRenderEndpoint(string? excludeId = null)
    {
        using var device = OpenAudibleRenderDevice(excludeId);
        return device is null ? null
            : new AudioEndpointInfo(device.ID, device.FriendlyName, "Render", device.State.ToString());
    }

    internal static bool IsVirtualCableName(string name) =>
        name.Contains("virtual", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("cable", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("vb-audio", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("voicemeeter", StringComparison.OrdinalIgnoreCase);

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
