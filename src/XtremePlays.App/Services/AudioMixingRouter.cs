using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace XtremePlays.App.Services;

/// <summary>Pull source for local audio (SFX, Downloads). 48 kHz stereo
/// float interleaved, additive mix, exactly one consumer at a time,
/// never blocks/throws on the audio thread.</summary>
public interface ISampleSource
{
    int ReadSamples(float[] buffer, int offset, int count);
    bool HasActiveSounds { get; }
    float PeakLevel { get; }
}

/// <summary>Browser process-loopback music + microphones mixed to a virtual
/// cable (call) and optional monitors. Voice goes to the cable only (no
/// monitor feedback); music + local SFX/Downloads go everywhere.
/// 3.0: soft limiter instead of hard clipping, RMS+peak levels, device
/// errors surface through Faulted instead of failing silently.</summary>
public sealed class AudioMixingRouter : IDisposable
{
    public const int SampleRate = 48_000;
    public const int Channels = 2;
    public static WaveFormat MixFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

    private readonly List<FloatBuffer> _voiceBuffers = [];
    private readonly List<FloatBuffer> _musicBuffers = [];
    private readonly List<Mixer> _mixers = [];
    private readonly List<MMDevice> _devices = [];
    private readonly List<WasapiRecorder> _micRecorders = [];
    private readonly List<WasapiPlayer> _players = [];
    private MMDeviceEnumerator? _enumerator;
    private WasapiRecorder? _browserRecorder;
    private ISampleSource[] _localSources = [];
    private readonly float[] _localScratch = new float[SampleRate * Channels / 10];

    public bool IsRunning { get; private set; }
    public float VoiceLevel => _mixers.FirstOrDefault()?.VoiceLevel ?? 0;
    public float MusicLevel => _mixers.FirstOrDefault()?.MusicLevel ?? 0;
    public float OutputLevel => _mixers.FirstOrDefault()?.OutputLevel ?? 0;
    public event EventHandler<string>? Faulted;

    [SupportedOSPlatform("windows10.0.19041")]
    public async Task StartAsync(
        IReadOnlyCollection<string> microphoneIds, string callOutputId,
        IReadOnlyCollection<string> monitorOutputIds, uint browserProcessId,
        float voiceGain, float musicGain, float masterGain,
        bool voiceMuted, bool musicMuted, IReadOnlyList<ISampleSource> localSources, bool noiseReduction = true)
    {
        Stop();
        try
        {
            var mics = microphoneIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray();
            if (mics.Length == 0)
                throw new InvalidOperationException("Choose at least one active microphone for the voice input.");
            var outputs = new[] { callOutputId }
                .Concat(monitorOutputIds.Where(id => !string.IsNullOrWhiteSpace(id)))
                .Distinct().ToArray();
            _localSources = localSources.ToArray();
            _enumerator = new MMDeviceEnumerator();

            var micDevices = mics.Select(id => GetDevice(id, DataFlow.Capture)).ToList();
            var outputDevices = outputs.Select(id => GetDevice(id, DataFlow.Render)).ToList();
            _devices.AddRange(micDevices);
            _devices.AddRange(outputDevices);

            foreach (var _ in outputDevices)
            {
                _voiceBuffers.Add(new FloatBuffer(SampleRate * Channels));
                _musicBuffers.Add(new FloatBuffer(SampleRate * Channels));
            }

            foreach (var mic in micDevices)
            {
                var recorder = new WasapiRecorderBuilder()
                    .WithDevice(mic).WithFormat(MixFormat).WithBufferLength(50).Build();
                var callVoice = _voiceBuffers[0]; // voice: cable only
                var denoiser = new VoiceDenoiser();
                var scratch = new float[SampleRate * Channels / 10];
                recorder.DataAvailable += (buffer, _, _, _) =>
                {
                    var samples = MemoryMarshal.Cast<byte, float>(buffer);
                    if (!noiseReduction) { callVoice.Write(samples); return; }
                    var n = Math.Min(samples.Length, scratch.Length);
                    samples[..n].CopyTo(scratch);
                    denoiser.Process(scratch.AsSpan(0, n));
                    callVoice.Write(scratch.AsSpan(0, n));
                };
                recorder.RecordingStopped += (_, e) => ReportFault("Microphone", e.Exception);
                _micRecorders.Add(recorder);
            }

            _browserRecorder = await new WasapiRecorderBuilder()
                .WithFormat(MixFormat).WithBufferLength(50)
                .WithProcessLoopback(browserProcessId, ProcessLoopbackMode.IncludeTargetProcessTree)
                .BuildAsync();
            var musicTargets = _musicBuffers.ToArray();
            _browserRecorder.DataAvailable += (buffer, _, _, _) =>
            {
                var samples = MemoryMarshal.Cast<byte, float>(buffer);
                foreach (var target in musicTargets) target.Write(samples);
                PullLocalSources(samples.Length, musicTargets);
            };
            _browserRecorder.RecordingStopped += (_, e) => ReportFault("Browser audio", e.Exception);

            for (var i = 0; i < outputDevices.Count; i++)
            {
                var mixer = new Mixer(_voiceBuffers[i], _musicBuffers[i]);
                mixer.SetGains(voiceGain, musicGain, masterGain);
                mixer.SetMutes(voiceMuted, musicMuted);
                var player = new WasapiPlayerBuilder()
                    .WithDevice(outputDevices[i]).WithSharedMode().WithLatency(100).Build();
                player.Init(mixer);
                player.PlaybackStopped += (_, e) => ReportFault("Audio output", e.Exception);
                _mixers.Add(mixer);
                _players.Add(player);
            }

            foreach (var player in _players) player.Play();
            foreach (var recorder in _micRecorders) recorder.StartRecording();
            _browserRecorder.StartRecording();
            IsRunning = true;
            CrashLog.Step("Audio sharing started");
        }
        catch { Stop(); throw; }
    }

