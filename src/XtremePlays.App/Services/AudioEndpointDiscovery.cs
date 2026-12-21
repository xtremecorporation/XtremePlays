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

    /// <summary>Pick the render device the user listens on. An explicit
    /// preferred device wins. Otherwise the Windows default output in the
    /// Console role — the same default browser/WebView music follows, so
    /// SFX and music come out of the same speaker/headphone — then the
    /// Multimedia default, then the first other active non-cable device.
    /// (Before 3.0.4 this used the Multimedia role first, which can point
    /// at a different device than the browser: music on the sound box,
    /// SFX in the headphone, with no way to switch.) Never a virtual
    /// cable. Caller owns/disposes the returned device.</summary>
    public static MMDevice? OpenListenRenderDevice(string? preferredId = null, string? excludeId = null)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (!string.IsNullOrWhiteSpace(preferredId))
            {
                try
                {
                    var preferred = enumerator.GetDevice(preferredId);
                    if (preferred.DataFlow == DataFlow.Render &&
                        preferred.State == DeviceState.Active &&
                        !IsVirtualCableName(preferred.FriendlyName) &&
                        !string.Equals(preferred.ID, excludeId, StringComparison.OrdinalIgnoreCase))
                        return preferred;
                    preferred.Dispose();
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
            }
            foreach (var role in new[] { Role.Console, Role.Multimedia })
            {
                try
                {
                    var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, role);
                    if (!IsVirtualCableName(def.FriendlyName) &&
                        !string.Equals(def.ID, excludeId, StringComparison.OrdinalIgnoreCase))
                        return def;
                    def.Dispose();
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
            }
            using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            foreach (var endpoint in endpoints)
            {
                if (!IsVirtualCableName(endpoint.FriendlyName) &&
                    !string.Equals(endpoint.ID, excludeId, StringComparison.OrdinalIgnoreCase))
                    return endpoint;
                endpoint.Dispose();
            }
            // Never fall back to a virtual cable: monitoring into a cable is
            // inaudible at best and a feedback path at worst.
            return null;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { return null; }
    }

    public static MMDevice? OpenAudibleRenderDevice(string? excludeId = null) =>
        OpenListenRenderDevice(null, excludeId);

    public static AudioEndpointInfo? ResolveListenRenderEndpoint(
        string? preferredId = null, string? excludeId = null)
    {
        using var device = OpenListenRenderDevice(preferredId, excludeId);
        return device is null ? null
            : new AudioEndpointInfo(device.ID, device.FriendlyName, "Render", device.State.ToString());
    }

    public static AudioEndpointInfo? ResolveAudibleRenderEndpoint(string? excludeId = null) =>
        ResolveListenRenderEndpoint(null, excludeId);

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
