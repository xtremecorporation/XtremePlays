using NAudio.Wave;

namespace XtremePlays.App.Services;

/// <summary>Plays the combined SFX/offline-download sample source on the local
/// speakers when audio sharing (the bridge) is not running.</summary>
public sealed class LocalMonitorPlayer : IDisposable
{
    private WaveOut? _output;
    public Func<float[], int>? SampleSource { get; set; }
    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;

    public void Start()
    {
        if (IsPlaying) return;
        Stop();
        _output = new WaveOut();
        _output.Init(new PullProvider(() => SampleSource));
        _output.Play();
    }

    public void Stop()
    {
        try { _output?.Stop(); } catch { }
        _output?.Dispose();
        _output = null;
    }

    public void Dispose() => Stop();

    private sealed class PullProvider(Func<Func<float[], int>?> sourceAccessor) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2);

        public int Read(Span<float> buffer)
        {
            buffer.Clear();
            var source = sourceAccessor();
            if (source is null) return buffer.Length;
            var temp = new float[buffer.Length];
            source(temp);
            temp.AsSpan().CopyTo(buffer);
            return buffer.Length;
        }
    }
}
