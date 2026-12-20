using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using NAudio.Wave;

namespace XtremePlays.App.Services;

/// <summary>One downloaded track kept for offline playback.</summary>
public sealed class DownloadedTrack
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public DateTimeOffset DownloadedAtUtc { get; set; }
}

public sealed class DownloadProgressEventArgs : EventArgs
{
    public required string Url { get; init; }

    /// <summary>0..100, or -1 when yt-dlp has not reported a percentage yet.</summary>
    public double Percent { get; init; } = -1;
    public string? Speed { get; init; }
    public string? Eta { get; init; }
    public string? Title { get; init; }
    public bool IsConverting { get; init; }
}

public enum DownloadRepeatMode
{
    Off,
    All,
    One,
}

/// <summary>
/// Downloads plugin engine + offline player.
///
/// Downloading is NOT built into the app: it runs the yt-dlp.exe / ffmpeg.exe
/// shipped by the Tools-category "Downloads" plugin (found under
/// DataDirectory\Plugins\Installed). Without that plugin
/// <see cref="IsToolInstalled"/> is false and Shell shows the
/// "install the Downloads plugin" prompt instead of this feature.
///
/// Downloaded mp3 files live in DataDirectory\Downloads and their library
/// (title, file, source URL, date) in DataDirectory\downloads-library.json,
/// so playback works fully offline.
///
/// Playback uses the same ISfxSampleSource pull model as SfxService: the
/// router pulls once per period and fans out to call + monitor, so a
/// downloaded song is heard locally AND goes through the virtual cable.
/// Exactly one consumer may pull at a time (see ISfxSampleSource).
/// </summary>
public sealed class DownloadService : ISfxSampleSource, IDisposable
{
    private const string LibraryFileName = "downloads-library.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();
    private readonly List<DownloadedTrack> _tracks = [];

    // Playback state (guarded by _gate; ReadSamples runs on the audio thread).
    private AudioFileReader? _reader;
    private ISampleProvider? _normalized;
    private float[] _scratch = [];
    private DownloadedTrack? _current;
    private bool _isPlaying;
    private float _volume = 1f;
    private bool _disposed;

    // Download state.
    private Process? _downloadProcess;
    private CancellationTokenSource? _downloadCancellation;

    public DownloadService()
    {
        RefreshLibrary();
    }

    public event EventHandler? LibraryChanged;
    public event EventHandler<DownloadProgressEventArgs>? DownloadProgress;
    public event EventHandler? PlaybackStateChanged;
    public event EventHandler<DownloadedTrack?>? TrackChanged;

    // ------------------------------------------------------------- tool lookup

    /// <summary>True only when the Downloads plugin (yt-dlp + ffmpeg) is installed.</summary>
    public bool IsToolInstalled => FindTool("yt-dlp.exe") is not null &&
                                   FindTool("ffmpeg.exe") is not null;

    private static string InstalledPluginsDirectory =>
        Path.Combine(AppPaths.DataDirectory, "Plugins", "Installed");

    private static string DownloadsDirectory =>
        Path.Combine(AppPaths.DataDirectory, "Downloads");

    private static string LibraryFile =>
        Path.Combine(AppPaths.DataDirectory, LibraryFileName);

