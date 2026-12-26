using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using XtremePlays.App.Models;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

/// <summary>Aurora Stage shell. One window, grouped sidebar, keep-alive
/// service WebViews, Now Playing bar + floating mini pill. Panel builders
/// live in partial files per section; shared state lives here.
/// Recursion guard: _refreshing blocks event -> refresh -> event loops.</summary>
public partial class ShellWindow : Window
{
    private readonly SettingsStore _settingsStore = new();
    private readonly SfxService _sfx = new();
    private readonly DownloadService _downloads = new();
    private readonly AudioMixingRouter _router = new();
    private readonly LocalMonitorPlayer _localMonitor;
    private readonly LevelMeterService _levelMeter = new();
    private readonly AdBlockService _adBlock = new();
    private readonly MusicApiService _musicApi = new();
    private readonly UpdateService _updateService = new();
    private readonly HotkeyService _hotkeys = new();
    private AudioDeviceWatcher? _deviceWatcher;
    private AppPreferences _prefs = new();
    private bool _refreshing;
    private bool _loaded;
    private bool _closingForReal;
    private string _currentPanel = "home";
    private readonly Dictionary<string, Button> _navButtons = new();
    private readonly Dictionary<string, WebView2> _webViews = new();
    private CoreWebView2Environment? _browserEnvironment;
    private string _activeServiceId = "youtube";
    private CatalogTrack? _apiTrack;
    private (string Title, string? Artist, string Service)? _mediaSession;
    private bool _browserPlaying;
    private bool _voiceMuted;
    private bool _musicMuted;
    private bool _sharing;
    private MiniPlayerWindow? _mini;
    private System.Windows.Forms.NotifyIcon? _tray;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private NowPlayingInfo _nowPlaying = new("X-TREME PLAY'S", "Nothing playing yet", false);

