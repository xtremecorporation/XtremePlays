using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using XtremePlays.App.Controls;
using XtremePlays.App.Models;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

public partial class ShellWindow
{
    private string _sfxCategory = "All";
    private readonly Dictionary<string, Button> _sfxPlayButtons = [];
    private readonly Dictionary<string, Button> _sfxHeartButtons = [];
    private bool _sfxStateHooked;
    private SfxPopOutWindow? _sfxPopOut;
    private Slider? _sfxPanelVolumeSlider;
    private bool _syncingSfxVolume;
    // Panel rebuild cache: signature of everything the built panel
    // shows except favourites/volume (those update in place). Opening
    // the SFX board again with nothing changed reuses the built cards
    // instead of rebuilding 100+ pads with visualizers.
    private string? _sfxPanelSignature;
    private string? _listenNameCacheKey;
    private string? _listenNameCache;
    private DownloadProgressEventArgs? _downloadProgress;

    private void InvalidateSfxPanelCache()
    {
        _sfxPanelSignature = null;
        _listenNameCacheKey = null;
        _listenNameCache = null;
    }

    /// <summary>Current SFX output device name for the board header.
    /// Resolving it enumerates audio endpoints (COM), so it is cached
    /// per listen-device selection and dropped on device hotplug.</summary>
    private string ListenOutputName()
    {
        var key = $"{_prefs.ListenOutputDeviceId}|{_localMonitor.CurrentDeviceName}";
        if (_listenNameCacheKey == key && _listenNameCache is not null)
            return _listenNameCache;
        _listenNameCache = _localMonitor.CurrentDeviceName
            ?? AudioEndpointDiscovery.ResolveListenRenderEndpoint(_prefs.ListenOutputDeviceId)?.Name
            ?? "System default";
        _listenNameCacheKey = key;
        return _listenNameCache;
    }

    /// <summary>One place for SFX volume: prefs, engine, player-bar
    /// slider, board slider and pop-out slider all stay in sync.</summary>
    private void SetSfxVolumePercent(int percent)
    {
        percent = Math.Clamp(percent, 0, 200);
        _prefs.SfxVolumePercent = percent;
        _sfx.Volume = percent / 100f;
        if (!_syncingSfxVolume)
        {
            _syncingSfxVolume = true;
            try
            {
                if ((int)SfxVolumeSlider.Value != percent) SfxVolumeSlider.Value = percent;
                if (_sfxPanelVolumeSlider is not null &&
                    (int)_sfxPanelVolumeSlider.Value != percent)
                    _sfxPanelVolumeSlider.Value = percent;
            }
            finally { _syncingSfxVolume = false; }
        }
        _sfxPopOut?.RefreshVolume();
        QueueSave();
    }

    /// <summary>One place for favourite toggles (board + pop-out):
    /// hearts update in place; only the Favourites view rebuilds,
    /// because a pad leaves/joins that list.</summary>
    private void ToggleSfxFavourite(SfxSound sound)
    {
        if (!_prefs.FavoriteSfxIds.Remove(sound.Id)) _prefs.FavoriteSfxIds.Add(sound.Id);
        QueueSave();
        if (_sfxHeartButtons.TryGetValue(sound.Id, out var heart))
            heart.Content = _prefs.FavoriteSfxIds.Contains(sound.Id) ? "♥" : "♡";
        if (_sfxCategory == "Favourites" && _currentPanel == "sfx") BuildSfxPanel();
    }

