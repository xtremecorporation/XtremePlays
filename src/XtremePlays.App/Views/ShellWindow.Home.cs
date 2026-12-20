using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using XtremePlays.App.Controls;
using XtremePlays.App.Models;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

public partial class ShellWindow
{
    private string _libraryFilter = "All";
    private List<CatalogTrack> _hybridResults = [];
    private string _hybridServiceId = "audius";
    private string _hybridStatus = string.Empty;

    // ------------------------------------------------------------ compact layout system
    // Minimal/compact direction (Rayhan, 2026-12-20): small cards/rows, tight
    // padding, no oversized hero/card chrome. Sizes are set locally so these
    // sections stay compact regardless of the global theme scale. Brushes stay
    // DynamicResource via the shared styles / SetResourceReference; the only
    // hard-coded colours are the service brand-tile colours below.
    private static Button CompactBtn(Button button, double height = 32, double padding = 14, double fontSize = 12.5)
    {
        button.Height = height;
        button.Padding = new Thickness(padding, 0, padding, 0);
        button.FontSize = fontSize;
        return button;
    }

    private static Button CompactChipBtn(Button button)
    {
        button.Height = 30;
        button.Padding = new Thickness(12, 0, 12, 0);
        button.FontSize = 12;
        button.Margin = new Thickness(0, 0, 6, 6);
        return button;
    }

    private static Button CompactIconBtn(Button button, double size = 30)
    {
        button.Width = size;
        button.Height = size;
        button.Padding = new Thickness(0);
        button.FontSize = 14;
        button.Margin = new Thickness(0);
        return button;
    }

