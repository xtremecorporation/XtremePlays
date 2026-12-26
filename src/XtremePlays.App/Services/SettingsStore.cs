using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using XtremePlays.App.Models;

namespace XtremePlays.App.Services;

/// <summary>settings.json load/save. Corruption-safe: every save keeps the
/// previous good file as settings.json.bak, and a corrupt main file falls
/// back to the backup before defaults (2.x lost everything to defaults).</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public async Task<(AppPreferences Preferences, string? Warning)> LoadAsync(CancellationToken ct = default)
    {
        foreach (var (file, isBackup) in new[] { (AppPaths.SettingsFile, false), (AppPaths.SettingsBackupFile, true) })
        {
            if (!File.Exists(file)) continue;
            try
            {
                await using var stream = File.OpenRead(file);
                var prefs = await JsonSerializer.DeserializeAsync<AppPreferences>(stream, JsonOptions, ct);
                if (prefs is not null)
                    return (Normalize(prefs), isBackup
                        ? "Saved preferences were damaged, so the backup copy was restored."
                        : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                CrashLog.Write("SettingsLoad", ex);
                // Preserve the damaged file for diagnosis instead of overwriting it.
                try { File.Copy(file, file + ".corrupt", overwrite: true); } catch { }
            }
        }
        var hadFile = File.Exists(AppPaths.SettingsFile);
        return (Normalize(new AppPreferences()),
            hadFile ? "Saved preferences could not be read. Default preferences are in use." : null);
    }

    public async Task SaveAsync(AppPreferences preferences, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        var tmp = AppPaths.SettingsFile + ".tmp";
        try
        {
            await using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, preferences, JsonOptions, ct);
                await stream.FlushAsync(ct);
            }
            // Rotate the previous file into .bak ONLY if it is still
            // valid JSON. After a corrupt-main load (prefs restored from
            // .bak), the first save used to copy the corrupt main over
            // the good .bak — a crash before the Move then left both
            // files corrupt and everything fell back to defaults.
            if (IsValidJsonObjectFile(AppPaths.SettingsFile))
                File.Copy(AppPaths.SettingsFile, AppPaths.SettingsBackupFile, overwrite: true);
            File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            _writeLock.Release();
        }
    }

    /// <summary>Export a settings backup the user can keep/restore manually.
    /// Exports the main file when valid, else the .bak; throws when
    /// neither is readable so the caller can say so instead of handing
    /// the user a corrupt "backup".</summary>
    public async Task ExportBackupAsync(string destination, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            var source = IsValidJsonObjectFile(AppPaths.SettingsFile)
                ? AppPaths.SettingsFile
                : IsValidJsonObjectFile(AppPaths.SettingsBackupFile)
                    ? AppPaths.SettingsBackupFile
                    : throw new InvalidDataException(
                        "No readable settings file to export yet. Change any setting, then try again.");
            File.Copy(source, destination, overwrite: true);
        }
        finally { _writeLock.Release(); }
    }

    internal static bool IsValidJsonObjectFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch { return false; }
    }

    public static AppPreferences Normalize(AppPreferences? prefs)
    {
        var r = prefs ?? new AppPreferences();
        if (r.WindowWidth is < 900 or > 10000 || double.IsNaN(r.WindowWidth)) r.WindowWidth = 1440;
        if (r.WindowHeight is < 600 or > 10000 || double.IsNaN(r.WindowHeight)) r.WindowHeight = 900;
        r.LastUrl = NormalizeWebUrl(r.LastUrl) ?? "https://www.youtube.com/";
        r.SelectedMicrophoneIds = NormalizeIds(r.SelectedMicrophoneIds);
        if (r.SelectedMicrophoneIds.Count == 0 && !string.IsNullOrWhiteSpace(r.SelectedMicrophoneId))
            r.SelectedMicrophoneIds.Add(r.SelectedMicrophoneId.Trim());
        if (r.SelectedMicrophoneIds.Count > 0) r.SelectedMicrophoneId = r.SelectedMicrophoneIds[0];
        r.MonitorOutputIds = NormalizeIds(r.MonitorOutputIds);
        if (string.IsNullOrWhiteSpace(r.ListenOutputDeviceId))
            r.ListenOutputDeviceId = r.MonitorOutputIds.FirstOrDefault();
        else
            r.ListenOutputDeviceId = r.ListenOutputDeviceId.Trim();
        r.MonitorOutputIds = r.ListenOutputDeviceId is null ? [] : [r.ListenOutputDeviceId];
        r.BrowserOutputDeviceId = string.IsNullOrWhiteSpace(r.BrowserOutputDeviceId)
            ? null : r.BrowserOutputDeviceId.Trim();
        r.ListenOutputDeviceName = string.IsNullOrWhiteSpace(r.ListenOutputDeviceName)
            ? null : r.ListenOutputDeviceName.Trim()[..Math.Min(r.ListenOutputDeviceName.Trim().Length, 256)];
        r.BrowserOutputDeviceName = string.IsNullOrWhiteSpace(r.BrowserOutputDeviceName)
            ? null : r.BrowserOutputDeviceName.Trim()[..Math.Min(r.BrowserOutputDeviceName.Trim().Length, 256)];
        r.VoiceVolumePercent = Math.Clamp(r.VoiceVolumePercent, 0, 200);
        r.MusicVolumePercent = Math.Clamp(r.MusicVolumePercent, 0, 200);
        r.MasterVolumePercent = Math.Clamp(r.MasterVolumePercent, 0, 200);
        r.SfxVolumePercent = Math.Clamp(r.SfxVolumePercent, 0, 200);
        r.PlayerVolumePercent = Math.Clamp(r.PlayerVolumePercent, 0, 100);
        r.VisualizerSensitivity = Math.Clamp(r.VisualizerSensitivity, 10, 150);
        r.GlowIntensity = Math.Clamp(r.GlowIntensity, 0, 1);
        r.GlassBlur = Math.Clamp(r.GlassBlur, 0, 48);
        r.CornerRadiusScale = Math.Clamp(r.CornerRadiusScale, 0.4, 1.6);
        r.PinnedServiceIds = (r.PinnedServiceIds ?? [])
            .Where(id => MusicServices.All.Any(s => s.Id == id)).Distinct().Take(3).ToList();
        while (r.PinnedServiceIds.Count < 3)
        {
            var next = MusicServices.All.First(s => !r.PinnedServiceIds.Contains(s.Id));
            r.PinnedServiceIds.Add(next.Id);
        }
        r.Bookmarks = (r.Bookmarks ?? []).Where(b => b is not null)
            .Select(b => new Bookmark { Title = SanitizeTitle(b.Title), Url = NormalizeWebUrl(b.Url) ?? string.Empty })
            .Where(b => b.Title.Length > 0 && b.Url.Length > 0)
            .GroupBy(b => b.Url, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .Take(100).ToList();
        r.RecentUrls = (r.RecentUrls ?? []).Select(NormalizeWebUrl).Where(u => u is not null)
            .Select(u => u!).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
        if (r.PopOutWidth is < 280 or > 4000 || double.IsNaN(r.PopOutWidth)) r.PopOutWidth = 340;
        if (r.PopOutHeight is < 420 or > 4000 || double.IsNaN(r.PopOutHeight)) r.PopOutHeight = 560;
        if (r.PopOutLeft is { } popLeft && (double.IsNaN(popLeft) || popLeft < -4000 || popLeft > 10000))
            r.PopOutLeft = null;
        if (r.PopOutTop is { } popTop && (double.IsNaN(popTop) || popTop < -4000 || popTop > 10000))
            r.PopOutTop = null;
        if (string.IsNullOrWhiteSpace(r.VoiceMuteHotkey)) r.VoiceMuteHotkey = "Ctrl+Alt+M";
        if (string.IsNullOrWhiteSpace(r.MusicMuteHotkey)) r.MusicMuteHotkey = "Ctrl+Alt+U";
        return r;
    }

    private static List<string> NormalizeIds(IEnumerable<string>? values) => (values ?? [])
        .Where(v => !string.IsNullOrWhiteSpace(v))
        .Select(v => v.Trim()[..Math.Min(v.Trim().Length, 512)])
        .Distinct(StringComparer.Ordinal).Take(12).ToList();

    public static string SanitizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var t = title.Trim();
        return t[..Math.Min(t.Length, 80)];
    }

    public static string? NormalizeWebUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
            return null;
        return uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? uri.AbsoluteUri : null;
    }

    /// <summary>Address-bar input: bare domain gets https, anything else is a web search.</summary>
    public static string ResolveAddressInput(string input)
    {
        var text = input.Trim();
        if (NormalizeWebUrl(text) is { } url) return url;
        if (!text.Contains(' ') && text.Contains('.') && !text.Contains(".."))
            return "https://" + text;
        return "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
    }
}