    /// <summary>Open (or focus) the single SFX pop-out overlay. It is
    /// deliberately not owned by the main window, so minimizing or
    /// hiding the main window leaves the overlay on screen. Size,
    /// position and pin state persist in prefs.</summary>
    private void ShowSfxPopOut()
    {
        if (_sfxPopOut is not null)
        {
            if (_sfxPopOut.WindowState == WindowState.Minimized)
                _sfxPopOut.WindowState = WindowState.Normal;
            _sfxPopOut.Activate();
            _sfxPopOut.Focus();
            return;
        }
        var popOut = new SfxPopOutWindow(
            _sfx,
            getSounds: () => _sfx.Sounds,
            playToggle: PlaySfx,
            isFavourite: id => _prefs.FavoriteSfxIds.Contains(id),
            toggleFavourite: ToggleSfxFavourite,
            getVolumePercent: () => _prefs.SfxVolumePercent,
            setVolumePercent: SetSfxVolumePercent,
            onTopmostChanged: topmost => { _prefs.PopOutTopmost = topmost; QueueSave(); },
            topmost: _prefs.PopOutTopmost);
        popOut.Width = Math.Clamp(_prefs.PopOutWidth, 280, SystemParameters.VirtualScreenWidth);
        popOut.Height = Math.Clamp(_prefs.PopOutHeight, 420, SystemParameters.VirtualScreenHeight);
        if (_prefs.PopOutLeft is { } left && _prefs.PopOutTop is { } top)
        {
            popOut.Left = Math.Clamp(left, SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 200);
            popOut.Top = Math.Clamp(top, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 120);
        }
        else
        {
            popOut.Left = SystemParameters.WorkArea.Right - popOut.Width - 24;
            popOut.Top = SystemParameters.WorkArea.Top + 24;
        }
        void RememberGeometry()
        {
            if (popOut.WindowState != WindowState.Normal) return;
            _prefs.PopOutLeft = popOut.Left;
            _prefs.PopOutTop = popOut.Top;
            _prefs.PopOutWidth = popOut.Width;
            _prefs.PopOutHeight = popOut.Height;
            _prefs.PopOutTopmost = popOut.Topmost;
            QueueSave();
        }
        popOut.LocationChanged += (_, _) => RememberGeometry();
        popOut.SizeChanged += (_, _) => RememberGeometry();
        popOut.Closed += (_, _) =>
        {
            RememberGeometry();
            if (ReferenceEquals(_sfxPopOut, popOut)) _sfxPopOut = null;
        };
        _sfxPopOut = popOut;
        popOut.Show();
        ApplyCapturePrivacy();
        popOut.Activate();
    }

    // ------------------------------------------------------------ SFX
    private List<SfxSound> VisibleSfxSounds() => _sfx.Sounds
        .Where(s => SfxService.MatchesCategory(s, _sfxCategory,
            id => _prefs.FavoriteSfxIds.Contains(id)))
        .ToList();

    private void PlaySfx(SfxSound sound)
    {
        // Toggle: clicking the SFX that is already playing stops it.
        // Clicking a different one stops the previous and plays the new.
        if (_sfx.IsPlaying(sound.Id))
        {
            _sfx.StopAll();
            CrashLog.Step($"SFX stop (toggle) '{sound.Name}'");
            UpdateSfxPlayButtons();
            UpdateNowPlaying();
            return;
        }
        if (!_sharing && !_localMonitor.IsRunning) _localMonitor.Start();
        CrashLog.Step(
            $"SFX play '{sound.Name}' sharing={_sharing} monitorRunning={_localMonitor.IsRunning} " +
            $"output='{_localMonitor.CurrentDeviceName ?? "sharing monitor/system default"}'");
        if (!_sfx.Play(sound.Id))
            ShowToast($"Could not play {sound.Name}. The file may be missing or unsupported.");
        UpdateSfxPlayButtons();
        UpdateNowPlaying();
    }

    private void UpdateSfxPlayButtons()
    {
        foreach (var (id, button) in _sfxPlayButtons)
        {
            var playing = _sfx.IsPlaying(id);
            button.Content = playing ? "■" : "▶";
            button.Opacity = playing ? 0.75 : 1;
            button.ToolTip = playing ? "Stop" : "Play";
        }
    }

