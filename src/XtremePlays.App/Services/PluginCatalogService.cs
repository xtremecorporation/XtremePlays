using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace XtremePlays.App.Services;

public sealed class PluginCatalog
{
    public int SchemaVersion { get; set; }
    public string UpdatedAt { get; set; } = string.Empty;
    public List<PluginCatalogEntry> Plugins { get; set; } = [];
}

public sealed class PluginCatalogEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Publisher { get; set; } = string.Empty;
    public string? SourceUrl { get; set; }
    public string? PackageUrl { get; set; }
    public string? Sha256 { get; set; }
    public string? ReleaseTag { get; set; }
    public string? AssetName { get; set; }
    public string? PayloadFile { get; set; }
    public string License { get; set; } = string.Empty;
    public List<string> Capabilities { get; set; } = [];
    public string? ExtensionId { get; set; }
    /// <summary>True while the package asset is not published yet. Shown in
    /// the store as "coming with the next release", never installable.</summary>
    public bool PendingAsset { get; set; }
    /// <summary>SFX packs only: Natural/Gaming/Reaction/Bangla/Hindi/… filter chip.</summary>
    public string? SfxCategory { get; set; }
}

public sealed record PluginCatalogResult(
    PluginCatalog Catalog, string Source, string? Warning, DateTimeOffset? CacheAge);

/// <summary>Curated plugin catalog over raw.githubusercontent.com (not the
/// GitHub API — no rate limit). Parse failures are surfaced with their real
/// reason instead of silently falling back (the 2.x "offline, 3 plugins"
/// bug). Downloads are direct release-asset URLs verified by the SHA-256
/// pinned in the catalog; the API digest path is gone.</summary>
public static class PluginCatalogService
{
    public const string CatalogUrl =
        "https://raw.githubusercontent.com/xtremecorporation/XtremePlays/main/plugins/catalog.json";
    public static readonly string[] Categories =
        ["All", "Ad blockers", "Extensions", "Music", "SFX", "Tools"];
    private const int MaxCatalogBytes = 2 * 1024 * 1024;
    private static readonly HttpClient Client = CreateClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static async Task<PluginCatalogResult> LoadAsync(CancellationToken ct = default)
    {
        string? liveError = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, CatalogUrl);
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            var bytes = await ReadBoundedAsync(response, ct);
            var catalog = Parse(bytes); // throws with the exact reason
            Directory.CreateDirectory(AppPaths.PluginsDirectory);
            await File.WriteAllBytesAsync(AppPaths.PluginCatalogCachePath, bytes, ct);
            return new PluginCatalogResult(catalog, "Live catalog", null, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                                       or JsonException or TaskCanceledException or UnauthorizedAccessException)
        {
            liveError = ex.Message;
            CrashLog.Write("PluginCatalogLive", ex);
        }

        if (File.Exists(AppPaths.PluginCatalogCachePath))
        {
            try
            {
                var info = new FileInfo(AppPaths.PluginCatalogCachePath);
                if (info.Length <= MaxCatalogBytes)
                {
                    var catalog = Parse(await File.ReadAllBytesAsync(info.FullName, ct));
                    return new PluginCatalogResult(catalog, "Saved copy",
                        $"Live catalog could not be loaded: {liveError}", info.LastWriteTimeUtc);
                }
            }
            catch (Exception ex) { CrashLog.Write("PluginCatalogCache", ex); }
        }

