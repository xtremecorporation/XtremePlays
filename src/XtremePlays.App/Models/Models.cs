namespace XtremePlays.App.Models;

public sealed class Bookmark
{
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
}

public enum AppThemeMode { Dark, Light, System }

/// <summary>All persisted preferences. Field names from 2.x are kept so an
/// existing settings.json migrates in place; new 3.0 fields default safely.</summary>
public sealed class AppPreferences
{
    // 2.x fields (kept for migration)
    public bool DarkTheme { get; set; } = true;
    public string ThemePaletteId { get; set; } = "aurora-violet";
    public double GlowIntensity { get; set; } = 0.65;
    public bool AnimationsEnabled { get; set; } = true;
    public bool MiniPlayerEnabled { get; set; } = true;
    public int SfxVolumePercent { get; set; } = 100;
    public bool AlwaysOnTop { get; set; }
    public double WindowWidth { get; set; } = 1440;
    public double WindowHeight { get; set; } = 900;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public string LastUrl { get; set; } = "https://www.youtube.com/";
    public string? SelectedMicrophoneId { get; set; }
    public string? SelectedAudioOutputId { get; set; }
    public List<string> SelectedMicrophoneIds { get; set; } = [];
    public List<string> MonitorOutputIds { get; set; } = [];
    public int VoiceVolumePercent { get; set; } = 100;
    public int MusicVolumePercent { get; set; } = 100;
    public int MasterVolumePercent { get; set; } = 100;
    public bool AdBlockingEnabled { get; set; } = true;
    public string VoiceMuteHotkey { get; set; } = "Ctrl+Alt+M";
    public string MusicMuteHotkey { get; set; } = "Ctrl+Alt+U";
    public List<Bookmark> Bookmarks { get; set; } = DefaultBookmarks();

    // 3.0.0 Aurora Stage fields
    public AppThemeMode AppThemeMode { get; set; } = AppThemeMode.Dark;
    public double GlassBlur { get; set; } = 28;
    public double CornerRadiusScale { get; set; } = 1.0;
    public int VisualizerSensitivity { get; set; } = 70;
    public bool DynamicAccent { get; set; }
    public bool ReduceMotion { get; set; }
    public bool StartWithWindows { get; set; }
    public bool LaunchToMiniPlayer { get; set; }
    public bool MonitorEnabled { get; set; } = true;
    /// <summary>Device SFX/Downloads and the sharing monitor play on.
    /// Null = system default (the same output browser music uses).
    /// 3.0.6: one unified "Hearing output" — this and
    /// BrowserOutputDeviceId are always saved as the same device.</summary>
    public string? ListenOutputDeviceId { get; set; }
    /// <summary>Device browser/WebView music plays on (applied in-page via
    /// setSinkId). Null = system default. Kept in sync with
    /// ListenOutputDeviceId by the unified Hearing output selector.</summary>
    public string? BrowserOutputDeviceId { get; set; }
    /// <summary>Friendly name of the hearing device at save time. The
    /// browser route matches setSinkId devices by label, and it must work
    /// on the first page load — before Audio Studio has enumerated
    /// endpoints — so the name is persisted next to the id instead of
    /// being looked up in a possibly-empty endpoint list.</summary>
    public string? ListenOutputDeviceName { get; set; }
    public string? BrowserOutputDeviceName { get; set; }
    public bool NoiseReductionEnabled { get; set; } = true;
    public bool QuickMute { get; set; }
    public List<string> PinnedServiceIds { get; set; } = ["youtube", "youtube-music", "spotify"];
    public List<string> PinnedPluginIds { get; set; } = [];
    public List<string> FavoriteSfxIds { get; set; } = [];
    public List<string> RecentUrls { get; set; } = [];
    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }
    public int PlayerVolumePercent { get; set; } = 80;
    public string? JamendoClientId { get; set; }

    // 3.0.4 SFX pop-out + recording privacy
    /// <summary>Hide the SFX pop-out and mini player from screen
    /// recording / screen share (WDA_EXCLUDEFROMCAPTURE). Default off.</summary>
    public bool HideFromRecording { get; set; }
    public double? PopOutLeft { get; set; }
    public double? PopOutTop { get; set; }
    public double PopOutWidth { get; set; } = 340;
    public double PopOutHeight { get; set; } = 560;
    public bool PopOutTopmost { get; set; } = true;

    public static List<Bookmark> DefaultBookmarks() => [];
}

public sealed record ServiceDefinition(
    string Id, string Name, string Tagline, string HomeUrl, bool IsHybrid, string ApiStatus, string Glyph);

public static class MusicServices
{
    /// <summary>Fixed in the app, never remote-controlled.</summary>
    public static readonly IReadOnlyList<ServiceDefinition> Fixed =
    [
        new("youtube", "YouTube", "Videos and music", "https://www.youtube.com/", false, "WebView session", "▶"),
        new("youtube-music", "YouTube Music", "Songs and albums", "https://music.youtube.com/", false, "WebView session", "◉"),
        new("spotify", "Spotify", "Playlists and podcasts", "https://open.spotify.com/", false, "WebView session", "◎"),
    ];

    /// <summary>Bundled defaults for the remote services — identical to
    /// plugins/services.json at ship time; used offline before any sync.</summary>
    public static readonly IReadOnlyList<ServiceDefinition> RemoteDefaults =
    [
        new("soundcloud", "SoundCloud", "Independent artists", "https://soundcloud.com/", true, "API key pending — WebView for now", "☁"),
        new("bandcamp", "Bandcamp", "Artists and labels", "https://bandcamp.com/", false, "WebView session", "▱"),
        new("audius", "Audius", "Free API search in-app", "https://audius.co/", true, "Free API, no key", "▲"),
        new("jamendo", "Jamendo", "Licensed free music", "https://www.jamendo.com/", true, "Free API with client_id", "♫"),
        new("archive", "Internet Archive", "Audio archive, keyless API", "https://archive.org/details/audio", true, "Free API, no key", "IA"),
    ];

    private static volatile IReadOnlyList<ServiceDefinition> _all =
        [.. Fixed, .. RemoteDefaults];

    /// <summary>Fixed three first, then the current remote list (synced
    /// from GitHub services.json on launch; see RemoteServicesService).</summary>
    public static IReadOnlyList<ServiceDefinition> All => _all;

    public static bool IsFixed(string id) => Fixed.Any(s => s.Id == id);

    /// <summary>Replace the remote portion. Fixed ids in the remote list
    /// are ignored, so a config edit can never move/remove the big three.</summary>
    public static void ApplyRemote(IReadOnlyList<ServiceDefinition> remote) =>
        _all = [.. Fixed, .. remote.Where(s => !IsFixed(s.Id)).DistinctBy(s => s.Id)];

    public static ServiceDefinition ById(string id) =>
        All.FirstOrDefault(s => s.Id == id) ?? All[0];
}

/// <summary>One track found through an official service API (hybrid search).</summary>
public sealed record CatalogTrack(
    string ServiceId, string ServiceName, string Title, string Artist,
    string PageUrl, string? ArtworkUrl, TimeSpan? Duration,
    string? License, bool DownloadAllowed, string? DownloadUrl);
