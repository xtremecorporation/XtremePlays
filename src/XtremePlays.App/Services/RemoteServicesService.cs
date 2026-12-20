using System.IO;
using System.Net.Http;
using System.Text.Json;
using XtremePlays.App.Models;

namespace XtremePlays.App.Services;

/// <summary>Remote All-Services config. YouTube / YouTube Music / Spotify
/// are fixed in the app; every other service comes from
/// plugins/services.json in the GitHub repo, fetched raw on launch (no
/// GitHub API, no rate limit — same route as the plugin catalog).
/// Rayhan edits that file and pushes to main: add/remove/rename/re-URL/
/// enable-disable takes effect on next launch, no app release needed.
/// Offline order: last synced cache, then the bundled copy embedded in
/// the app, then the compiled-in defaults.</summary>
public static class RemoteServicesService
{
    public const string ConfigUrl =
        "https://raw.githubusercontent.com/xtremecorporation/XtremePlays/main/plugins/services.json";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static string CacheFile => Path.Combine(AppPaths.DataDirectory, "services-cache.json");

    /// <summary>Synchronous best-available list for first paint:
    /// cache if present and valid, else bundled embedded copy.</summary>
    public static void LoadCachedOrBundled()
    {
        try
        {
            if (File.Exists(CacheFile) &&
                TryParse(File.ReadAllText(CacheFile)) is { } cached)
            {
                MusicServices.ApplyRemote(cached);
                CrashLog.Step($"Remote services: {cached.Count} from cache");
                return;
            }
        }
        catch (Exception ex) { CrashLog.Step($"Remote services cache unreadable ({ex.GetType().Name})"); }
        try
        {
            using var stream = typeof(RemoteServicesService).Assembly
                .GetManifestResourceStream("XtremePlays.App.plugins.services.json");
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                if (TryParse(reader.ReadToEnd()) is { } bundled)
                {
                    MusicServices.ApplyRemote(bundled);
                    CrashLog.Step($"Remote services: {bundled.Count} from bundled copy");
                }
            }
        }
        catch (Exception ex) { CrashLog.Step($"Remote services bundled unreadable ({ex.GetType().Name})"); }
    }

    /// <summary>Fetch the live config, cache it, apply it. Returns true
    /// when the visible list changed (caller rebuilds nav/panels).</summary>
    public static async Task<bool> SyncAsync()
    {
        try
        {
            var url = $"{ConfigUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
            var json = await Http.GetStringAsync(url).ConfigureAwait(false);
            if (TryParse(json) is not { } remote)
            {
                CrashLog.Step("Remote services sync: live config invalid, keeping current list");
                return false;
            }
            var before = string.Join(",", MusicServices.All.Select(s => s.Id + "|" + s.Name + "|" + s.HomeUrl));
            MusicServices.ApplyRemote(remote);
            var after = string.Join(",", MusicServices.All.Select(s => s.Id + "|" + s.Name + "|" + s.HomeUrl));
            try
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                var temp = CacheFile + ".tmp-" + Guid.NewGuid().ToString("N");
                await File.WriteAllTextAsync(temp, json).ConfigureAwait(false);
                File.Move(temp, CacheFile, overwrite: true);
            }
            catch { /* cache write is best-effort; live list already applied */ }
            CrashLog.Step($"Remote services sync: {remote.Count} live from GitHub");
            return before != after;
        }
        catch (Exception ex)
        {
            CrashLog.Step($"Remote services sync failed ({ex.GetType().Name}); keeping cached/bundled list");
            return false;
        }
    }

    /// <summary>Parse + validate. Null when the document is unusable.
    /// Entries need a slug id, a name and an https URL; enabled:false
    /// hides a service; fixed-service ids are dropped in ApplyRemote.</summary>
    internal static List<ServiceDefinition>? TryParse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("services", out var list) ||
                list.ValueKind != JsonValueKind.Array)
                return null;
            var result = new List<ServiceDefinition>();
            foreach (var entry in list.EnumerateArray())
            {
                string Get(string key) =>
                    entry.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                        ? v.GetString() ?? "" : "";
                var id = Get("id").Trim().ToLowerInvariant();
                var name = Get("name").Trim();
                var url = Get("url").Trim();
                var enabled = !entry.TryGetProperty("enabled", out var en) ||
                              en.ValueKind != JsonValueKind.False;
                if (!enabled) continue;
                if (id.Length == 0 || name.Length == 0) continue;
                if (!id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) continue;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps) continue;
                var hybrid = entry.TryGetProperty("hybrid", out var hy) &&
                             hy.ValueKind == JsonValueKind.True;
                result.Add(new ServiceDefinition(
                    id, name,
                    Get("tagline") is { Length: > 0 } tag ? tag : "Music service",
                    url, hybrid,
                    Get("apiStatus") is { Length: > 0 } api ? api : "WebView session",
                    Get("glyph") is { Length: > 0 } glyph ? glyph[..Math.Min(2, glyph.Length)] : "♫"));
            }
            return result;
        }
        catch { return null; }
    }
}
