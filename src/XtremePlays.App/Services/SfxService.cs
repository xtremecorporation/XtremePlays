using System.IO;
using System.Text.Json;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace XtremePlays.App.Services;

/// <summary>
/// Pull model shared by every local sound source (SFX, Downloads) that feeds
/// the AudioMixingRouter mix.
///
/// Contract for the consumer (Shell / AudioMixingRouter):
///  * Exactly ONE consumer pulls at a time. Each pull consumes samples, so if
///    the call output and the monitor both pulled, each would hear half the
///    audio. The router must pull ONCE per period and fan the same samples
///    out to every music buffer (exactly like it already does for browser
///    process-loopback audio).
///  * When audio sharing is stopped, Shell may instead pull from a local
///    monitor player so SFX/downloads are still audible locally. It must
///    hand over cleanly: stop one consumer before starting the other.
///  * Format is always the router mix format: 48 kHz, stereo, IEEE float,
///    interleaved L/R. Sources resample/channel-convert internally.
///  * ReadSamples runs on the audio thread: it never blocks on disk or UI,
///    never throws, and zero-fills whatever it cannot supply.
/// </summary>
public interface ISfxSampleSource
{
    /// <summary>Mixes this source into <paramref name="buffer"/> (additive).
    /// Returns the number of samples written (always <paramref name="count"/>).</summary>
    int ReadSamples(float[] buffer, int offset, int count);

    /// <summary>True while at least one sound is audibly playing.</summary>
    bool HasActiveSounds { get; }
}

/// <summary>One playable sound in the SFX library.</summary>
public sealed class SfxSound
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;

    /// <summary>"My SFX" for user imports, otherwise the pack's display name.</summary>
    public string PackName { get; set; } = SfxService.UserPackName;

    /// <summary>Hotkey text such as "Ctrl+Alt+1". Data only — Shell owns the
    /// Win32 RegisterHotKey registration and calls Play(id) when it fires.</summary>
    public string? Hotkey { get; set; }

    /// <summary>Per-sound volume, 0..2 (1 = original level).</summary>
    public float Volume { get; set; } = 1f;

    public bool IsUserImported =>
        string.Equals(PackName, SfxService.UserPackName, StringComparison.Ordinal);
}

/// <summary>
/// SFX (soundboard) library + playback.
///
/// Sources of sounds:
///  1. User imports — mp3/wav copied into DataDirectory\Sfx\User so the
///     original file can move/be deleted without breaking the library.
///  2. Installed sfx-pack plugins — every manifest.json found under
///     DataDirectory\Plugins\Installed\*\*\ is read; manifests whose
///     "type" is "sfx-pack" (or that carry a "sounds" array) contribute
///     their sounds, grouped by pack name. Nothing is copied; pack files
///     stay inside the plugin folder and disappear when it is removed.
///
/// Persistence: DataDirectory\sfx-library.json holds user sounds plus
/// hotkey/volume overrides for pack sounds (pack contents themselves are
/// re-discovered on every Refresh, so plugin install/remove just works).
///
/// Playback: each Play() decodes the file with NAudio's AudioFileReader,
/// normalizes it to 48 kHz stereo float and adds it as an independent
/// voice, so any number of sounds overlap. Voices are mixed in
/// ReadSamples, which the router pulls into the same music path as browser
/// audio — therefore SFX reach both the virtual cable and the monitor.
/// </summary>
public sealed class SfxService : ISfxSampleSource, IDisposable
{
    public const string UserPackName = "My SFX";
    private const string LibraryFileName = "sfx-library.json";
    private static readonly string[] SupportedExtensions = [".mp3", ".wav"];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();
    private readonly List<SfxSound> _sounds = [];
    private readonly List<Voice> _voices = [];
    private float _masterVolume = 1f;
    private bool _disposed;

    public SfxService()
    {
        Refresh();
    }

    /// <summary>Raised after import/remove/rename/hotkey change or Refresh.</summary>
    public event EventHandler? LibraryChanged;

    /// <summary>Raised when a sound starts or the last voice finishes.</summary>
    public event EventHandler? PlaybackStateChanged;

    public IReadOnlyList<SfxSound> Sounds
    {
        get { lock (_gate) return _sounds.ToArray(); }
    }

    /// <summary>Overall SFX volume, 0..2 (1 = original level).</summary>
    public float Volume
    {
        get => Volatile.Read(ref _masterVolume);
        set => Volatile.Write(ref _masterVolume, Math.Clamp(value, 0f, 2f));
    }