    /// <summary>Finds a tool inside any installed plugin folder. Prefers a
    /// plugin whose folder name mentions "download" so an unrelated plugin
    /// shipping the same exe name cannot shadow the Downloads plugin.</summary>
    private static string? FindTool(string exeName)
    {
        if (!Directory.Exists(InstalledPluginsDirectory))
            return null;
        try
        {
            var matches = Directory
                .EnumerateFiles(InstalledPluginsDirectory, exeName, SearchOption.AllDirectories)
                .ToList();
            return matches.FirstOrDefault(path =>
                       path.Contains("download", StringComparison.OrdinalIgnoreCase))
                   ?? matches.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- library

    public IReadOnlyList<DownloadedTrack> Tracks
    {
        get { lock (_gate) return _tracks.ToArray(); }
    }

    /// <summary>Reloads the library JSON and drops entries whose file is gone.</summary>
    public void RefreshLibrary()
    {
        var loaded = new List<DownloadedTrack>();
        try
        {
            if (File.Exists(LibraryFile))
            {
                loaded = JsonSerializer.Deserialize<List<DownloadedTrack>>(
                             File.ReadAllText(LibraryFile), JsonOptions) ?? [];
            }
        }
        catch
        {
            loaded = []; // corrupt library: start clean, files stay on disk
        }

        lock (_gate)
        {
            _tracks.Clear();
            _tracks.AddRange(loaded
                .Where(track => File.Exists(track.FilePath))
                .OrderByDescending(track => track.DownloadedAtUtc));
        }
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Removes a track from the library and deletes its file.</summary>
    public bool Remove(string id)
    {
        DownloadedTrack? track;
        lock (_gate)
        {
            track = _tracks.FirstOrDefault(t => t.Id == id);
            if (track is null)
                return false;
            _tracks.Remove(track);
            if (_current?.Id == id)
                StopPlaybackLocked();
        }

        try { if (File.Exists(track.FilePath)) File.Delete(track.FilePath); }
        catch { /* locked file: library entry is already gone */ }

        SaveLibrary();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        RaisePlaybackEvents(trackChanged: true);
        return true;
    }

    private void SaveLibrary()
    {
        List<DownloadedTrack> snapshot;
        lock (_gate) snapshot = [.. _tracks];
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            var temporary = LibraryFile + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot, JsonOptions));
            File.Move(temporary, LibraryFile, overwrite: true);
        }
        catch
        {
            // Next change retries; playback/download must not crash on save.
        }
    }

    // --------------------------------------------------------------- download

    public bool IsDownloading
    {
        get { lock (_gate) return _downloadProcess is not null; }
    }

