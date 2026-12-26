using System.IO;
using System.Text.Json;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace XtremePlays.App.Services;

public sealed class SfxSound
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string PackName { get; set; } = SfxService.UserPackName;
    public string Category { get; set; } = "Custom";
    public string? Hotkey { get; set; }
    public float Volume { get; set; } = 1f;
    public bool IsUserImported => PackName == SfxService.UserPackName;
}

/// <summary>Soundboard: user imports (copied into Sfx\User) + sfx-pack
/// plugins (manifest.json with a sounds array). One voice at a time:
/// playing a new sound stops the previous one immediately. Pulled by the
/// local monitor or the sharing router. No copyrighted sounds ship.</summary>
public sealed class SfxService : ISampleSource, IDisposable
{
    public const string UserPackName = "My SFX";

    /// <summary>Board filter chips derived from the sounds that actually
    /// exist: "All", then each distinct pack/user category (trimmed,
    /// case-insensitive de-dupe, alphabetical), then "Favourites".
    /// The old hardcoded chip list (Reactions/Gaming/Memes/Nature/…)
    /// never matched real pack categories (e.g. the catalog packs are
    /// "Bangla"), so those sounds were reachable only under "All" and
    /// most chips were permanently empty.</summary>
    public static IReadOnlyList<string> CategoriesFor(IEnumerable<SfxSound> sounds)
    {
        var categories = sounds
            .Select(s => (s.Category ?? string.Empty).Trim())
            .Where(c => c.Length > 0 &&
                        !c.Equals("All", StringComparison.OrdinalIgnoreCase) &&
                        !c.Equals("Favourites", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return ["All", .. categories, "Favourites"];
    }

    /// <summary>True when a sound belongs to the selected chip.
    /// Category comparison is case-insensitive (pack manifests are
    /// free text; "bangla" and "Bangla" are the same chip).</summary>
    public static bool MatchesCategory(SfxSound sound, string category,
        Func<string, bool> isFavourite) =>
        category == "All" ||
        string.Equals((sound.Category ?? string.Empty).Trim(), category,
            StringComparison.OrdinalIgnoreCase) ||
        (category == "Favourites" && isFavourite(sound.Id));

    private static readonly string[] Extensions = [".mp3", ".wav"];
    private static readonly JsonSerializerOptions JsonOptions = new()
    { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly object _gate = new();
    private readonly List<SfxSound> _sounds = [];
    private readonly List<Voice> _voices = [];
    private float _volume = 1f;
    private float _peak;
    private bool _disposed;

    public SfxService() => Refresh();
    public event EventHandler? LibraryChanged;
    public event EventHandler? PlaybackStateChanged;
    public IReadOnlyList<SfxSound> Sounds { get { lock (_gate) return _sounds.ToArray(); } }
    public float Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Math.Clamp(value, 0f, 2f));
    }
    public bool HasActiveSounds { get { lock (_gate) return _voices.Count > 0; } }
    public bool IsPlaying(string id)
    {
        lock (_gate) return _voices.Any(v => v.SoundId == id);
    }
    public SfxSound? CurrentSound
    {
        get
        {
            lock (_gate)
            {
                var id = _voices.FirstOrDefault()?.SoundId;
                return id is null ? null : _sounds.FirstOrDefault(s => s.Id == id);
            }
        }
    }
    public IReadOnlyCollection<string> ActiveSoundIds
    {
        get { lock (_gate) return _voices.Select(v => v.SoundId).Distinct().ToArray(); }
    }
    public float PeakLevel => Volatile.Read(ref _peak);

    public void Refresh()
    {
        var persisted = LoadPersisted();
        var merged = new List<SfxSound>();
        merged.AddRange(persisted.UserSounds.Where(s => File.Exists(s.FilePath)));
        foreach (var pack in DiscoverPackSounds())
        {
            if (persisted.Overrides.TryGetValue(pack.Id, out var over))
            {
                pack.Hotkey = over.Hotkey;
                pack.Volume = Math.Clamp(over.Volume, 0f, 2f);
            }
            merged.Add(pack);
        }
        lock (_gate)
        {
            _sounds.Clear();
            _sounds.AddRange(merged.OrderBy(s => s.IsUserImported ? 0 : 1)
                .ThenBy(s => s.PackName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase));
        }
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    public SfxSound? Import(string sourcePath)
    {
        if (!File.Exists(sourcePath)) return null;
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (!Extensions.Contains(ext)) return null;
        Directory.CreateDirectory(AppPaths.SfxUserDirectory);
        var id = Guid.NewGuid().ToString("N");
        var destination = Path.Combine(AppPaths.SfxUserDirectory,
            $"{id}_{Sanitize(Path.GetFileNameWithoutExtension(sourcePath))}{ext}");
        File.Copy(sourcePath, destination, overwrite: false);
        var sound = new SfxSound
        {
            Id = id, Name = Path.GetFileNameWithoutExtension(sourcePath),
            FilePath = destination, PackName = UserPackName, Category = "Custom"
        };
        lock (_gate) _sounds.Insert(0, sound);
        SavePersisted();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        return sound;
    }

    public bool Remove(string id)
    {
        SfxSound? sound;
        lock (_gate)
        {
            sound = _sounds.FirstOrDefault(s => s.Id == id);
            if (sound is null || !sound.IsUserImported) return false;
            _sounds.Remove(sound);
        }
        try { if (File.Exists(sound.FilePath)) File.Delete(sound.FilePath); } catch { }
        SavePersisted();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Play(string id)
    {
        SfxSound? sound;
        lock (_gate) sound = _sounds.FirstOrDefault(s => s.Id == id);
        if (sound is null || !File.Exists(sound.FilePath)) return false;
        Voice voice;
        try { voice = new Voice(sound.Id, sound.FilePath, Math.Clamp(sound.Volume, 0f, 2f)); }
        catch { return false; }
        List<Voice> stopped;
        lock (_gate)
        {
            if (_disposed) { voice.Dispose(); return false; }
            // One SFX at a time: the new sound replaces whatever is playing
            // (clicking the same sound again restarts it from the beginning).
            stopped = [.. _voices];
            _voices.Clear();
            _voices.Add(voice);
        }
        foreach (var previous in stopped) previous.Dispose();
        // Single notification after the swap: the previous card's button
        // reverts to ▶ and the new card shows its playing state.
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void StopAll()
    {
        List<Voice> stopped;
        lock (_gate) { stopped = [.. _voices]; _voices.Clear(); }
        foreach (var voice in stopped) voice.Dispose();
        if (stopped.Count > 0) PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public int ReadSamples(float[] buffer, int offset, int count)
    {
        count -= count % AudioMixingRouter.Channels;
        if (count <= 0) return 0;
        var finished = new List<Voice>();
        var peak = 0f;
        lock (_gate)
        {
            foreach (var voice in _voices)
                if (!voice.MixInto(buffer, offset, count, Volume, ref peak)) finished.Add(voice);
            foreach (var voice in finished) _voices.Remove(voice);
        }
        Volatile.Write(ref _peak, peak);
        if (finished.Count > 0)
        {
            foreach (var voice in finished) voice.Dispose();
            _ = Task.Run(() => PlaybackStateChanged?.Invoke(this, EventArgs.Empty));
        }
        return count;
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        StopAll();
    }

    /// <summary>One conversion to the 48 kHz stereo mix format: channel
    /// mapping, then a single WDL resample only when the source rate
    /// differs (48 kHz sources pass through untouched). The cable/Discord
    /// path is 48 kHz, so no second resample happens there; a hearing
    /// device whose Windows mix format is 44.1 kHz adds the engine's own
    /// conversion on that leg only, which shared mode cannot avoid.</summary>
    internal static ISampleProvider NormalizeToMixFormat(ISampleProvider source)
    {
        ISampleProvider current = source;
        if (current.WaveFormat.Channels == 1) current = new MonoToStereoSampleProvider(current);
        else if (current.WaveFormat.Channels > 2) current = new FirstTwoChannels(current);
        if (current.WaveFormat.SampleRate != AudioMixingRouter.SampleRate)
            current = new WdlResamplingSampleProvider(current, AudioMixingRouter.SampleRate);
        return current;
    }

    private sealed class FirstTwoChannels(ISampleProvider source) : ISampleProvider
    {
        private float[] _scratch = [];
        public WaveFormat WaveFormat { get; } =
            WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        public int Read(Span<float> buffer)
        {
            var frames = buffer.Length / 2;
            var needed = frames * source.WaveFormat.Channels;
            if (_scratch.Length < needed) _scratch = new float[needed];
            var read = source.Read(_scratch.AsSpan(0, needed));
            var readFrames = read / source.WaveFormat.Channels;
            for (var i = 0; i < readFrames; i++)
            {
                buffer[i * 2] = _scratch[i * source.WaveFormat.Channels];
                buffer[i * 2 + 1] = _scratch[i * source.WaveFormat.Channels + 1];
            }
            return readFrames * 2;
        }
    }

    private sealed class Voice : IDisposable
    {
        private readonly AudioFileReader _reader;
        private readonly ISampleProvider _normalized;
        private readonly float _volume;
        private float[] _scratch = [];
        public string SoundId { get; }
        public Voice(string soundId, string filePath, float volume)
        {
            SoundId = soundId;
            _reader = new AudioFileReader(filePath);
            _normalized = NormalizeToMixFormat(_reader);
            _volume = volume;
        }
        public bool MixInto(float[] buffer, int offset, int count, float master, ref float peak)
        {
            if (_scratch.Length < count) _scratch = new float[count];
            // Loop until full or true EOF: a resampling provider may
            // legitimately return a short read mid-file, and treating
            // that as "finished" cut SFX off early.
            var filled = 0;
            while (filled < count)
            {
                var read = _normalized.Read(_scratch.AsSpan(filled, count - filled));
                if (read <= 0) break;
                filled += read;
            }
            for (var i = 0; i < filled; i++)
            {
                var sample = _scratch[i] * _volume * master;
                buffer[offset + i] += sample;
                peak = Math.Max(peak, Math.Abs(sample));
            }
            return filled >= count;
        }
        public void Dispose() => _reader.Dispose();
    }

    private static List<SfxSound> DiscoverPackSounds()
    {
        var result = new List<SfxSound>();
        if (!Directory.Exists(AppPaths.InstalledPluginsDirectory)) return result;
        foreach (var manifestPath in Directory.EnumerateFiles(
                     AppPaths.InstalledPluginsDirectory, "manifest.json", SearchOption.AllDirectories))
        {
            try
            {
                var packDir = Path.GetDirectoryName(manifestPath)!;
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (!root.TryGetProperty("sounds", out var sounds) || sounds.ValueKind != JsonValueKind.Array)
                    continue;
                var type = GetString(root, "type");
                if (type is not null && !type.Equals("sfx-pack", StringComparison.OrdinalIgnoreCase)) continue;
                var packName = GetString(root, "name") ?? GetString(root, "packName") ?? Path.GetFileName(packDir);
                var slug = Sanitize(Path.GetRelativePath(AppPaths.InstalledPluginsDirectory, packDir)
                    .Replace(Path.DirectorySeparatorChar, '-'));
                foreach (var entry in sounds.EnumerateArray())
                {
                    var file = GetString(entry, "file");
                    if (string.IsNullOrWhiteSpace(file)) continue;
                    if (!Extensions.Contains(Path.GetExtension(file).ToLowerInvariant())) continue;
                    var full = Path.GetFullPath(Path.Combine(packDir, file));
                    var rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packDir)) + Path.DirectorySeparatorChar;
                    if (!full.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) continue;
                    result.Add(new SfxSound
                    {
                        Id = $"pack:{slug}:{GetString(entry, "id") ?? Path.GetFileNameWithoutExtension(file)}",
                        Name = GetString(entry, "name") ?? Path.GetFileNameWithoutExtension(file),
                        FilePath = full, PackName = packName,
                        Category = GetString(entry, "category") ?? "Custom",
                        Hotkey = GetString(entry, "hotkey")
                    });
                }
            }
            catch { /* one broken pack must not hide the rest */ }
        }
        return result;
    }

    private sealed class PersistedLibrary
    {
        public List<SfxSound> UserSounds { get; set; } = [];
        public Dictionary<string, SoundOverride> Overrides { get; set; } = new();
    }
    private sealed class SoundOverride
    {
        public string? Hotkey { get; set; }
        public float Volume { get; set; } = 1f;
    }

    private PersistedLibrary LoadPersisted()
    {
        foreach (var file in new[] { AppPaths.SfxLibraryFile, AppPaths.SfxLibraryFile + ".bak" })
        {
            try
            {
                if (!File.Exists(file)) continue;
                var data = JsonSerializer.Deserialize<PersistedLibrary>(File.ReadAllText(file), JsonOptions);
                if (data is not null) return data;
            }
            catch (Exception ex) { CrashLog.Write("SfxLibraryLoad", ex); }
        }
        return new PersistedLibrary();
    }

    private void SavePersisted()
    {
        var previous = LoadPersisted();
        List<SfxSound> user;
        lock (_gate) user = _sounds.Where(s => s.IsUserImported).ToList();
        var data = new PersistedLibrary { UserSounds = user, Overrides = previous.Overrides };
        try
        {
            var tmp = AppPaths.SfxLibraryFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOptions));
            // Same guard as SettingsStore: never rotate a corrupt main
            // file over the good .bak.
            if (SettingsStore.IsValidJsonObjectFile(AppPaths.SfxLibraryFile))
                File.Copy(AppPaths.SfxLibraryFile, AppPaths.SfxLibraryFile + ".bak", overwrite: true);
            File.Move(tmp, AppPaths.SfxLibraryFile, overwrite: true);
        }
        catch (Exception ex) { CrashLog.Write("SfxLibrarySave", ex); }
    }

    internal static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '-' : c).ToArray()).Trim();
        return cleaned.Length == 0 ? "sound" : cleaned[..Math.Min(cleaned.Length, 60)];
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
