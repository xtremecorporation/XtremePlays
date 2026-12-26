using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

/// <summary>SFX Board pop-out: a small vertical overlay that stays on
/// screen while the main window is minimized (e.g. during a game or
/// call). It owns no state of its own — sounds, play/toggle,
/// favourites and volume all go through the shell's callbacks and the
/// shared <see cref="SfxService"/>, so playing state and volume stay
/// in sync with the main board both ways. UI is code-built with the
/// same theme resources/styles as the main window.</summary>
public partial class SfxPopOutWindow : Window
{
    // Chips are derived from the actual sounds (SfxService.CategoriesFor),
    // same as the main board — a hardcoded list never matched real pack
    // categories (e.g. "Bangla").

    private readonly SfxService _sfx;
    private readonly Func<IReadOnlyList<SfxSound>> _getSounds;
    private readonly Action<SfxSound> _playToggle;
    private readonly Func<string, bool> _isFavourite;
    private readonly Action<SfxSound> _toggleFavourite;
    private readonly Func<int> _getVolumePercent;
    private readonly Action<int> _setVolumePercent;
    private readonly Action<bool> _onTopmostChanged;

    private string _category = "All";
    private string _search = string.Empty;
    private List<SfxSound> _visible = [];
    private readonly Dictionary<string, Button> _playButtons = [];
    private readonly Dictionary<string, Button> _heartButtons = [];
    private readonly Dictionary<string, Border> _cards = [];
    private readonly Dictionary<string, Button> _chipButtons = [];
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };

    private WrapPanel _chipsPanel = null!;
    private Button _pinButton = null!;
    private UniformGrid _pads = null!;
    private TextBlock _emptyLabel = null!;
    private Slider _volumeSlider = null!;
    private TextBlock _volumeLabel = null!;
    private bool _syncingVolume;

    public SfxPopOutWindow(
        SfxService sfx,
        Func<IReadOnlyList<SfxSound>> getSounds,
        Action<SfxSound> playToggle,
        Func<string, bool> isFavourite,
        Action<SfxSound> toggleFavourite,
        Func<int> getVolumePercent,
        Action<int> setVolumePercent,
        Action<bool> onTopmostChanged,
        bool topmost)
    {
        InitializeComponent();
        _sfx = sfx;
        _getSounds = getSounds;
        _playToggle = playToggle;
        _isFavourite = isFavourite;
        _toggleFavourite = toggleFavourite;
        _getVolumePercent = getVolumePercent;
        _setVolumePercent = setVolumePercent;
        _onTopmostChanged = onTopmostChanged;
        Topmost = topmost;

        BuildUi();
        RebuildPads();
        RefreshVolume();

        // Playing state syncs from anywhere (main board, hotkeys,
        // natural finish); unsubscribed on close so a closed pop-out
        // never leaks or receives callbacks.
        _sfx.PlaybackStateChanged += OnPlaybackStateChanged;
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); RebuildPads(); };
        SizeChanged += (_, _) => UpdatePadColumns();
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) =>
        {
            _sfx.PlaybackStateChanged -= OnPlaybackStateChanged;
            _searchTimer.Stop();
        };
    }

    private void OnPlaybackStateChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(UpdatePlayStates);

    /// <summary>Library changed (import/remove/pack install): rebuild
    /// the pads, keeping the current search and category.</summary>
    public void RefreshSounds()
    {
        RebuildChips(); // categories may have appeared/vanished with the library
        RebuildPads();
    }

    /// <summary>Volume changed elsewhere (main board / player bar):
    /// move this slider without echoing back into the callback.</summary>
    public void RefreshVolume()
    {
        var percent = Math.Clamp(_getVolumePercent(), 0, 200);
        _syncingVolume = true;
        try { _volumeSlider.Value = percent; }
        finally { _syncingVolume = false; }
        _volumeLabel.Text = $"{percent}%";
    }

    // ------------------------------------------------------------ UI build
    private void BuildUi()
    {
        RootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header: title + pin (always-on-top) toggle + close. Draggable.
        var header = new Grid { Background = Brushes.Transparent, Margin = new Thickness(2, 0, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = "SFX Board", FontSize = 15, FontWeight = FontWeights.Bold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var caption = new TextBlock { Text = "Pop-out · keys 1–9 play the first pads", FontSize = 10.5 };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        titles.Children.Add(title);
        titles.Children.Add(caption);
        header.Children.Add(titles);

        _pinButton = new Button
        {
            Content = "Pin", Height = 30, Padding = new Thickness(12, 0, 12, 0),
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Always on top"
        };
        _pinButton.Click += (_, _) =>
        {
            Topmost = !Topmost;
            UpdatePinButton();
            _onTopmostChanged(Topmost);
        };
        UpdatePinButton();
        Grid.SetColumn(_pinButton, 1);
        header.Children.Add(_pinButton);

        var close = new Button
        {
            Content = "✕", Style = (Style)FindResource("IconButton"),
            Width = 30, Height = 30, FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "Close pop-out"
        };
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 2);
        header.Children.Add(close);

        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1) return;
            if (e.OriginalSource is DependencyObject source &&
                FindAncestor<Button>(source) is not null) return;
            try { DragMove(); } catch { /* drag raced a close/resize */ }
        };
        RootGrid.Children.Add(header);

        // Search
        var searchGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        var searchBox = new TextBox
        {
            Style = (Style)FindResource("SearchPill"),
            Height = 36, FontSize = 12.5, Padding = new Thickness(14, 0, 14, 0)
        };
        var searchHint = new TextBlock
        {
            Text = "Search sounds…", FontSize = 12,
            Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        searchHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        searchBox.TextChanged += (_, _) =>
        {
            _search = searchBox.Text.Trim();
            searchHint.Visibility = searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _searchTimer.Stop();
            _searchTimer.Start(); // debounce: one rebuild per pause in typing
        };
        searchGrid.Children.Add(searchBox);
        searchGrid.Children.Add(searchHint);
        Grid.SetRow(searchGrid, 1);
        RootGrid.Children.Add(searchGrid);

        // Category chips (rebuilt when the library changes)
        _chipsPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        RebuildChips();
        Grid.SetRow(_chipsPanel, 2);
        RootGrid.Children.Add(_chipsPanel);

        // Pads (scrollable) + empty state
        var padsHost = new Grid();
        _pads = new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _pads
        };
        padsHost.Children.Add(scroll);
        _emptyLabel = new TextBlock
        {
            Text = "No sounds here yet. Add your own mp3/wav or install an SFX pack " +
                   "from Plugins in the main window.",
            FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 6, 8, 0), Visibility = Visibility.Collapsed
        };
        _emptyLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        padsHost.Children.Add(_emptyLabel);
        Grid.SetRow(padsHost, 3);
        RootGrid.Children.Add(padsHost);

        // Footer: SFX volume + stop all
        var footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var volumeCaption = new TextBlock
        {
            Text = "SFX volume", FontSize = 11, FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        volumeCaption.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        footer.Children.Add(volumeCaption);
        _volumeSlider = new Slider
        {
            Style = (Style)FindResource("AuroraSlider"),
            Minimum = 0, Maximum = 200, Margin = new Thickness(10, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "Sound Effects volume"
        };
        _volumeSlider.ValueChanged += (_, e) =>
        {
            _volumeLabel.Text = $"{(int)e.NewValue}%";
            if (!_syncingVolume) _setVolumePercent((int)e.NewValue);
        };
        Grid.SetColumn(_volumeSlider, 1);
        footer.Children.Add(_volumeSlider);
        _volumeLabel = new TextBlock
        {
            Text = "100%", FontSize = 11, Width = 38,
            VerticalAlignment = VerticalAlignment.Center
        };
        _volumeLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Grid.SetColumn(_volumeLabel, 2);
        footer.Children.Add(_volumeLabel);
        var stopAll = new Button
        {
            Content = "Stop all", Style = (Style)FindResource("ChipButton"),
            Height = 30, Padding = new Thickness(12, 0, 12, 0), FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0)
        };
        stopAll.Click += (_, _) => _sfx.StopAll();
        Grid.SetColumn(stopAll, 3);
        footer.Children.Add(stopAll);
        Grid.SetRow(footer, 4);
        RootGrid.Children.Add(footer);
    }

    private void UpdatePinButton()
    {
        _pinButton.Style = (Style)FindResource(Topmost ? "ChipButtonSelected" : "ChipButton");
        _pinButton.ToolTip = Topmost ? "Always on top: on" : "Always on top: off";
    }

    private void RebuildChips()
    {
        var categories = SfxService.CategoriesFor(_getSounds());
        if (!categories.Contains(_category)) _category = "All";
        _chipButtons.Clear();
        _chipsPanel.Children.Clear();
        foreach (var category in categories)
        {
            var name = category;
            var chip = new Button
            {
                Content = name, Height = 28, Padding = new Thickness(11, 0, 11, 0),
                FontSize = 11.5, Margin = new Thickness(0, 0, 6, 6)
            };
            chip.Click += (_, _) =>
            {
                _category = name;
                UpdateChipStyles();
                RebuildPads();
            };
            _chipButtons[name] = chip;
            _chipsPanel.Children.Add(chip);
        }
        UpdateChipStyles();
    }

    private void UpdateChipStyles()
    {
        foreach (var (name, chip) in _chipButtons)
            chip.Style = (Style)FindResource(name == _category ? "ChipButtonSelected" : "ChipButton");
    }

    private void UpdatePadColumns()
    {
        // ~150px per pad column; the grid reflows as the window resizes.
        var columns = Math.Clamp((int)((ActualWidth - 32) / 150), 1, 4);
        if (_pads.Columns != columns) _pads.Columns = columns;
    }

    // ------------------------------------------------------------ pads
    private void RebuildPads()
    {
        _visible = _getSounds()
            .Where(s => SfxService.MatchesCategory(s, _category, _isFavourite))
            .Where(s => _search.Length == 0 ||
                        s.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
                        s.PackName.Contains(_search, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _playButtons.Clear();
        _heartButtons.Clear();
        _cards.Clear();
        _pads.Children.Clear();
        _emptyLabel.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        for (var i = 0; i < _visible.Count; i++)
        {
            var sound = _visible[i];
            var index = i;
            var panel = new StackPanel();
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var play = new Button
            {
                Content = "▶", Style = (Style)FindResource("PlayButton"),
                Width = 36, Height = 36, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Left
            };
            play.Click += (_, _) => _playToggle(sound);
            _playButtons[sound.Id] = play;
            header.Children.Add(play);
            var heart = new Button
            {
                Content = _isFavourite(sound.Id) ? "♥" : "♡",
                Style = (Style)FindResource("IconButton"),
                Width = 28, Height = 28, FontSize = 14, Padding = new Thickness(0),
                ToolTip = "Favourite"
            };
            heart.Click += (_, _) =>
            {
                _toggleFavourite(sound);
                // In the Favourites view the pad leaves/joins the list;
                // elsewhere just flip the heart in place (no rebuild).
                if (_category == "Favourites") RebuildPads();
                else heart.Content = _isFavourite(sound.Id) ? "♥" : "♡";
            };
            _heartButtons[sound.Id] = heart;
            Grid.SetColumn(heart, 1);
            header.Children.Add(heart);
            panel.Children.Add(header);

            var name = new TextBlock
            {
                Text = sound.Name, FontSize = 13, FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 7, 0, 1), TextWrapping = TextWrapping.Wrap,
                MaxHeight = 36, TextTrimming = TextTrimming.CharacterEllipsis
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            panel.Children.Add(name);
            var caption = new TextBlock
            {
                Text = $"{sound.PackName} · {sound.Category}" +
                       (index < 9 ? $" · key {index + 1}" : string.Empty),
                FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis
            };
            caption.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            panel.Children.Add(caption);

            var card = new Border
            {
                Style = (Style)FindResource("GlassCard"), Child = panel,
                Padding = new Thickness(12), CornerRadius = new CornerRadius(14),
                Margin = new Thickness(0, 0, 8, 8), Effect = null,
                Cursor = Cursors.Hand
            };
            card.MouseLeftButtonUp += (_, e) =>
            {
                // Whole pad plays, except clicks on its buttons.
                for (var node = e.OriginalSource as DependencyObject;
                     node is not null && node != card;
                     node = VisualTreeHelper.GetParent(node))
                    if (node is Button) return;
                _playToggle(sound);
            };
            _cards[sound.Id] = card;
            _pads.Children.Add(card);
        }
        UpdatePadColumns();
        UpdatePlayStates();
    }

    /// <summary>Play-state changes update buttons/card highlight only —
    /// never a full pad rebuild.</summary>
    private void UpdatePlayStates()
    {
        foreach (var (id, button) in _playButtons)
        {
            var playing = _sfx.IsPlaying(id);
            button.Content = playing ? "■" : "▶";
            button.Opacity = playing ? 0.75 : 1;
            button.ToolTip = playing ? "Stop" : "Play";
            if (_cards.TryGetValue(id, out var card))
                card.SetResourceReference(Border.BorderBrushProperty,
                    playing ? "SecondaryBrush" : "GlassStrokeBrush");
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox) return;
        if (e.Key is >= Key.D1 and <= Key.D9)
        {
            var index = e.Key - Key.D1;
            if (index < _visible.Count) _playToggle(_visible[index]);
            e.Handled = true;
        }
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
}