    private MMDevice GetDevice(string id, DataFlow expected)
    {
        MMDevice device;
        try { device = _enumerator!.GetDevice(id); }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "A selected audio device is no longer available. Refresh devices and choose again.", ex);
        }
        if (device.DataFlow != expected)
        {
            device.Dispose();
            throw new InvalidOperationException($"Selected device is not a {expected} device.");
        }
        return device;
    }

    private void PullLocalSources(int sampleCount, FloatBuffer[] targets)
    {
        if (_localSources.Length == 0) return;
        var count = Math.Min(sampleCount, _localScratch.Length);
        count -= count % Channels;
        if (count <= 0) return;
        Array.Clear(_localScratch, 0, count);
        var any = false;
        foreach (var source in _localSources)
        {
            try { source.ReadSamples(_localScratch, 0, count); any |= source.HasActiveSounds; }
            catch { /* audio thread: never throw */ }
        }
        if (!any) return;
        foreach (var target in targets) target.Write(_localScratch.AsSpan(0, count));
    }

    private void ReportFault(string what, Exception? exception)
    {
        if (exception is null || !IsRunning) return;
        CrashLog.Write("AudioRouter", exception);
        Faulted?.Invoke(this, $"{what} stopped: {exception.Message}");
    }

    public void SetGains(float voice, float music, float master)
    {
        foreach (var mixer in _mixers) mixer.SetGains(voice, music, master);
    }

    public void SetMutes(bool voiceMuted, bool musicMuted)
    {
        foreach (var mixer in _mixers) mixer.SetMutes(voiceMuted, musicMuted);
    }

    public void Stop()
    {
        var wasRunning = IsRunning;
        IsRunning = false;
        foreach (var r in _micRecorders) try { r.StopRecording(); } catch { }
        try { _browserRecorder?.StopRecording(); } catch { }
        foreach (var p in _players) try { p.Stop(); } catch { }
        foreach (var r in _micRecorders) TryDispose(r);
        TryDispose(_browserRecorder);
        foreach (var p in _players) TryDispose(p);
        foreach (var d in _devices) TryDispose(d);
        TryDispose(_enumerator);
        _micRecorders.Clear(); _browserRecorder = null; _players.Clear();
        _devices.Clear(); _enumerator = null; _mixers.Clear();
        _voiceBuffers.Clear(); _musicBuffers.Clear(); _localSources = [];
        if (wasRunning) CrashLog.Step("Audio sharing stopped");
    }

    public void Dispose() => Stop();
    private static void TryDispose(IDisposable? item) { try { item?.Dispose(); } catch { } }

    /// <summary>Soft limiter: transparent below 0.85, tanh knee above.</summary>
    internal static float Limit(float sample)
    {
        var a = Math.Abs(sample);
        if (a <= 0.85f) return sample;
        var limited = 0.85f + 0.15f * MathF.Tanh((a - 0.85f) / 0.15f);
        return Math.Sign(sample) * limited;
    }

    /// <summary>Managed voice cleanup (zero-cost, no native DLL): 80 Hz
    /// high-pass removes rumble/fan hum, adaptive noise gate fades steady
    /// background noise between speech. Not Krisp/RNNoise-grade AI, but
    /// removes constant fan/room noise. Audio-thread safe, no allocation.</summary>
    private sealed class VoiceDenoiser
    {
        private float _hpL, _hpR, _inL, _inR, _env, _floor = 0.004f, _gain = 1f;
        public void Process(Span<float> s)
        {
            for (var i = 0; i + 1 < s.Length; i += 2)
            {
                // one-pole high-pass ~80Hz @48k
                _hpL = 0.989f * (_hpL + s[i] - _inL); _inL = s[i];
                _hpR = 0.989f * (_hpR + s[i + 1] - _inR); _inR = s[i + 1];
                var level = Math.Max(Math.Abs(_hpL), Math.Abs(_hpR));
                _env = Math.Max(level, _env * 0.9995f);
                if (_env < _floor * 2f) _floor = _floor * 0.999f + _env * 0.001f;
                var threshold = Math.Max(0.012f, _floor * 3.5f);
                var target = _env > threshold ? 1f : 0.12f;
                _gain += (target - _gain) * (target > _gain ? 0.02f : 0.0008f);
                s[i] = _hpL * _gain; s[i + 1] = _hpR * _gain;
            }
        }
    }

    private sealed class Mixer(FloatBuffer voice, FloatBuffer music) : IWaveProvider
    {
        private float _voiceGain = 1, _musicGain = 1, _masterGain = 1;
        private int _voiceMuted, _musicMuted;
        private float _voiceLevel, _musicLevel, _outputLevel;
        public WaveFormat WaveFormat => MixFormat;
        public float VoiceLevel => Volatile.Read(ref _voiceLevel);
        public float MusicLevel => Volatile.Read(ref _musicLevel);
        public float OutputLevel => Volatile.Read(ref _outputLevel);

        public void SetGains(float v, float m, float master)
        {
            Volatile.Write(ref _voiceGain, Math.Clamp(v, 0, 2));
            Volatile.Write(ref _musicGain, Math.Clamp(m, 0, 2));
            Volatile.Write(ref _masterGain, Math.Clamp(master, 0, 2));
        }
        public void SetMutes(bool v, bool m)
        {
            Volatile.Write(ref _voiceMuted, v ? 1 : 0);
            Volatile.Write(ref _musicMuted, m ? 1 : 0);
        }

        public int Read(Span<byte> destination)
        {
            var sampleBytes = destination.Length - destination.Length % sizeof(float);
            var samples = MemoryMarshal.Cast<byte, float>(destination[..sampleBytes]);
            samples.Clear();
            var voicePeak = Volatile.Read(ref _voiceMuted) == 1
                ? voice.Drain(samples.Length)
                : voice.MixInto(samples, Volatile.Read(ref _voiceGain));
            var musicPeak = Volatile.Read(ref _musicMuted) == 1
                ? music.Drain(samples.Length)
                : music.MixInto(samples, Volatile.Read(ref _musicGain));
            var master = Volatile.Read(ref _masterGain);
            var outputPeak = 0f;
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = Limit(samples[i] * master);
                outputPeak = Math.Max(outputPeak, Math.Abs(samples[i]));
            }
            Volatile.Write(ref _voiceLevel, voicePeak);
            Volatile.Write(ref _musicLevel, musicPeak);
            Volatile.Write(ref _outputLevel, outputPeak);
            return sampleBytes;
        }
    }

    private sealed class FloatBuffer(int capacity)
    {
        private readonly float[] _buffer = new float[capacity];
        private readonly object _gate = new();
        private int _head, _count;

        public void Write(ReadOnlySpan<float> source)
        {
            lock (_gate)
            {
                foreach (var sample in source)
                {
                    _buffer[(_head + _count) % _buffer.Length] = sample;
                    if (_count < _buffer.Length) _count++;
                    else _head = (_head + 1) % _buffer.Length; // drop oldest on overflow
                }
            }
        }

        public float MixInto(Span<float> destination, float gain)
        {
            var peak = 0f;
            lock (_gate)
            {
                var n = Math.Min(destination.Length, _count);
                for (var i = 0; i < n; i++)
                {
                    var sample = _buffer[_head];
                    _head = (_head + 1) % _buffer.Length;
                    destination[i] += sample * gain;
                    peak = Math.Max(peak, Math.Abs(sample));
                }
                _count -= n;
            }
            return peak;
        }

        public float Drain(int count)
        {
            lock (_gate)
            {
                var n = Math.Min(count, _count);
                var peak = 0f;
                for (var i = 0; i < n; i++)
                {
                    peak = Math.Max(peak, Math.Abs(_buffer[_head]));
                    _head = (_head + 1) % _buffer.Length;
                }
                _count -= n;
                return peak;
            }
        }
    }
}