    private void BuildSfxPanel()
    {
        if (!_sfxStateHooked)
        {
            _sfxStateHooked = true;
            _sfx.PlaybackStateChanged += (_, _) =>
                Dispatcher.BeginInvoke(UpdateSfxPlayButtons);
        }
        // Chips come from the actual sounds (see SfxService.CategoriesFor);
        // if the selected category vanished (pack removed), fall back to All.
        var sfxCategories = SfxService.CategoriesFor(_sfx.Sounds);
        if (!sfxCategories.Contains(_sfxCategory)) _sfxCategory = "All";
        // Reuse the built panel when nothing it shows has changed
        // (favourites and volume update in place, play state updates
        // buttons only — see ToggleSfxFavourite/SetSfxVolumePercent/
        // UpdateSfxPlayButtons).
        var signature = string.Join("|", _sfxCategory, _sharing, ListenOutputName(),
            _sfxCategory == "Favourites" ? string.Join(",", _prefs.FavoriteSfxIds) : string.Empty,
            string.Join(",", _sfx.Sounds.Select(s => $"{s.Id}:{s.Name}:{s.PackName}:{s.Category}")));
        if (signature == _sfxPanelSignature && SfxContent.Children.Count > 0)
        {
            UpdateSfxPlayButtons();
            if (_sfxPanelVolumeSlider is not null &&
                (int)_sfxPanelVolumeSlider.Value != _prefs.SfxVolumePercent)
            {
                _syncingSfxVolume = true;
                try { _sfxPanelVolumeSlider.Value = _prefs.SfxVolumePercent; }
                finally { _syncingSfxVolume = false; }
            }
            return;
        }
        _sfxPanelSignature = signature;
        _sfxPlayButtons.Clear();
        _sfxHeartButtons.Clear();
        SfxContent.Children.Clear();
        var categories = new WrapPanel();
        foreach (var category in sfxCategories)
        {
            var name = category;
            categories.Children.Add(CompactChipBtn(Btn(name, () => { _sfxCategory = name; BuildSfxPanel(); },
                _sfxCategory == name ? "ChipButtonSelected" : "ChipButton")));
        }
        var popOutButton = CompactChipBtn(Btn("Pop out", ShowSfxPopOut, "PrimaryButton"));
        popOutButton.ToolTip = "Floating SFX overlay — stays on screen while the main window is minimized";
        categories.Children.Add(popOutButton);
        categories.Children.Add(CompactChipBtn(Btn("Add your sound", ImportSfx, "PrimaryButton")));
        categories.Children.Add(CompactChipBtn(Btn("Stop all", () => _sfx.StopAll(), "ChipButton")));
        categories.Children.Add(CompactChipBtn(Btn(
            $"Output: {ListenOutputName()}", () => ShowPanel("audio"), "ChipButton")));
        SfxContent.Children.Add(categories);

        var sounds = VisibleSfxSounds();
        if (sounds.Count == 0)
        {
            SfxContent.Children.Add(CompactCard(CompactBody(
                "No sounds here yet. Add your own mp3/wav, or install an SFX pack from Plugins. " +
                "Pads play instantly, work offline, and route into your call through Audio Studio. " +
                "Keys 1–9 play the first nine pads.")));
        }
        var grid = new WrapPanel();
        for (var i = 0; i < sounds.Count; i++)
        {
            var sound = sounds[i];
            var index = i;
            var panel = new StackPanel();
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var play = new Button
            {
                Content = "▶", Style = (Style)FindResource("PlayButton"),
                Width = 40, Height = 40, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Left
            };
            play.Click += (_, _) => PlaySfx(sound);
            _sfxPlayButtons[sound.Id] = play;
            header.Children.Add(play);
            var favourite = _prefs.FavoriteSfxIds.Contains(sound.Id);
            var heart = CompactIconBtn(Btn(favourite ? "♥" : "♡",
                () => ToggleSfxFavourite(sound), "IconButton"));
            _sfxHeartButtons[sound.Id] = heart;
            Grid.SetColumn(heart, 1);
            header.Children.Add(heart);
            panel.Children.Add(header);
            panel.Children.Add(new TextBlock
            {
                Text = sound.Name, FontSize = 14, FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextBrush"),
                Margin = new Thickness(0, 8, 0, 1), TextTrimming = TextTrimming.CharacterEllipsis
            });
            panel.Children.Add(CompactCaption($"{sound.PackName} · {sound.Category}" +
                                   (index < 9 ? $" · key {index + 1}" : string.Empty), singleLine: true));
            panel.Children.Add(new VisualizerControl { BarCount = 12, Height = 16, Margin = new Thickness(0, 6, 0, 0) });
            if (sound.IsUserImported)
            {
                var remove = CompactBtn(Btn("Remove", () =>
                    ConfirmDialog("Remove sound", $"Remove '{sound.Name}' from your SFX board?",
                        "Remove", () => { _sfx.Remove(sound.Id); BuildSfxPanel(); }, danger: true)),
                    height: 28, padding: 12, fontSize: 11.5);
                remove.Margin = new Thickness(0, 8, 0, 0);
                remove.HorizontalAlignment = HorizontalAlignment.Left;
                panel.Children.Add(remove);
            }
            var card = CompactCard(panel, width: 248, padding: 14);
            card.Cursor = System.Windows.Input.Cursors.Hand;
            card.MouseLeftButtonUp += (_, e) =>
            {
                // Whole card plays, except clicks on its buttons
                // (play / favourite / remove handle themselves).
                for (var node = e.OriginalSource as DependencyObject;
                     node is not null && node != card;
                     node = VisualTreeHelper.GetParent(node))
                    if (node is Button) return;
                PlaySfx(sound);
            };
            card.MinHeight = 128;
            card.Margin = new Thickness(0, 0, 10, 10);
            grid.Children.Add(card);
        }
        SfxContent.Children.Add(grid);
        var footer = new StackPanel();
        footer.Children.Add(CompactBody(
            _sharing
                ? "Audio sharing is live: pads go to your virtual cable and your monitor."
                : "Pads play on this PC. Start Audio Studio sharing to send them into a call too."));
        var volumeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        volumeRow.Children.Add(CompactCaption("SFX volume"));
        var slider = new Slider
        {
            Style = (Style)FindResource("AuroraSlider"), Width = 180, Minimum = 0, Maximum = 200,
            Value = _prefs.SfxVolumePercent, Margin = new Thickness(10, 0, 0, 0)
        };
        _sfxPanelVolumeSlider = slider;
        slider.ValueChanged += (_, e) =>
        {
            if (!_syncingSfxVolume) SetSfxVolumePercent((int)e.NewValue);
        };
        volumeRow.Children.Add(slider);
        footer.Children.Add(volumeRow);
        SfxContent.Children.Add(CompactCard(footer));
        UpdateSfxPlayButtons();
    }

