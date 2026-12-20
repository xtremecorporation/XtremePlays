using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace XtremePlays.App.Services;

/// <summary>Native Brave adblock-rust engine (plugin DLL) with EasyList +
/// EasyPrivacy. 3.0 fixes: filter lists refresh periodically during long
/// sessions (not only at enable), blocked-today counter, fail-open.</summary>
public sealed class AdBlockService : IDisposable
{
    private const long MaxListBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan ListFreshness = TimeSpan.FromHours(24);
    private static readonly (string FileName, string Url)[] FilterLists =
    [
        ("easylist.txt", "https://easylist.to/easylist/easylist.txt"),
        ("easyprivacy.txt", "https://easylist.to/easylist/easyprivacy.txt")
    ];

    private readonly HttpClient _http = new(new HttpClientHandler
        { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
        { Timeout = TimeSpan.FromSeconds(20) };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _engineLock = new();
    private NativeEngine? _engine;
    private string? _enginePath;
    private Timer? _refreshTimer;
    private long _blockedToday;
    private DateTime _blockedDay = DateTime.Today;
    private bool _disposed;

    public bool IsEnabled { get { lock (_engineLock) return _engine is not null; } }
    public long BlockedToday
    {
        get
        {
            if (DateTime.Today != _blockedDay) { _blockedDay = DateTime.Today; Interlocked.Exchange(ref _blockedToday, 0); }
            return Interlocked.Read(ref _blockedToday);
        }
    }
    public event EventHandler? BlockedCountChanged;

    public async Task<int> EnableAsync(string enginePath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!File.Exists(enginePath))
            throw new FileNotFoundException("Install Brave Adblock Engine from Plugins first.", enginePath);
        _enginePath = Path.GetFullPath(enginePath);
        await _gate.WaitAsync(ct);
        try
        {
            var lists = await LoadListsAsync(forceDownload: false, ct);
            if (lists.Count == 0)
                throw new IOException("No usable ad filter lists are available. Connect to the internet and try again.");
            SwapEngine(lists);
            StartPeriodicRefresh();
            return lists.Values.Sum(CountRules);
        }
        finally { _gate.Release(); }
    }

    public void Disable()
    {
        _refreshTimer?.Dispose();
        _refreshTimer = null;
        NativeEngine? old;
        lock (_engineLock) { old = _engine; _engine = null; }
        old?.Dispose();
    }

    /// <summary>Network requests only; callers must not pass top-level
    /// document navigations (a page itself is never blocked).</summary>
    public bool ShouldBlock(string url, string sourceUrl, string requestType, string method)
    {
        bool blocked;
        lock (_engineLock)
            blocked = _engine?.ShouldBlock(url, sourceUrl, requestType, method) == true;
        if (blocked)
        {
            if (DateTime.Today != _blockedDay) { _blockedDay = DateTime.Today; Interlocked.Exchange(ref _blockedToday, 0); }
            Interlocked.Increment(ref _blockedToday);
            BlockedCountChanged?.Invoke(this, EventArgs.Empty);
        }
        return blocked;
    }

    private void StartPeriodicRefresh()
    {
        _refreshTimer?.Dispose();
        // Check every 6 hours; download only when a list is older than 24h.
        _refreshTimer = new Timer(_ => _ = RefreshIfStaleAsync(),
            null, TimeSpan.FromHours(6), TimeSpan.FromHours(6));
    }

    private async Task RefreshIfStaleAsync()
    {
        try
        {
            if (!IsEnabled || _enginePath is null) return;
            if (FilterLists.All(l => IsFresh(CachePath(l.FileName)))) return;
            if (!await _gate.WaitAsync(0)) return;
            try
            {
                var lists = await LoadListsAsync(forceDownload: true, _lifetime.Token);
                if (lists.Count == FilterLists.Length && IsEnabled)
                {
                    SwapEngine(lists);
                    CrashLog.Step("AdBlock filter lists refreshed");
                }
            }
            finally { _gate.Release(); }
        }
        catch (Exception ex) { CrashLog.Write("AdBlockRefresh", ex); }
    }

    private void SwapEngine(Dictionary<string, string> lists)
    {
        var replacement = NativeEngine.Create(string.Join("\n", lists.Values), _enginePath!);
        NativeEngine? old;
        lock (_engineLock) { old = _engine; _engine = replacement; }
        old?.Dispose();
    }

    private async Task<Dictionary<string, string>> LoadListsAsync(bool forceDownload, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (fileName, url) in FilterLists)
        {
            var cache = CachePath(fileName);
            string? text = null;
            if (!forceDownload || IsFresh(cache))
            {
                try
                {
                    var info = new FileInfo(cache);
                    if (info.Exists && info.Length is > 0 and <= MaxListBytes)
                    {
                        var cached = await File.ReadAllTextAsync(cache, ct);
                        if (IsUsableList(cached)) text = cached;
                    }
                }
                catch { /* fall through to download */ }
            }
            if (text is null || !IsFresh(cache))
            {
                try
                {
                    var fresh = await DownloadListAsync(url, ct);
                    Directory.CreateDirectory(AppPaths.AdBlockListsDirectory);
                    var tmp = cache + ".tmp";
                    await File.WriteAllTextAsync(tmp, fresh, new UTF8Encoding(false), ct);
                    File.Move(tmp, cache, overwrite: true);
                    text = fresh;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
                {
                    CrashLog.Write("AdBlockListDownload", ex); // keep cached copy if any
                }
            }
            if (text is not null) result[fileName] = text;
        }
        return result;
    }

    private async Task<string> DownloadListAsync(string url, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxListBytes)
            throw new IOException("The filter list exceeded the allowed download size.");
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + read > MaxListBytes)
                throw new IOException("The filter list exceeded the allowed download size.");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        var text = new UTF8Encoding(false, true).GetString(output.ToArray());
        if (!IsUsableList(text)) throw new IOException("The filter list response did not contain valid rules.");
        return text;
    }

    private static bool IsUsableList(string text) =>
        text.Length >= 1000 &&
        (text.StartsWith("[Adblock Plus 2.0]", StringComparison.OrdinalIgnoreCase) ||
         text.StartsWith("! Title:", StringComparison.OrdinalIgnoreCase)) &&
        !text.Contains("<html", StringComparison.OrdinalIgnoreCase) &&
        text.Count(c => c == '\n') >= 100;

    private static int CountRules(string text) => text.Split('\n')
        .Count(line => !string.IsNullOrWhiteSpace(line) &&
                       !line.TrimStart().StartsWith('!') && !line.TrimStart().StartsWith('['));

    private static bool IsFresh(string path) =>
        File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < ListFreshness;

    private static string CachePath(string fileName) => Path.Combine(AppPaths.AdBlockListsDirectory, fileName);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        Disable();
        _http.Dispose();
        _lifetime.Dispose();
    }

    private sealed class NativeEngine(NativeApi api, EngineHandle handle) : IDisposable
    {
        public static NativeEngine Create(string filters, string libraryPath)
        {
            var api = new NativeApi(libraryPath);
            try
            {
                var pointer = api.Create(filters);
                if (pointer == IntPtr.Zero)
                    throw new InvalidOperationException("The Brave ad-block engine could not load the filter lists.");
                return new NativeEngine(api, new EngineHandle(pointer, api));
            }
            catch { api.Dispose(); throw; }
        }
        public bool ShouldBlock(string url, string source, string type, string method) =>
            api.ShouldBlock(handle.DangerousGetHandle(), url, source, type, method) != 0;
        public void Dispose() => handle.Dispose();
    }

    private sealed class EngineHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private readonly NativeApi api;
        public EngineHandle(IntPtr handle, NativeApi api) : base(ownsHandle: true)
        {
            this.api = api;
            SetHandle(handle);
        }
        public override bool IsInvalid => handle == IntPtr.Zero || handle == new IntPtr(-1);
        protected override bool ReleaseHandle()
        {
            api.Destroy(handle);
            api.Dispose();
            return true;
        }
    }

    private sealed class NativeApi : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr CreateDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string filters);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ShouldBlockDelegate(IntPtr engine,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string url,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string source,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string type,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string method);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void DestroyDelegate(IntPtr engine);

        private IntPtr _library;
        private readonly CreateDelegate _create;
        private readonly ShouldBlockDelegate _shouldBlock;
        private readonly DestroyDelegate _destroy;

        public NativeApi(string path)
        {
            _library = NativeLibrary.Load(path);
            try
            {
                _create = Load<CreateDelegate>("xtreme_adblock_engine_create");
                _shouldBlock = Load<ShouldBlockDelegate>("xtreme_adblock_engine_should_block");
                _destroy = Load<DestroyDelegate>("xtreme_adblock_engine_destroy");
            }
            catch { NativeLibrary.Free(_library); _library = IntPtr.Zero; throw; }
        }
        public IntPtr Create(string filters) => _create(filters);
        public int ShouldBlock(IntPtr e, string u, string s, string t, string m) => _shouldBlock(e, u, s, t, m);
        public void Destroy(IntPtr e) => _destroy(e);
        private T Load<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));
        public void Dispose()
        {
            var lib = Interlocked.Exchange(ref _library, IntPtr.Zero);
            if (lib != IntPtr.Zero) NativeLibrary.Free(lib);
        }
    }
}
