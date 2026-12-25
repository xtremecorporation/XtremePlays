using System.IO;
using System.Runtime.InteropServices;

namespace XtremePlays.App.Services;

/// <summary>RNNoise AI noise reduction (Xiph.Org, BSD-3-Clause) — the one
/// user-facing "AI noise reduction" engine. Native library: rnnoise.dll
/// beside the executable, built in CI from pinned xiph/rnnoise v0.2
/// (see packaging/build-rnnoise.ps1). Loaded lazily, exactly once, from the
/// app base directory only — never from PATH. If the DLL is missing or
/// fails to load, <see cref="IsAvailable"/> is false and the router uses a
/// silent internal safety fallback so sharing never breaks; that fallback
/// is not a user-facing option.
///
/// C API (include/rnnoise.h, xiph/rnnoise):
///   DenoiseState *rnnoise_create(RNNModel *model);            // NULL = default model
///   void rnnoise_destroy(DenoiseState *st);
///   float rnnoise_process_frame(DenoiseState *st, float *out, const float *in);
///   int rnnoise_get_frame_size();                             // 480
/// Frames are 480 mono samples at 48 kHz (10 ms). Samples are float in
/// 16-bit PCM range (about +/-32768), NOT normalized +/-1.0 — the upstream
/// demo feeds int16 values straight into the float buffer. The router mix
/// format is already 48 kHz stereo float, so no resampling is needed:
/// downmix to mono, scale up, process, scale back, upmix.
///
/// One instance per microphone (DenoiseState is stateful). ProcessStereo is
/// allocation-free after construction and safe to call from the capture
/// thread; Dispose is serialized against it.</summary>
public sealed class RnNoiseService : IDisposable
{
    public const int FrameSize = 480;          // 10 ms @ 48 kHz
    private const float PcmScale = 32768f;     // float +/-1.0 <-> int16 range

    // ---- native library, loaded once -------------------------------------
    private delegate IntPtr CreateFn(IntPtr model);
    private delegate void DestroyFn(IntPtr state);
    private delegate float ProcessFrameFn(IntPtr state, IntPtr output, IntPtr input);
    private delegate int GetFrameSizeFn();

    private sealed class Native
    {
        public required CreateFn Create;
        public required DestroyFn Destroy;
        public required ProcessFrameFn ProcessFrame;
    }

    private static readonly Lazy<Native?> Library = new(LoadNative);

    /// <summary>True when rnnoise.dll loaded and reports the expected
    /// 480-sample frame size. Triggers the one-time lazy load.</summary>
    public static bool IsAvailable => Library.Value is not null;

    private static Native? LoadNative()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "rnnoise.dll");
            if (!NativeLibrary.TryLoad(path, out var handle))
            {
                CrashLog.Step("RNNoise: rnnoise.dll not found beside the app; AI noise reduction unavailable");
                return null;
            }
            var getFrameSize = Marshal.GetDelegateForFunctionPointer<GetFrameSizeFn>(
                NativeLibrary.GetExport(handle, "rnnoise_get_frame_size"));
            var frameSize = getFrameSize();
            if (frameSize != FrameSize)
            {
                CrashLog.Step($"RNNoise: unexpected frame size {frameSize} (expected {FrameSize}); unavailable");
                return null;
            }
            return new Native
            {
                Create = Marshal.GetDelegateForFunctionPointer<CreateFn>(
                    NativeLibrary.GetExport(handle, "rnnoise_create")),
                Destroy = Marshal.GetDelegateForFunctionPointer<DestroyFn>(
                    NativeLibrary.GetExport(handle, "rnnoise_destroy")),
                ProcessFrame = Marshal.GetDelegateForFunctionPointer<ProcessFrameFn>(
                    NativeLibrary.GetExport(handle, "rnnoise_process_frame")),
            };
        }
        catch (Exception ex)
        {
            CrashLog.Step($"RNNoise: load failed ({ex.GetType().Name}: {ex.Message}); unavailable");
            return null;
        }
    }

    // ---- per-microphone state --------------------------------------------
    private readonly Native _native;
    private readonly object _gate = new();
    private IntPtr _state;
    // Pinned so their addresses can be handed to rnnoise_process_frame
    // without unsafe code or per-call pinning.
    private readonly float[] _inFrame = GC.AllocateArray<float>(FrameSize, pinned: true);
    private readonly float[] _outFrame = GC.AllocateArray<float>(FrameSize, pinned: true);
    private readonly IntPtr _inPtr;
    private readonly IntPtr _outPtr;
    private int _pending;                                       // samples in _inFrame

    private RnNoiseService(Native native, IntPtr state)
    {
        _native = native;
        _state = state;
        _inPtr = Marshal.UnsafeAddrOfPinnedArrayElement(_inFrame, 0);
        _outPtr = Marshal.UnsafeAddrOfPinnedArrayElement(_outFrame, 0);
    }

    /// <summary>Create a denoiser for one microphone, or null when the
    /// native library is unavailable (caller falls back silently).</summary>
    public static RnNoiseService? TryCreate()
    {
        var native = Library.Value;
        if (native is null) return null;
        try
        {
            var state = native.Create(IntPtr.Zero); // NULL model = built-in default
            return state == IntPtr.Zero ? null : new RnNoiseService(native, state);
        }
        catch (Exception ex)
        {
            CrashLog.Step($"RNNoise: rnnoise_create failed ({ex.GetType().Name}); unavailable");
            return null;
        }
    }

    /// <summary>Denoise interleaved 48 kHz stereo float (+/-1.0). Partial
    /// 480-sample frames are buffered across calls, so the number of stereo
    /// samples written can lag the input by up to one frame (10 ms);
    /// <paramref name="output"/> must hold input.Length + 2*FrameSize.
    /// Returns stereo samples written. No allocation.</summary>
    public int ProcessStereo(ReadOnlySpan<float> input, Span<float> output)
    {
        lock (_gate)
        {
            if (_state == IntPtr.Zero) // disposed mid-stream: pass through
            {
                var n = Math.Min(input.Length, output.Length);
                input[..n].CopyTo(output);
                return n;
            }
            var written = 0;
            var i = 0;
            while (i + 1 < input.Length)
            {
                var take = Math.Min(FrameSize - _pending, (input.Length - i) / 2);
                for (var k = 0; k < take; k++)
                {
                    var mono = (input[i] + input[i + 1]) * 0.5f;
                    _inFrame[_pending + k] = Math.Clamp(mono, -1f, 1f) * PcmScale;
                    i += 2;
                }
                _pending += take;
                if (_pending < FrameSize) break;
                _pending = 0;
                _native.ProcessFrame(_state, _outPtr, _inPtr);
                for (var k = 0; k < FrameSize; k++)
                {
                    var sample = Math.Clamp(_outFrame[k] / PcmScale, -1f, 1f);
                    output[written++] = sample;
                    output[written++] = sample;
                }
            }
            return written;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_state == IntPtr.Zero) return;
            try { _native.Destroy(_state); } catch { /* never throw on teardown */ }
            _state = IntPtr.Zero;
        }
    }
}
