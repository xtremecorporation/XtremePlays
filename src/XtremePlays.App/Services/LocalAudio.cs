using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace XtremePlays.App.Services;

/// <summary>Plays local sources (SFX + Downloads) on the hearing output
/// when audio sharing is off. Exactly one consumer pulls the sources at
/// a time: sharing router OR this monitor, never both.
///
/// Routing: an explicit hearing device is opened by id. "System default"
/// uses WASAPI automatic stream routing
/// (WasapiPlayerBuilder.WithDefaultDeviceStreamRouting, Windows 10
/// 1607+): Windows itself transfers the stream when the default render
/// device changes, so SFX/Downloads follow a headphone→speaker switch
/// with no restart and no gap. Binding the then-current default device
/// by id (the old behaviour) stranded playback on the old device.</summary>
public sealed class LocalMonitorPlayer : IDisposable
{
    private readonly ISampleSource[] _sources;
    private readonly object _gate = new();
    private WasapiPlayer? _player;
    private MMDevice? _device;
    private int _generation;
    private bool _startPending;
    private float _peak;

    public LocalMonitorPlayer(IReadOnlyList<ISampleSource> sources) => _sources = sources.ToArray();
    /// <summary>Chosen hearing device; null = system default (follows
    /// Windows). Set before Start, or call Restart to apply.</summary>
    public string? PreferredDeviceId { get; set; }
    public string? CurrentDeviceName { get; private set; }
    public bool IsRunning { get { lock (_gate) return _player is not null || _startPending; } }
    public float PeakLevel => Volatile.Read(ref _peak);

    /// <summary>Re-open on the (new) preferred device immediately.</summary>
    public void Restart()
    {
        var wasRunning = IsRunning;
        Stop();
        if (wasRunning) Start();
    }

    public async Task RestartAsync()
    {
        var wasRunning = IsRunning;
        Stop();
        if (wasRunning) await StartAsync();
    }

    public void Start() => _ = StartAsync();

    public async Task StartAsync()
    {
        int generation;
        lock (_gate)
        {
            if (_player is not null || _startPending) return;
            _startPending = true;
            generation = ++_generation;
        }
        WasapiPlayer? player = null;
        MMDevice? device = null;
        try
        {
            var builder = new WasapiPlayerBuilder()
                .WithSharedMode().WithLatency(100)
                .WithCategory(AudioStreamCategory.Media)
                .WithMmcssThreadPriority("Playback");
            string? deviceName;
            if (string.IsNullOrWhiteSpace(PreferredDeviceId))
            {
                // Follow the Windows default render device live.
                builder.WithDefaultDeviceStreamRouting();
                deviceName = AudioEndpointDiscovery.ResolveListenRenderEndpoint()?.Name;
            }
            else
            {
                device = AudioEndpointDiscovery.OpenListenRenderDevice(PreferredDeviceId);
                if (device is not null) builder.WithDevice(device);
                else builder.WithDefaultDeviceStreamRouting();
                deviceName = device?.FriendlyName
                    ?? AudioEndpointDiscovery.ResolveListenRenderEndpoint()?.Name;
            }
            player = await builder.BuildAsync();
            lock (_gate)
            {
                if (generation != _generation)
                {
                    // Stopped/restarted while activating: drop this one.
                    try { player.Dispose(); } catch { }
                    try { device?.Dispose(); } catch { }
                    return;
                }
                _player = player;
                _device = device;
                _startPending = false;
                CurrentDeviceName = deviceName;
            }
            player.PlaybackStopped += (_, e) =>
            {
                if (e.Exception is null) return;
                CrashLog.Write("LocalMonitor", e.Exception);
                // Device invalidated (unplug / format change): re-open
                // once on the current hearing/default device instead of
                // staying silently dead until the next SFX click.
                lock (_gate)
                {
                    if (generation != _generation || !ReferenceEquals(_player, player)) return;
                }
                _ = RecoverAsync(generation);
            };
            CrashLog.Step($"LocalMonitor started on '{CurrentDeviceName ?? "system default"}'" +
                          (string.IsNullOrWhiteSpace(PreferredDeviceId) ? " (follows Windows default)" : ""));
            player.Init(new PullProvider(_sources, peak => Volatile.Write(ref _peak, peak)));
            player.Play();
        }
        catch (Exception ex)
        {
            CrashLog.Write("LocalMonitor", ex);
            try { player?.Dispose(); } catch { }
            try { device?.Dispose(); } catch { }
            lock (_gate)
            {
                if (generation == _generation)
                {
                    _startPending = false;
                    if (ReferenceEquals(_player, player)) _player = null;
                    if (ReferenceEquals(_device, device)) _device = null;
                    CurrentDeviceName = null;
                }
            }
        }
    }