    private void ImportSfx()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add your sound", Filter = "Audio (*.mp3;*.wav)|*.mp3;*.wav",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;
        var added = 0;
        foreach (var file in dialog.FileNames)
            if (_sfx.Import(file) is not null) added++;
        ShowToast(added > 0 ? $"Added {added} sound(s)." : "No supported sound files were added.");
        BuildSfxPanel();
    }

    // ------------------------------------------------------------ Bookmarks
    private void BuildBookmarksPanel()
    {
        BookmarksContent.Children.Clear();
        var actions = new WrapPanel();
        actions.Children.Add(CompactChipBtn(Btn("Add bookmark", () =>
            ShowBookmarkDialog(new Bookmark(), isNew: true), "PrimaryButton")));
        actions.Children.Add(CompactChipBtn(Btn("Export JSON", ExportBookmarks, "ChipButton")));
        actions.Children.Add(CompactChipBtn(Btn("Restore JSON", ImportBookmarks, "ChipButton")));
        BookmarksContent.Children.Add(actions);
        var countCaption = CompactCaption(
            $"{_prefs.Bookmarks.Count} of 100 bookmarks. The same list appears on Home and in the browser.");
        countCaption.Margin = new Thickness(0, 0, 0, 8);
        BookmarksContent.Children.Add(countCaption);
        if (_prefs.Bookmarks.Count == 0)
            BookmarksContent.Children.Add(CompactCard(CompactBody("No bookmarks yet.")));
        for (var i = 0; i < _prefs.Bookmarks.Count; i++)
        {
            var bookmark = _prefs.Bookmarks[i];
            var index = i;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(BookmarkTile(bookmark));
            var labels = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0)
            };
            labels.Children.Add(new TextBlock
            {
                Text = bookmark.Title, FontSize = 13.5, FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var urlCaption = CompactCaption($"{ProviderLabel(bookmark.Url)} · {bookmark.Url}", singleLine: true);
            urlCaption.FontSize = 11;
            labels.Children.Add(urlCaption);
            Grid.SetColumn(labels, 1);
            grid.Children.Add(labels);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            void AddRowButton(Button button)
            {
                CompactBtn(button, height: 28, padding: 11, fontSize: 11.5);
                button.Margin = new Thickness(0, 0, 6, 0);
                buttons.Children.Add(button);
            }
            AddRowButton(Btn("Open", () => _ = OpenUrlInBrowserAsync(bookmark.Url), "PrimaryButton"));
            foreach (var (glyph, direction) in new[] { ("↑", -1), ("↓", +1) })
            {
                var move = CompactIconBtn(Btn(glyph, () => MoveBookmark(index, direction), "IconButton"), 28);
                move.Margin = new Thickness(0, 0, 6, 0);
                buttons.Children.Add(move);
            }
            AddRowButton(Btn("Edit", () => ShowBookmarkDialog(bookmark, isNew: false)));
            var delete = CompactBtn(Btn("Delete", () =>
                ConfirmDialog("Delete bookmark", $"Delete '{bookmark.Title}'?", "Delete", () =>
                {
                    _prefs.Bookmarks.Remove(bookmark);
                    QueueSave();
                    BuildBookmarksPanel();
                }, danger: true), "DangerButton"), height: 28, padding: 11, fontSize: 11.5);
            delete.Margin = new Thickness(0);
            buttons.Children.Add(delete);
            Grid.SetColumn(buttons, 2);
            grid.Children.Add(buttons);
            BookmarksContent.Children.Add(new Border
            {
                Style = (Style)FindResource("GlassCard"), Padding = new Thickness(12, 9, 12, 9),
                CornerRadius = new CornerRadius(14), Effect = null, MinHeight = 54,
                Margin = new Thickness(0, 0, 0, 8), Child = grid
            });
        }
    }

    // Small provider tile for a bookmark row: brand mark for known services,
    // otherwise the title initial on the palette gradient.
    private Border BookmarkTile(Bookmark bookmark)
    {
        var serviceId = ProviderLabel(bookmark.Url) switch
        {
            "YouTube" => "youtube",
            "YouTube Music" => "youtube-music",
            "Spotify" => "spotify",
            "SoundCloud" => "soundcloud",
            "Bandcamp" => "bandcamp",
            "Audius" => "audius",
            "Jamendo" => "jamendo",
            "Internet Archive" => "archive",
            _ => null
        };
        if (serviceId is not null) return ServiceTile(serviceId, 34);
        return new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(9),
            Background = (Brush)FindResource("GradientBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = bookmark.Title.Length > 0 ? bookmark.Title[..1].ToUpperInvariant() : "♪",
                Foreground = (Brush)FindResource("OnGradientBrush"),
                FontWeight = FontWeights.Bold, FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private void MoveBookmark(int index, int direction)
    {
        var target = index + direction;
        if (target < 0 || target >= _prefs.Bookmarks.Count) return;
        (_prefs.Bookmarks[index], _prefs.Bookmarks[target]) =
            (_prefs.Bookmarks[target], _prefs.Bookmarks[index]);
        QueueSave();
        BuildBookmarksPanel();
    }

    private void ShowBookmarkDialog(Bookmark bookmark, bool isNew)
    {
        var panel = new StackPanel();
        panel.Children.Add(CompactSection(isNew ? "Add bookmark" : "Edit bookmark", topMargin: 0));
        var titleBox = new TextBox
        {
            Style = (Style)FindResource("AuroraTextBox"), Text = bookmark.Title,
            MaxLength = 80, Margin = new Thickness(0, 0, 0, 10),
            Height = 40, FontSize = 13, Padding = new Thickness(14, 0, 14, 0)
        };
        var urlBox = new TextBox
        {
            Style = (Style)FindResource("AuroraTextBox"), Text = bookmark.Url,
            Margin = new Thickness(0, 0, 0, 10),
            Height = 40, FontSize = 13, Padding = new Thickness(14, 0, 14, 0)
        };
        var error = Text(string.Empty, "CaptionText");
        error.Foreground = (Brush)FindResource("DangerBrush");
        panel.Children.Add(CompactCaption("Title (up to 80 characters)"));
        panel.Children.Add(titleBox);
        panel.Children.Add(CompactCaption("URL (http/https)"));
        panel.Children.Add(urlBox);
        panel.Children.Add(error);
        var buttons = Row(CompactBtn(Btn("Cancel", CloseDialog)), CompactBtn(Btn("Save", () =>
        {
            var title = SettingsStore.SanitizeTitle(titleBox.Text);
            var url = SettingsStore.NormalizeWebUrl(urlBox.Text);
            if (title.Length == 0) { error.Text = "Enter a title."; return; }
            if (url is null) { error.Text = "Enter a valid http/https URL."; return; }
            if (_prefs.Bookmarks.Any(b => !ReferenceEquals(b, bookmark) &&
                    b.Url.Equals(url, StringComparison.OrdinalIgnoreCase)))
            {
                error.Text = "That URL is already bookmarked.";
                return;
            }
            if (isNew && _prefs.Bookmarks.Count >= 100)
            {
                error.Text = "Bookmark limit reached (100).";
                return;
            }
            bookmark.Title = title;
            bookmark.Url = url;
            if (isNew) _prefs.Bookmarks.Add(bookmark);
            QueueSave();
            CloseDialog();
            ShowToast("Bookmark saved.");
            if (_currentPanel == "bookmarks") BuildBookmarksPanel();
            if (_currentPanel == "home") BuildHomePanel();
        }, "PrimaryButton")));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(buttons);
        ShowDialog(panel);
        titleBox.Focus();
    }

    private void ExportBookmarks()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export bookmarks",
            FileName = $"XtremePlays-Bookmarks-{DateTime.Now:yyyyMMdd}.json",
            Filter = "JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        var payload = new
        {
            Format = "XtremePlays.Bookmarks", Version = 1,
            Bookmarks = _prefs.Bookmarks.Select(b => new { b.Title, b.Url }).ToList()
        };
        File.WriteAllText(dialog.FileName,
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        ShowToast("Bookmarks exported.");
    }

    private void ImportBookmarks()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Restore bookmarks", Filter = "JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length > 1024 * 1024)
                throw new InvalidDataException("The bookmark file is larger than 1 MB.");
            using var doc = JsonDocument.Parse(File.ReadAllText(dialog.FileName));
            var root = doc.RootElement;
            if (root.GetProperty("Format").GetString() != "XtremePlays.Bookmarks" ||
                root.GetProperty("Version").GetInt32() != 1)
                throw new InvalidDataException("This is not an X-TREME PLAY'S bookmark file (version 1).");
            var imported = new List<Bookmark>();
            foreach (var item in root.GetProperty("Bookmarks").EnumerateArray())
            {
                var title = SettingsStore.SanitizeTitle(item.GetProperty("Title").GetString());
                var url = SettingsStore.NormalizeWebUrl(item.GetProperty("Url").GetString());
                if (title.Length == 0 || url is null)
                    throw new InvalidDataException("The file contains an invalid bookmark; nothing was changed.");
                if (imported.Any(b => b.Url.Equals(url, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("The file contains duplicate URLs; nothing was changed.");
                imported.Add(new Bookmark { Title = title, Url = url });
            }
            if (imported.Count > 100)
                throw new InvalidDataException("The file has more than 100 bookmarks; nothing was changed.");
            ConfirmDialog("Restore bookmarks",
                $"Replace your {_prefs.Bookmarks.Count} bookmarks with {imported.Count} from the file?",
                "Replace", () =>
                {
                    _prefs.Bookmarks = imported;
                    QueueSave();
                    BuildBookmarksPanel();
                    ShowToast("Bookmarks restored.");
                });
        }
        catch (Exception ex)
        {
            ShowToast($"Restore failed: {ex.Message}");
        }
    }

    // ------------------------------------------------------------ Downloads
    private void BuildDownloadsPanel()
    {
        DownloadsContent.Children.Clear();
        if (!_downloads.IsToolInstalled)
        {
            var prompt = new StackPanel();
            prompt.Children.Add(CompactTitle("Music Downloader plugin needed for link downloads"));
            prompt.Children.Add(CompactBody(
                "Offline playback works now, and license-permitted API tracks can download directly. " +
                "Downloading from a link uses the Music Downloader plugin from Plugins \u2192 Tools."));
            var promptActions = Row(
                CompactBtn(Btn("Install from Plugins", () => GoToPlugin("Tools", "xtreme-downloads"), "PrimaryButton")),
                CompactBtn(Btn("Add local files", AddLocalDownloads)));
            promptActions.Margin = new Thickness(0, 10, 0, 0);
            prompt.Children.Add(promptActions);
            DownloadsContent.Children.Add(CompactCard(prompt));
        }
        else
        {
            var add = new StackPanel();
            add.Children.Add(CompactTitle("Download from a link"));
            var urlBox = new TextBox
            {
                Style = (Style)FindResource("SearchPill"), Margin = new Thickness(0, 6, 0, 10),
                Height = 38, FontSize = 13, Padding = new Thickness(14, 0, 14, 0)
            };
            add.Children.Add(urlBox);
            add.Children.Add(Row(
                CompactBtn(Btn("Download", () => _ = StartLinkDownloadAsync(urlBox.Text), "PrimaryButton")),
                CompactBtn(Btn("Add local files", AddLocalDownloads)),
                CompactBtn(Btn("Open folder", () => OpenExternal(AppPaths.DownloadsDirectory)))));
            if (_downloadProgress is { } progress)
            {
                add.Children.Add(new ProgressBar
                {
                    Style = (Style)FindResource("AuroraProgress"),
                    Minimum = 0, Maximum = 100,
                    Value = Math.Max(0, progress.Percent),
                    IsIndeterminate = progress.Percent < 0,
                    Margin = new Thickness(0, 10, 0, 4)
                });
                add.Children.Add(CompactCaption(
                    $"{progress.Title ?? "Downloading"} · {(progress.Percent >= 0 ? $"{progress.Percent:0}%" : "…")}" +
                    $"{(progress.Speed is not null ? $" · {progress.Speed}" : string.Empty)}" +
                    $"{(progress.Eta is not null ? $" · ETA {progress.Eta}" : string.Empty)}" +
                    $"{(progress.IsConverting ? " · converting" : string.Empty)}"));
                var cancel = CompactBtn(Btn("Cancel download", () => _downloads.CancelDownload(), "DangerButton"),
                    height: 28, padding: 12, fontSize: 11.5);
                cancel.Margin = new Thickness(0, 8, 0, 0);
                cancel.HorizontalAlignment = HorizontalAlignment.Left;
                add.Children.Add(cancel);
            }
            DownloadsContent.Children.Add(CompactCard(add));
        }

        var storage = new StackPanel();
        var totalMb = _downloads.StorageBytes / 1024.0 / 1024.0;
        storage.Children.Add(CompactTitle("Storage"));
        storage.Children.Add(CompactBody(
            $"{_downloads.Tracks.Count} tracks · {totalMb:0.0} MB in {AppPaths.DownloadsDirectory}"));
        var storageActions = Row(CompactBtn(Btn("Open folder", () => OpenExternal(AppPaths.DownloadsDirectory)),
            height: 30, padding: 12, fontSize: 12));
        storageActions.Margin = new Thickness(0, 8, 0, 0);
        storage.Children.Add(storageActions);
        DownloadsContent.Children.Add(CompactCard(storage));

        if (_downloads.Tracks.Count == 0)
            DownloadsContent.Children.Add(CompactCard(CompactBody("No offline tracks yet.")));
        foreach (var track in _downloads.Tracks)
        {
            var captured = track;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tile = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(10),
                Background = (Brush)FindResource("GradientBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = track.Title.Length > 0 ? track.Title[..1].ToUpperInvariant() : "♪",
                    Foreground = (Brush)FindResource("OnGradientBrush"),
                    FontWeight = FontWeights.Bold, FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            grid.Children.Add(tile);
            var labels = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0)
            };
            var isCurrent = _downloads.CurrentTrack?.Id == track.Id;
            labels.Children.Add(new TextBlock
            {
                Text = track.Title, FontSize = 13.5, FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource(isCurrent ? "SecondaryBrush" : "TextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            labels.Children.Add(CompactCaption(
                $"{(track.Artist is not null ? track.Artist + " · " : string.Empty)}" +
                $"{Path.GetExtension(track.FilePath).TrimStart('.').ToUpperInvariant()} · " +
                $"{track.SizeBytes / 1024.0 / 1024.0:0.0} MB · downloaded ✓", singleLine: true));
            Grid.SetColumn(labels, 1);
            grid.Children.Add(labels);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var playPause = CompactBtn(Btn(isCurrent && _downloads.IsPlaying ? "Pause" : "Play", () =>
            {
                if (isCurrent) _downloads.TogglePlayPause();
                else _downloads.Play(captured);
                UpdateNowPlaying();
                BuildDownloadsPanel();
            }, "PrimaryButton"), height: 28, padding: 13, fontSize: 11.5);
            playPause.Margin = new Thickness(0, 0, 6, 0);
            buttons.Children.Add(playPause);
            var removeTrack = CompactBtn(Btn("Remove", () =>
                ConfirmDialog("Remove track", $"Remove '{captured.Title}' and delete its file?",
                    "Remove", () =>
                    {
                        _downloads.Remove(captured.Id);
                        BuildDownloadsPanel();
                        RefreshDownloadsBadge();
                    }, danger: true), "DangerButton"), height: 28, padding: 11, fontSize: 11.5);
            removeTrack.Margin = new Thickness(0);
            buttons.Children.Add(removeTrack);
            Grid.SetColumn(buttons, 2);
            grid.Children.Add(buttons);
            DownloadsContent.Children.Add(new Border
            {
                Style = (Style)FindResource("GlassCard"), Padding = new Thickness(12, 9, 12, 9),
                CornerRadius = new CornerRadius(14), Effect = null, MinHeight = 54,
                Margin = new Thickness(0, 0, 0, 8), Child = grid
            });
        }
    }

    private void AddLocalDownloads()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add local audio files",
            Filter = "Audio (*.mp3;*.wav;*.m4a;*.ogg;*.flac)|*.mp3;*.wav;*.m4a;*.ogg;*.flac",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;
        var added = dialog.FileNames.Count(f => _downloads.AddLocalFile(f) is not null);
        ShowToast($"Added {added} track(s) to Downloads.");
        BuildDownloadsPanel();
        RefreshDownloadsBadge();
    }

    private async Task StartLinkDownloadAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) { ShowToast("Paste a link first."); return; }
        try
        {
            var progress = new Progress<DownloadProgressEventArgs>(args =>
            {
                _downloadProgress = args;
                if (_currentPanel == "downloads") BuildDownloadsPanel();
            });
            var track = await _downloads.DownloadAsync(url, progress);
            _downloadProgress = null;
            ShowToast(track is null ? "Download cancelled." : $"Downloaded: {track.Title}");
        }
        catch (Exception ex)
        {
            _downloadProgress = null;
            CrashLog.Write("LinkDownload", ex);
            ShowToast(ex.Message);
        }
        BuildDownloadsPanel();
        RefreshDownloadsBadge();
    }
}
