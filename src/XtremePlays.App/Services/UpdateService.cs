using Velopack;
using Velopack.Sources;

namespace XtremePlays.App.Services;

/// <summary>Velopack updates through the direct releases download path
/// (SimpleWebSource). No GitHub API is used anywhere, so there is no
/// 60-requests/hour rate limit no matter how often we release.</summary>
public sealed class UpdateService
{
    public const string FeedUrl = "https://github.com/xtremecorporation/XtremePlays/releases/latest/download/";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly UpdateManager _manager = new(new SimpleWebSource(FeedUrl));

    public static bool IsInstalledApp()
    {
        try { return new UpdateManager(new SimpleWebSource(FeedUrl)).IsInstalled; }
        catch { return false; }
    }

    public string CurrentVersion =>
        _manager.CurrentVersion?.ToString() ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "3.0.6";

    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        if (AppPaths.IsPortable) return null;
        await Gate.WaitAsync(ct);
        try { return await _manager.CheckForUpdatesAsync(); }
        finally { Gate.Release(); }
    }

    public async Task DownloadAsync(UpdateInfo update, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try { await _manager.DownloadUpdatesAsync(update, progress is null ? null : v => progress.Report(v), ct); }
        finally { Gate.Release(); }
    }

    public void ApplyAndRestart(UpdateInfo update) => _manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
}
