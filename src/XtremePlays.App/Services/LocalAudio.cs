using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace XtremePlays.App.Services;

/// <summary>Plays local sources (SFX + Downloads) on the default output when
/// audio sharing is off. Exactly one consumer pulls the sources at a time:
/// sharing router OR this monitor, never both.</summary>
public sealed class LocalMonitorPlayer : IDisposable
{
    private readonly ISampleSource[] _sources;
    private WasapiPlayer? _player;
    private MMDevice? _device;
    private float _peak;

    public LocalMonitorPlayer(IReadOnlyList<ISampleSource> sources) => _sources = sources.ToArray();
    /// <summary>Chosen listen device; null = system default (same output
    /// browser music uses). Set before Start, or call Restart to apply.</summary>
    public string? PreferredDeviceId { get; set; }
    public string? CurrentDeviceName { get; private set; }
    public bool IsRunning => _player is not null;

    /// <summary>Re-open on the (new) preferred device immediately.</summary>
    public void Restart()
    {
        var wasRunning = IsRunning;
        Stop();
        if (wasRunning) Start();
    }
    public float PeakLevel => Volatile.Read(ref _peak);

    public void Start()
    {
        if (_player is not null) return;
        try
        {
            _device = AudioEndpointDiscovery.OpenListenRenderDevice(PreferredDeviceId);
            var builder = new WasapiPlayerBuilder().WithSharedMode().WithLatency(100);
            if (_device is not null) builder.WithDevice(_device);
            _player = builder.Build();
            CurrentDeviceName = _device?.FriendlyName;
            CrashLog.Step(_device is null
                ? "LocalMonitor started on system default output"
                : $"LocalMonitor started on '{_device.FriendlyName}'");
            _player.Init(new PullProvider(_sources, peak => Volatile.Write(ref _peak, peak)));
            _player.Play();
        }
        catch (Exception ex)
        {
            CrashLog.Write("LocalMonitor", ex);
            Stop();
        }
    }

    public void Stop()
    {
        try { _player?.Stop(); } catch { }
        try { _player?.Dispose(); } catch { }
        _player = null;
        try { _device?.Dispose(); } catch { }
        _device = null;
        CurrentDeviceName = null;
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

/// <summary>Real output level for the visualizer: WASAPI peak meter of the
/// default render device (what the user actually hears), combined by the UI
/// with router/local peaks. Never a fake pattern; silence rests flat.</summary>
public sealed class LevelMeterService : IDisposable
{
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private DateTime _lastRefresh = DateTime.MinValue;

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
                return 0f;
            }
        }
    }

    private void Refresh()
    {
        _lastRefresh = DateTime.UtcNow;
        _enumerator ??= new MMDeviceEnumerator();
        var fresh = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        _device?.Dispose();
        _device = fresh;
    }

    public void Dispose()
    {
        _device?.Dispose();
        _enumerator?.Dispose();
    }
}