    /// <summary>
    /// Downloads audio (mp3) from a URL with the plugin's yt-dlp + ffmpeg.
    /// One download at a time. Progress arrives via DownloadProgress and the
    /// optional IProgress. Cancel with CancelDownload() or the token.
    /// Returns the library entry, or null on failure/cancel.
    /// </summary>
    public async Task<DownloadedTrack?> DownloadAsync(
        string url,
        IProgress<DownloadProgressEventArgs>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Enter a valid http/https link.", nameof(url));

        var ytDlp = FindTool("yt-dlp.exe");
        var ffmpeg = FindTool("ffmpeg.exe");
        if (ytDlp is null || ffmpeg is null)
            throw new InvalidOperationException(
                "The Downloads plugin is not installed. Install it from Plugins → Tools first.");

        lock (_gate)
        {
            if (_downloadProcess is not null)
                throw new InvalidOperationException("A download is already running.");
        }

        Directory.CreateDirectory(DownloadsDirectory);
        var outputTemplate = Path.Combine(DownloadsDirectory, "%(title)s [%(id)s].%(ext)s");

        var startInfo = new ProcessStartInfo
        {
            FileName = ytDlp,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // ArgumentList (never a shell string): the URL cannot inject options.
        foreach (var argument in new[]
                 {
                     "--no-playlist",
                     "--newline",
                     "--progress",
                     "-x",
                     "--audio-format", "mp3",
                     "--audio-quality", "0",
                     "--ffmpeg-location", Path.GetDirectoryName(ffmpeg)!,
                     "--progress-template",
                     "download:PROGRESS:%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
                     "--print", "before_dl:TITLE:%(title)s",
                     "--print", "after_move:FILE:%(filepath)s",
                     "-o", outputTemplate,
                     "--",
                     uri.ToString(),
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_gate)
        {
            _downloadProcess = process;
            _downloadCancellation = linked;
        }

        string? title = null;
        string? filePath = null;
        var errorTail = new StringBuilder();

        void Report(DownloadProgressEventArgs args)
        {
            DownloadProgress?.Invoke(this, args);
            progress?.Report(args);
        }

        try
        {
            process.Start();

            using var cancelRegistration = linked.Token.Register(() =>
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            });

            var stderrTask = Task.Run(async () =>
            {
                while (await process.StandardError.ReadLineAsync() is { } line)
                {
                    lock (errorTail)
                    {
                        errorTail.AppendLine(line);
                        if (errorTail.Length > 4000)
                            errorTail.Remove(0, errorTail.Length - 4000);
                    }
                }
            });

            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("TITLE:", StringComparison.Ordinal))
                {
                    title = line["TITLE:".Length..].Trim();
                    Report(new DownloadProgressEventArgs { Url = uri.ToString(), Title = title });
                }
                else if (line.StartsWith("FILE:", StringComparison.Ordinal))
                {
                    filePath = line["FILE:".Length..].Trim();
                }
                else if (line.StartsWith("PROGRESS:", StringComparison.Ordinal))
                {
                    var parts = line["PROGRESS:".Length..].Split('|');
                    var percent = -1d;
                    if (parts.Length > 0 &&
                        double.TryParse(parts[0].Trim().TrimEnd('%'),
                            NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                        percent = Math.Clamp(parsed, 0, 100);
                    Report(new DownloadProgressEventArgs
                    {
                        Url = uri.ToString(),
                        Title = title,
                        Percent = percent,
                        Speed = parts.Length > 1 ? parts[1].Trim() : null,
                        Eta = parts.Length > 2 ? parts[2].Trim() : null,
                        IsConverting = percent >= 100,
                    });
                }
            }

            await process.WaitForExitAsync();
            await stderrTask;

            if (linked.IsCancellationRequested)
                return null;
            if (process.ExitCode != 0 || filePath is null || !File.Exists(filePath))
            {
                var detail = errorTail.ToString().Trim();
                throw new InvalidOperationException(detail.Length > 0
                    ? $"Download failed: {detail.Split('\n')[^1].Trim()}"
                    : "Download failed. The link may be unsupported or unavailable.");
            }

            var track = new DownloadedTrack
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = string.IsNullOrWhiteSpace(title)
                    ? Path.GetFileNameWithoutExtension(filePath)
                    : title,
                FilePath = filePath,
                SourceUrl = uri.ToString(),
                DownloadedAtUtc = DateTimeOffset.UtcNow,
            };
            lock (_gate) _tracks.Insert(0, track);
            SaveLibrary();
            LibraryChanged?.Invoke(this, EventArgs.Empty);
            return track;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_downloadProcess, process))
                {
                    _downloadProcess = null;
                    _downloadCancellation = null;
                }
            }
        }
    }

    public void CancelDownload()
    {
        CancellationTokenSource? cancellation;
        lock (_gate) cancellation = _downloadCancellation;
        try { cancellation?.Cancel(); } catch { }
    }

    // --------------------------------------------------------------- playback

    public DownloadedTrack? CurrentTrack
    {
        get { lock (_gate) return _current; }
    }

    public bool IsPlaying
    {
        get { lock (_gate) return _isPlaying; }
    }

    public bool HasActiveSounds => IsPlaying;

    public DownloadRepeatMode RepeatMode { get; set; } = DownloadRepeatMode.Off;

    /// <summary>Playback volume, 0..2 (1 = original level).</summary>
    public float Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Math.Clamp(value, 0f, 2f));
    }

    public TimeSpan Position
    {
        get { lock (_gate) return _reader?.CurrentTime ?? TimeSpan.Zero; }
    }

    public TimeSpan Duration
    {
        get { lock (_gate) return _reader?.TotalTime ?? TimeSpan.Zero; }
    }

    public bool Play(string id)
    {
        DownloadedTrack? track;
        lock (_gate) track = _tracks.FirstOrDefault(t => t.Id == id);
        return track is not null && Play(track);
    }

    public bool Play(DownloadedTrack track)
    {
        lock (_gate)
        {
            if (_disposed || !File.Exists(track.FilePath))
                return false;
            StopPlaybackLocked();
            try
            {
                _reader = new AudioFileReader(track.FilePath);
                _normalized = SfxService.NormalizeToMixFormat(_reader);
            }
            catch
            {
                StopPlaybackLocked();
                return false;
            }
            _current = track;
            _isPlaying = true;
        }
        RaisePlaybackEvents(trackChanged: true);
        return true;
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (!_isPlaying)
                return;
            _isPlaying = false;
        }
        RaisePlaybackEvents(trackChanged: false);
    }

    public void Resume()
    {
        bool resumed;
        lock (_gate)
        {
            resumed = _reader is not null && !_isPlaying;
            if (resumed)
                _isPlaying = true;
        }
        if (resumed)
            RaisePlaybackEvents(trackChanged: false);
        else if (CurrentTrack is null)
        {
            var first = Tracks.FirstOrDefault();
            if (first is not null)
                Play(first);
        }
    }

    public void TogglePlayPause()
    {
        if (IsPlaying)
            Pause();
        else
            Resume();
    }

    public void Stop()
    {
        lock (_gate) StopPlaybackLocked();
        RaisePlaybackEvents(trackChanged: true);
    }

    public bool Next() => Step(+1);

    public bool Previous()
    {
        // Like most players: restart the song unless pressed near its start.
        if (Position > TimeSpan.FromSeconds(3) && CurrentTrack is not null)
        {
            Seek(TimeSpan.Zero);
            return true;
        }
        return Step(-1);
    }

    private bool Step(int direction)
    {
        DownloadedTrack? next;
        lock (_gate)
        {
            if (_tracks.Count == 0)
                return false;
            var index = _current is null
                ? -1
                : _tracks.FindIndex(t => t.Id == _current.Id);
            var nextIndex = index + direction;
            if (nextIndex < 0 || nextIndex >= _tracks.Count)
            {
                if (RepeatMode != DownloadRepeatMode.All)
                    return false;
                nextIndex = (nextIndex + _tracks.Count) % _tracks.Count;
            }
            next = _tracks[nextIndex];
        }
        return Play(next);
    }

    public void Seek(TimeSpan position)
    {
        lock (_gate)
        {
            if (_reader is null)
                return;
            var clamped = TimeSpan.FromTicks(Math.Clamp(
                position.Ticks, 0, Math.Max(0, _reader.TotalTime.Ticks - 1)));
            try { _reader.CurrentTime = clamped; } catch { }
        }
        RaisePlaybackEvents(trackChanged: false);
    }

    /// <summary>Audio-thread pull. Additive mix; see ISfxSampleSource.
    /// When the track ends, the next one starts automatically (respecting
    /// RepeatMode); the remainder of this block stays silent so the
    /// transition never clicks or blocks on opening the next file mid-read
    /// beyond one quick local open.</summary>
    public int ReadSamples(float[] buffer, int offset, int count)
    {
        count -= count % AudioMixingRouter.Channels;
        if (count <= 0)
            return 0;

        var advance = false;
        lock (_gate)
        {
            if (!_isPlaying || _normalized is null)
                return count; // paused: leave the mix untouched

            if (_scratch.Length < count)
                _scratch = new float[count];

            int read;
            try { read = _normalized.Read(_scratch.AsSpan(0, count)); }
            catch { read = 0; }

            var gain = Volume;
            for (var i = 0; i < read; i++)
                buffer[offset + i] += _scratch[i] * gain;

            if (read < count)
            {
                _isPlaying = false;
                advance = true;
            }
        }

        if (advance)
        {
            // File open + events off the audio thread.
            _ = Task.Run(AdvanceAfterEnd);
        }
        return count;
    }

    private void AdvanceAfterEnd()
    {
        if (RepeatMode == DownloadRepeatMode.One && CurrentTrack is { } current)
        {
            Play(current);
            return;
        }
        if (!Step(+1))
            RaisePlaybackEvents(trackChanged: false);
    }

    private void StopPlaybackLocked()
    {
        _isPlaying = false;
        _current = null;
        _normalized = null;
        try { _reader?.Dispose(); } catch { }
        _reader = null;
    }

    private void RaisePlaybackEvents(bool trackChanged)
    {
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        if (trackChanged)
            TrackChanged?.Invoke(this, CurrentTrack);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            StopPlaybackLocked();
        }
        CancelDownload();
    }
}
