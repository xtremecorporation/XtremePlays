using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

public partial class ShellWindow
{
    private PluginCatalogResult? _catalog;
    private string _pluginCategory = "All";
    private string _pluginSfxCategory = "All";
    private string _pluginSearch = string.Empty;
    private string _pluginStatus = string.Empty;
    private string? _highlightPluginId;
    private TextBlock? _pluginStatusText;

    /// <summary>Jump straight to one plugin: Plugins panel, its category
    /// tab selected, search cleared, card highlighted and scrolled to.</summary>
    private void GoToPlugin(string category, string pluginId)
    {
        _pluginCategory = category;
        _pluginSearch = string.Empty;
        _highlightPluginId = pluginId;
        ShowPanel("plugins");
        Dispatcher.BeginInvoke(() =>
        {
            var card = PluginsContent.Children.OfType<StackPanel>()
                .SelectMany(s => s.Children.OfType<Border>())
                .FirstOrDefault(b => (b.Tag as string) == pluginId);
            card?.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }
    private readonly HashSet<string> _busyPlugins = new();
    private readonly Dictionary<string, ImageSource?> _pluginIconCache = new();
    private readonly HashSet<string> _pluginIconsLoading = new();
    private Dictionary<string, string>? _catalogIconUrls;
    private static readonly HttpClient PluginIconClient = new() { Timeout = TimeSpan.FromSeconds(15) };

    private async Task LoadPluginCatalogAsync(bool autoUpdate)
    {
        try
        {
            _catalog = await PluginCatalogService.LoadAsync();
            _catalogIconUrls = null;
            _pluginStatus = _catalog.Warning ??
                $"{_catalog.Source} · {_catalog.Catalog.Plugins.Count} plugins · updated {_catalog.Catalog.UpdatedAt}";
            if (_catalog.CacheAge is { } age)
                _pluginStatus += $" · saved copy from {age:yyyy-MM-dd HH:mm} UTC";
        }
        catch (Exception ex)
        {
            CrashLog.Write("PluginCatalog", ex);
            _pluginStatus = $"Catalog could not be loaded: {ex.Message}";
        }
        if (_currentPanel == "plugins") BuildPluginsPanel();
        if (autoUpdate) await AutoUpdatePluginsAsync();
    }

    /// <summary>Background auto-update for non-extension plugins. Extensions
    /// update manually because their permissions must be reviewed again.</summary>
    private async Task AutoUpdatePluginsAsync()
    {
        if (_catalog is null) return;
        var installed = PluginPackageInstaller.GetInstalled();
        foreach (var entry in _catalog.Catalog.Plugins)
        {
            if (entry.PendingAsset || entry.Type == "browser-extension") continue;
            if (!installed.TryGetValue(entry.Id, out var record)) continue;
            if (!PluginPackageInstaller.IsNewerVersion(entry.Version, record.Version)) continue;
            try
            {
                CrashLog.Step($"Auto-updating plugin {entry.Id} {record.Version} -> {entry.Version}");
                var staged = await PluginPackageInstaller.DownloadAndStageAsync(entry);
                PluginPackageInstaller.CommitInstall(entry, staged);
                ShowToast($"{entry.Name} updated to {entry.Version}.");
                if (entry.Id == "brave-adblock" && _prefs.AdBlockingEnabled)
                {
                    _adBlock.Disable();
                    await EnableAdBlockIfWantedAsync();
                }
                if (entry.Type == "sfx-pack") _sfx.Refresh();
            }
            catch (Exception ex)
            {
                CrashLog.Write("PluginAutoUpdate", ex);
            }
        }
        if (_currentPanel == "plugins") BuildPluginsPanel();
    }

    private void BuildPluginsPanel()
    {
        PluginsContent.Children.Clear();
        var search = new TextBox
        {
            Style = (Style)FindResource("SearchPill"), Text = _pluginSearch,
            Margin = new Thickness(0, 0, 0, 10), Height = 38, FontSize = 13,
            Padding = new Thickness(14, 0, 14, 0)
        };
        search.TextChanged += (_, _) =>
        {
            _pluginSearch = search.Text;
            if (!_refreshing) BuildPluginsPanelKeepFocus();
        };
        var searchRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        search.Margin = new Thickness(0);
        searchRow.Children.Add(search);
        var refresh = CompactBtn(Btn("Refresh", () => _ = LoadPluginCatalogAsync(autoUpdate: false), "ChipButton"), height: 38, padding: 16, fontSize: 12);
        refresh.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(refresh, 1);
        searchRow.Children.Add(refresh);
        PluginsContent.Children.Add(searchRow);
        var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (var category in PluginCatalogService.Categories)
        {
            var name = category;
            tabs.Children.Add(CompactChipBtn(Btn(name, () => { _pluginCategory = name; BuildPluginsPanel(); },
                _pluginCategory == name ? "ChipButtonSelected" : "ChipButton")));
        }
        PluginsContent.Children.Add(tabs);
        if (_pluginStatus.Length > 0)
        {
            var status = CompactCaption(_pluginStatus);
            status.Margin = new Thickness(0, 0, 0, 8);
            _pluginStatusText = status;
            PluginsContent.Children.Add(status);
        }

        var installed = PluginPackageInstaller.GetInstalled();
        var featured = new StackPanel();
        var featuredHeader = new StackPanel { Orientation = Orientation.Horizontal };
        featuredHeader.Children.Add(PluginTile("brave-adblock", "Brave Adblock Engine",
            installed.GetValueOrDefault("brave-adblock")));
        var featuredTitle = CompactTitle("Brave Adblock Engine");
        featuredTitle.Margin = new Thickness(10, 0, 0, 0);
        featuredTitle.VerticalAlignment = VerticalAlignment.Center;
        featuredHeader.Children.Add(featuredTitle);
        featuredHeader.Margin = new Thickness(0, 0, 0, 6);
        featured.Children.Add(featuredHeader);
        featured.Children.Add(CompactBody(
            $"Native network blocking with EasyList + EasyPrivacy. Blocked today: {_adBlock.BlockedToday}. " +
            (_adBlock.IsEnabled ? "Engine is running." : "Engine is off or not installed yet.")));
        var adRow = SettingRow("Ad blocking",
            "Also available in Settings. Top-level pages are never blocked.",
            Toggle(_prefs.AdBlockingEnabled, v => _ = SetAdBlockingAsync(v)));
        adRow.Margin = new Thickness(0, 8, 0, 0);
        featured.Children.Add(adRow);
        PluginsContent.Children.Add(CompactCard(featured));

        if (_catalog is null)
        {
            PluginsContent.Children.Add(CompactCard(CompactBody("Loading the plugin catalog…")));
            return;
        }
        if (_pluginCategory == "SFX")
        {
            var sfxTabs = new WrapPanel();
            var cats = new[] { "All" }.Concat(_catalog.Catalog.Plugins
                .Where(e => e.Type == "sfx-pack" && !string.IsNullOrWhiteSpace(e.SfxCategory))
                .Select(e => e.SfxCategory!).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase));
            foreach (var cat in cats)
            {
                var name = cat;
                sfxTabs.Children.Add(CompactChipBtn(Btn(name, () => { _pluginSfxCategory = name; BuildPluginsPanel(); },
                    _pluginSfxCategory == name ? "ChipButtonSelected" : "ChipButton")));
            }
            PluginsContent.Children.Add(sfxTabs);
        }
        var entries = _catalog.Catalog.Plugins
            .Where(e => _pluginCategory == "All" || e.Category == _pluginCategory)
            .Where(e => _pluginCategory != "SFX" || _pluginSfxCategory == "All" || string.Equals(e.SfxCategory, _pluginSfxCategory, StringComparison.OrdinalIgnoreCase))
            .Where(e => _pluginSearch.Length == 0 ||
                        e.Name.Contains(_pluginSearch, StringComparison.OrdinalIgnoreCase) ||
                        e.Description.Contains(_pluginSearch, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => _prefs.PinnedPluginIds.Contains(e.Id))
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (entries.Count == 0)
            PluginsContent.Children.Add(CompactCard(CompactBody("No plugins match this category/search.")));
        var grid = new StackPanel();
        foreach (var entry in entries)
            grid.Children.Add(PluginCard(entry, installed));
        PluginsContent.Children.Add(grid);

        var trust = new StackPanel();
        trust.Children.Add(CompactTitle("How installs stay safe"));
        trust.Children.Add(CompactBody(
            "Every package downloads directly from the X-TREME GitHub release, is verified against the " +
            "SHA-256 pinned in the catalog before extraction, is extracted with zip-slip/symlink guards, " +
            "and browser extensions show their requested permissions for your approval before enabling. " +
            "Curated catalog only — no arbitrary sideloading."));
        PluginsContent.Children.Add(CompactCard(trust));
    }

    private void BuildPluginsPanelKeepFocus()
    {
        // Rebuild results without stealing focus from the search box:
        // only the cards below the tabs change, so a full rebuild is fine
        // as long as we restore focus + caret.
        var caret = _pluginSearch.Length;
        _refreshing = true;
        try { BuildPluginsPanel(); }
        finally { _refreshing = false; }
        if (PluginsContent.Children.OfType<TextBox>().FirstOrDefault() is { } box)
        {
            box.Focus();
            box.CaretIndex = Math.Min(caret, box.Text.Length);
        }
    }

    private Border PluginCard(PluginCatalogEntry entry,
        IReadOnlyDictionary<string, InstalledPluginRecord> installed)
    {
        // One uniform row per plugin: logo | name+description+meta | actions.
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = PluginTile(entry.Id, entry.Name, installed.GetValueOrDefault(entry.Id));
        tile.Width = 44; tile.Height = 44;
        row.Children.Add(tile);
        var middle = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = entry.Name, FontSize = 14, FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        });
        var pinned = _prefs.PinnedPluginIds.Contains(entry.Id);
        var pin = CompactIconBtn(Btn(pinned ? "★" : "☆", () =>
        {
            if (!_prefs.PinnedPluginIds.Remove(entry.Id)) _prefs.PinnedPluginIds.Add(entry.Id);
            QueueSave();
            BuildPluginsPanel();
        }, "IconButton"));
        pin.ToolTip = "Pin to top";
        pin.Margin = new Thickness(4, 0, 0, 0);
        titleRow.Children.Add(pin);
        middle.Children.Add(titleRow);
        var description = CompactBody(entry.Description);
        description.FontSize = 11.5;
        description.LineHeight = 15;
        description.MaxHeight = 30;
        description.TextTrimming = TextTrimming.CharacterEllipsis;
        description.Margin = new Thickness(0, 2, 0, 0);
        middle.Children.Add(description);
        middle.Children.Add(CompactCaption(
            $"v{entry.Version} · {entry.SfxCategory ?? entry.Category} · {entry.License} · {entry.Publisher}",
            singleLine: true));
        Grid.SetColumn(middle, 1);
        row.Children.Add(middle);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center
        };
        void AddAction(Button button, bool last = false)
        {
            CompactBtn(button, height: 32, padding: 14, fontSize: 12);
            button.Margin = new Thickness(0, 0, last ? 0 : 6, 0);
            actions.Children.Add(button);
        }
        var busy = _busyPlugins.Contains(entry.Id);
        if (entry.PendingAsset)
        {
            AddAction(Btn("Coming with next release", () =>
                ShowToast($"{entry.Name} is packaged and verified; it installs after the next release.")));
        }
        else if (!installed.TryGetValue(entry.Id, out var record))
        {
            AddAction(Btn(busy ? "Installing…" : "Install",
                () => _ = InstallPluginAsync(entry), "PrimaryButton"));
        }
        else
        {
            var installedChip = SmallChip($"INSTALLED v{record.Version}", gradient: true);
            installedChip.Margin = new Thickness(0, 0, 6, 0);
            installedChip.VerticalAlignment = VerticalAlignment.Center;
            actions.Children.Add(installedChip);
            if (PluginPackageInstaller.IsNewerVersion(entry.Version, record.Version))
                AddAction(Btn(busy ? "Updating…" : $"Update to {entry.Version}",
                    () => _ = InstallPluginAsync(entry), "PrimaryButton"));
            if (entry.Type == "browser-extension")
                AddAction(Btn("Enable / Disable", () => _ = ToggleExtensionAsync(entry)));
            AddAction(Btn("Remove", () => RemovePluginAsync(entry, record), "DangerButton"));
        }
        if (!string.IsNullOrWhiteSpace(entry.SourceUrl))
            AddAction(Btn("Source", () => OpenExternal(entry.SourceUrl!)), last: true);
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        var card = CompactCard(row, padding: 14);
        card.Margin = new Thickness(0, 0, 0, 8);
        card.Tag = entry.Id;
        if (entry.Id == _highlightPluginId)
        {
            card.BorderThickness = new Thickness(2);
            card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        }
        return card;
    }


    // ------------------------------------------------------------ plugin logos
    // Resolution order: (1) installed package — manifest.json icons /
    // action.default_icon, else an icon/logo image in the plugin folder;
    // (2) catalog iconUrl (read from the cached catalog JSON, so it works
    // before install once the catalog carries one); (3) initial-letter glyph.
    // Resolved icons are copied/downloaded once into
    // <app data>/Plugins/IconCache and decoded from there afterwards.
    private Border PluginTile(string pluginId, string pluginName, InstalledPluginRecord? record)
    {
        var icon = ResolvePluginIcon(pluginId, record);
        if (icon is not null)
        {
            var tile = new Border
            {
                Width = 40, Height = 40, CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Clip = new RectangleGeometry(new Rect(0, 0, 40, 40), 11, 11),
                Child = new Image
                {
                    Source = icon, Stretch = Stretch.Uniform, Margin = new Thickness(5)
                }
            };
            tile.SetResourceReference(Border.BackgroundProperty, "GlassRaisedBrush");
            tile.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");
            return tile;
        }
        return new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(11),
            Background = (Brush)FindResource("GradientBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = pluginName.Length > 0 ? pluginName[..1] : "P",
                FontSize = 16, FontWeight = FontWeights.ExtraBold,
                Foreground = (Brush)FindResource("OnGradientBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private ImageSource? ResolvePluginIcon(string pluginId, InstalledPluginRecord? record)
    {
        var key = pluginId + "|" + (record?.Version ?? "catalog");
        if (_pluginIconCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            // Bundled real logo (Assets/PluginLogos/<id>.png) — shows before
            // install too, so every plugin has its logo, not just installed ones.
            var bundled = LoadBundledPluginLogo(pluginId);
            if (bundled is not null) { _pluginIconCache[key] = bundled; return bundled; }
            if (record is not null && FindInstalledIconPath(record) is { } installedPath)
            {
                var cacheFile = CachePluginIconFile(pluginId, record.Version, installedPath);
                var image = LoadPluginIconImage(cacheFile ?? installedPath);
                _pluginIconCache[key] = image;
                return image;
            }
            if (CatalogIconUrl(pluginId) is { } iconUrl)
            {
                var cacheFile = PluginIconCachePath(pluginId, "catalog", Path.GetExtension(iconUrl.AbsolutePath));
                if (File.Exists(cacheFile))
                {
                    var image = LoadPluginIconImage(cacheFile);
                    _pluginIconCache[key] = image;
                    return image;
                }
                // Not cached yet: show the glyph now, download once in the
                // background, then rebuild so the real logo appears.
                if (_pluginIconsLoading.Add(key))
                    _ = DownloadPluginIconAsync(key, iconUrl, cacheFile);
                return null;
            }
        }
        catch (Exception ex) { CrashLog.Write("PluginIcon", ex); }
        _pluginIconCache[key] = null;
        return null;
    }

    private static ImageSource? LoadBundledPluginLogo(string pluginId)
    {
        foreach (var name in new[] { pluginId, "sfx-pack" })
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 96;
                image.UriSource = new Uri(
                    $"pack://application:,,,/Assets/PluginLogos/{name}.png", UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch { /* try fallback name */ }
        }
        return null;
    }

    private async Task DownloadPluginIconAsync(string key, Uri iconUrl, string cacheFile)
    {
        try
        {
            using var response = await PluginIconClient.GetAsync(iconUrl);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (bytes.Length is 0 or > 2 * 1024 * 1024)
                throw new InvalidDataException("Plugin icon is empty or larger than 2 MB.");
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            var temp = cacheFile + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes);
            File.Move(temp, cacheFile, overwrite: true);
            _pluginIconCache[key] = LoadPluginIconImage(cacheFile);
        }
        catch (Exception ex)
        {
            CrashLog.Write("PluginIconDownload", ex);
            _pluginIconCache[key] = null; // glyph for this session; no retry loop
        }
        finally { _pluginIconsLoading.Remove(key); }
        // Rebuild only when it cannot steal focus from the search box.
        if (_currentPanel == "plugins" && _pluginSearch.Length == 0) BuildPluginsPanel();
    }

    private static string PluginIconCachePath(string pluginId, string version, string extension)
    {
        static string Safe(string value) => new(value
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray());
        var ext = extension.ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".ico" or ".bmp" or ".gif")) ext = ".png";
        return Path.Combine(AppPaths.PluginsDirectory, "IconCache",
            $"{Safe(pluginId)}-{Safe(version)}{ext}");
    }

    private static string? CachePluginIconFile(string pluginId, string version, string sourcePath)
    {
        try
        {
            var cacheFile = PluginIconCachePath(pluginId, version, Path.GetExtension(sourcePath));
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            if (!File.Exists(cacheFile) ||
                File.GetLastWriteTimeUtc(sourcePath) > File.GetLastWriteTimeUtc(cacheFile))
                File.Copy(sourcePath, cacheFile, overwrite: true);
            return cacheFile;
        }
        catch { return null; }
    }

    private static ImageSource? LoadPluginIconImage(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 80;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    private static string? FindInstalledIconPath(InstalledPluginRecord record)
    {
        var root = record.InstallDirectory;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
        // Browser extensions: manifest icons first (the real store logo).
        var manifestPath = Path.Combine(root, "manifest.json");
        if (File.Exists(manifestPath) && new FileInfo(manifestPath).Length <= 1024 * 1024)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var manifest = doc.RootElement;
            foreach (var candidate in ManifestIconCandidates(manifest))
            {
                var resolved = ResolveInsideFolder(root, candidate);
                if (resolved is not null) return resolved;
            }
        }
        // Other plugin types: an icon/logo image in the package root or a
        // conventional asset subfolder, largest-looking name first.
        var folders = new List<string> { root };
        foreach (var sub in new[] { "icons", "images", "img", "assets" })
        {
            var folder = Path.Combine(root, sub);
            if (Directory.Exists(folder)) folders.Add(folder);
        }
        return folders
            .SelectMany(folder => Directory.EnumerateFiles(folder))
            .Where(path => Path.GetExtension(path).ToLowerInvariant()
                is ".png" or ".jpg" or ".jpeg" or ".ico" or ".bmp" or ".gif")
            .Where(path => Path.GetFileNameWithoutExtension(path)
                .Contains("icon", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileNameWithoutExtension(path)
                .Contains("logo", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(path => IconSizeHint(Path.GetFileNameWithoutExtension(path)))
            .FirstOrDefault(path => new FileInfo(path).Length <= 2 * 1024 * 1024);
    }

    private static IEnumerable<string> ManifestIconCandidates(JsonElement manifest)
    {
        // Prefer the size closest to the 40px tile at 2x: smallest >= 48,
        // otherwise the largest available.
        static IEnumerable<string> FromIconValue(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.String &&
                value.GetString() is { Length: > 0 } single)
                yield return single;
            else if (value.ValueKind == JsonValueKind.Object)
            {
                var sized = value.EnumerateObject()
                    .Where(p => p.Value.ValueKind == JsonValueKind.String)
                    .Select(p => (Size: int.TryParse(p.Name, out var n) ? n : 0,
                        Path: p.Value.GetString()!))
                    .OrderBy(p => p.Size >= 48 ? p.Size : int.MaxValue - p.Size)
                    .ToList();
                foreach (var entry in sized) yield return entry.Path;
            }
        }

        if (manifest.TryGetProperty("icons", out var icons))
            foreach (var path in FromIconValue(icons)) yield return path;
        foreach (var actionName in new[] { "action", "browser_action", "page_action" })
            if (manifest.TryGetProperty(actionName, out var action) &&
                action.ValueKind == JsonValueKind.Object &&
                action.TryGetProperty("default_icon", out var defaultIcon))
                foreach (var path in FromIconValue(defaultIcon)) yield return path;
    }

    private static string? ResolveInsideFolder(string root, string relativePath)
    {
        var cleaned = relativePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        var fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, cleaned));
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) &&
               File.Exists(full) && new FileInfo(full).Length <= 2 * 1024 * 1024
            ? full : null;
    }

    private static int IconSizeHint(string fileName)
    {
        var digits = new string(fileName.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var size) ? size : 0;
    }

    // The catalog model has no icon field yet, so read iconUrl/icon/logoUrl
    // straight from the cached catalog JSON; entries without one simply
    // fall through to the installed-package / glyph paths.
    private Uri? CatalogIconUrl(string pluginId)
    {
        if (_catalogIconUrls is null)
        {
            _catalogIconUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(AppPaths.PluginCatalogCachePath))
                {
                    using var doc = JsonDocument.Parse(
                        File.ReadAllText(AppPaths.PluginCatalogCachePath));
                    if (doc.RootElement.TryGetProperty("plugins", out var plugins) &&
                        plugins.ValueKind == JsonValueKind.Array)
                        foreach (var plugin in plugins.EnumerateArray())
                        {
                            if (!plugin.TryGetProperty("id", out var id) ||
                                id.GetString() is not { Length: > 0 } pluginKey) continue;
                            foreach (var field in new[] { "iconUrl", "icon", "logoUrl" })
                                if (plugin.TryGetProperty(field, out var value) &&
                                    value.GetString() is { Length: > 0 } url)
                                {
                                    _catalogIconUrls[pluginKey] = url;
                                    break;
                                }
                        }
                }
            }
            catch (Exception ex) { CrashLog.Write("PluginIconCatalog", ex); }
        }
        return _catalogIconUrls.TryGetValue(pluginId, out var raw) &&
               Uri.TryCreate(raw, UriKind.Absolute, out var uri) &&
               uri.Scheme == Uri.UriSchemeHttps
            ? uri : null;
    }

    private async Task<CoreWebView2Profile?> BrowserProfileAsync()
    {
        var webView = await EnsureWebViewAsync(_activeServiceId);
        return webView.CoreWebView2?.Profile;
    }

    private async Task InstallPluginAsync(PluginCatalogEntry entry)
    {
        if (!_busyPlugins.Add(entry.Id)) return;
        BuildPluginsPanel();
        string? staged = null;
        try
        {
            ShowToast($"Downloading {entry.Name}…");
            _pluginStatus = $"Downloading {entry.Name}: 0%";
            if (_pluginStatusText is not null) _pluginStatusText.Text = _pluginStatus;
            staged = await PluginPackageInstaller.DownloadAndStageAsync(entry,
                new Progress<int>(p =>
                {
                    _pluginStatus = $"Downloading {entry.Name}: {p}%";
                    if (_pluginStatusText is not null) _pluginStatusText.Text = _pluginStatus;
                }));
            _pluginStatus = $"Installing {entry.Name}…";
            if (_pluginStatusText is not null) _pluginStatusText.Text = _pluginStatus;
            if (entry.Type == "browser-extension")
            {
                var manifest = PluginPackageInstaller.InspectExtensionManifest(staged);
                var approved = await ShowPermissionReviewAsync(entry, manifest);
                if (!approved)
                {
                    PluginPackageInstaller.DiscardStaging(staged);
                    ShowToast("Install cancelled. Nothing was enabled.");
                    return;
                }
            }
            var record = PluginPackageInstaller.CommitInstall(entry, staged);
            staged = null;
            if (entry.Type == "browser-extension")
            {
                var profile = await BrowserProfileAsync();
                if (profile is not null)
                {
                    var existing = (await profile.GetBrowserExtensionsAsync())
                        .FirstOrDefault(e => e.Id == (record.ExtensionId ?? entry.ExtensionId));
                    if (existing is not null) await existing.RemoveAsync();
                    var added = await profile.AddBrowserExtensionAsync(record.InstallDirectory);
                    PluginPackageInstaller.RecordExtensionId(entry.Id, added.Id);
                }
            }
            if (entry.Id == "brave-adblock" && _prefs.AdBlockingEnabled)
            {
                _adBlock.Disable();
                await EnableAdBlockIfWantedAsync();
            }
            if (entry.Type == "sfx-pack") _sfx.Refresh();
            if (entry.Id == "xtreme-downloads") RefreshDownloadsBadge();
            _pluginStatus = $"{entry.Name} {entry.Version} installed.";
            ShowToast(_pluginStatus);
        }
        catch (Exception ex)
        {
            CrashLog.Write("PluginInstall", ex);
            if (staged is not null) PluginPackageInstaller.DiscardStaging(staged);
            // Honest, specific reason — never a silent or cryptic failure.
            // A 404 means the package asset is not on the release yet
            // (v3.0.0 plugin packs upload at publish time).
            var reason = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? $"{entry.Name} package is not published yet. It will install " +
                  $"automatically once the {entry.ReleaseTag ?? "next"} release is published."
                : ex.Message;
            _pluginStatus = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } ? reason : $"Install failed: {reason}";
            ShowToast(_pluginStatus);
        }
        finally
        {
            _busyPlugins.Remove(entry.Id);
            BuildPluginsPanel();
        }
    }

    private Task<bool> ShowPermissionReviewAsync(PluginCatalogEntry entry, ExtensionManifestInfo manifest)
    {
        var completion = new TaskCompletionSource<bool>();
        var panel = new StackPanel();
        panel.Children.Add(CompactSection("Review extension permissions", topMargin: 0));
        panel.Children.Add(CompactBody(
            $"{entry.Name} ({manifest.Name}, manifest v{manifest.ManifestVersion}) requests:"));
        var access = manifest.RequestedAccess.Count == 0
            ? "No site permissions were declared."
            : string.Join(Environment.NewLine, manifest.RequestedAccess.Take(24)) +
              (manifest.RequestedAccess.Count > 24
                  ? $"{Environment.NewLine}… and {manifest.RequestedAccess.Count - 24} more"
                  : string.Empty);
        panel.Children.Add(CompactCard(CompactBody(access)));
        panel.Children.Add(CompactBody(
            "Browser extensions can read or change page data covered by these permissions. " +
            "This package came from the X-TREME catalog and its SHA-256 was verified."));
        var buttons = Row(
            CompactBtn(Btn("Cancel", () => { CloseDialog(); completion.TrySetResult(false); })),
            CompactBtn(Btn("Approve & enable", () => { CloseDialog(); completion.TrySetResult(true); }, "PrimaryButton")));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(buttons);
        ShowDialog(panel);
        return completion.Task;
    }

    private async Task ToggleExtensionAsync(PluginCatalogEntry entry)
    {
        try
        {
            var profile = await BrowserProfileAsync();
            var actualId = PluginPackageInstaller.GetInstalled()
                .TryGetValue(entry.Id, out var installedRecord)
                ? installedRecord.ExtensionId ?? entry.ExtensionId : entry.ExtensionId;
            var extension = profile is null ? null
                : (await profile.GetBrowserExtensionsAsync())
                    .FirstOrDefault(e => e.Id == actualId);
            if (extension is null)
            {
                ShowToast("This extension is not in the browser profile yet. Reinstall it to enable.");
                return;
            }
            await extension.EnableAsync(!extension.IsEnabled);
            ShowToast($"{entry.Name} is now {(extension.IsEnabled ? "enabled" : "disabled")}.");
        }
        catch (Exception ex)
        {
            CrashLog.Write("ExtensionToggle", ex);
            ShowToast(ex.Message);
        }
    }

    private void RemovePluginAsync(PluginCatalogEntry entry, InstalledPluginRecord record)
    {
        ConfirmDialog("Remove plugin", $"Remove {entry.Name}?", "Remove", async () =>
        {
            try
            {
                if (entry.Type == "browser-extension")
                {
                    var profile = await BrowserProfileAsync();
                    var extension = profile is null ? null
                        : (await profile.GetBrowserExtensionsAsync())
                            .FirstOrDefault(e => e.Id == (record.ExtensionId ?? entry.ExtensionId));
                    if (extension is not null) await extension.RemoveAsync();
                }
                if (entry.Id == "brave-adblock") _adBlock.Disable();
                PluginPackageInstaller.Remove(record);
                if (entry.Type == "sfx-pack") _sfx.Refresh();
                ShowToast($"{entry.Name} removed.");
            }
            catch (Exception ex)
            {
                CrashLog.Write("PluginRemove", ex);
                ShowToast($"Remove failed: {ex.Message}");
            }
            BuildPluginsPanel();
            UpdateAdBlockChip();
        }, danger: true);
    }

    private async Task SetAdBlockingAsync(bool enabled)
    {
        _prefs.AdBlockingEnabled = enabled;
        QueueSave();
        if (!enabled)
        {
            _adBlock.Disable();
            UpdateAdBlockChip();
            ShowToast("Ad blocking off.");
        }
        else
        {
            if (PluginPackageInstaller.GetPayloadFile("brave-adblock", "xtreme_adblock_bridge.dll") is null)
                ShowToast("Install Brave Adblock Engine from Plugins to enable blocking.");
            await EnableAdBlockIfWantedAsync();
            if (_adBlock.IsEnabled) ShowToast("Ad blocking on.");
        }
        if (_currentPanel == "plugins") BuildPluginsPanel();
        if (_currentPanel == "settings") BuildSettingsPanel();
    }
}
