using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace XtremePlays.App.Services;

public sealed class InstalledPluginRecord
{
    public string Id { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string? ExtensionId { get; set; }
    public string InstallDirectory { get; set; } = string.Empty;
    public DateTimeOffset InstalledAt { get; set; }
}

public sealed record ExtensionManifestInfo(
    string Name, string Description, int ManifestVersion, IReadOnlyList<string> RequestedAccess);

/// <summary>Plugin install pipeline: direct download -> SHA-256 verify ->
/// safe extract (zip-slip/symlink/size guards) -> record. Browser-extension
/// permission review happens in the UI between extract and enable, using
/// InspectExtensionManifest. installed.json keeps a .bak like settings.</summary>
public static class PluginPackageInstaller
{
    private const long MaxPackageBytes = 220L * 1024 * 1024;
    private const long MaxExpandedBytes = 800L * 1024 * 1024;
    private const int MaxFiles = 20_000;
    private static readonly HttpClient Client = CreateClient();
    private static readonly JsonSerializerOptions JsonOptions = new()
    { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static IReadOnlyDictionary<string, InstalledPluginRecord> GetInstalled() => LoadState();

    public static string? GetPayloadFile(string pluginId, string fileName)
    {
        if (!LoadState().TryGetValue(pluginId, out var record)) return null;
        var path = Path.Combine(record.InstallDirectory, fileName);
        return File.Exists(path) ? path : null;
    }

    public static bool IsNewerVersion(string candidate, string installed)
    {
        static long[] Parts(string v) => v.Split('.', '-', '+')
            .Select(p => long.TryParse(new string(p.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0)
            .ToArray();
        var a = Parts(candidate); var b = Parts(installed);
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : 0; var y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y;
        }
        return false;
    }

    /// <summary>Downloads and extracts to a staging folder, verified.
    /// Returns the staging directory; caller reviews permissions, then
    /// calls CommitInstall (or DiscardStaging).</summary>
    public static async Task<string> DownloadAndStageAsync(
        PluginCatalogEntry plugin, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var (url, expectedSha) = PluginCatalogService.ResolvePackage(plugin);
        Directory.CreateDirectory(AppPaths.InstalledPluginsDirectory);
        var stagingRoot = Path.Combine(AppPaths.InstalledPluginsDirectory, ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        var zipPath = Path.Combine(stagingRoot, "package.zip");
        try
        {
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            if (total is > MaxPackageBytes)
                throw new InvalidDataException("The plugin package is larger than the allowed size.");
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = File.Create(zipPath))
            {
                var buffer = new byte[64 * 1024];
                long done = 0; int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    done += read;
                    if (done > MaxPackageBytes)
                        throw new InvalidDataException("The plugin package is larger than the allowed size.");
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    if (total is > 0) progress?.Report((int)(done * 100 / total.Value));
                }
            }
            var actualSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(zipPath, ct)));
            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"SHA-256 mismatch for '{plugin.Name}'. Expected {expectedSha}, got {actualSha}. Nothing was installed.");
            var extractDir = Path.Combine(stagingRoot, "content");
            SafeExtract(zipPath, extractDir);
            File.Delete(zipPath);
            // Resolve the real payload root (manifest.json / payload file
            // at its top level) — AddBrowserExtensionAsync requires the
            // unpacked folder whose ROOT contains manifest.json.
            return FindPayloadRoot(extractDir, plugin);
        }
        catch
        {
            TryDeleteDirectory(stagingRoot);
            throw;
        }
    }

    public static InstalledPluginRecord CommitInstall(PluginCatalogEntry plugin, string stagedContentDir)
    {
        var finalDir = Path.Combine(AppPaths.InstalledPluginsDirectory, plugin.Id, plugin.Version);
        Directory.CreateDirectory(Path.GetDirectoryName(finalDir)!);
        if (Directory.Exists(finalDir))
        {
            // Reinstall of the same version: copy OVER the existing folder
            // instead of deleting it first. For a browser extension this
            // folder is the live unpacked source Chromium loads from —
            // deleting it (even briefly, before the caller re-adds) can
            // leave the profile extension corrupted/disabled.
            CopyDirectoryOver(stagedContentDir, finalDir);
        }
        else
        {
            Directory.Move(stagedContentDir, finalDir);
        }
        // Remove the staging root either way (after a move the staged path
        // no longer exists, but DiscardStaging walks parent names).
        DiscardStaging(stagedContentDir);
        var record = new InstalledPluginRecord
        {
            Id = plugin.Id, Version = plugin.Version, Type = plugin.Type,
            ExtensionId = plugin.ExtensionId, InstallDirectory = finalDir,
            InstalledAt = DateTimeOffset.UtcNow
        };
        var state = LoadState();
        // Keep a previously persisted ACTUAL extension id across reinstalls
        // of the same plugin; the catalog id is only the expected value.
        if (state.TryGetValue(plugin.Id, out var previous) &&
            !string.IsNullOrWhiteSpace(previous.ExtensionId))
            record.ExtensionId = previous.ExtensionId;
        state[plugin.Id] = record;
        SaveState(state);
        CrashLog.Step($"Plugin installed {plugin.Id} {plugin.Version} dir={finalDir} " +
                      $"manifestAtRoot={File.Exists(Path.Combine(finalDir, "manifest.json"))}");
        return record;
    }

    /// <summary>Persists the extension id actually returned by
    /// AddBrowserExtensionAsync (may differ from the catalog/store id for
    /// unpacked folders without a manifest "key"), so startup checks match
    /// the profile entry instead of re-adding a duplicate.</summary>
    public static void RecordExtensionId(string pluginId, string extensionId)
    {
        try
        {
            var state = LoadState();
            if (!state.TryGetValue(pluginId, out var record)) return;
            if (string.Equals(record.ExtensionId, extensionId, StringComparison.OrdinalIgnoreCase)) return;
            record.ExtensionId = extensionId;
            SaveState(state);
            CrashLog.Step($"Plugin {pluginId} extension id persisted: {extensionId}");
        }
        catch (Exception ex) { CrashLog.Write("RecordExtensionId", ex); }
    }

    /// <summary>The folder to hand to AddBrowserExtensionAsync: the install
    /// directory when manifest.json is at its root (normal layout), else
    /// the shallowest subfolder containing manifest.json (heals installs
    /// extracted with a wrapping folder). Null when no manifest exists.</summary>
    public static string? ResolveExtensionDirectory(InstalledPluginRecord record)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(record.InstallDirectory) ||
                !Directory.Exists(record.InstallDirectory))
                return null;
            if (File.Exists(Path.Combine(record.InstallDirectory, "manifest.json")))
                return record.InstallDirectory;
            var manifest = Directory
                .EnumerateFiles(record.InstallDirectory, "manifest.json", SearchOption.AllDirectories)
                .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar))
                .FirstOrDefault();
            var folder = manifest is null ? null : Path.GetDirectoryName(manifest);
            if (folder is not null)
                CrashLog.Step($"Extension {record.Id} manifest not at install root; using {folder}");
            return folder;
        }
        catch (Exception ex)
        {
            CrashLog.Write($"ResolveExtensionDirectory {record.Id}", ex);
            return null;
        }
    }

    public static void DiscardStaging(string stagedContentDir)
    {
        var dir = new DirectoryInfo(stagedContentDir);
        // stagedContentDir is <staging>/content or <staging>/content/<wrap>
        while (dir is not null && !dir.Name.StartsWith(".staging-", StringComparison.Ordinal))
            dir = dir.Parent;
        if (dir is not null) TryDeleteDirectory(dir.FullName);
    }

    public static void Remove(InstalledPluginRecord record)
    {
        var root = Path.GetFullPath(AppPaths.InstalledPluginsDirectory);
        var target = Path.GetFullPath(record.InstallDirectory);
        if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The saved plugin record points outside its managed folder; left untouched.");
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        var state = LoadState();
        state.Remove(record.Id);
        SaveState(state);
        CrashLog.Step($"Plugin removed {record.Id}");
    }

    public static ExtensionManifestInfo InspectExtensionManifest(string folder)
    {
        var manifestPath = Path.Combine(folder, "manifest.json");
        if (!File.Exists(manifestPath))
            throw new InvalidDataException("The extension package has no manifest.json at its top level.");
        if (new FileInfo(manifestPath).Length > 1024 * 1024)
            throw new InvalidDataException("The extension manifest is larger than 1 MB.");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("manifest_version", out var v) || !v.TryGetInt32(out var version) ||
            version is not (2 or 3))
            throw new InvalidDataException("Only manifest version 2 or 3 extensions are supported.");
        var access = new List<string>();
        AddStrings(root, "permissions", access, null);
        AddStrings(root, "host_permissions", access, "Website access");
        AddStrings(root, "optional_permissions", access, "Optional permission");
        AddStrings(root, "optional_host_permissions", access, "Optional website access");
        if (root.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
            foreach (var script in scripts.EnumerateArray())
                AddStrings(script, "matches", access, "Page access");
        return new ExtensionManifestInfo(
            GetString(root, "name"), GetString(root, "description"), version,
            access.Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToList());
    }

    private static void SafeExtract(string zipPath, string destination)
    {
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxFiles)
            throw new InvalidDataException("The plugin package contains too many files.");
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            // Reject symlinks (unix file type 0xA000 in external attributes).
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new InvalidDataException("The plugin package contains a symbolic link and was rejected.");
            var target = Path.GetFullPath(Path.Combine(destination, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(target, Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The plugin package contains a path outside its folder (zip-slip) and was rejected.");
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            expanded += entry.Length;
            if (expanded > MaxExpandedBytes)
                throw new InvalidDataException("The plugin package expands larger than the allowed size.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: false);
        }
    }

    /// <summary>Mirrors the proven 2.x FindPayloadRoot: the payload root is
    /// the folder whose top level holds manifest.json (browser extension)
    /// or the declared payload file (native/tool). The old flatten only
    /// unwrapped a lone child folder with no sibling files, so a zip like
    /// "AdBlock/manifest.json + README.txt" kept the manifest one level
    /// down and install/loading failed. Search is shallowest-first so a
    /// nested copy (e.g. _metadata, locales) never wins over the real one.</summary>
    private static string FindPayloadRoot(string extractDir, PluginCatalogEntry plugin)
    {
        var marker = plugin.Type == "browser-extension" ? "manifest.json"
            : !string.IsNullOrWhiteSpace(plugin.PayloadFile) &&
              Path.GetFileName(plugin.PayloadFile) == plugin.PayloadFile
                ? plugin.PayloadFile
                : null;
        if (marker is null)
        {
            // sfx-pack and friends: unwrap lone wrapping folders only.
            var dir = extractDir;
            while (Directory.GetFiles(dir).Length == 0 &&
                   Directory.GetDirectories(dir) is [var only])
                dir = only;
            return dir;
        }
        if (File.Exists(Path.Combine(extractDir, marker))) return extractDir;
        var found = Directory
            .EnumerateFiles(extractDir, marker, SearchOption.AllDirectories)
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar))
            .FirstOrDefault();
        var root = found is null ? extractDir : Path.GetDirectoryName(found)!;
        CrashLog.Step($"Plugin {plugin.Id} payload root: {root} (marker {marker})");
        return root;
    }

    private static void CopyDirectoryOver(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static Dictionary<string, InstalledPluginRecord> LoadState()
    {
        foreach (var file in new[] { AppPaths.PluginStateFile, AppPaths.PluginStateFile + ".bak" })
        {
            try
            {
                if (!File.Exists(file)) continue;
                var state = JsonSerializer.Deserialize<Dictionary<string, InstalledPluginRecord>>(
                    File.ReadAllText(file), JsonOptions);
                if (state is not null) return state;
            }
            catch (Exception ex) { CrashLog.Write("PluginStateLoad", ex); }
        }
        return new Dictionary<string, InstalledPluginRecord>();
    }

    private static void SaveState(Dictionary<string, InstalledPluginRecord> state)
    {
        Directory.CreateDirectory(AppPaths.PluginsDirectory);
        var tmp = AppPaths.PluginStateFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOptions));
        if (File.Exists(AppPaths.PluginStateFile))
            File.Copy(AppPaths.PluginStateFile, AppPaths.PluginStateFile + ".bak", overwrite: true);
        File.Move(tmp, AppPaths.PluginStateFile, overwrite: true);
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;

    private static void AddStrings(JsonElement element, string name, List<string> target, string? prefix)
    {
        if (!element.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return;
        foreach (var item in array.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text)
                target.Add(prefix is null ? text : $"{prefix}: {text}");
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XtremePlays/3.0.1");
        return client;
    }
}
