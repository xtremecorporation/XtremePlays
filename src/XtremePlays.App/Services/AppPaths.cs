using System.IO;

namespace XtremePlays.App.Services;

public static class AppPaths
{
    private static bool _initialized;
    public static string DataDirectory { get; private set; } = string.Empty;
    public static bool IsPortable { get; private set; }
    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string SettingsBackupFile => SettingsFile + ".bak";
    public static string BrowserUserDataDirectory => Path.Combine(DataDirectory, "BrowserData");
    public static string PluginsDirectory => Path.Combine(DataDirectory, "Plugins");
    public static string PluginCatalogCachePath => Path.Combine(PluginsDirectory, "catalog.json");
    public static string PluginStateFile => Path.Combine(PluginsDirectory, "installed.json");
    public static string InstalledPluginsDirectory => Path.Combine(PluginsDirectory, "Installed");
    public static string DownloadsDirectory => Path.Combine(DataDirectory, "Downloads");
    public static string DownloadsLibraryFile => Path.Combine(DataDirectory, "downloads-library.json");
    public static string SfxDirectory => Path.Combine(DataDirectory, "Sfx");
    public static string SfxUserDirectory => Path.Combine(SfxDirectory, "User");
    public static string SfxLibraryFile => Path.Combine(DataDirectory, "sfx-library.json");
    public static string AdBlockListsDirectory => Path.Combine(DataDirectory, "AdBlockLists");
    public static string ExtensionSourcesDirectory => Path.Combine(DataDirectory, "ExtensionSources");
    public static string CrashLogFile => Path.Combine(DataDirectory, "crash.log");
    public static string StepLogFile => Path.Combine(DataDirectory, "steps.log");
    // v2: the v1 cache could pin a stale pre-sync photo forever (it was
    // shown before the bundled photo and only replaced on a successful
    // fetch). A new name ignores that stale file; the bundled photo —
    // kept identical to the website photo — shows until the first sync.
    public static string AvatarCacheFile => Path.Combine(DataDirectory, "developer-avatar-cache-v2.jpg");

    public static void Initialize(IEnumerable<string>? arguments = null)
    {
        if (_initialized) return;
        var portableFlag = Path.Combine(AppContext.BaseDirectory, "portable.flag");
        IsPortable = (arguments ?? []).Any(a => string.Equals(a, "--portable", StringComparison.OrdinalIgnoreCase))
                     || File.Exists(portableFlag);
        DataDirectory = IsPortable
            ? Path.Combine(AppContext.BaseDirectory, "portable-data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "XtremeCorporation", "XtremePlays");
        foreach (var dir in new[]
                 {
                     DataDirectory, BrowserUserDataDirectory, PluginsDirectory, InstalledPluginsDirectory,
                     DownloadsDirectory, SfxUserDirectory, AdBlockListsDirectory, ExtensionSourcesDirectory
                 })
            Directory.CreateDirectory(dir);
        _initialized = true;
    }
}
