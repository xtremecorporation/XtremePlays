namespace XtremePlays.App.Services;

public sealed record NowPlayingInfo(string Title, string SourceCaption, bool IsPlaying, string? ArtworkUrl = null);

/// <summary>Song-title resolution, spec section 8 priority:
/// Downloads metadata &gt; API metadata &gt; mediaSession &gt; cleaned browser
/// title &gt; service name. The caption always says how we know.</summary>
public static class TitleResolver
{
    private static readonly string[] Suffixes =
    [
        " - YouTube Music", " - YouTube", " | Spotify", " - Spotify",
        " - SoundCloud", " | Bandcamp", " - Bandcamp", " | Audius",
        " - Jamendo", " | Internet Archive", " - Google Search"
    ];

    private static readonly HashSet<string> BareServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "YouTube", "YouTube Music", "Spotify", "SoundCloud", "Bandcamp",
        "Audius", "Jamendo", "Internet Archive", "Archive.org", ""
    };

    public static string CleanBrowserTitle(string? documentTitle)
    {
        var title = (documentTitle ?? string.Empty).Trim();
        // Notification-count prefix, e.g. "(3) Song - YouTube".
        if (title.StartsWith('('))
        {
            var close = title.IndexOf(')');
            if (close > 0 && close < 8) title = title[(close + 1)..].Trim();
        }
        foreach (var suffix in Suffixes)
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                title = title[..^suffix.Length].Trim();
        return BareServiceNames.Contains(title) ? string.Empty : title;
    }

    public static NowPlayingInfo Resolve(
        (string Title, string? Artist)? download,
        (string Title, string Artist, string Service)? api,
        (string Title, string? Artist, string Service)? mediaSession,
        (string DocumentTitle, string Service)? browser,
        bool isPlaying)
    {
        if (download is { Title.Length: > 0 } d)
            return new(Join(d.Title, d.Artist), "Downloads · Offline track", isPlaying);
        if (api is { Title.Length: > 0 } a)
            return new(Join(a.Title, a.Artist), $"{a.Service} · API metadata", isPlaying);
        if (mediaSession is { Title.Length: > 0 } m)
            return new(Join(m.Title, m.Artist), $"{m.Service} · Media session", isPlaying);
        if (browser is { } b && CleanBrowserTitle(b.DocumentTitle) is { Length: > 0 } cleaned)
            return new(cleaned, $"{b.Service} · Browser title", isPlaying);
        var service = browser?.Service ?? mediaSession?.Service ?? "X-TREME PLAY'S";
        return new(service, "Nothing playing yet", false);
    }

    private static string Join(string title, string? artist) =>
        string.IsNullOrWhiteSpace(artist) || title.Contains(artist, StringComparison.OrdinalIgnoreCase)
            ? title.Trim()
            : $"{title.Trim()} — {artist.Trim()}";
}