    private Border SmallChip(string label, bool gradient = false)
    {
        var text = new TextBlock
        {
            Text = label, FontSize = 10, FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty,
            gradient ? "OnGradientBrush" : "TextSecondaryBrush");
        var chip = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 6, 6), Child = text,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        chip.SetResourceReference(Border.BackgroundProperty,
            gradient ? "GradientBrush" : "GlassRaisedBrush");
        return chip;
    }

    private Border CompactCard(UIElement child, double? width = null, double padding = 14)
    {
        var card = new Border
        {
            Style = (Style)FindResource("GlassCard"), Child = child,
            Padding = new Thickness(padding), CornerRadius = new CornerRadius(16),
            Margin = new Thickness(0, 0, 0, 10), Effect = null
        };
        if (width is not null) card.Width = width.Value;
        return card;
    }

    private TextBlock CompactSection(string text, double topMargin = 10)
    {
        var block = Text(text, "SectionTitle");
        block.FontSize = 16;
        block.Margin = new Thickness(0, topMargin, 0, 8);
        return block;
    }

    private TextBlock CompactTitle(string text)
    {
        var block = Text(text, "CardTitle");
        block.FontSize = 14.5;
        block.Margin = new Thickness(0, 0, 0, 4);
        return block;
    }

    private TextBlock CompactBody(string text)
    {
        var block = Text(text);
        block.FontSize = 12.5;
        block.LineHeight = 17;
        return block;
    }

    private TextBlock CompactCaption(string text, bool singleLine = false)
    {
        var block = Text(text, "CaptionText");
        block.FontSize = 11.5;
        if (singleLine)
        {
            block.TextWrapping = TextWrapping.NoWrap;
            block.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        return block;
    }

    // Service brand tiles use the shared theme resources in
    // Themes/Controls.xaml: ServiceBrush<Name> tile + ServiceIcon<Name>
    // geometry drawn by a white ServiceIconPath. Home, All Services and
    // Bookmarks provider tiles all go through here.
    private Border ServiceTile(string serviceId, double size = 40)
    {
        var suffix = serviceId switch
        {
            "youtube" => "YouTube",
            "youtube-music" => "YouTubeMusic",
            "spotify" => "Spotify",
            "soundcloud" => "SoundCloud",
            "bandcamp" => "Bandcamp",
            "audius" => "Audius",
            "jamendo" => "Jamendo",
            "archive" => "Archive",
            _ => null
        };
        if (suffix is null)
            return new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.25),
                Background = (Brush)FindResource("GradientBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "♪", FontSize = size * 0.42, FontWeight = FontWeights.Bold,
                    Foreground = (Brush)FindResource("OnGradientBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.25),
            Background = (Brush)FindResource("ServiceBrush" + suffix),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Path
            {
                Style = (Style)FindResource("ServiceIconPath"),
                Data = (Geometry)FindResource("ServiceIcon" + suffix),
                Margin = new Thickness(size * 0.2)
            }
        };
    }

    private void BuildHomePanel()
    {
        HomeContent.Children.Clear();
        // Hero
        var hero = new Border
        {
            CornerRadius = new CornerRadius(16), Padding = new Thickness(24, 20, 24, 20),
            Background = (Brush)FindResource("HeroGradientBrush"),
            Margin = new Thickness(0, 0, 0, 16), MinHeight = 170
        };
        var heroGrid = new Grid();
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        var heroText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        heroText.Children.Add(SmallChip("NEW IN 3.0.0 · AURORA STAGE", gradient: true));
        heroText.Children.Add(new TextBlock
        {
            Text = "Your Music. Your Space. Your Play.", FontSize = 28, FontWeight = FontWeights.ExtraBold,
            Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 6)
        });
        heroText.Children.Add(new TextBlock
        {
            Text = "Eight music services on one calm stage, with a live visualizer that follows your real audio.",
            FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14)
        });
        heroText.Children.Add(Row(
            CompactBtn(Btn("Play now", () => _ = OpenServiceAsync(_prefs.PinnedServiceIds[0]), "PrimaryButton"), height: 34, padding: 16),
            CompactBtn(Btn("Explore services", () => ShowPanel("services")), height: 34, padding: 16)));
        heroGrid.Children.Add(heroText);
        var heroVisual = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) };
        heroVisual.Children.Add(new VisualizerControl { BarCount = 16, Height = 56, Name = "HeroVisualizer" });
        heroVisual.Children.Add(new TextBlock
        {
            Text = _nowPlaying.Title, FontSize = 13.5, FontWeight = FontWeights.Bold,
            Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 8, 0, 0)
        });
        heroVisual.Children.Add(new TextBlock
        {
            Text = _nowPlaying.SourceCaption, FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF))
        });
        Grid.SetColumn(heroVisual, 1);
        heroGrid.Children.Add(heroVisual);
        hero.Child = heroGrid;
        HomeContent.Children.Add(hero);

        // Services grid
        HomeContent.Children.Add(CompactSection("Services", topMargin: 0));
        var serviceGrid = new WrapPanel();
        foreach (var service in MusicServices.All.DistinctBy(s => s.Id))
            serviceGrid.Children.Add(ServiceCard(service, compact: true));
        HomeContent.Children.Add(serviceGrid);

        // Library — saved links (bookmarks) only, never services/downloads
        HomeContent.Children.Add(CompactSection("Your Library"));
        var library = new StackPanel();
        var savedLinks = _prefs.Bookmarks
            .Where(b => !MusicServices.All.Any(s => string.Equals(s.HomeUrl.TrimEnd('/'), b.Url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
            .Take(8).ToList();
        foreach (var bookmark in savedLinks)
            library.Children.Add(LibraryRow(bookmark.Title, ProviderLabel(bookmark.Url),
                () => _ = OpenUrlInBrowserAsync(bookmark.Url)));
        if (savedLinks.Count == 0)
            library.Children.Add(CompactCard(CompactBody("No saved links yet. Bookmark a page and it will appear here.")));
        HomeContent.Children.Add(library);

        // Up next + audio status
        var bottom = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var queue = new StackPanel();
        queue.Children.Add(CompactTitle("Up next"));
        var upcoming = _downloads.Tracks.Take(4).ToList();
        if (upcoming.Count == 0)
            queue.Children.Add(CompactCaption("Your Downloads queue is empty."));
        foreach (var track in upcoming)
            queue.Children.Add(LibraryRow(track.Title, "Downloads",
                () => { _downloads.Play(track); UpdateNowPlaying(); }));
        var queueCard = CompactCard(queue);
        queueCard.Margin = new Thickness(0);
        bottom.Children.Add(queueCard);
        var audio = new StackPanel();
        audio.Children.Add(CompactTitle("Audio sharing"));
        audio.Children.Add(CompactBody(_sharing
            ? "Sharing is live — music + voice are going to your virtual cable."
            : "Not sharing. Open Audio Studio to mix music and voice into a call."));
        var audioButton = CompactBtn(Btn("Open Audio Studio", () => ShowPanel("audio")), height: 30, padding: 12, fontSize: 12);
        audioButton.Margin = new Thickness(0, 8, 0, 0);
        audioButton.HorizontalAlignment = HorizontalAlignment.Left;
        audio.Children.Add(audioButton);
        var audioCard = CompactCard(audio);
        audioCard.Margin = new Thickness(0);
        Grid.SetColumn(audioCard, 2);
        bottom.Children.Add(audioCard);
        HomeContent.Children.Add(bottom);
    }

    private Border LibraryRow(string title, string caption, Action onClick)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10),
            Background = (Brush)FindResource("GradientBrush"),
            Child = new TextBlock
            {
                Text = title.Length > 0 ? title[..1].ToUpperInvariant() : "♪",
                Foreground = (Brush)FindResource("OnGradientBrush"),
                FontWeight = FontWeights.Bold, FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        grid.Children.Add(tile);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
        labels.Children.Add(new TextBlock
        {
            Text = title, FontSize = 13.5, FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextBrush"), TextTrimming = TextTrimming.CharacterEllipsis
        });
        labels.Children.Add(CompactCaption(caption, singleLine: true));
        Grid.SetColumn(labels, 1);
        grid.Children.Add(labels);
        var play = CompactBtn(Btn("Play", onClick, "ChipButton"), height: 28, padding: 12, fontSize: 11.5);
        play.Margin = new Thickness(0);
        play.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(play, 2);
        grid.Children.Add(play);
        return new Border
        {
            Style = (Style)FindResource("GlassCard"), Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(14), Effect = null, MinHeight = 54,
            Margin = new Thickness(0, 0, 0, 8), Child = grid
        };
    }

    internal static string ProviderLabel(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "Web";
        var host = uri.Host.ToLowerInvariant();
        return host switch
        {
            var h when h.Contains("music.youtube") => "YouTube Music",
            var h when h.Contains("youtube") => "YouTube",
            var h when h.Contains("spotify") => "Spotify",
            var h when h.Contains("soundcloud") => "SoundCloud",
            var h when h.Contains("bandcamp") => "Bandcamp",
            var h when h.Contains("audius") => "Audius",
            var h when h.Contains("jamendo") => "Jamendo",
            var h when h.Contains("archive.org") => "Internet Archive",
            _ => uri.Host
        };
    }

    private async Task OpenUrlInBrowserAsync(string url)
    {
        var serviceId = MusicServices.All.FirstOrDefault(s =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            Uri.TryCreate(s.HomeUrl, UriKind.Absolute, out var home) &&
            uri.Host.EndsWith(home.Host.Replace("www.", string.Empty), StringComparison.OrdinalIgnoreCase))?.Id
            ?? _activeServiceId;
        await OpenServiceAsync(serviceId, url);
    }

    private Border ServiceCard(ServiceDefinition service, bool compact)
    {
        var panel = new StackPanel();
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(ServiceTile(service.Id, 40));
        var modeChip = SmallChip(service.IsHybrid ? "HYBRID" : "WEBVIEW", gradient: service.IsHybrid);
        modeChip.Margin = new Thickness(0);
        modeChip.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(modeChip, 1);
        header.Children.Add(modeChip);
        panel.Children.Add(header);
        panel.Children.Add(new TextBlock
        {
            Text = service.Name, FontSize = 14.5, FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextBrush"), Margin = new Thickness(0, 10, 0, 1),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(CompactCaption(service.Tagline, singleLine: true));
        if (!compact)
        {
            var apiStatus = CompactCaption(service.ApiStatus, singleLine: true);
            apiStatus.Margin = new Thickness(0, 2, 0, 0);
            panel.Children.Add(apiStatus);
            var pinned = _prefs.PinnedServiceIds.Contains(service.Id);
            var actions = Row(
                CompactBtn(Btn("Open", () => _ = OpenServiceAsync(service.Id), "PrimaryButton"),
                    height: 30, padding: 14, fontSize: 12),
                CompactBtn(Btn(pinned ? "Pinned" : "Pin to sidebar", () => PinService(service.Id)),
                    height: 30, padding: 12, fontSize: 12));
            actions.Margin = new Thickness(0, 10, 0, 0);
            panel.Children.Add(actions);
        }
        var card = CompactCard(panel, width: 252, padding: 15);
        card.MinHeight = compact ? 112 : 162;
        card.Margin = new Thickness(0, 0, 12, 12);
        card.Cursor = System.Windows.Input.Cursors.Hand;
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                FindAncestor<Button>(source) is null)
                _ = OpenServiceAsync(service.Id);
        };
        return card;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void PinService(string serviceId)
    {
        if (_prefs.PinnedServiceIds.Contains(serviceId)) return;
        // Pinning swaps the last slot; the sidebar never grows (anti-cramped).
        _prefs.PinnedServiceIds[2] = serviceId;
        QueueSave();
        BuildNavigation();
        BuildServicesPanel();
        ShowToast($"{MusicServices.ById(serviceId).Name} pinned to the sidebar.");
    }

    // ------------------------------------------------------------ services hub + hybrid search
    private void BuildServicesPanel()
    {
        ServicesContent.Children.Clear();
        var grid = new WrapPanel();
        foreach (var service in MusicServices.All)
            grid.Children.Add(ServiceCard(service, compact: false));
        ServicesContent.Children.Add(grid);

        var explainer = new StackPanel();
        explainer.Children.Add(CompactTitle("How hybrid search works"));
        explainer.Children.Add(CompactBody(
            "Audius and Internet Archive search through their official free APIs right here in the app. " +
            "Jamendo joins once a client_id is added in Settings. Clicking a result opens the official " +
            "page in the embedded browser — playback, account and rights stay with the service. " +
            "No scraping, ever. Downloads appear only where the license explicitly allows them."));
        ServicesContent.Children.Add(CompactCard(explainer));

        var search = new StackPanel();
        search.Children.Add(CompactSection("Search inside the app (API)", topMargin: 0));
        var serviceChips = new WrapPanel();
        foreach (var (id, label) in new[] { ("audius", "Audius"), ("archive", "Internet Archive"), ("jamendo", "Jamendo") })
        {
            var captured = id;
            serviceChips.Children.Add(CompactChipBtn(Btn(label, () => { _hybridServiceId = captured; BuildServicesPanel(); },
                _hybridServiceId == id ? "ChipButtonSelected" : "ChipButton")));
        }
        search.Children.Add(serviceChips);
        var queryBox = new TextBox
        {
            Style = (Style)FindResource("SearchPill"), Margin = new Thickness(0, 0, 0, 10),
            Height = 38, FontSize = 13, Padding = new Thickness(14, 0, 14, 0)
        };
        queryBox.KeyDown += async (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
                await RunHybridSearchAsync(_hybridServiceId, queryBox.Text);
        };
        search.Children.Add(queryBox);
        search.Children.Add(Row(CompactBtn(Btn("Search", () => _ = RunHybridSearchAsync(_hybridServiceId, queryBox.Text),
            "PrimaryButton"), height: 32, padding: 16)));
        if (_hybridStatus.Length > 0)
        {
            var status = CompactCaption(_hybridStatus);
            status.Margin = new Thickness(0, 8, 0, 0);
            search.Children.Add(status);
        }
        ServicesContent.Children.Add(CompactCard(search));

        foreach (var track in _hybridResults)
            ServicesContent.Children.Add(TrackRow(track));
    }

    private Border TrackRow(CatalogTrack track)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(10),
            Background = (Brush)FindResource("GradientBrush"),
            Clip = new RectangleGeometry(new Rect(0, 0, 40, 40), 10, 10)
        };
        if (!string.IsNullOrWhiteSpace(track.ArtworkUrl))
        {
            try
            {
                tile.Child = new Image
                {
                    Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(track.ArtworkUrl)),
                    Stretch = Stretch.UniformToFill
                };
            }
            catch { }
        }
        grid.Children.Add(tile);
        var labels = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock
        {
            Text = track.Title, FontSize = 13.5, FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextBrush"), TextTrimming = TextTrimming.CharacterEllipsis
        });
        var meta = $"{track.Artist} · {track.ServiceName} · API metadata";
        if (track.Duration is { } duration) meta += $" · {duration:mm\\:ss}";
        if (!string.IsNullOrWhiteSpace(track.License)) meta += $" · {track.License}";
        labels.Children.Add(CompactCaption(meta, singleLine: true));
        Grid.SetColumn(labels, 1);
        grid.Children.Add(labels);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var playButton = CompactBtn(Btn("Play", () =>
        {
            _apiTrack = track;
            UpdateNowPlaying();
            _ = OpenServiceAsync(track.ServiceId, track.PageUrl);
        }, "PrimaryButton"), height: 28, padding: 14, fontSize: 11.5);
        playButton.Margin = new Thickness(0, 0, 6, 0);
        actions.Children.Add(playButton);
        if (track.DownloadAllowed && track.DownloadUrl is not null)
        {
            var downloadButton = CompactBtn(Btn("Download", () => _ = DownloadApiTrackAsync(track)),
                height: 28, padding: 12, fontSize: 11.5);
            downloadButton.Margin = new Thickness(0);
            actions.Children.Add(downloadButton);
        }
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);
        return new Border
        {
            Style = (Style)FindResource("GlassCard"), Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(14), Effect = null, MinHeight = 56,
            Margin = new Thickness(0, 0, 0, 8), Child = grid
        };
    }

    private async Task DownloadApiTrackAsync(CatalogTrack track)
    {
        try
        {
            ShowToast($"Downloading {track.Title}…");
            var fileUrl = track.DownloadUrl!;
            if (fileUrl.StartsWith("archive:", StringComparison.Ordinal))
            {
                fileUrl = await _musicApi.ResolveArchiveFileAsync(fileUrl["archive:".Length..])
                          ?? throw new InvalidOperationException("No downloadable audio file in this Archive item.");
            }
            var saved = await _downloads.DownloadDirectAsync(
                fileUrl, track.Title, track.Artist, track.PageUrl);
            ShowToast(saved is null ? "Download failed." : $"Saved to Downloads: {saved.Title}");
            RefreshDownloadsBadge();
        }
        catch (Exception ex)
        {
            CrashLog.Write("ApiDownload", ex);
            ShowToast($"Download failed: {ex.Message}");
        }
    }

    private async Task RunHybridSearchAsync(string serviceId, string query)
    {
        query = query.Trim();
        if (query.Length == 0) return;
        _hybridServiceId = serviceId;
        _hybridStatus = $"Searching {MusicServices.ById(serviceId).Name}…";
        BuildServicesPanel();
        try
        {
            _hybridResults = await _musicApi.SearchAsync(serviceId, query, _prefs.JamendoClientId);
            _hybridStatus = _hybridResults.Count == 0
                ? serviceId == "jamendo" && string.IsNullOrWhiteSpace(_prefs.JamendoClientId)
                    ? "Jamendo needs a free client_id (Settings). Until then it opens as a WebView service."
                    : "No results. Try another search."
                : $"{_hybridResults.Count} results from {MusicServices.ById(serviceId).Name} (official API).";
        }
        catch (Exception ex)
        {
            CrashLog.Write("HybridSearch", ex);
            _hybridResults = [];
            _hybridStatus = $"Search failed: {ex.Message}";
        }
        BuildServicesPanel();
    }
}
