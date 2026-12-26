using System.Diagnostics;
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
/// monitor feedback); browser music + Downloads + SFX go to the cable
/// AND the hearing monitor. SFX has its own buffer/gain path: it is not
/// subject to the music gain or the music mute (muting music used to
/// silently kill SFX in Discord while it still played locally).
/// Soft limiter instead of hard clipping; device errors surface through
/// Faulted (generation-guarded, so a stale recorder from a previous run
/// cannot fault the current one) for the shell's auto-restart.</summary>
public sealed class AudioMixingRouter : IDisposable
{
    public const int SampleRate = 48_000;
    public const int Channels = 2;
    public static WaveFormat MixFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

    private readonly List<FloatBuffer> _voiceBuffers = [];
    private readonly List<FloatBuffer> _musicBuffers = [];
    private readonly List<FloatBuffer> _sfxBuffers = [];
    private readonly List<Mixer> _mixers = [];
    private readonly List<MMDevice> _devices = [];
    private readonly List<WasapiRecorder> _micRecorders = [];
    private readonly List<RnNoiseService> _rnNoiseSessions = [];
    private readonly List<WasapiPlayer> _players = [];
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private MMDeviceEnumerator? _enumerator;
    private WasapiRecorder? _browserRecorder;
    private Timer? _localPullTimer;
    private FloatBuffer[] _musicTargets = [];
    private FloatBuffer[] _sfxTargets = [];
    private ISampleSource[] _musicLocalSources = [];
    private ISampleSource[] _sfxSources = [];
    private readonly float[] _localScratch = new float[SampleRate * Channels / 10];
    private readonly Stopwatch _pullClock = new();
    private double _pullRemainderFrames;
    private int _generation;

    public bool IsRunning { get; private set; }
    /// <summary>WebView2 browser process captured by this run (0 = none).</summary>
    public uint BrowserProcessId { get; private set; }
    /// <summary>True when process-loopback capture actually started.</summary>
    public bool BrowserCaptureActive { get; private set; }
    /// <summary>Endpoint ids this run depends on (mics, cable, monitor),
    /// for the shell's hotplug restart decision.</summary>
    public IReadOnlyList<string> ActiveDeviceIds { get; private set; } = [];
    public float VoiceLevel => _mixers.FirstOrDefault()?.VoiceLevel ?? 0;
    public float MusicLevel => _mixers.FirstOrDefault()?.MusicLevel ?? 0;
    public float OutputLevel => _mixers.FirstOrDefault()?.OutputLevel ?? 0;
    public event EventHandler<string>? Faulted;

    /// <param name="musicLocalSources">Local sources mixed as music
    /// (Downloads): music gain + music mute apply.</param>
    /// <param name="sfxSources">Soundboard sources: own path, music
    /// gain/mute do NOT apply (their own volume control does).</param>
    [SupportedOSPlatform("windows10.0.19041")]
    public async Task StartAsync(
        IReadOnlyCollection<string> microphoneIds, string callOutputId,
        IReadOnlyCollection<string> monitorOutputIds, uint browserProcessId,
        float voiceGain, float musicGain, float masterGain,
        bool voiceMuted, bool musicMuted,
        IReadOnlyList<ISampleSource> musicLocalSources,
        IReadOnlyList<ISampleSource>? sfxSources = null,
        bool noiseReduction = true)
    {
        // Serialize starts: a device-change restart racing a manual
        // start/stop used to interleave device lists and recorders.
        await _startGate.WaitAsync();
        try
        {
            Stop();
            var generation = _generation;
            BrowserProcessId = browserProcessId;
            BrowserCaptureActive = false;
            await StartCoreAsync(microphoneIds, callOutputId, monitorOutputIds,
                browserProcessId, voiceGain, musicGain, masterGain,
                voiceMuted, musicMuted, musicLocalSources,
                sfxSources ?? [], noiseReduction, generation);
        }
        finally { _startGate.Release(); }
    }

