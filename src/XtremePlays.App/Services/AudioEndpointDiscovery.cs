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

    /// <summary>Friendly name for one endpoint id, resolved directly from
    /// Windows. The browser setSinkId route needs the hearing device's
    /// name on the first page load, before Audio Studio has enumerated
    /// endpoints — looking it up in that (still empty) list used to
    /// silently reset browser music to the system default.</summary>
    public static string? GetEndpointName(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(id);
            return device.FriendlyName;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { return null; }
    }

    public static bool IsEndpointActive(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(id);
            return device.State == DeviceState.Active;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { return false; }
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

/// <summary>Device hotplug + default-device watcher. NAudio's
/// IMMNotificationClient is internal, so this polls every 2 seconds and
/// raises Changed when the active endpoint set OR any role default
/// (Console / Multimedia / Communications, render + capture) differs.
/// The defaults must be in the signature: switching Windows output from
/// headphone to speaker changes no endpoint ids, and without it the
/// local monitor stayed bound to the old default ("speaker selected,
/// sound only in the headphone") and sharing never re-routed.</summary>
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
            if (current.Length > 0 && current != _signature)
            {
                _signature = current;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    private static string Signature()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var parts = new List<string>();
            foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
            foreach (var role in new[] { Role.Console, Role.Multimedia, Role.Communications })
            {
                try
                {
                    using var def = enumerator.GetDefaultAudioEndpoint(flow, role);
                    parts.Add($"{flow}/{role}={def.ID}");
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException)
                {
                    parts.Add($"{flow}/{role}=");
                }
            }
            using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);
            var ids = new List<string>();
            foreach (var endpoint in endpoints)
            {
                using (endpoint) ids.Add(endpoint.ID);
            }
            ids.Sort(StringComparer.Ordinal);
            parts.AddRange(ids);
            return string.Join("|", parts);
        }
        catch { return string.Empty; }
    }

    public void Dispose() => _timer.Dispose();
}