    public ShellWindow()
    {
        InitializeComponent();
        _localMonitor = new LocalMonitorPlayer([_sfx, _downloads]);
        Loaded += OnLoaded;
        Closing += OnClosing;
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && _prefs.MiniPlayerEnabled) ShowMini();
        };
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        PreviewKeyDown += OnPreviewKeyDown;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastBorder.Visibility = Visibility.Collapsed; };
        _saveTimer.Tick += async (_, _) => { _saveTimer.Stop(); await SavePreferencesAsync(); };
        _pollTimer.Tick += async (_, _) =>
        {
            // Nothing on screen needs browser state while both the main
            // window and mini player are hidden (tray): skip the
            // WebView script round-trip; the next visible tick catches up.
            if (!IsVisible && _mini is not { IsVisible: true }) return;
            CheckSharingBrowserProcess();
            await PollBrowserStateAsync();
        };
        GlobalSearchBox.TextChanged += (_, _) =>
            GlobalSearchHint.Visibility = GlobalSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _downloads.PlaybackStateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateNowPlaying);
        _downloads.TrackChanged += (_, _) => Dispatcher.BeginInvoke(() => { UpdateNowPlaying(); RefreshDownloadsBadge(); });
        _downloads.LibraryChanged += (_, _) => Dispatcher.BeginInvoke(RefreshDownloadsBadge);
        _sfx.LibraryChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_currentPanel == "sfx") BuildSfxPanel();
            _sfxPopOut?.RefreshSounds();
        });
        _sfx.PlaybackStateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateNowPlaying);
        _adBlock.BlockedCountChanged += (_, _) => Dispatcher.BeginInvoke(UpdateAdBlockChip);
        _router.Faulted += (_, message) => Dispatcher.BeginInvoke(() => OnRouterFaulted(message));
        CompositionTarget.Rendering += OnRendering;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        CrashLog.Step("Shell loaded");
        var (prefs, warning) = await _settingsStore.LoadAsync();
        _prefs = prefs;
        ThemeService.Apply(_prefs, animate: false);
        Width = _prefs.WindowWidth;
        Height = _prefs.WindowHeight;
        if (_prefs.WindowLeft is { } left && _prefs.WindowTop is { } top &&
            left > -2000 && top > -2000 && left < SystemParameters.VirtualScreenWidth &&
            top < SystemParameters.VirtualScreenHeight)
        {
            Left = left; Top = top;
        }
        Topmost = _prefs.AlwaysOnTop;
        VolumeSlider.Value = _prefs.PlayerVolumePercent;
        SfxVolumeSlider.Value = _prefs.SfxVolumePercent;
        _downloads.Volume = _prefs.PlayerVolumePercent / 100f;
        _sfx.Volume = _prefs.SfxVolumePercent / 100f;
        RemoteServicesService.LoadCachedOrBundled();
        try { BuildNavigation(); } catch (Exception ex) { CrashLog.Write("BuildNavigation", ex); }
        try { BuildHomePanel(); } catch (Exception ex) { CrashLog.Write("BuildHomePanel", ex); }
        ShowPanel("home");
        NormalizeHearingPrefs();
        _localMonitor.PreferredDeviceId = _prefs.ListenOutputDeviceId;
        _levelMeter.PreferredDeviceId = _prefs.ListenOutputDeviceId;
        _localMonitor.Start();
        SetupTray();
        _hotkeys.Attach(this);
        RegisterHotkeys();
        try
        {
            _deviceWatcher = new AudioDeviceWatcher();
            _deviceWatcher.Changed += (_, _) => Dispatcher.BeginInvoke(OnAudioDevicesChanged);
        }
        catch (Exception ex) { CrashLog.Write("DeviceWatcher", ex); }
        _pollTimer.Start();
        _loaded = true;
        if (warning is not null) ShowToast(warning);
        if (_prefs.LaunchToMiniPlayer && _prefs.MiniPlayerEnabled)
        {
            ShowMini();
            Hide();
        }
        else if (_prefs.MiniPlayerEnabled && _prefs.MiniLeft is not null)
        {
            ShowMini();
        }
        RefreshSidebarMutes();
        ScheduleDeferredStartup();
        StartAuroraDrift();
        CrashLog.Step("Shell ready");
    }

    /// <summary>Non-essential startup work runs after the first render,
    /// staggered so network/disk jobs do not compete with first paint
    /// or each other on low-end PCs. Order: adblock + remote services
    /// at dispatcher idle (needed soonest), then plugin catalog /
    /// auto-update, avatar sync and the update check seconds later.
    /// Audio device scanning was already lazy (first Audio Studio
    /// open) and stays that way.</summary>
    private void ScheduleDeferredStartup()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _ = SyncRemoteServicesAsync();
            _ = EnableAdBlockIfWantedAsync();
        }, DispatcherPriority.ApplicationIdle);
        _ = DeferredStartupJobsAsync();
    }

    private async Task DeferredStartupJobsAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        if (_closingForReal) return;
        await LoadPluginCatalogAsync(autoUpdate: true);
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        if (_closingForReal) return;
        await SyncAvatarAsync();
        await Task.Delay(TimeSpan.FromSeconds(2));
        if (_closingForReal) return;
        await CheckForUpdatesAsync(quiet: true);
    }

    /// <summary>Apply the Hide-from-recording preference to the two
    /// overlay windows (SFX pop-out + mini player). Called when either
    /// window opens and live when the Settings toggle changes.
    /// Returns false if an open window could not be hidden (old
    /// Windows), so the toggle can say so honestly.</summary>
    private bool ApplyCapturePrivacy()
    {
        var ok = true;
        if (_sfxPopOut is not null)
            ok &= WindowCapturePrivacy.Apply(_sfxPopOut, _prefs.HideFromRecording);
        if (_mini is not null)
            ok &= WindowCapturePrivacy.Apply(_mini, _prefs.HideFromRecording);
        return ok;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_closingForReal && _prefs.MiniPlayerEnabled && _mini is { IsVisible: true })
        {
            e.Cancel = true;
            Hide();
            ShowToast("Still playing in the mini player. Use the tray icon to quit.");
            return;
        }
        _prefs.WindowWidth = Width;
        _prefs.WindowHeight = Height;
        _prefs.WindowLeft = Left;
        _prefs.WindowTop = Top;
        if (_mini is not null) { _prefs.MiniLeft = _mini.Left; _prefs.MiniTop = _mini.Top; }
        _ = SavePreferencesAsync();
        _pollTimer.Stop();
        CompositionTarget.Rendering -= OnRendering;
        _router.Dispose();
        _localMonitor.Dispose();
        _levelMeter.Dispose();
        _adBlock.Dispose();
        _hotkeys.Dispose();
        _deviceWatcher?.Dispose();
        _tray?.Dispose();
        _sfxPopOut?.Close();
        _mini?.Close();
        CrashLog.Step("Shell closed");
    }

    public void RestoreFromTrayOrMini()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Focus();
    }

    private void QuitForReal()
    {
        _closingForReal = true;
        Close();
    }

    private void ApplyResponsiveLayout()
    {
        // Small-window support (down to 900x600): sidebar becomes an icon
        // rail, player title narrows, visualizer hides — content never
        // clips and fonts/items never shrink.
        var narrow = ActualWidth < 1020;
        SidebarColumn.Width = new GridLength(narrow ? 76 : 216);
        PlayerTitleColumn.Width = new GridLength(ActualWidth < 1100 ? 140 : 210);
        PlayerVisualizer.Visibility = ActualWidth < 1000
            ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (key, button) in _navButtons)
        {
            if (button.Content is StackPanel row && row.Children.Count > 1 &&
                row.Children[1] is TextBlock label)
                label.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            _ = key;
        }
        foreach (var child in NavPanel.Children)
            if (child is TextBlock group)
                group.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
    }

    private void StartAuroraDrift() { /* corner glows removed: theme is full-app */ }

    // ------------------------------------------------------------ navigation
    private void BuildNavigation()
    {
        NavPanel.Children.Clear();
        _navButtons.Clear();
        AddGroup("LISTEN");
        AddNav("home", "⌂", "Home");
        AddNav("sfx", "♫", "SFX Board");
        AddGroup("SERVICES");
        foreach (var id in _prefs.PinnedServiceIds)
        {
            var service = MusicServices.ById(id);
            AddNav("service:" + id, service.Glyph, service.Name);
        }
        AddNav("services", "▦", "All Services");
        AddGroup("LIBRARY");
        AddNav("bookmarks", "⚑", "Bookmarks");
        AddNav("downloads", "↓", "Downloads", _downloads.Tracks.Count);
        AddGroup("STUDIO");
        AddNav("audio", "◉", "Audio Studio", dot: _sharing);
        AddNav("plugins", "▣", "Plugins");
        AddGroup("SYSTEM");
        AddNav("appearance", "◐", "Appearance");
        AddNav("settings", "⚙", "Settings");
        AddNav("about", "ⓘ", "About");
        UpdateNavActive();
    }

    private void AddGroup(string label) =>
        NavPanel.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("GroupLabel") });

    private void AddNav(string key, string icon, string label, int? badge = null, bool dot = false)
    {
      try { AddNavCore(key, icon, label, badge, dot); }
      catch (Exception ex) { CrashLog.Write("Nav:" + key, ex); }
    }

    private void AddNavCore(string key, string icon, string label, int? badge = null, bool dot = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (key.StartsWith("service:", StringComparison.Ordinal))
            row.Children.Add(ServiceNavIcon(key["service:".Length..]));
        else
            row.Children.Add(new TextBlock
            {
                Text = icon, Width = 26, FontSize = 13.5, TextAlignment = TextAlignment.Center,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        if (badge is > 0)
            row.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = (Brush)FindResource("GradientBrushSoft"),
                Child = new TextBlock { Text = badge.Value.ToString(), FontSize = 10.5, FontWeight = FontWeights.Bold }
            });
        if (dot)
            row.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 9, Height = 9, Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = (Brush)FindResource("SuccessBrush")
            });
        var button = new Button
        {
            Content = row, Style = (Style)FindResource("NavItem"),
            ToolTip = label
        };
        button.Click += (_, _) =>
        {
            if (key.StartsWith("service:", StringComparison.Ordinal))
                _ = OpenServiceAsync(key["service:".Length..]);
            else
                ShowPanel(key);
        };
        _navButtons[key] = button;
        NavPanel.Children.Add(button);
    }

    // Brand icon resources live in Themes/Controls.xaml (ServiceIcon*/ServiceBrush*).
    private UIElement ServiceNavIcon(string serviceId)
    {
        var (iconKey, brushKey) = serviceId switch
        {
            "youtube" => ("ServiceIconYouTube", "ServiceBrushYouTube"),
            "youtube-music" => ("ServiceIconYouTubeMusic", "ServiceBrushYouTubeMusic"),
            "spotify" => ("ServiceIconSpotify", "ServiceBrushSpotify"),
            "soundcloud" => ("ServiceIconSoundCloud", "ServiceBrushSoundCloud"),
            "bandcamp" => ("ServiceIconBandcamp", "ServiceBrushBandcamp"),
            "audius" => ("ServiceIconAudius", "ServiceBrushAudius"),
            "jamendo" => ("ServiceIconJamendo", "ServiceBrushJamendo"),
            "archive" => ("ServiceIconArchive", "ServiceBrushArchive"),
            _ => ("ServiceIconYouTube", "ServiceBrushYouTube"),
        };
        var tile = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(6),
            Background = (Brush)FindResource(brushKey),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource(iconKey),
                Fill = Brushes.White, Stretch = Stretch.Uniform, Margin = new Thickness(3.5)
            }
        };
        return new Grid { Width = 26, Children = { tile } };
    }

    private void UpdateNavActive()
    {
        foreach (var (key, button) in _navButtons)
        {
            var active = key == _currentPanel ||
                         (key == "service:" + _activeServiceId && _currentPanel == "browser");
            button.Tag = active ? "active" : null;
        }
    }

    private void RefreshDownloadsBadge()
    {
        if (_refreshing) return;
        BuildNavigation();
    }

    private static readonly Dictionary<string, (string Title, string Caption)> PanelTitles = new()
    {
        ["home"] = ("Home", "Your Music. Your Space. Your Play."),
        ["sfx"] = ("SFX Board", "Instant sounds, routed into your call"),
        ["services"] = ("All Services", "Eight music services, one stage"),
        ["browser"] = ("Service", "Official page in the embedded browser"),
        ["bookmarks"] = ("Bookmarks", "Your saved places, exportable"),
        ["downloads"] = ("Downloads", "Offline tracks on this PC"),
        ["audio"] = ("Audio Studio", "Mix music + voice into a call"),
        ["plugins"] = ("Plugins & AdBlock", "Curated, checksum-verified"),
        ["appearance"] = ("Appearance", "12 palettes, glass and glow — live"),
        ["settings"] = ("Settings", "App behaviour and data"),
        ["about"] = ("About", "X-TREME PLAY'S 3.0.6 · Aurora Stage"),
    };

    private void ShowPanel(string key)
    {
        _currentPanel = key;
        var panels = new Dictionary<string, FrameworkElement>
        {
            ["home"] = PanelHome, ["sfx"] = PanelSfx, ["services"] = PanelServices,
            ["browser"] = PanelBrowser, ["bookmarks"] = PanelBookmarks,
            ["downloads"] = PanelDownloads, ["audio"] = PanelAudio,
            ["plugins"] = PanelPlugins, ["appearance"] = PanelAppearance,
            ["settings"] = PanelSettings, ["about"] = PanelAbout
        };
        foreach (var (name, panel) in panels)
            // Browser panel is Hidden, never Collapsed: collapsing it
            // destroys the WebView2 HWNDs and pages reload on return.
            panel.Visibility = name == key ? Visibility.Visible
                : name == "browser" ? Visibility.Hidden : Visibility.Collapsed;
        ApplyServiceKeepAlive();
        if (PanelTitles.TryGetValue(key, out var title))
        {
            PageTitleText.Text = key == "browser" ? MusicServices.ById(_activeServiceId).Name : title.Title;
            PageCaptionText.Text = title.Caption;
        }
        UpdateNavActive();
        if (!_refreshing)
        {
            _refreshing = true;
            try
            {
                switch (key)
                {
                    case "home": BuildHomePanel(); break;
                    case "sfx": BuildSfxPanel(); break;
                    case "services": BuildServicesPanel(); break;
                    case "bookmarks": BuildBookmarksPanel(); break;
                    case "downloads": BuildDownloadsPanel(); break;
                    case "audio": BuildAudioPanel(); break;
                    case "plugins": BuildPluginsPanel(); break;
                    case "appearance": BuildAppearancePanel(); break;
                    case "settings": BuildSettingsPanel(); break;
                    case "about": BuildAboutPanel(); _ = SyncAvatarAsync(); break;
                }
            }
            catch (Exception ex)
            {
                CrashLog.Write("ShowPanel:" + key, ex);
                ShowToast("This section hit a problem and was logged. Please reopen it.");
            }
            finally { _refreshing = false; }
        }
        // No opacity/transform animation on the browser panel: the
        // WebView2 HWND ignores WPF transforms (airspace) and the
        // churn can force a repaint/reload.
        if (key != "browser") AnimatePanelIn(panels[key]);
        else PanelBrowser.Opacity = 1;
        CrashLog.Step($"Panel {key}");
    }

    private void AnimatePanelIn(FrameworkElement panel)
    {
        if (_prefs.ReduceMotion || !_prefs.AnimationsEnabled) { panel.Opacity = 1; return; }
        panel.RenderTransform = new TranslateTransform(0, 10);
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(260)))
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        var rise = new DoubleAnimation(10, 0, new Duration(TimeSpan.FromMilliseconds(260)))
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(fade, panel);
        Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
        Storyboard.SetTarget(rise, panel);
        Storyboard.SetTargetProperty(rise, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));
        storyboard.Children.Add(fade);
        storyboard.Children.Add(rise);
        storyboard.Begin();
    }

    // ------------------------------------------------------------ shared UI helpers
    private Border Card(UIElement child, double? width = null)
    {
        var border = new Border { Style = (Style)FindResource("GlassCard"), Child = child, Margin = new Thickness(0, 0, 0, 12) };
        if (width is not null) border.Width = width.Value;
        return border;
    }

    private TextBlock Text(string text, string style = "BodyText") =>
        new() { Text = text, Style = (Style)FindResource(style) };

    private Button Btn(string label, Action onClick, string style = "GlassButton")
    {
        var button = new Button { Content = label, Style = (Style)FindResource(style) };
        button.Click += (_, _) => onClick();
        return button;
    }

    private StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children)
        {
            if (child is FrameworkElement fe && fe.Margin == default)
                fe.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(child);
        }
        return row;
    }

    private Border Chip(string label, bool gradient = false) => new()
    {
        CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 3),
        Margin = new Thickness(0, 0, 6, 6),
        Background = (Brush)FindResource(gradient ? "GradientBrush" : "GlassRaisedBrush"),
        Child = new TextBlock
        {
            Text = label, FontSize = 10.5, FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource(gradient ? "OnGradientBrush" : "TextSecondaryBrush")
        }
    };

    private Grid SettingRow(string title, string caption, UIElement control)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labels = new StackPanel();
        labels.Children.Add(new TextBlock
        {
            Text = title, FontSize = 13, FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextBrush")
        });
        labels.Children.Add(Text(caption, "CaptionText"));
        grid.Children.Add(labels);
        Grid.SetColumn(control, 1);
        if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(control);
        return grid;
    }

    private CheckBox Toggle(bool value, Action<bool> onChanged)
    {
        var toggle = new CheckBox { Style = (Style)FindResource("ToggleSwitch"), IsChecked = value };
        toggle.Checked += (_, _) => { if (!_refreshing) onChanged(true); };
        toggle.Unchecked += (_, _) => { if (!_refreshing) onChanged(false); };
        return toggle;
    }

    public void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void ShowDialog(UIElement content)
    {
        DialogContent.Children.Clear();
        DialogContent.Children.Add(content);
        DialogOverlay.Visibility = Visibility.Visible;
        // WebView2 is an HWND host: it always paints above WPF content
        // in the same window (airspace), so a dialog opened from the
        // browser panel (e.g. Bookmark) was hidden behind the page and
        // its buttons unreachable. Hide the service views while the
        // dialog is up — Hidden keeps the HWND/page alive (keep-alive
        // design), so playback continues and nothing reloads.
        foreach (var view in _webViews.Values)
            view.Visibility = Visibility.Hidden;
    }

    private void CloseDialog()
    {
        DialogOverlay.Visibility = Visibility.Collapsed;
        ApplyServiceKeepAlive(); // restore the active service view
    }

    private void ConfirmDialog(string title, string body, string confirmLabel, Action onConfirm, bool danger = false)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text(title, "SectionTitle"));
        panel.Children.Add(Text(body));
        var buttons = Row(
            Btn("Cancel", CloseDialog),
            Btn(confirmLabel, () => { CloseDialog(); onConfirm(); }, danger ? "DangerButton" : "PrimaryButton"));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 20, 0, 0);
        panel.Children.Add(buttons);
        ShowDialog(panel);
    }

    private async Task SavePreferencesAsync()
    {
        try { await _settingsStore.SaveAsync(_prefs); }
        catch (Exception ex) { CrashLog.Write("SettingsSave", ex); }
    }

    private void QueueSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var typing = Keyboard.FocusedElement is TextBox;
        if (e.Key == Key.K && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            GlobalSearchBox.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.L && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && _currentPanel == "browser")
        {
            AddressBox.Focus();
            AddressBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && _currentPanel == "browser")
        {
            ActiveWebView()?.CoreWebView2?.Reload();
            e.Handled = true;
        }
        else if (e.Key == Key.Space && !typing && Keyboard.FocusedElement is not Button)
        {
            TogglePlayPause();
            e.Handled = true;
        }
        else if (!typing && _currentPanel == "sfx" && e.Key is >= Key.D1 and <= Key.D9)
        {
            var index = e.Key - Key.D1;
            var sounds = VisibleSfxSounds();
            if (index < sounds.Count) PlaySfx(sounds[index]);
            e.Handled = true;
        }
    }

    private async void GlobalSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var query = GlobalSearchBox.Text.Trim();
        if (query.Length == 0) return;
        // Hybrid API search first (Audius), else open YouTube Music search page.
        ShowPanel("services");
        await RunHybridSearchAsync("audius", query);
    }

    private void SetupTray()
    {
        try
        {
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Text = "X-TREME PLAY'S",
                Visible = true,
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(
                    Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty)
            };
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Play / Pause", null, (_, _) => Dispatcher.BeginInvoke(TogglePlayPause));
            menu.Items.Add("Next", null, (_, _) => Dispatcher.BeginInvoke(() => StepTrack(+1)));
            menu.Items.Add("Show window", null, (_, _) => Dispatcher.BeginInvoke(RestoreFromTrayOrMini));
            menu.Items.Add("Mini player on/off", null, (_, _) => Dispatcher.BeginInvoke(ToggleMini));
            menu.Items.Add("Quit", null, (_, _) => Dispatcher.BeginInvoke(QuitForReal));
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(RestoreFromTrayOrMini);
        }
        catch (Exception ex) { CrashLog.Write("Tray", ex); }
    }

    // Fresh developer photo from the website, at startup and on every About
    // open. The service fetches cache-busted, validates/decodes, and only
    // then replaces the cache file; on any failure it returns null and the
    // cached/bundled photo stays. The About image is updated in place —
    // rebuilding the panel reset scroll and, via WPF's URI image cache,
    // kept showing the stale photo anyway.
    // All-Services list beyond the fixed three is remote-controlled from
    // GitHub (plugins/services.json). Sync on launch; if the list
    // changed, rebuild navigation and any visible service panels.
    private async Task SyncRemoteServicesAsync()
    {
        if (!await RemoteServicesService.SyncAsync()) return;
        Dispatcher.BeginInvoke(() =>
        {
            BuildNavigation();
            if (_currentPanel == "home") BuildHomePanel();
            if (_currentPanel == "services") BuildServicesPanel();
        });
    }

    private async Task SyncAvatarAsync()
    {
        var fresh = await DeveloperPhotoService.SyncAsync();
        if (fresh is null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_aboutAvatarImage is not null)
            {
                _aboutAvatarImage.Source = fresh;
                _aboutAvatarImage.InvalidateVisual();
                CrashLog.Step("Developer photo sync: About photo swapped to fresh website photo");
            }
        });
    }

    /// <summary>Bitmap decoded near its display size (about 2x for
    /// high-DPI) instead of full resolution — artwork/logo sources are
    /// often 512px+ shown in 40–56px tiles.</summary>
    internal static System.Windows.Media.Imaging.BitmapImage DecodeSizedImage(string uri, int decodePixelWidth)
    {
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(uri);
        image.DecodePixelWidth = decodePixelWidth;
        image.EndInit();
        return image;
    }

    internal static void OpenExternal(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { CrashLog.Write("OpenExternal", ex); }
    }
}