    public bool HasActiveSounds
    {
        get { lock (_gate) return _voices.Count > 0; }
    }

    public int ActiveVoiceCount
    {
        get { lock (_gate) return _voices.Count; }
    }

    private static string SfxDirectory => Path.Combine(AppPaths.DataDirectory, "Sfx");
    private static string UserDirectory => Path.Combine(SfxDirectory, "User");
    private static string LibraryFile => Path.Combine(AppPaths.DataDirectory, LibraryFileName);
    private static string InstalledPluginsDirectory =>
        Path.Combine(AppPaths.DataDirectory, "Plugins", "Installed");

    // ---------------------------------------------------------------- library

    /// <summary>Re-reads the persisted library and re-discovers pack sounds.
    /// Call after a plugin install/remove and once at startup.</summary>
    public void Refresh()
    {
        var persisted = LoadPersisted();
        var merged = new List<SfxSound>();

        foreach (var user in persisted.UserSounds)
        {
            if (File.Exists(user.FilePath))
                merged.Add(user);
        }

        foreach (var packSound in DiscoverPackSounds())
        {
            if (persisted.Overrides.TryGetValue(packSound.Id, out var over))
            {
                packSound.Hotkey = over.Hotkey;
                packSound.Volume = Math.Clamp(over.Volume, 0f, 2f);
            }
            merged.Add(packSound);
        }

        lock (_gate)
        {
            _sounds.Clear();
            _sounds.AddRange(merged
                .OrderBy(s => s.IsUserImported ? 0 : 1)
                .ThenBy(s => s.PackName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase));
        }
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Copies an mp3/wav into the SFX user folder and adds it.
    /// Returns the new sound, or null if the file is missing/unsupported.</summary>
    public SfxSound? Import(string sourcePath, string? displayName = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return null;
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (!SupportedExtensions.Contains(extension))
            return null;

        Directory.CreateDirectory(UserDirectory);
        var id = Guid.NewGuid().ToString("N");
        var safeName = SanitizeFileName(Path.GetFileNameWithoutExtension(sourcePath));
        var destination = Path.Combine(UserDirectory, $"{id}_{safeName}{extension}");
        File.Copy(sourcePath, destination, overwrite: false);

        var sound = new SfxSound
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(displayName)
                ? Path.GetFileNameWithoutExtension(sourcePath)
                : displayName.Trim(),
            FilePath = destination,
            PackName = UserPackName,
        };

        lock (_gate) _sounds.Insert(0, sound);
        SavePersisted();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        return sound;
    }