    [SupportedOSPlatform("windows10.0.19041")]
    private async Task StartCoreAsync(
        IReadOnlyCollection<string> microphoneIds, string callOutputId,
        IReadOnlyCollection<string> monitorOutputIds, uint browserProcessId,
        float voiceGain, float musicGain, float masterGain,
        bool voiceMuted, bool musicMuted,
        IReadOnlyList<ISampleSource> musicLocalSources,
        IReadOnlyList<ISampleSource> sfxSources, bool noiseReduction, int generation)
    {
        try
        {
            var mics = microphoneIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray();
            if (mics.Length == 0)
                throw new InvalidOperationException("Choose at least one active microphone for the voice input.");
            var outputs = new[] { callOutputId }
                .Concat(monitorOutputIds.Where(id => !string.IsNullOrWhiteSpace(id)))
                .Distinct().ToArray();
            _musicLocalSources = musicLocalSources.ToArray();
            _sfxSources = sfxSources.ToArray();
            _enumerator = new MMDeviceEnumerator();

            var micDevices = mics.Select(id => GetDevice(id, DataFlow.Capture)).ToList();
            // Feedback guard: a virtual-cable capture device (CABLE Output)
            // as "microphone" feeds the cable mix straight back into itself
            // — endless voice repeat. Never allow it.
            foreach (var mic in micDevices)
                if (AudioEndpointDiscovery.IsVirtualCableName(mic.FriendlyName))
                    throw new InvalidOperationException(
                        $"'{mic.FriendlyName}' is a virtual cable, not a microphone. " +
                        "Choose your real microphone in Audio Studio.");
            var outputDevices = outputs.Select(id => GetDevice(id, DataFlow.Render)).ToList();
            // Call output must be the virtual cable: sending the mix to real
            // speakers makes the user hear their own voice and the mic
            // re-captures it (echo loop).
            if (!AudioEndpointDiscovery.IsVirtualCableName(outputDevices[0].FriendlyName))
                throw new InvalidOperationException(
                    "Call output must be the virtual cable (CABLE Input), not speakers/headphones. " +
                    "Choose CABLE Input as call output; use Monitor to hear the music yourself.");
            // Monitors: never a virtual cable, never the call output itself.
            for (var i = outputDevices.Count - 1; i >= 1; i--)
            {
                if (!AudioEndpointDiscovery.IsVirtualCableName(outputDevices[i].FriendlyName)) continue;
                CrashLog.Step($"Sharing monitor '{outputDevices[i].FriendlyName}' skipped: virtual cable");
                outputDevices[i].Dispose();
                outputDevices.RemoveAt(i);
            }
            _devices.AddRange(micDevices);
            _devices.AddRange(outputDevices);
            ActiveDeviceIds = _devices.Select(d => d.ID).ToArray();

            foreach (var _ in outputDevices)
            {
                // Voice/music get a small jitter prime (see FloatBuffer):
                // capture packets and render pulls are phase-offset, and
                // an unprimed FIFO underruns into silence gaps. SFX is
                // unprimed so short sounds are never held back.
                _voiceBuffers.Add(new FloatBuffer(SampleRate * Channels, primeSamples: SampleRate * Channels * 30 / 1000));
                _musicBuffers.Add(new FloatBuffer(SampleRate * Channels, primeSamples: SampleRate * Channels * 30 / 1000));
                _sfxBuffers.Add(new FloatBuffer(SampleRate * Channels));
            }

            // AI noise reduction is RNNoise (one session per mic). The mix
            // format is already 48 kHz stereo float, matching RNNoise's
            // 48 kHz mono frames after downmix — no resampling. If
            // rnnoise.dll is unavailable, a silent internal safety fallback
            // (high-pass + minimal gate) keeps sharing working; it is not a
            // user-facing option. Gain order is unchanged: mic -> noise
            // reduction -> voice gain -> master -> limiter (in Mixer).
            var rnNoiseAvailable = noiseReduction && RnNoiseService.IsAvailable;
            foreach (var mic in micDevices)
            {
                // Shared mode + AutoConvertPcm: the Windows engine converts
                // the mic's native format to 48 kHz stereo float exactly
                // once. Deliberately NOT WithCommunicationsMode: that
                // engages Windows AEC/noise-suppression/AGC on top of
                // RNNoise — double processing, pumping, unclear voice.
                var recorder = new WasapiRecorderBuilder()
                    .WithDevice(mic).WithFormat(MixFormat).WithBufferLength(50)
                    .WithMmcssThreadPriority("Capture").Build();
                var callVoice = _voiceBuffers[0]; // voice: cable only
                var rnNoise = rnNoiseAvailable ? RnNoiseService.TryCreate() : null;
                if (rnNoise is not null) _rnNoiseSessions.Add(rnNoise);
                var fallback = rnNoise is null && noiseReduction ? new MicFallbackGate() : null;
                var scratch = new float[SampleRate * Channels / 10];
                var denoised = new float[scratch.Length + RnNoiseService.FrameSize * Channels];
                recorder.DataAvailable += (buffer, _, _, _) =>
                {
                    var samples = MemoryMarshal.Cast<byte, float>(buffer);
                    if (rnNoise is null && fallback is null) { callVoice.Write(samples); return; }
                    for (var offset = 0; offset < samples.Length; offset += scratch.Length)
                    {
                        var chunk = samples.Slice(offset, Math.Min(scratch.Length, samples.Length - offset));
                        if (rnNoise is not null)
                        {
                            var written = rnNoise.ProcessStereo(chunk, denoised);
                            if (written > 0) callVoice.Write(denoised.AsSpan(0, written));
                        }
                        else
                        {
                            chunk.CopyTo(scratch);
                            fallback!.Process(scratch.AsSpan(0, chunk.Length));
                            callVoice.Write(scratch.AsSpan(0, chunk.Length));
                        }
                    }
                };
                recorder.RecordingStopped += (_, e) => ReportFault(generation, "Microphone", e.Exception);
                _micRecorders.Add(recorder);
            }
            var noiseEngine = !noiseReduction ? "off"
                : _rnNoiseSessions.Count > 0 ? "rnnoise"
                : "fallback-highpass-gate (rnnoise.dll unavailable)";

            // Browser music capture: ONLY the WebView2 browser process tree.
            // Never our own process — including it captures our monitor and
            // cable render streams and re-mixes them (voice/SFX echo loop).
            // No browser open yet = no browser capture; SFX/Downloads still
            // flow through the dedicated local pull timer below.
            _musicTargets = _musicBuffers.ToArray();
            _sfxTargets = _sfxBuffers.ToArray();
            if (browserProcessId != 0 && browserProcessId != (uint)Environment.ProcessId)
            {
                try
                {
                    _browserRecorder = await new WasapiRecorderBuilder()
                        .WithFormat(MixFormat).WithBufferLength(50)
                        .WithMmcssThreadPriority("Capture")
                        .WithProcessLoopback(browserProcessId, ProcessLoopbackMode.IncludeTargetProcessTree)
                        .BuildAsync();
                    var musicTargets = _musicTargets;
                    _browserRecorder.DataAvailable += (buffer, _, _, _) =>
                    {
                        var samples = MemoryMarshal.Cast<byte, float>(buffer);
                        foreach (var target in musicTargets) target.Write(samples);
                    };
                    _browserRecorder.RecordingStopped += (_, e) => ReportFault(generation, "Browser audio", e.Exception);
                    BrowserCaptureActive = true;
                }
                catch (Exception ex)
                {
                    // A dead/restarting browser process must not kill the
                    // whole share: voice + SFX keep flowing, and the shell
                    // watchdog restarts the router when a browser process
                    // (re)appears.
                    CrashLog.Write("BrowserCaptureStart", ex);
                    CrashLog.Step($"Sharing: browser capture unavailable for pid {browserProcessId}: {ex.Message}");
                    TryDispose(_browserRecorder);
                    _browserRecorder = null;
                    BrowserCaptureActive = false;
                }
            }
            else CrashLog.Step("Sharing: no browser process yet, browser capture skipped");

            for (var i = 0; i < outputDevices.Count; i++)
            {
                var mixer = new Mixer(_voiceBuffers[i], _musicBuffers[i], _sfxBuffers[i]);
                mixer.SetGains(voiceGain, musicGain, masterGain);
                mixer.SetMutes(voiceMuted, musicMuted);
                // Shared mode: engine converts 48 kHz float to the device
                // mix format once (cable is normally 48 kHz already, so
                // the Discord path is resample-free in the common case).
                // Category Media, not Communications: a communications
                // stream makes Windows duck other audio.
                var player = new WasapiPlayerBuilder()
                    .WithDevice(outputDevices[i]).WithSharedMode().WithLatency(100)
                    .WithCategory(AudioStreamCategory.Media)
                    .WithMmcssThreadPriority("Playback").Build();
                player.Init(mixer);
                player.PlaybackStopped += (_, e) => ReportFault(generation, "Audio output", e.Exception);
                _mixers.Add(mixer);
                _players.Add(player);
            }

            foreach (var player in _players) player.Play();
            foreach (var recorder in _micRecorders) recorder.StartRecording();
            _browserRecorder?.StartRecording();
            // SFX/Downloads pulled on a steady clock, NOT from browser
            // packets: WASAPI loopback delivers nothing while the browser
            // is silent and bursts otherwise, which made SFX glitch.
            // The amount pulled is computed from ELAPSED time, not a
            // fixed 10 ms per tick: the Windows timer granularity is
            // ~15.6 ms, so a fixed 10 ms pull delivered SFX to Discord
            // at ~64% of real time — buffer starvation, gaps, "SFX
            // sometimes missing/unclear in Discord" while it sounded
            // fine locally (the local monitor pulls on the WASAPI clock).
            _pullClock.Restart();
            _pullRemainderFrames = 0;
            if (generation != _generation)
            {
                // Stop() landed while starting (user stop during a
                // restart): do not resurrect a stopped share.
                Stop();
                return;
            }
            _localPullTimer = new Timer(_ =>
            {
                try { PullLocalSourcesElapsed(); } catch { }
            }, null, 0, 5);
            IsRunning = true;
            CrashLog.Step($"Audio sharing started; noiseReduction engine={noiseEngine}");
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

    private void PullLocalSourcesElapsed()
    {
        var elapsedFrames = _pullClock.Elapsed.TotalSeconds * SampleRate + _pullRemainderFrames;
        _pullClock.Restart();
        // Cap catch-up after a stall (sleep, debugger, CPU spike) so a
        // burst of stale audio is never dumped into the call.
        var frames = (int)Math.Min(elapsedFrames, SampleRate / 10); // 100 ms
        _pullRemainderFrames = Math.Min(elapsedFrames - frames, SampleRate / 100.0);
        if (frames <= 0) return;
        PullLocalSources(_musicLocalSources, frames * Channels, _musicTargets);
        PullLocalSources(_sfxSources, frames * Channels, _sfxTargets);
    }

    private void PullLocalSources(ISampleSource[] sources, int sampleCount, FloatBuffer[] targets)
    {
        if (sources.Length == 0 || targets.Length == 0) return;
        var remaining = sampleCount;
        while (remaining > 0)
        {
            var count = Math.Min(remaining, _localScratch.Length);
            count -= count % Channels;
            if (count <= 0) return;
            Array.Clear(_localScratch, 0, count);
            // Active state BEFORE the read: a sound that ends inside
            // this read has already removed itself afterwards, and its
            // tail samples in the scratch were being dropped.
            var any = sources.Any(s => s.HasActiveSounds);
            foreach (var source in sources)
            {
                try { source.ReadSamples(_localScratch, 0, count); }
                catch { /* audio thread: never throw */ }
            }
            if (any)
                foreach (var target in targets) target.Write(_localScratch.AsSpan(0, count));
            remaining -= count;
        }
    }

    private void ReportFault(int generation, string what, Exception? exception)
    {
        if (exception is null || !IsRunning || generation != _generation) return;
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
        _generation++;
        BrowserCaptureActive = false;
        ActiveDeviceIds = [];
        try { _localPullTimer?.Dispose(); } catch { }
        _localPullTimer = null;
        foreach (var r in _micRecorders) try { r.StopRecording(); } catch { }
        try { _browserRecorder?.StopRecording(); } catch { }
        foreach (var p in _players) try { p.Stop(); } catch { }
        foreach (var r in _micRecorders) TryDispose(r);
        foreach (var s in _rnNoiseSessions) TryDispose(s);
        _rnNoiseSessions.Clear();
        TryDispose(_browserRecorder);
        foreach (var p in _players) TryDispose(p);
        foreach (var d in _devices) TryDispose(d);
        TryDispose(_enumerator);
        _micRecorders.Clear(); _browserRecorder = null; _players.Clear();
        _devices.Clear(); _enumerator = null; _mixers.Clear();
        _musicTargets = []; _sfxTargets = [];
        _voiceBuffers.Clear(); _musicBuffers.Clear(); _sfxBuffers.Clear();
        _musicLocalSources = []; _sfxSources = [];
        if (wasRunning) CrashLog.Step("Audio sharing stopped");
    }

    public void Dispose() => Stop();
    private static void TryDispose(IDisposable? item) { try { item?.Dispose(); } catch { } }

    /// <summary>Soft limiter: fully transparent below 0.92, tanh knee
    /// above, asymptote 1.0 — no hard clipping. The old 0.85 knee was
    /// already colouring loud-but-clean music/SFX peaks.</summary>
    internal static float Limit(float sample)
    {
        var a = Math.Abs(sample);
        if (a <= 0.92f) return sample;
        var limited = 0.92f + 0.08f * MathF.Tanh((a - 0.92f) / 0.08f);
        return Math.Sign(sample) * limited;
    }

    /// <summary>Silent safety fallback ONLY, used when the user enabled AI
    /// noise reduction but rnnoise.dll failed to load — sharing must never
    /// break. Not a user-facing system or option: 120 Hz high-pass plus a
    /// minimal fixed-threshold gate. The old adaptive expander was removed
    /// in 3.0.4; RNNoise is the noise-reduction engine.
    /// Audio-thread safe, no allocation.</summary>
    private sealed class MicFallbackGate
    {
        private float _hpL, _hpR, _inL, _inR;
        private float _env;
        private float _gain = 1f;

        public void Process(Span<float> s)
        {
            for (var i = 0; i + 1 < s.Length; i += 2)
            {
                // one-pole high-pass ~120 Hz @48k (rumble/fan hum)
                _hpL = 0.984f * (_hpL + s[i] - _inL); _inL = s[i];
                _hpR = 0.984f * (_hpR + s[i + 1] - _inR); _inR = s[i + 1];
                var level = Math.Max(Math.Abs(_hpL), Math.Abs(_hpR));
                _env = level > _env ? _env + (level - _env) * 0.25f
                                     : _env + (level - _env) * 0.00035f;
                var target = _env > 0.008f ? 1f : 0.05f; // closed: about -26 dB
                _gain += (target - _gain) * (target > _gain ? 0.006f : 0.00025f);
                s[i] = _hpL * _gain;
                s[i + 1] = _hpR * _gain;
            }
        }
    }

    private sealed class Mixer(FloatBuffer voice, FloatBuffer music, FloatBuffer sfx) : IWaveProvider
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
            // SFX: own path at unity here (the soundboard volume is
            // applied in SfxService) — music gain/mute must not touch it.
            sfx.MixInto(samples, 1f);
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

    private sealed class FloatBuffer(int capacity, int primeSamples = 0)
    {
        private readonly float[] _buffer = new float[capacity];
        private readonly object _gate = new();
        private int _head, _count;
        private bool _primed = primeSamples <= 0;
        // Drift control: capture and render clocks differ slightly, so the
        // fill slowly grows or shrinks. Trim in small 5 ms steps spread
        // over successive writes instead of one 200 ms cut (audible gap).
        private const int MaxFill = SampleRate * Channels * 2 / 5;   // 400 ms
        private const int TargetFill = SampleRate * Channels / 5;    // 200 ms
        private const int TrimStep = SampleRate * Channels * 5 / 1000; // 5 ms

        public void Write(ReadOnlySpan<float> source)
        {
            lock (_gate)
            {
                if (_count > MaxFill)
                {
                    var drop = Math.Min(_count - TargetFill, TrimStep);
                    drop -= drop % Channels;
                    _head = (_head + drop) % _buffer.Length;
                    _count -= drop;
                }
                if (source.Length >= _buffer.Length)
                    source = source[^_buffer.Length..];
                var overflow = _count + source.Length - _buffer.Length;
                if (overflow > 0)
                {
                    _head = (_head + overflow) % _buffer.Length;
                    _count -= overflow;
                }
                var tail = (_head + _count) % _buffer.Length;
                var first = Math.Min(source.Length, _buffer.Length - tail);
                source[..first].CopyTo(_buffer.AsSpan(tail));
                if (first < source.Length)
                    source[first..].CopyTo(_buffer.AsSpan(0));
                _count += source.Length;
            }
        }

        public float MixInto(Span<float> destination, float gain)
        {
            var peak = 0f;
            lock (_gate)
            {
                // Jitter prime: hold output (silence) until a small
                // cushion exists, so capture/render phase offset does
                // not underrun into gaps. Re-primes after a full drain
                // (source paused/stopped) for the same reason.
                if (!_primed)
                {
                    if (_count < primeSamples) return 0f;
                    _primed = true;
                }
                var n = Math.Min(destination.Length, _count);
                for (var i = 0; i < n; i++)
                {
                    var sample = _buffer[_head];
                    _head = (_head + 1) % _buffer.Length;
                    destination[i] += sample * gain;
                    peak = Math.Max(peak, Math.Abs(sample));
                }
                _count -= n;
                if (primeSamples > 0 && _count == 0 && n < destination.Length)
                    _primed = false; // underran: rebuild the cushion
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
