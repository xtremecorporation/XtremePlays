using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using NAudio.Wave;

namespace XtremePlays.App.Services;

public sealed class DownloadedTrack
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Artist { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public DateTimeOffset DownloadedAtUtc { get; set; }
    public long SizeBytes => File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0;
}

public sealed class DownloadProgressEventArgs : EventArgs
{
    public required string Url { get; init; }
    public double Percent { get; init; } = -1;
    public string? Speed { get; init; }
    public string? Eta { get; init; }
    public string? Title { get; init; }
    public bool IsConverting { get; init; }
}

public enum DownloadRepeatMode { Off, All, One }

/// <summary>Offline downloads + player. Downloading runs the Downloads
/// plugin's yt-dlp + FFmpeg (LGPL build) when installed; license-permitted
/// direct files (Archive/Jamendo) download without the plugin. Playback is
/// pulled by the local monitor or the sharing router, so a downloaded song
/// is heard locally and goes through the virtual cable.</summary>
public sealed class DownloadService : ISampleSource, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    private readonly object _gate = new();
    private readonly List<DownloadedTrack> _tracks = [];
    private AudioFileReader? _reader;
    private ISampleProvider? _normalized;
    private float[] _scratch = [];
    private DownloadedTrack? _current;
    private bool _isPlaying;
    private bool _shuffle;
    private float _volume = 1f;
    private float _peak;
    private bool _disposed;
    private Process? _downloadProcess;
    private CancellationTokenSource? _downloadCancellation;

    public DownloadService() => RefreshLibrary();
    public event EventHandler? LibraryChanged;
    public event EventHandler<DownloadProgressEventArgs>? DownloadProgress;
    public event EventHandler? PlaybackStateChanged;
    public event EventHandler<DownloadedTrack?>? TrackChanged;

    public bool IsToolInstalled =>
        FindTool("yt-dlp.exe") is not null && FindTool("ffmpeg.exe") is not null;
    public IReadOnlyList<DownloadedTrack> Tracks { get { lock (_gate) return _tracks.ToArray(); } }
    public DownloadedTrack? CurrentTrack { get { lock (_gate) return _current; } }
    public bool IsPlaying { get { lock (_gate) return _isPlaying; } }
    public bool HasActiveSounds => IsPlaying;
    public float PeakLevel => Volatile.Read(ref _peak);
    public DownloadRepeatMode RepeatMode { get; set; } = DownloadRepeatMode.Off;
    public bool Shuffle { get => _shuffle; set => _shuffle = value; }
    public float Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Math.Clamp(value, 0f, 2f));
    }
    public TimeSpan Position { get { lock (_gate) return _reader?.CurrentTime ?? TimeSpan.Zero; } }
    public TimeSpan Duration { get { lock (_gate) return _reader?.TotalTime ?? TimeSpan.Zero; } }
    public bool IsDownloading { get { lock (_gate) return _downloadProcess is not null; } }
    public long StorageBytes => Tracks.Sum(t => t.SizeBytes);

    private static string? FindTool(string exeName)
    {
        if (!Directory.Exists(AppPaths.InstalledPluginsDirectory)) return null;
        try
        {
            var matches = Directory.EnumerateFiles(
                AppPaths.InstalledPluginsDirectory, exeName, SearchOption.AllDirectories).ToList();
            return matches.FirstOrDefault(p => p.Contains("download", StringComparison.OrdinalIgnoreCase))
                   ?? matches.FirstOrDefault();
        }
        catch { return null; }
    }

    public void RefreshLibrary()
    {
        var loaded = new List<DownloadedTrack>();
        foreach (var file in new[] { AppPaths.DownloadsLibraryFile, AppPaths.DownloadsLibraryFile + ".bak" })
        {
            try
            {
                if (!File.Exists(file)) continue;
                loaded = JsonSerializer.Deserialize<List<DownloadedTrack>>(File.ReadAllText(file), JsonOptions) ?? [];
                break;
            }
            catch (Exception ex) { CrashLog.Write("DownloadsLibraryLoad", ex); }
        }
        lock (_gate)
        {
            _tracks.Clear();
            _tracks.AddRange(loaded.Where(t => File.Exists(t.FilePath))
                .OrderByDescending(t => t.DownloadedAtUtc));
        }
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    public DownloadedTrack? AddLocalFile(string sourcePath)
    {
        if (!File.Exists(sourcePath)) return null;
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (ext is not (".mp3" or ".wav" or ".m4a" or ".ogg" or ".flac")) return null;
        Directory.CreateDirectory(AppPaths.DownloadsDirectory);
        var destination = Path.Combine(AppPaths.DownloadsDirectory,
            $"{SfxService.Sanitize(Path.GetFileNameWithoutExtension(sourcePath))}{ext}");
        if (File.Exists(destination))
            destination = Path.Combine(AppPaths.DownloadsDirectory,
                $"{Path.GetFileNameWithoutExtension(destination)}-{Guid.NewGuid():N}"[..40] + ext);
        File.Copy(sourcePath, destination);
        var track = new DownloadedTrack
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = Path.GetFileNameWithoutExtension(sourcePath),
            FilePath = destination, SourceUrl = string.Empty,
            DownloadedAtUtc = DateTimeOffset.UtcNow
        };
        lock (_gate) _tracks.Insert(0, track);
        SaveLibrary();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        return track;
    }

    public bool Remove(string id)
    {
        DownloadedTrack? track;
        lock (_gate)
        {
            track = _tracks.FirstOrDefault(t => t.Id == id);
            if (track is null) return false;
            _tracks.Remove(track);
            if (_current?.Id == id) StopPlaybackLocked();
        }
        try { if (File.Exists(track.FilePath)) File.Delete(track.FilePath); } catch { }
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
            var tmp = AppPaths.DownloadsLibraryFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOptions));
            if (File.Exists(AppPaths.DownloadsLibraryFile))
                File.Copy(AppPaths.DownloadsLibraryFile, AppPaths.DownloadsLibraryFile + ".bak", overwrite: true);
            File.Move(tmp, AppPaths.DownloadsLibraryFile, overwrite: true);
        }
        catch (Exception ex) { CrashLog.Write("DownloadsLibrarySave", ex); }
    }

    /// <summary>Direct file download for license-permitted items only
    /// (the caller checks the license flag from the API metadata).</summary>
    public async Task<DownloadedTrack?> DownloadDirectAsync(
        string fileUrl, string title, string? artist, string sourceUrl,
        IProgress<DownloadProgressEventArgs>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(AppPaths.DownloadsDirectory);
        var ext = Path.GetExtension(new Uri(fileUrl).AbsolutePath).ToLowerInvariant();
        if (ext is not (".mp3" or ".ogg" or ".wav" or ".m4a" or ".flac")) ext = ".mp3";
        var destination = Path.Combine(AppPaths.DownloadsDirectory, SfxService.Sanitize(title) + ext);
        using var response = await Http.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using (var source = await response.Content.ReadAsStreamAsync(ct))
        await using (var target = File.Create(destination))
        {
            var buffer = new byte[64 * 1024];
            long done = 0; int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                done += read;
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                var args = new DownloadProgressEventArgs
                {
                    Url = sourceUrl, Title = title,
                    Percent = total is > 0 ? done * 100.0 / total.Value : -1
                };
                DownloadProgress?.Invoke(this, args);
                progress?.Report(args);
            }
        }
        var track = new DownloadedTrack
        {
            Id = Guid.NewGuid().ToString("N"), Title = title, Artist = artist,
            FilePath = destination, SourceUrl = sourceUrl, DownloadedAtUtc = DateTimeOffset.UtcNow
        };
        lock (_gate) _tracks.Insert(0, track);
        SaveLibrary();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        return track;
    }

    public async Task<DownloadedTrack?> DownloadAsync(
        string url, IProgress<DownloadProgressEventArgs>? progress = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("Enter a valid http/https link.", nameof(url));
        var ytDlp = FindTool("yt-dlp.exe");
        var ffmpeg = FindTool("ffmpeg.exe");
        if (ytDlp is null || ffmpeg is null)
            throw new InvalidOperationException(
                "The Music Downloader plugin is not installed. Install it from Plugins \u2192 Tools first.");
        lock (_gate)
        {
            if (_downloadProcess is not null)
                throw new InvalidOperationException("A download is already running.");
        }
        Directory.CreateDirectory(AppPaths.DownloadsDirectory);
        var startInfo = new ProcessStartInfo
        {
            FileName = ytDlp, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in new[]
                 {
                     "--no-playlist", "--newline", "--progress",
                     "-x", "--audio-format", "mp3", "--audio-quality", "0",
                     "--ffmpeg-location", Path.GetDirectoryName(ffmpeg)!,
                     "--progress-template",
                     "download:PROGRESS:%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
                     "--print", "before_dl:TITLE:%(title)s",
                     "--print", "after_move:FILE:%(filepath)s",
                     "-o", Path.Combine(AppPaths.DownloadsDirectory, "%(title)s [%(id)s].%(ext)s"),
                     "--", uri.ToString()
                 })
            startInfo.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = startInfo };
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate) { _downloadProcess = process; _downloadCancellation = linked; }
        string? title = null, filePath = null;
        var errorTail = new StringBuilder();
        void Report(DownloadProgressEventArgs args)
        {
            DownloadProgress?.Invoke(this, args);
            progress?.Report(args);
        }
        try
        {
            process.Start();
            using var registration = linked.Token.Register(() =>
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
                        if (errorTail.Length > 4000) errorTail.Remove(0, errorTail.Length - 4000);
                    }
                }
            });
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("TITLE:", StringComparison.Ordinal))
                {
                    title = line[6..].Trim();
                    Report(new DownloadProgressEventArgs { Url = uri.ToString(), Title = title });
                }
                else if (line.StartsWith("FILE:", StringComparison.Ordinal))
                {
                    filePath = line[5..].Trim();
                }
                else if (line.StartsWith("PROGRESS:", StringComparison.Ordinal))
                {
                    var parts = line[9..].Split('|');
                    var percent = -1d;
                    if (parts.Length > 0 && double.TryParse(parts[0].Trim().TrimEnd('%'),
                            NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                        percent = Math.Clamp(parsed, 0, 100);
                    Report(new DownloadProgressEventArgs
                    {
                        Url = uri.ToString(), Title = title, Percent = percent,
                        Speed = parts.Length > 1 ? parts[1].Trim() : null,
                        Eta = parts.Length > 2 ? parts[2].Trim() : null,
                        IsConverting = percent >= 100
                    });
                }
            }
            await process.WaitForExitAsync();
            await stderrTask;
            if (linked.IsCancellationRequested) return null;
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
                Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(filePath) : title,
                FilePath = filePath, SourceUrl = uri.ToString(), DownloadedAtUtc = DateTimeOffset.UtcNow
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
            if (_disposed || !File.Exists(track.FilePath)) return false;
            StopPlaybackLocked();
            try
            {
                _reader = new AudioFileReader(track.FilePath);
                _normalized = SfxService.NormalizeToMixFormat(_reader);
            }
            catch { StopPlaybackLocked(); return false; }
            _current = track;
            _isPlaying = true;
        }
        RaisePlaybackEvents(trackChanged: true);
        return true;
    }

    public void Pause()
    {
        lock (_gate) { if (!_isPlaying) return; _isPlaying = false; }
        RaisePlaybackEvents(trackChanged: false);
    }

    public void Resume()
    {
        lock (_gate) { if (_current is null || _isPlaying) return; _isPlaying = true; }
        RaisePlaybackEvents(trackChanged: false);
    }

    public void TogglePlayPause() { if (IsPlaying) Pause(); else Resume(); }

    public void Stop()
    {
        lock (_gate) StopPlaybackLocked();
        RaisePlaybackEvents(trackChanged: true);
    }

    public bool Next() => Step(+1);
    public bool Previous() => Step(-1);

    private bool Step(int direction)
    {
        DownloadedTrack? target;
        lock (_gate)
        {
            if (_tracks.Count == 0) return false;
            if (_shuffle && _tracks.Count > 1)
            {
                do { target = _tracks[Random.Shared.Next(_tracks.Count)]; }
                while (target.Id == _current?.Id);
            }
            else
            {
                var index = _current is null ? -1 : _tracks.FindIndex(t => t.Id == _current.Id);
                var next = index + direction;
                if (next < 0) next = _tracks.Count - 1;
                if (next >= _tracks.Count) next = 0;
                target = _tracks[next];
            }
        }
        return Play(target);
    }

    public void Seek(TimeSpan position)
    {
        lock (_gate)
        {
            if (_reader is null) return;
            _reader.CurrentTime = TimeSpan.FromTicks(
                Math.Clamp(position.Ticks, 0, _reader.TotalTime.Ticks));
        }
    }

    public int ReadSamples(float[] buffer, int offset, int count)
    {
        count -= count % AudioMixingRouter.Channels;
        if (count <= 0) return 0;
        var ended = false;
        var peak = 0f;
        lock (_gate)
        {
            if (_isPlaying && _normalized is not null)
            {
                if (_scratch.Length < count) _scratch = new float[count];
                // Loop until full or true EOF: a resampling provider may
                // return a short read mid-track; that is not track end.
                var filled = 0;
                while (filled < count)
                {
                    var read = _normalized.Read(_scratch.AsSpan(filled, count - filled));
                    if (read <= 0) break;
                    filled += read;
                }
                for (var i = 0; i < filled; i++)
                {
                    var sample = _scratch[i] * Volume;
                    buffer[offset + i] += sample;
                    peak = Math.Max(peak, Math.Abs(sample));
                }
                if (filled < count) ended = true;
            }
        }
        Volatile.Write(ref _peak, peak);
        if (ended) _ = Task.Run(HandleTrackEnded);
        return count;
    }

    private void HandleTrackEnded()
    {
        DownloadedTrack? current;
        lock (_gate)
        {
            current = _current;
            if (RepeatMode == DownloadRepeatMode.One && _reader is not null)
            {
                _reader.CurrentTime = TimeSpan.Zero;
                _isPlaying = true;
                return;
            }
            _isPlaying = false;
        }
        if (RepeatMode == DownloadRepeatMode.All && current is not null && Next()) return;
        RaisePlaybackEvents(trackChanged: false);
    }

    private void StopPlaybackLocked()
    {
        _isPlaying = false;
        _current = null;
        _normalized = null;
        _reader?.Dispose();
        _reader = null;
    }

    private void RaisePlaybackEvents(bool trackChanged)
    {
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        if (trackChanged) TrackChanged?.Invoke(this, CurrentTrack);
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