    /// <summary>Removes a user-imported sound and its copied file.
    /// Pack sounds cannot be removed here (remove the plugin instead).</summary>
    public bool Remove(string id)
    {
        SfxSound? sound;
        lock (_gate)
        {
            sound = _sounds.FirstOrDefault(s => s.Id == id);
            if (sound is null || !sound.IsUserImported)
                return false;
            _sounds.Remove(sound);
        }

        try { if (File.Exists(sound.FilePath)) File.Delete(sound.FilePath); }
        catch { /* a locked file must not break the library */ }

        SavePersisted();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Rename(string id, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName))
            return false;
        lock (_gate)
        {
            var sound = _sounds.FirstOrDefault(s => s.Id == id);
            if (sound is null || !sound.IsUserImported)
                return false;
            sound.Name = newName.Trim();
        }
        SavePersisted();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Stores (or clears, with null/empty) the hotkey for any sound.
    /// Shell reads Sounds[].Hotkey and registers the global hotkeys itself.</summary>
    public bool SetHotkey(string id, string? hotkey)
    {
        lock (_gate)
        {
            var sound = _sounds.FirstOrDefault(s => s.Id == id);
            if (sound is null)
                return false;
            sound.Hotkey = string.IsNullOrWhiteSpace(hotkey) ? null : hotkey.Trim();
        }
        SavePersisted();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool SetSoundVolume(string id, float volume)
    {
        lock (_gate)
        {
            var sound = _sounds.FirstOrDefault(s => s.Id == id);
            if (sound is null)
                return false;
            sound.Volume = Math.Clamp(volume, 0f, 2f);
        }
        SavePersisted();
        return true;
    }

    // --------------------------------------------------------------- playback

    /// <summary>Starts a sound. Overlapping plays are independent voices;
    /// pressing the same sound twice layers it. False if unknown/unreadable.</summary>
    public bool Play(string id)
    {
        SfxSound? sound;
        lock (_gate) sound = _sounds.FirstOrDefault(s => s.Id == id);
        if (sound is null || !File.Exists(sound.FilePath))
            return false;

        Voice voice;
        try
        {
            voice = new Voice(sound.FilePath, Math.Clamp(sound.Volume, 0f, 2f));
        }
        catch
        {
            return false; // corrupt/unsupported file: fail quietly, UI shows status
        }

        lock (_gate)
        {
            if (_disposed)
            {
                voice.Dispose();
                return false;
            }
            _voices.Add(voice);
        }
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void StopAll()
    {
        List<Voice> stopped;
        lock (_gate)
        {
            stopped = [.. _voices];
            _voices.Clear();
        }
        foreach (var voice in stopped)
            voice.Dispose();
        if (stopped.Count > 0)
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Audio-thread pull. Additive mix; see ISfxSampleSource.</summary>
    public int ReadSamples(float[] buffer, int offset, int count)
    {
        count -= count % AudioMixingRouter.Channels;
        if (count <= 0)
            return 0;

        var master = Volume;
        var finished = new List<Voice>();
        lock (_gate)
        {
            foreach (var voice in _voices)
            {
                if (!voice.MixInto(buffer, offset, count, master))
                    finished.Add(voice);
            }
            foreach (var voice in finished)
                _voices.Remove(voice);
        }

        if (finished.Count > 0)
        {
            foreach (var voice in finished)
                voice.Dispose();
            // Never raise events on the audio thread synchronously into UI;
            // subscribers must marshal. Fire-and-forget keeps Read non-blocking.
            _ = Task.Run(() => PlaybackStateChanged?.Invoke(this, EventArgs.Empty));
        }
        return count;
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        StopAll();
    }

    // ------------------------------------------------------------- pack scan

    /// <summary>
    /// sfx-pack manifest.json shape (inside the plugin zip, next to the files):
    /// {
    ///   "type": "sfx-pack",
    ///   "name": "Meme Pack Vol. 1",
    ///   "sounds": [
    ///     { "id": "airhorn", "name": "Air Horn", "file": "airhorn.mp3", "hotkey": "Ctrl+Alt+1" }
    ///   ]
    /// }
    /// "packName" is accepted as an alias for "name". Files must stay inside
    /// the pack folder (zip-slip style paths are rejected).
    /// </summary>
    private static List<SfxSound> DiscoverPackSounds()
    {
        var result = new List<SfxSound>();
        if (!Directory.Exists(InstalledPluginsDirectory))
            return result;

        foreach (var manifestPath in Directory.EnumerateFiles(
                     InstalledPluginsDirectory, "manifest.json", SearchOption.AllDirectories))
        {
            try
            {
                var packDirectory = Path.GetDirectoryName(manifestPath)!;
                using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    continue;

                var type = GetString(root, "type");
                if (!root.TryGetProperty("sounds", out var sounds) ||
                    sounds.ValueKind != JsonValueKind.Array)
                    continue;
                if (type is not null &&
                    !string.Equals(type, "sfx-pack", StringComparison.OrdinalIgnoreCase))
                    continue;

                var packName = GetString(root, "name") ?? GetString(root, "packName")
                               ?? Path.GetFileName(packDirectory);
                var packSlug = SanitizeFileName(
                    Path.GetRelativePath(InstalledPluginsDirectory, packDirectory)
                        .Replace(Path.DirectorySeparatorChar, '-'));

                foreach (var entry in sounds.EnumerateArray())
                {
                    var file = GetString(entry, "file");
                    if (string.IsNullOrWhiteSpace(file))
                        continue;
                    var extension = Path.GetExtension(file).ToLowerInvariant();
                    if (!SupportedExtensions.Contains(extension))
                        continue;

                    var fullPath = Path.GetFullPath(Path.Combine(packDirectory, file));
                    var packRoot = Path.TrimEndingDirectorySeparator(
                        Path.GetFullPath(packDirectory)) + Path.DirectorySeparatorChar;
                    if (!fullPath.StartsWith(packRoot, StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(fullPath))
                        continue;

                    var soundId = GetString(entry, "id")
                                  ?? Path.GetFileNameWithoutExtension(file);
                    result.Add(new SfxSound
                    {
                        Id = $"pack:{packSlug}:{soundId}",
                        Name = GetString(entry, "name")
                               ?? Path.GetFileNameWithoutExtension(file),
                        FilePath = fullPath,
                        PackName = packName,
                        Hotkey = GetString(entry, "hotkey"),
                    });
                }
            }
            catch
            {
                // One broken pack manifest must not hide every other pack.
            }
        }
        return result;
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // ------------------------------------------------------------ persistence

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
        try
        {
            if (!File.Exists(LibraryFile))
                return new PersistedLibrary();
            return JsonSerializer.Deserialize<PersistedLibrary>(
                       File.ReadAllText(LibraryFile), JsonOptions)
                   ?? new PersistedLibrary();
        }
        catch
        {
            return new PersistedLibrary(); // corrupt file: start clean, never crash
        }
    }

    private void SavePersisted()
    {
        PersistedLibrary persisted;
        lock (_gate)
        {
            persisted = new PersistedLibrary
            {
                UserSounds = _sounds.Where(s => s.IsUserImported).ToList(),
                Overrides = _sounds
                    .Where(s => !s.IsUserImported &&
                                (s.Hotkey is not null || Math.Abs(s.Volume - 1f) > 0.001f))
                    .ToDictionary(
                        s => s.Id,
                        s => new SoundOverride { Hotkey = s.Hotkey, Volume = s.Volume }),
            };
        }

        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            var temporary = LibraryFile + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(persisted, JsonOptions));
            File.Move(temporary, LibraryFile, overwrite: true);
        }
        catch
        {
            // Persistence failure must not break playback; next change retries.
        }
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '-');
        name = name.Trim();
        return name.Length == 0 ? "sound" : name;
    }

    // ----------------------------------------------------------------- voice

    /// <summary>One playing sound, normalized to the router mix format.</summary>
    private sealed class Voice : IDisposable
    {
        private readonly AudioFileReader _reader;
        private readonly ISampleProvider _normalized;
        private readonly float _volume;
        private float[] _scratch = [];

        public Voice(string filePath, float volume)
        {
            _volume = volume;
            _reader = new AudioFileReader(filePath);
            _normalized = NormalizeToMixFormat(_reader);
        }

        /// <summary>Adds this voice into the buffer. False when finished.</summary>
        public bool MixInto(float[] buffer, int offset, int count, float masterVolume)
        {
            if (_scratch.Length < count)
                _scratch = new float[count];

            int read;
            try
            {
                read = _normalized.Read(_scratch.AsSpan(0, count));
            }
            catch
            {
                return false;
            }
            if (read <= 0)
                return false;

            var gain = _volume * masterVolume;
            for (var i = 0; i < read; i++)
                buffer[offset + i] += _scratch[i] * gain;
            return read >= count; // short read = end of file after this block
        }

        public void Dispose()
        {
            try { _reader.Dispose(); } catch { }
        }
    }

    /// <summary>Any mp3/wav (mono/stereo/multi, any rate) → 48 kHz stereo float.
    /// NOTE: DownloadService carries the same helper; when integrating, lift
    /// this into one shared AudioSampleNormalizer to avoid drift.</summary>
    internal static ISampleProvider NormalizeToMixFormat(ISampleProvider source)
    {
        var provider = source;
        if (provider.WaveFormat.Channels == 1)
            provider = new MonoToStereoSampleProvider(provider);
        else if (provider.WaveFormat.Channels > AudioMixingRouter.Channels)
            provider = new FirstTwoChannelsProvider(provider);

        if (provider.WaveFormat.SampleRate != AudioMixingRouter.SampleRate)
            provider = new WdlResamplingSampleProvider(provider, AudioMixingRouter.SampleRate);
        return provider;
    }

    private sealed class FirstTwoChannelsProvider(ISampleProvider source) : ISampleProvider
    {
        private float[] _scratch = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(
            source.WaveFormat.SampleRate, AudioMixingRouter.Channels);

        public int Read(Span<float> buffer)
        {
            var sourceChannels = source.WaveFormat.Channels;
            var frames = buffer.Length / AudioMixingRouter.Channels;
            var needed = frames * sourceChannels;
            if (_scratch.Length < needed)
                _scratch = new float[needed];
            var read = source.Read(_scratch.AsSpan(0, needed));
            var readFrames = read / sourceChannels;
            for (var frame = 0; frame < readFrames; frame++)
            {
                buffer[frame * 2] = _scratch[frame * sourceChannels];
                buffer[frame * 2 + 1] = _scratch[frame * sourceChannels + 1];
            }
            return readFrames * AudioMixingRouter.Channels;
        }
    }
}
