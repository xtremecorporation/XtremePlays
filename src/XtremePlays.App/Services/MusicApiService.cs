using System.Net.Http;
using System.Text.Json;
using XtremePlays.App.Models;

namespace XtremePlays.App.Services;

/// <summary>Official-API search for the hybrid services. Search/metadata only;
/// playback always opens the official page in the WebView. No scraping, no
/// undocumented endpoints. Audius + Internet Archive are keyless; Jamendo
/// needs a registered client_id (Settings) and falls back to WebView without
/// one; SoundCloud stays WebView until a key is approved.</summary>
public sealed class MusicApiService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly Dictionary<string, (DateTimeOffset At, List<CatalogTrack> Tracks)> _cache = new();
    private string? _audiusHost;

    static MusicApiService() =>
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("XtremePlays/3.0.1 (+https://xtcorp.pro.bd)");

    public async Task<List<CatalogTrack>> SearchAsync(string serviceId, string query, string? jamendoClientId, CancellationToken ct = default)
    {
        var cacheKey = $"{serviceId}:{query.Trim().ToLowerInvariant()}";
        if (_cache.TryGetValue(cacheKey, out var hit) && DateTimeOffset.UtcNow - hit.At < TimeSpan.FromHours(24))
            return hit.Tracks;
        var tracks = serviceId switch
        {
            "audius" => await SearchAudiusAsync(query, ct),
            "archive" => await SearchArchiveAsync(query, ct),
            "jamendo" => await SearchJamendoAsync(query, jamendoClientId, ct),
            _ => []
        };
        _cache[cacheKey] = (DateTimeOffset.UtcNow, tracks);
        return tracks;
    }

    // ---- Audius (free, no key; host discovery with failover) ----
    private async Task<string> AudiusHostAsync(CancellationToken ct)
    {
        if (_audiusHost is not null) return _audiusHost;
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://api.audius.co", ct));
            var hosts = doc.RootElement.GetProperty("data").EnumerateArray()
                .Select(e => e.GetString()).Where(h => !string.IsNullOrWhiteSpace(h)).ToList();
            _audiusHost = hosts.FirstOrDefault() ?? "https://discoveryprovider.audius.co";
        }
        catch { _audiusHost = "https://discoveryprovider.audius.co"; }
        return _audiusHost;
    }

    private async Task<List<CatalogTrack>> SearchAudiusAsync(string query, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var host = await AudiusHostAsync(ct);
                var url = $"{host}/v1/tracks/search?query={Uri.EscapeDataString(query)}&app_name=XtremePlays";
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
                var results = new List<CatalogTrack>();
                foreach (var item in doc.RootElement.GetProperty("data").EnumerateArray().Take(30))
                {
                    var title = GetString(item, "title");
                    var permalink = GetString(item, "permalink");
                    if (title.Length == 0 || permalink.Length == 0) continue;
                    var user = item.TryGetProperty("user", out var u) ? GetString(u, "name") : string.Empty;
                    string? artwork = null;
                    if (item.TryGetProperty("artwork", out var art) && art.ValueKind == JsonValueKind.Object)
                        artwork = GetString(art, "480x480") is { Length: > 0 } a ? a : GetString(art, "150x150");
                    var duration = item.TryGetProperty("duration", out var d) && d.TryGetInt32(out var secs)
                        ? TimeSpan.FromSeconds(secs) : (TimeSpan?)null;
                    var downloadable = item.TryGetProperty("downloadable", out var dl) && dl.ValueKind == JsonValueKind.True;
                    results.Add(new CatalogTrack("audius", "Audius", title, user,
                        "https://audius.co" + permalink, artwork, duration,
                        GetString(item, "genre") is { Length: > 0 } g ? g : null,
                        downloadable, null));
                }
                return results;
            }
            catch (Exception ex) when (attempt == 0 && ex is HttpRequestException or TaskCanceledException)
            {
                _audiusHost = null; // fail over to a fresh discovery host once
            }
        }
        return [];
    }

    // ---- Internet Archive (free, keyless; license shown per item) ----
    private async Task<List<CatalogTrack>> SearchArchiveAsync(string query, CancellationToken ct)
    {
        var q = Uri.EscapeDataString($"({query}) AND mediatype:(audio)");
        var url = "https://archive.org/advancedsearch.php" +
                  $"?q={q}&fl[]=identifier&fl[]=title&fl[]=creator&fl[]=collection&fl[]=licenseurl&fl[]=runtime" +
                  "&rows=30&page=1&output=json";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        var results = new List<CatalogTrack>();
        if (!doc.RootElement.TryGetProperty("response", out var response) ||
            !response.TryGetProperty("docs", out var docs)) return results;
        foreach (var item in docs.EnumerateArray())
        {
            var id = GetString(item, "identifier");
            var title = GetString(item, "title");
            if (id.Length == 0 || title.Length == 0) continue;
            var license = GetString(item, "licenseurl");
            var permissive = license.Contains("creativecommons.org/licenses/by", StringComparison.OrdinalIgnoreCase)
                             || license.Contains("publicdomain", StringComparison.OrdinalIgnoreCase);
            results.Add(new CatalogTrack("archive", "Internet Archive", title,
                FirstString(item, "creator"), $"https://archive.org/details/{id}",
                $"https://archive.org/services/img/{id}", ParseRuntime(GetString(item, "runtime")),
                license.Length > 0 ? license : "License not stated by uploader",
                permissive, permissive ? $"archive:{id}" : null));
        }
        return results;
    }

    // ---- Jamendo (free with registered client_id; credit + link back) ----
    private async Task<List<CatalogTrack>> SearchJamendoAsync(string query, string? clientId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return [];
        var url = "https://api.jamendo.com/v3.0/tracks/" +
                  $"?client_id={Uri.EscapeDataString(clientId.Trim())}&format=json&limit=30" +
                  $"&search={Uri.EscapeDataString(query)}&include=musicinfo&audioformat=mp32";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        var results = new List<CatalogTrack>();
        if (!doc.RootElement.TryGetProperty("results", out var items)) return results;
        foreach (var item in items.EnumerateArray())
        {
            var title = GetString(item, "name");
            var page = GetString(item, "shareurl");
            if (title.Length == 0 || page.Length == 0) continue;
            var downloadAllowed = item.TryGetProperty("audiodownload_allowed", out var da) && da.ValueKind == JsonValueKind.True;
            results.Add(new CatalogTrack("jamendo", "Jamendo", title, GetString(item, "artist_name"),
                page, GetString(item, "image") is { Length: > 0 } img ? img : null,
                item.TryGetProperty("duration", out var d) && d.TryGetInt32(out var secs) ? TimeSpan.FromSeconds(secs) : null,
                GetString(item, "license_ccurl") is { Length: > 0 } lic ? lic : "Jamendo license",
                downloadAllowed,
                downloadAllowed && GetString(item, "audiodownload") is { Length: > 0 } dl ? dl : null));
        }
        return results;
    }

    /// <summary>Resolves a license-permitted Archive item to its first
    /// audio file through the official Metadata API.</summary>
    public async Task<string?> ResolveArchiveFileAsync(string identifier, CancellationToken ct = default)
    {
        using var doc = JsonDocument.Parse(
            await Http.GetStringAsync($"https://archive.org/metadata/{identifier}", ct));
        if (!doc.RootElement.TryGetProperty("files", out var files)) return null;
        foreach (var file in files.EnumerateArray())
        {
            var name = GetString(file, "name");
            if (name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
                return $"https://archive.org/download/{identifier}/{Uri.EscapeDataString(name)}";
        }
        return null;
    }

    private static string GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? string.Empty
              : value.ValueKind == JsonValueKind.Number ? value.ToString() : string.Empty
            : string.Empty;

    private static string FirstString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return string.Empty;
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(v => v.GetString()).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? string.Empty
            : value.GetString() ?? string.Empty;
    }

    private static TimeSpan? ParseRuntime(string runtime)
    {
        var parts = runtime.Split(':');
        try
        {
            return parts.Length switch
            {
                3 => new TimeSpan(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2])),
                2 => new TimeSpan(0, int.Parse(parts[0]), int.Parse(parts[1])),
                _ => null
            };
        }
        catch { return null; }
    }
}
