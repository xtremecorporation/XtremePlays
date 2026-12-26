using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows.Media.Imaging;

namespace XtremePlays.App.Services;

/// <summary>Developer photo auto-sync. The website photo
/// (https://aburayhan.pro.bd/profile.jpg) is the source of truth: it is
/// fetched fresh — cache-busting query + no-cache headers, so no CDN/proxy
/// copy can pin the old photo — validated, decoded, and only then written
/// over the on-disk cache (temp file + atomic replace). Every bitmap is
/// decoded from bytes with CacheOption.OnLoad and frozen, so nothing ever
/// holds the cache file open (the old Uri-based BitmapImage locked it,
/// which made the cache overwrite fail silently) and WPF's URI image
/// cache can never serve the stale photo for a replaced file. Any failure
/// (offline, HTTP error, non-image response) returns null and the caller
/// keeps showing the cached or bundled photo.</summary>
public static class DeveloperPhotoService
{
    private const string PhotoUrl = "https://aburayhan.pro.bd/profile.jpg";
    private const int MinBytes = 1024;
    private const int MaxBytes = 10 * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();
    private static readonly object Gate = new();
    private static Task<BitmapImage?>? _inFlight;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XtremePlays/3.0.7 (+https://xtcorp.pro.bd)");
        client.DefaultRequestHeaders.Accept.ParseAdd("image/jpeg, image/png, image/webp, image/*;q=0.8");
        return client;
    }

    /// <summary>Photo to show right now: last synced cache, else bundled.</summary>
    public static BitmapImage? CurrentOrBundled() => LoadCached() ?? LoadBundled();

    private static BitmapImage? LoadCached()
    {
        try
        {
            if (!File.Exists(AppPaths.AvatarCacheFile)) return null;
            var bytes = File.ReadAllBytes(AppPaths.AvatarCacheFile);
            var image = IsPlausibleImage(bytes) ? Decode(bytes) : null;
            if (image is null)
                CrashLog.Step("Developer photo: cached photo invalid, using bundled photo");
            return image;
        }
        catch (Exception ex)
        {
            CrashLog.Step($"Developer photo: cache unreadable ({ex.GetType().Name}), using bundled photo");
            return null;
        }
    }

    private static BitmapImage? LoadBundled()
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            // Shown at 64px in About; decode near display size
            // (the bundled/cached file itself stays full resolution).
            image.DecodePixelWidth = 192;
            image.UriSource = new Uri("pack://application:,,,/Assets/DeveloperAvatar.jpg");
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            CrashLog.Write("DeveloperPhotoBundled", ex);
            return null;
        }
    }

    /// <summary>Fetch the fresh website photo, update the cache, and return
    /// the decoded image for display. Concurrent calls (startup + About
    /// open) share one fetch. Null on any failure — keep cache/bundled.</summary>
    public static Task<BitmapImage?> SyncAsync()
    {
        lock (Gate)
        {
            if (_inFlight is { IsCompleted: false } running) return running;
            _inFlight = SyncCoreAsync();
            return _inFlight;
        }
    }

    private static async Task<BitmapImage?> SyncCoreAsync()
    {
        string? tempFile = null;
        try
        {
            CrashLog.Step("Developer photo sync: fetching fresh profile.jpg");
            var url = $"{PhotoUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            request.Headers.Pragma.ParseAdd("no-cache");
            using var response = await Http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaxBytes)
            {
                CrashLog.Step("Developer photo sync: response too large, keeping cached/bundled photo");
                return null;
            }
            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (!IsPlausibleImage(bytes))
            {
                CrashLog.Step(
                    $"Developer photo sync: response was not a valid image ({bytes.Length} bytes), " +
                    "keeping cached/bundled photo");
                return null;
            }
            // Decode before touching the cache: an undecodable response must
            // never poison the last good photo.
            var image = Decode(bytes);
            if (image is null)
            {
                CrashLog.Step("Developer photo sync: photo could not be decoded, keeping cached/bundled photo");
                return null;
            }
            try
            {
                if (File.Exists(AppPaths.AvatarCacheFile) &&
                    File.ReadAllBytes(AppPaths.AvatarCacheFile).AsSpan().SequenceEqual(bytes))
                {
                    CrashLog.Step("Developer photo sync: photo unchanged");
                    return image;
                }
            }
            catch { /* unreadable cache: fall through and rewrite it */ }

            Directory.CreateDirectory(AppPaths.DataDirectory);
            tempFile = AppPaths.AvatarCacheFile + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(tempFile, bytes).ConfigureAwait(false);
            File.Move(tempFile, AppPaths.AvatarCacheFile, overwrite: true);
            tempFile = null;
            CrashLog.Step($"Developer photo sync: fresh photo cached ({bytes.Length} bytes)");
            return image;
        }
        catch (Exception ex)
        {
            CrashLog.Step(
                $"Developer photo sync failed ({ex.GetType().Name}: {ex.Message}); " +
                "keeping cached/bundled photo");
            return null;
        }
        finally
        {
            if (tempFile is not null)
            {
                try { File.Delete(tempFile); } catch { /* leftover temp is harmless */ }
            }
        }
    }

    private static bool IsPlausibleImage(byte[] bytes)
    {
        if (bytes.Length is < MinBytes or > MaxBytes) return false;
        var jpeg = bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
        var png = bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
        var gif = bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38;
        var webp = bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
                   bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50;
        return jpeg || png || gif || webp;
    }

    /// <summary>Decode from bytes (never from a file Uri): OnLoad releases
    /// the stream immediately and Freeze makes the image usable on the UI
    /// thread even when decoded on a background thread.</summary>
    private static BitmapImage? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 192;
            image.StreamSource = stream;
            image.EndInit();
            if (image.PixelWidth <= 0 || image.PixelHeight <= 0) return null;
            image.Freeze();
            return image;
        }
        catch { return null; }
    }
}