    private async Task RecoverAsync(int generation)
    {
        await Task.Delay(600);
        lock (_gate)
        {
            if (generation != _generation) return;
        }
        Stop();
        await StartAsync();
    }

    /// <summary>Refresh the displayed device name after a Windows
    /// default change (the stream itself already followed it).</summary>
    public void RefreshCurrentDeviceName()
    {
        if (!string.IsNullOrWhiteSpace(PreferredDeviceId)) return;
        CurrentDeviceName = AudioEndpointDiscovery.ResolveListenRenderEndpoint()?.Name
                            ?? CurrentDeviceName;
    }

    public void Stop()
    {
        WasapiPlayer? player;
        MMDevice? device;
        lock (_gate)
        {
            _generation++;
            _startPending = false;
            player = _player; _player = null;
            device = _device; _device = null;
            CurrentDeviceName = null;
        }
        try { player?.Stop(); } catch { }
        try { player?.Dispose(); } catch { }
        try { device?.Dispose(); } catch { }
        Volatile.Write(ref _peak, 0);
    }

    public void Dispose() => Stop();

    private sealed class PullProvider(ISampleSource[] sources, Action<float> reportPeak) : IWaveProvider
    {
        private float[] _scratch = [];
        public WaveFormat WaveFormat => AudioMixingRouter.MixFormat;
        public int Read(Span<byte> destination)
        {
            var sampleBytes = destination.Length - destination.Length % sizeof(float);
            var samples = MemoryMarshal.Cast<byte, float>(destination[..sampleBytes]);
            samples.Clear();
            if (_scratch.Length < samples.Length) _scratch = new float[samples.Length];
            Array.Clear(_scratch, 0, samples.Length);
            foreach (var source in sources)
            {
                try { source.ReadSamples(_scratch, 0, samples.Length); } catch { }
            }
            var peak = 0f;
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = AudioMixingRouter.Limit(_scratch[i]);
                peak = Math.Max(peak, Math.Abs(samples[i]));
            }
            reportPeak(peak);
            return sampleBytes;
        }
    }
}

/// <summary>Real output level for the visualizer: WASAPI peak meter of
/// the hearing render device (explicit choice, else the Console-role
/// default — the same default browser music and the local monitor
/// follow; the Multimedia default can be a different device and made
/// the meter watch the wrong output).</summary>
public sealed class LevelMeterService : IDisposable
{
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private string? _deviceId;
    private DateTime _lastRefresh = DateTime.MinValue;

    /// <summary>Explicit hearing device to meter; null = Console default.</summary>
    public string? PreferredDeviceId { get; set; }

    public float Peak
    {
        get
        {
            try
            {
                if (_device is null || DateTime.UtcNow - _lastRefresh > TimeSpan.FromSeconds(5))
                    Refresh();
                return _device?.AudioMeterInformation.MasterPeakValue ?? 0f;
            }
            catch
            {
                _device = null;
                _deviceId = null;
                return 0f;
            }
        }
    }

    private void Refresh()
    {
        _lastRefresh = DateTime.UtcNow;
        _enumerator ??= new MMDeviceEnumerator();
        MMDevice? fresh = null;
        if (!string.IsNullOrWhiteSpace(PreferredDeviceId))
        {
            try
            {
                var candidate = _enumerator.GetDevice(PreferredDeviceId);
                if (candidate.State == DeviceState.Active) fresh = candidate;
                else candidate.Dispose();
            }
            catch { /* fall through to default */ }
        }
        fresh ??= _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        if (fresh.ID == _deviceId && _device is not null)
        {
            fresh.Dispose();
            return;
        }
        _device?.Dispose();
        _device = fresh;
        _deviceId = fresh.ID;
    }

    public void Dispose()
    {
        _device?.Dispose();
        _enumerator?.Dispose();
    }
}