        await using var stream = typeof(PluginCatalogService).Assembly
            .GetManifestResourceStream("XtremePlays.App.plugins.catalog.json")
            ?? throw new InvalidDataException($"Plugin catalog unavailable. Live error: {liveError}");
        using var output = new MemoryStream();
        await stream.CopyToAsync(output, ct);
        return new PluginCatalogResult(Parse(output.ToArray()), "Built-in catalog",
            $"Live catalog could not be loaded: {liveError}", null);
    }

    /// <summary>Direct download URL + pinned checksum. No API call, ever.</summary>
    public static (Uri Url, string Sha256) ResolvePackage(PluginCatalogEntry plugin)
    {
        if (plugin.PendingAsset)
            throw new InvalidOperationException(
                $"'{plugin.Name}' is prepared but its package is not published yet. It will install after the next release.");
        string? url = null;
        if (!string.IsNullOrWhiteSpace(plugin.ReleaseTag) && !string.IsNullOrWhiteSpace(plugin.AssetName))
            url = "https://github.com/xtremecorporation/XtremePlays/releases/download/" +
                  $"{Uri.EscapeDataString(plugin.ReleaseTag)}/{Uri.EscapeDataString(plugin.AssetName)}";
        else if (!string.IsNullOrWhiteSpace(plugin.PackageUrl))
            url = plugin.PackageUrl;
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsAllowedGitHubUrl(uri))
            throw new InvalidDataException($"The package URL for '{plugin.Name}' is not an approved GitHub HTTPS URL.");
        var sha = plugin.Sha256?.Trim();
        if (string.IsNullOrWhiteSpace(sha) || sha.Length != 64 || sha.Any(c => !Uri.IsHexDigit(c)))
            throw new InvalidDataException(
                $"The catalog has no valid SHA-256 for '{plugin.Name}', so it will not be installed.");
        return (uri, sha.ToUpperInvariant());
    }

    public static PluginCatalog Parse(byte[] bytes)
    {
        var catalog = JsonSerializer.Deserialize<PluginCatalog>(bytes, JsonOptions)
                      ?? throw new InvalidDataException("The plugin catalog is empty.");
        if (catalog.SchemaVersion != 1 || catalog.Plugins.Count > 500)
            throw new InvalidDataException("The plugin catalog uses an unsupported format.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in catalog.Plugins)
        {
            if (string.IsNullOrWhiteSpace(p.Id) || p.Id.Length > 80 ||
                p.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
                throw new InvalidDataException($"Invalid plugin ID '{p.Id}'.");
            if (!ids.Add(p.Id)) throw new InvalidDataException($"Duplicate plugin ID '{p.Id}'.");
            if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 120 ||
                string.IsNullOrWhiteSpace(p.Description) || p.Description.Length > 800)
                throw new InvalidDataException($"Plugin '{p.Id}' has invalid display information.");
            if (p.Type is not ("browser-extension" or "native-adblock" or "sfx-pack" or "tool"))
                throw new InvalidDataException($"Plugin '{p.Id}' has unsupported type '{p.Type}'.");
            if (!Categories.Skip(1).Contains(p.Category))
                throw new InvalidDataException($"Plugin '{p.Id}' has unsupported category '{p.Category}'.");
            if (string.IsNullOrWhiteSpace(p.Version) || p.Version.Length > 40)
                throw new InvalidDataException($"Plugin '{p.Id}' has an invalid version.");
            if (p.Type == "browser-extension" && string.IsNullOrWhiteSpace(p.ExtensionId))
                throw new InvalidDataException($"Browser extension '{p.Id}' is missing its extensionId.");
            if (!p.PendingAsset)
            {
                if (string.IsNullOrWhiteSpace(p.Sha256) || p.Sha256.Length != 64)
                    throw new InvalidDataException($"Plugin '{p.Id}' is missing its pinned SHA-256.");
                if (string.IsNullOrWhiteSpace(p.AssetName) && string.IsNullOrWhiteSpace(p.PackageUrl))
                    throw new InvalidDataException($"Plugin '{p.Id}' has no package location.");
            }
        }
        return catalog;
    }

    public static bool IsAllowedGitHubUrl(Uri uri) => uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is > MaxCatalogBytes)
            throw new InvalidDataException("The plugin catalog is larger than the allowed size.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + read > MaxCatalogBytes)
                throw new InvalidDataException("The plugin catalog is larger than the allowed size.");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return output.ToArray();
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XtremePlays/3.0.4");
        return client;
    }
}
