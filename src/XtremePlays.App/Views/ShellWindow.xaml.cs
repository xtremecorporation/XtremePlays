using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using Velopack;
using XtremePlays.App.Models;
using XtremePlays.App.Themes;
using System.Windows.Media.Imaging;
using XtremePlays.App.Services;
using XtremePlays.App.Views;

namespace XtremePlays.App.Views;

public partial class ShellWindow : Window
{
    private const string RuntimeDownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";
    private const string BookmarkBackupFormat = "XtremePlays.Bookmarks";
    private const int WindowMessageHotKey = 0x0312;
    private const int VoiceMuteHotkeyId = 0x584D;
    private const int MusicMuteHotkeyId = 0x5855;
    private const uint HotkeyModifierAlt = 0x0001;
    private const uint HotkeyModifierControl = 0x0002;
    private const uint HotkeyModifierShift = 0x0004;
    private const uint HotkeyModifierWindows = 0x0008;
    private const uint HotkeyModifierNoRepeat = 0x4000;
    private readonly SettingsStore _settingsStore = new();
    private readonly UpdateService _updateService = new();
    private readonly AudioMixingRouter _audioMixingRouter = new();
    private readonly AdBlockService _adBlockService = new();
    private readonly SfxService _sfxService = new();
    private readonly DownloadService _downloadService = new();
    private readonly LocalMonitorPlayer _localMonitor = new();
    private MiniPlayerWindow? _miniPlayer;
    private readonly DispatcherTimer _audioMeterTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly ObservableCollection<Bookmark> _bookmarks = [];
    private readonly ObservableCollection<BrowserExtensionItem> _browserExtensions = [];
    private AppPreferences _preferences = new();
    private PluginStoreWindow? _pluginStoreWindow;
    private bool _settingsLoaded;
    private bool _browserAvailable;
    private bool _extensionSupportAvailable;
    private bool _isFinishingClose;
    private bool _compactMode;
    private bool _topmostBeforeCompact;
    private bool _voiceMuted;
    private bool _musicMuted;
    private bool _voiceHotkeyRegistered;
    private bool _musicHotkeyRegistered;
    private bool _updatePromptShown;
    private bool _isUpdateDownloadActive;
    private bool _isUpdateCheckActive;
    private UpdateInfo? _availableUpdate;
    private bool _adBlockFilterRegistered;
    private long _blockedAdRequestCount;
    private string? _hotkeyCaptureTarget;
    private string? _pendingTopLevelNavigationUrl;
    private HwndSource? _windowSource;
    private double _normalWidth;
    private double _normalHeight;

    public ShellWindow()
    {
        InitializeComponent();
        GoogleSignInButton.Content = "Account";
        System.Windows.Automation.AutomationProperties.SetName(GoogleSignInButton, "Open Google account sign-in in the app browser");
        AboutVersionText.Text = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3) ?? "2.0.0"} · X-TREME CORPORATION";
        BookmarkList.ItemsSource = _bookmarks;
        QuickBookmarkSelector.ItemsSource = _bookmarks;
        BrowserExtensionList.ItemsSource = _browserExtensions;
        HomeSavedLinksList.ItemsSource = _bookmarks;
        _audioMeterTimer.Tick += AudioMeterTimer_Tick;
        DownloadProgressHub.Changed += TransferProgressChanged;
        PreviewKeyDown += ShellWindow_PreviewKeyDown;
        StateChanged += ShellWindow_StateChanged;
        _audioMixingRouter.ExtraSampleSource = ReadExtraSamples;
        _localMonitor.SampleSource = ReadExtraSamples;
        _sfxService.LibraryChanged += (_, _) => Dispatcher.Invoke(RefreshSfxList);
        _downloadService.LibraryChanged += (_, _) => Dispatcher.Invoke(RefreshDownloadsList);
        _downloadService.DownloadProgress += (_, args) => Dispatcher.Invoke(() =>
            DownloadsStatusText.Text = args.IsConverting ? "Converting to audio…" :
                args.Percent >= 0 ? $"Downloading… {args.Percent:0}%" : "Downloading…");
        PaletteSelector.ItemsSource = ThemeManager.Palettes;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AppPaths.Initialize(Environment.GetCommandLineArgs());
        var (preferences, warning) = await _settingsStore.LoadAsync();
        _preferences = preferences;
        _bookmarks.Clear();
        foreach (var bookmark in _preferences.Bookmarks)
        {
            _bookmarks.Add(bookmark);
        }

        _normalWidth = _preferences.WindowWidth;
        _normalHeight = _preferences.WindowHeight;
        Width = _normalWidth;
        Height = _normalHeight;
        if (IsValidRestorePosition(_preferences.WindowLeft, _preferences.WindowTop))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = _preferences.WindowLeft!.Value;
            Top = _preferences.WindowTop!.Value;
        }

        DarkThemeCheckBox.IsChecked = _preferences.DarkTheme;
        AlwaysOnTopCheckBox.IsChecked = _preferences.AlwaysOnTop;
        AdBlockingCheckBox.IsChecked = _preferences.AdBlockingEnabled;
        VoiceGainSlider.Value = _preferences.VoiceVolumePercent;
        MusicGainSlider.Value = _preferences.MusicVolumePercent;
        MasterGainSlider.Value = _preferences.MasterVolumePercent;
        UpdateMixerGainLabels();
        Topmost = _preferences.AlwaysOnTop;
        DataLocationText.Text = AppPaths.IsPortable
            ? $"Portable data folder: {AppPaths.DataDirectory}"
            : $"Private local data folder: {AppPaths.DataDirectory}";
        AnimationsCheckBox.IsChecked = _preferences.AnimationsEnabled;
        MiniPlayerCheckBox.IsChecked = _preferences.MiniPlayerEnabled;
        GlowSlider.Value = Math.Clamp(_preferences.GlowIntensity, 0, 1) * 100;
        SfxVolumeSlider.Value = Math.Clamp(_preferences.SfxVolumePercent, 0, 200);
        _sfxService.Volume = (float)(_preferences.SfxVolumePercent / 100.0);
        PaletteSelector.SelectedItem = ThemeManager.Palettes.FirstOrDefault(item => item.Id == _preferences.ThemePaletteId)
            ?? ThemeManager.Palettes[0];
        _settingsLoaded = true;
        ApplyTheme(_preferences.DarkTheme);
        RefreshSfxList();
        RefreshDownloadsList();
        _ = SyncDeveloperAvatarAsync();
        UpdateQuickAudioDeviceButton();
        InitializeMuteHotkeys();
        UpdateMuteButtons();
        if (warning is not null)
        {
            SetStatus(warning, isError: true);
        }

        await MigrateLegacyMusicDataAsync();
        await InitializeBrowserAsync();
        StartUpdateCheckOnLaunch();
        _ = AutoUpdatePluginsAsync();
    }


    private async Task AutoUpdatePluginsAsync()
    {
        // Velopack-style plugin updates: check the live GitHub catalog in the
        // background and update installed SFX packs, tools and the native
        // engine. Browser extensions keep their permission review in Plugins.
        try
        {
            var catalog = await PluginCatalogService.LoadAsync();
            var installed = PluginPackageInstaller.GetInstalledPlugins();
            foreach (var entry in catalog.Plugins)
            {
                if (entry.PendingAsset || entry.Type == "browser-extension") continue;
                if (!installed.TryGetValue(entry.Id, out var record)) continue;
                if (string.Equals(record.Version, entry.Version, StringComparison.Ordinal)) continue;
                var profile = _browserAvailable && _extensionSupportAvailable ? Browser.CoreWebView2.Profile : null;
                await PluginPackageInstaller.InstallAsync(entry, profile, null, null, null);
                SetStatus($"{entry.Name} updated to {entry.Version}.");
                if (entry.Type == "native-adblock" && _preferences.AdBlockingEnabled)
                    await EnableAdBlockingAsync(savePreference: false);
                if (entry.Type == "sfx-pack") { _sfxService.Refresh(); RefreshSfxList(); }
                if (entry.Type == "tool") RefreshDownloadsList();
            }
        }
        catch { /* Plugin auto-update is best-effort; the old version keeps working. */ }
    }

    private void StartUpdateCheckOnLaunch() => _ = CheckAndInstallAvailableUpdateAsync();

    private async Task CheckAndInstallAvailableUpdateAsync()
    {
        try
        {
            _isUpdateDownloadActive = true;
            TransferPanel.Visibility = Visibility.Visible;
            TransferTitleText.Text = "Checking for app updates…";
            TransferDetailText.Text = "The current version stays open while the update is checked.";
            TransferProgressBar.IsIndeterminate = true;
            TransferPercentText.Text = string.Empty;

            var progress = new Progress<int>(percent =>
            {
                if (_isFinishingClose) return;
                TransferProgressBar.IsIndeterminate = false;
                TransferProgressBar.Value = Math.Clamp(percent, 0, 100);
                TransferPercentText.Text = $"{Math.Clamp(percent, 0, 100)}%";
                TransferTitleText.Text = "Downloading app update…";
                TransferDetailText.Text = "You can keep using X-TREME PLAY'S while it downloads.";
            });
            var availableUpdate = await _updateService.CheckForUpdatesAsync();
            if (_isFinishingClose) return;
            if (availableUpdate is null)
            {
                _isUpdateDownloadActive = false;
                TransferPanel.Visibility = Visibility.Collapsed;
                return;
            }

            ShowAvailableUpdate(availableUpdate);
            var update = await _updateService.DownloadUpdateAsync(availableUpdate, progress);
            if (_isFinishingClose) return;

            TransferProgressBar.IsIndeterminate = false;
            TransferProgressBar.Value = 100;
            TransferPercentText.Text = "Ready";
            TransferTitleText.Text = $"Version {update.Version} is ready";
            TransferDetailText.Text = "Choose when to restart and install the update.";
            SetStatus($"Version {update.Version} downloaded. Choose when to install it.");
            AboutUpdateVersionButton.Content = $"Version {update.Version} ready · Install";
            AboutUpdateStatusText.Text = $"Version {update.Version} downloaded. Choose when to install it.";
            _isUpdateDownloadActive = false;

            if (_updatePromptShown) return;
            _updatePromptShown = true;
            await PromptToInstallDownloadedUpdateAsync(update);
        }
        catch (Exception exception)
        {
            _isFinishingClose = false;
            _isUpdateDownloadActive = false;
            TransferPanel.Visibility = Visibility.Collapsed;
            SetStatus($"Could not check or apply updates: {exception.Message}. The app will retry next time.", isError: true);
        }
    }

    private void ShowAvailableUpdate(UpdateInfo update)
    {
        _availableUpdate = update;
        AboutUpdateVersionButton.Content = $"Version {update.TargetFullRelease.Version} available · Download";
        AboutUpdateVersionButton.Visibility = Visibility.Visible;
    }

    private async void CheckForUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdateCheckActive || _isUpdateDownloadActive)
        {
            AboutUpdateStatusText.Text = "An update check or download is already in progress.";
            return;
        }
        if (AppPaths.IsPortable)
        {
            AboutUpdateStatusText.Text = "Portable builds do not update themselves. Download the latest Full Setup from GitHub Releases to update.";
            return;
        }

        _isUpdateCheckActive = true;
        AboutCheckForUpdatesButton.IsEnabled = false;
        AboutUpdateStatusText.Text = "Checking for updates…";
        try
        {
            var update = await _updateService.CheckForUpdatesAsync();
            if (_isFinishingClose) return;
            if (update is null)
            {
                _availableUpdate = null;
                AboutUpdateVersionButton.Visibility = Visibility.Collapsed;
                AboutUpdateStatusText.Text = "You're up to date. Updates are also checked automatically when the app opens.";
                return;
            }

            ShowAvailableUpdate(update);
            AboutUpdateStatusText.Text = $"Version {update.TargetFullRelease.Version} is available. Choose Download to get it now.";
        }
        catch (Exception exception)
        {
            AboutUpdateStatusText.Text = $"Could not check for updates: {exception.Message}. Try again later.";
        }
        finally
        {
            _isUpdateCheckActive = false;
            AboutCheckForUpdatesButton.IsEnabled = true;
        }
    }

    private async void InstallAvailableUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null || _isUpdateCheckActive || _isUpdateDownloadActive) return;
        if (AppPaths.IsPortable)
        {
            AboutUpdateStatusText.Text = "Portable builds do not update themselves. Download the latest Full Setup from GitHub Releases to update.";
            return;
        }

        var availableUpdate = _availableUpdate;
        _isUpdateCheckActive = true;
        _isUpdateDownloadActive = true;
        AboutCheckForUpdatesButton.IsEnabled = false;
        AboutUpdateVersionButton.IsEnabled = false;
        TransferPanel.Visibility = Visibility.Visible;
        TransferTitleText.Text = "Downloading app update…";
        TransferDetailText.Text = "You can keep using X-TREME PLAY'S while it downloads.";
        TransferProgressBar.IsIndeterminate = true;
        TransferPercentText.Text = string.Empty;
        AboutUpdateStatusText.Text = $"Downloading version {availableUpdate.TargetFullRelease.Version}…";

        var progress = new Progress<int>(percent =>
        {
            if (_isFinishingClose) return;
            TransferProgressBar.IsIndeterminate = false;
            TransferProgressBar.Value = Math.Clamp(percent, 0, 100);
            TransferPercentText.Text = $"{Math.Clamp(percent, 0, 100)}%";
            AboutUpdateStatusText.Text = $"Downloading version {availableUpdate.TargetFullRelease.Version}… {Math.Clamp(percent, 0, 100)}%";
        });

        try
        {
            var update = await _updateService.DownloadUpdateAsync(availableUpdate, progress);
            if (_isFinishingClose) return;

            TransferProgressBar.IsIndeterminate = false;
            TransferProgressBar.Value = 100;
            TransferPercentText.Text = "Ready";
            TransferTitleText.Text = $"Version {update.Version} is ready";
            TransferDetailText.Text = "Choose when to restart and install the update.";
            SetStatus($"Version {update.Version} downloaded. Choose when to install it.");
            AboutUpdateVersionButton.Content = $"Version {update.Version} ready · Install";
            AboutUpdateStatusText.Text = $"Version {update.Version} downloaded. Choose when to install it.";
            _isUpdateDownloadActive = false;

            _updatePromptShown = true;
            await PromptToInstallDownloadedUpdateAsync(update);
        }
        catch (Exception exception)
        {
            _isFinishingClose = false;
            _isUpdateDownloadActive = false;
            TransferPanel.Visibility = Visibility.Collapsed;
            AboutUpdateStatusText.Text = $"Could not download the update: {exception.Message}. Try again later.";
            SetStatus($"Could not download the update: {exception.Message}.", isError: true);
        }
        finally
        {
            _isUpdateCheckActive = false;
            AboutCheckForUpdatesButton.IsEnabled = true;
            AboutUpdateVersionButton.IsEnabled = true;
        }
    }

    private async Task PromptToInstallDownloadedUpdateAsync(VelopackAsset update)
    {
        var prompt = new UpdateReadyWindow(update.Version.ToString()) { Owner = this };
        if (prompt.ShowDialog() != true)
        {
            TransferTitleText.Text = $"Update {update.Version} is ready";
            TransferDetailText.Text = "It will install automatically the next time you open X-TREME PLAY'S.";
            SetStatus($"Update {update.Version} is saved. It will install the next time you open the app.");
            AboutUpdateStatusText.Text = $"Update {update.Version} is saved. It will install automatically the next time you open X-TREME PLAY'S.";
            return;
        }

        if (!_compactMode)
        {
            _preferences.WindowWidth = Width;
            _preferences.WindowHeight = Height;
            _preferences.WindowLeft = Left;
            _preferences.WindowTop = Top;
        }
        else
        {
            _preferences.WindowWidth = _normalWidth;
            _preferences.WindowHeight = _normalHeight;
            _preferences.AlwaysOnTop = _topmostBeforeCompact;
        }

        if (Browser.Source is not null) _preferences.LastUrl = Browser.Source.ToString();
        _preferences.Bookmarks = _bookmarks.Select(bookmark => new Bookmark { Title = bookmark.Title, Url = bookmark.Url }).ToList();
        if (!await SavePreferencesSafelyAsync()) return;

        _audioMeterTimer.Stop();
        _audioMixingRouter.Stop();
        _isFinishingClose = true;
        await Task.Delay(500);
        _updateService.ApplyUpdatesAndRestart(update);
    }

    private void TransferProgressChanged(DownloadProgressUpdate? update)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => TransferProgressChanged(update));
            return;
        }

        if (_isUpdateDownloadActive) return;
        if (update is null)
        {
            TransferPanel.Visibility = Visibility.Collapsed;
            return;
        }

        TransferPanel.Visibility = Visibility.Visible;
        TransferTitleText.Text = update.Title;
        TransferDetailText.Text = update.Detail;
        TransferProgressBar.IsIndeterminate = update.Percent is null;
        if (update.Percent is { } percent)
        {
            TransferProgressBar.Value = percent;
            TransferPercentText.Text = $"{percent}%";
        }
        else
        {
            TransferPercentText.Text = string.Empty;
        }
    }

    private async Task InitializeBrowserAsync()
    {
        try
        {
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
            CoreWebView2Environment environment;
            try
            {
                var options = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true };
                environment = await CoreWebView2Environment.CreateAsync(null, AppPaths.BrowserUserDataDirectory, options);
                _extensionSupportAvailable = true;
            }
            catch
            {
                // Keep the existing browser usable if this WebView2 Runtime cannot enable extensions.
                environment = await CoreWebView2Environment.CreateAsync(null, AppPaths.BrowserUserDataDirectory);
                _extensionSupportAvailable = false;
            }

            await Browser.EnsureCoreWebView2Async(environment);
            Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
            Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            Browser.CoreWebView2.NavigationStarting += Browser_NavigationStarting;
            Browser.CoreWebView2.NavigationCompleted += Browser_NavigationCompleted;
            Browser.CoreWebView2.SourceChanged += Browser_SourceChanged;
            Browser.CoreWebView2.NewWindowRequested += Browser_NewWindowRequested;
            Browser.CoreWebView2.ProcessFailed += Browser_ProcessFailed;
            _browserAvailable = true;
            BrowserUnavailablePanel.Visibility = Visibility.Collapsed;
            Browser.Visibility = Visibility.Visible;
            AppStatusBadge.Text = "Loading plugins";
            var migrationNotices = (_extensionSupportAvailable ? await UnwantedBrowserExtensionCleanup.RemoveAsync(Browser.CoreWebView2.Profile) : Array.Empty<string>()).Concat(await BundledBrowserExtensionService.RemoveLegacyDefaultsAsync(Browser.CoreWebView2.Profile)).ToArray();
            if (_preferences.AdBlockingEnabled)
            {
                await EnableAdBlockingAsync(savePreference: false);
            }
            else
            {
                UpdateAdBlockStatusText();
            }
            var readyMessage = _adBlockService.IsEnabled
                ? "Ready. Optional ad filtering is on for new browser requests."
                : "Ready. Choose a music service to begin.";
            if (migrationNotices.Length > 0)
                readyMessage += " Earlier default extensions could not all be removed; review them in Plugins.";
            SetStatus(readyMessage);
            AppStatusBadge.Text = "Browser ready";
            UpdateNavigationButtons();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowBrowserUnavailable("Microsoft Edge WebView2 Runtime was not found. Install the free Evergreen Runtime, then reopen X-TREME PLAY'S.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or COMException)
        {
            ShowBrowserUnavailable($"The embedded browser could not start ({exception.Message}). Check that this folder is writable and WebView2 Runtime is installed.");
        }
        catch (Exception exception)
        {
            ShowBrowserUnavailable($"The embedded browser could not start. {exception.Message}");
        }
    }

    private void ShowBrowserUnavailable(string message)
    {
        _browserAvailable = false;
        BrowserErrorText.Text = message;
        Browser.Visibility = Visibility.Collapsed;
        BrowserUnavailablePanel.Visibility = Visibility.Visible;
        AppStatusBadge.Text = "Browser unavailable";
        SetStatus("Install WebView2 Runtime to browse music services.", isError: true);
    }

    private void NavigationItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string destination }) return;

        switch (destination)
        {
            case "Home": ShowPanel(HomePanel); SetStatus("Home"); break;
            case "YouTube": NavigateToService("YouTube", "https://www.youtube.com/"); break;
            case "YouTube Music": NavigateToService("YouTube Music", "https://music.youtube.com/"); break;
            case "Spotify": NavigateToService("Spotify", "https://open.spotify.com/"); break;
            case "Bookmarks": ShowPanel(BookmarksPanel); SetStatus("Bookmarks"); break;
            case "SFX": _sfxService.Refresh(); RefreshSfxList(); ShowPanel(SfxPanel); SetStatus("SFX"); break;
            case "Downloads": RefreshDownloadsList(); ShowPanel(DownloadsPanel); SetStatus("Downloads"); break;
            case "Appearance": ShowPanel(AppearancePanel); SetStatus("Appearance"); break;
            case "Plugins": ShowPluginStore(); break;
            case "Audio Sharing":
                ShowPanel(AudioPanel);
                _ = RefreshAudioDevicesAsync();
                break;
            case "Settings": ShowPanel(SettingsPanel); SetStatus("Settings"); break;
            case "About": ShowPanel(AboutPanel); SetStatus("About X-TREME PLAY'S"); break;
        }
    }

    private void GoogleSignIn_Click(object sender, RoutedEventArgs e)
    {
        if (!_browserAvailable)
        {
            SetStatus("Start the embedded browser before opening Google sign-in.", isError: true);
            return;
        }

        NavigateTo("https://accounts.google.com/");
        SetStatus("Google opened in X-TREME PLAY'S browser profile. Google may block account sign-in in embedded browsers.");
    }

    private async void QuickAudioDevices_Click(object sender, RoutedEventArgs e)
    {
        var wasSharing = _audioMixingRouter.IsRunning;
        if (wasSharing)
        {
            _audioMeterTimer.Stop();
            _audioMixingRouter.Stop();
        }

        try
        {
            var endpoints = await AudioEndpointDiscovery.DiscoverAsync();
            var microphones = endpoints.Where(endpoint => endpoint.Direction == "Capture").ToArray();
            var outputs = endpoints.Where(endpoint => endpoint.Direction == "Render" && !IsVirtualAudioOutput(endpoint)).ToArray();
            if (microphones.Length == 0)
            {
                SetStatus("Windows did not find an active microphone.", isError: true);
                return;
            }

            var selectedMicrophones = _preferences.SelectedMicrophoneIds.Count > 0
                ? _preferences.SelectedMicrophoneIds
                : _preferences.SelectedMicrophoneId is { } savedMicrophone ? [savedMicrophone] : [];
            if (selectedMicrophones.Count == 0 && AudioEndpointDiscovery.GetDefaultEndpointId(DataFlow.Capture, Role.Communications) is { } defaultMicrophone)
                selectedMicrophones = [defaultMicrophone];

            var selectedOutputs = _preferences.MonitorOutputIds;
            if (selectedOutputs.Count == 0 && AudioEndpointDiscovery.GetDefaultEndpointId(DataFlow.Render, Role.Multimedia) is { } defaultOutput
                && outputs.Any(endpoint => string.Equals(endpoint.Id, defaultOutput, StringComparison.Ordinal)))
                selectedOutputs = [defaultOutput];

            var dialog = new AudioDevicePickerWindow(microphones, outputs, selectedMicrophones, selectedOutputs) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                var previousMicrophones = _preferences.SelectedMicrophoneIds.ToList();
                var previousMonitorOutputs = _preferences.MonitorOutputIds.ToList();
                _preferences.SelectedMicrophoneIds = dialog.SelectedMicrophoneIds.ToList();
                _preferences.SelectedMicrophoneId = _preferences.SelectedMicrophoneIds.FirstOrDefault();
                _preferences.MonitorOutputIds = dialog.SelectedOutputIds.ToList();
                if (!await SavePreferencesSafelyAsync())
                {
                    _preferences.SelectedMicrophoneIds = previousMicrophones;
                    _preferences.SelectedMicrophoneId = previousMicrophones.FirstOrDefault();
                    _preferences.MonitorOutputIds = previousMonitorOutputs;
                }
                else
                {
                    SetStatus($"Saved {dialog.SelectedMicrophoneIds.Count} microphone(s) and {dialog.SelectedOutputIds.Count} listening output(s).");
                }
            }

            await RefreshAudioDevicesAsync();
            UpdateQuickAudioDeviceButton();
        }
        catch (Exception exception)
        {
            SetStatus($"Could not open audio devices: {exception.Message}", isError: true);
        }
        finally
        {
            if (wasSharing && !_isFinishingClose)
                await RestartAudioSharingAsync();
        }
    }

    private void OpenSavedLink_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not Bookmark bookmark) return;
        NavigateTo(bookmark.Url);
        SetStatus($"Opening {bookmark.Title} on {bookmark.ProviderLabel}.");
    }

    private void AddLibraryLink_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BookmarkDialog(itemLabel: "music link") { Owner = this };
        if (dialog.ShowDialog() == true) AddBookmark(dialog.Result);
    }

    private async Task MigrateLegacyMusicDataAsync()
    {
        var cacheFile = AppPaths.MusicLibraryCacheFile;
        var tokenFile = AppPaths.MusicTokensFile;
        var imported = new List<Bookmark>();
        var keepCacheForLater = false;
        try
        {
            var info = new FileInfo(cacheFile);
            if (info.Exists && info.Length > 5 * 1024 * 1024)
            {
                SetStatus("Old music cache is larger than the safe import limit; it was kept unchanged.", isError: true);
                return;
            }
            if (info.Exists && info.Length is > 0 and <= 5 * 1024 * 1024)
            {
                var legacyTracks = JsonSerializer.Deserialize<List<MusicLibraryTrack>>(await File.ReadAllBytesAsync(cacheFile)) ?? [];
                foreach (var track in legacyTracks)
                {
                    if (track is null) continue;
                    var title = SettingsStore.SanitizeTitle(track.Title);
                    var url = SettingsStore.NormalizeWebUrl(track.Url);
                    if (title.Length == 0 || url is null || _bookmarks.Any(item => string.Equals(item.Url, url, StringComparison.OrdinalIgnoreCase)) || imported.Any(item => string.Equals(item.Url, url, StringComparison.OrdinalIgnoreCase))) continue;
                    if (_bookmarks.Count + imported.Count >= 100)
                    {
                        keepCacheForLater = true;
                        continue;
                    }
                    var artist = SettingsStore.SanitizeTitle(track.Artist);
                    if (!string.IsNullOrWhiteSpace(artist) && title.Length < 55) title = SettingsStore.SanitizeTitle($"{title} · {artist}");
                    imported.Add(new Bookmark { Title = title, Url = url });
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            SetStatus("Old synced music links could not be imported. Your bookmarks and browser sign-ins are safe.", isError: true);
            return;
        }

        foreach (var bookmark in imported) _bookmarks.Add(bookmark);
        if (imported.Count > 0)
        {
            var previousBookmarks = _preferences.Bookmarks;
            _preferences.Bookmarks = _bookmarks.Select(bookmark => new Bookmark { Title = bookmark.Title, Url = bookmark.Url }).ToList();
            if (!await SavePreferencesSafelyAsync())
            {
                foreach (var bookmark in imported) _bookmarks.Remove(bookmark);
                _preferences.Bookmarks = previousBookmarks;
                return;
            }
        }

        try
        {
            if (File.Exists(tokenFile)) File.Delete(tokenFile);
            if (!keepCacheForLater && File.Exists(cacheFile)) File.Delete(cacheFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetStatus("Old account-sync data could not be fully removed. Website sign-ins and saved links still work.", isError: true);
        }

        if (keepCacheForLater)
            SetStatus($"Moved {imported.Count} old link(s). Some remain cached until you have room in your bookmarks.");
        else if (imported.Count > 0)
            SetStatus($"Moved {imported.Count} old music link(s) into your local library.");
    }

    private void ShowPanel(UIElement panel)
    {
        if (_compactMode) ExitCompactMode();
        HomePanel.Visibility = Visibility.Collapsed;
        BrowserPanel.Visibility = Visibility.Collapsed;
        BookmarksPanel.Visibility = Visibility.Collapsed;
        AudioPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;
        AboutPanel.Visibility = Visibility.Collapsed;
        ExtensionsPanel.Visibility = Visibility.Collapsed;
        AppearancePanel.Visibility = Visibility.Collapsed;
        SfxPanel.Visibility = Visibility.Collapsed;
        DownloadsPanel.Visibility = Visibility.Collapsed;
        panel.Visibility = Visibility.Visible;
    }

    private async Task ShowExtensionsPanelAsync()
    {
        ShowPanel(ExtensionsPanel);
        await RefreshBrowserExtensionsAsync();
        SetStatus("Browser extensions");
    }

    private void ShowPluginStore(string? initialCategory = null)
    {
        if (_pluginStoreWindow is { IsVisible: true })
        {
            _pluginStoreWindow.Activate();
            return;
        }

        var profile = _browserAvailable && _extensionSupportAvailable ? Browser.CoreWebView2.Profile : null;
        var window = new PluginStoreWindow(
            profile,
            async () =>
            {
                DisableAdBlocking();
                _preferences.AdBlockingEnabled = false;
                AdBlockingCheckBox.IsChecked = false;
                UpdateAdBlockStatusText();
                await SavePreferencesSafelyAsync();
            },
            () => { _sfxService.Refresh(); RefreshSfxList(); RefreshDownloadsList(); _ = RefreshBrowserExtensionsAsync(); },
            initialCategory)
        {
            Owner = this
        };
        _pluginStoreWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_pluginStoreWindow, window)) _pluginStoreWindow = null;
        };
        window.Show();
        SetStatus("Plugins");
    }

    private async Task RefreshBrowserExtensionsAsync()
    {
        _browserExtensions.Clear();
        UpdateBrowserExtensionControls();

        if (!_browserAvailable)
        {
            ExtensionManagerStatusText.Text = "Browser extensions are unavailable until WebView2 starts.";
            return;
        }

        if (!_extensionSupportAvailable)
        {
            ExtensionManagerStatusText.Text = "This WebView2 Runtime could not enable extension support. The browser and other app features are still available.";
            return;
        }

        try
        {
            var installed = await Browser.CoreWebView2.Profile.GetBrowserExtensionsAsync();
            foreach (var extension in installed
                         .OrderByDescending(item => BrowserExtensionPreferences.IsPinned(item.Id))
                         .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
                _browserExtensions.Add(new BrowserExtensionItem(extension));

            ExtensionManagerStatusText.Text = installed.Count == 0
                ? "No extensions are installed in X-TREME PLAY'S yet."
                : $"{installed.Count} extension(s) installed. Some Chrome extensions or toolbar popups may not be supported by WebView2.";
        }
        catch (Exception exception)
        {
            _extensionSupportAvailable = false;
            ExtensionManagerStatusText.Text = $"Could not read extensions from this WebView2 Runtime: {exception.Message}";
        }

        UpdateBrowserExtensionControls();
    }

    private void UpdateBrowserExtensionControls()
    {
        RestoreBundledExtensionsButton.IsEnabled = _browserAvailable && _extensionSupportAvailable && BundledBrowserExtensionService.HasRemovedExtensions;
    }

    private void BrowserExtensionList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateBrowserExtensionControls();

    private BrowserExtensionItem? GetBrowserExtensionItem(object sender) =>
        (sender as FrameworkElement)?.DataContext as BrowserExtensionItem
        ?? BrowserExtensionList.SelectedItem as BrowserExtensionItem;

    private void ManageExtensions_Click(object sender, RoutedEventArgs e) => ShowPluginStore();

    private void OpenAdBlockSettings_Click(object sender, RoutedEventArgs e)
    {
        ShowPanel(SettingsPanel);
        SetStatus("Ad and tracker blocking settings");
    }

    private void OpenExtensionStore_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://chromewebstore.google.com/") { UseShellExecute = true });
            ExtensionManagerStatusText.Text = "Opened Chrome Web Store. Store installs go to Chrome; import a compatible unpacked folder to use an extension in this app.";
        }
        catch (Exception exception)
        {
            ExtensionManagerStatusText.Text = $"Could not open Chrome Web Store: {exception.Message}";
        }
    }

    private async void RestoreBundledExtensions_Click(object sender, RoutedEventArgs e)
    {
        if (!_browserAvailable || !_extensionSupportAvailable)
        {
            ExtensionManagerStatusText.Text = "Browser extension support is not available in the current WebView2 Runtime.";
            return;
        }

        try
        {
            BundledBrowserExtensionService.RestoreRemovedExtensions();
            var notices = await BundledBrowserExtensionService.EnsureInstalledAsync(
                Browser.CoreWebView2.Profile,
                message => SetStatus(message));
            await RefreshBrowserExtensionsAsync();
            ExtensionManagerStatusText.Text = notices.Count == 0
                ? "The included AdBlock and AdGuard extensions are restored."
                : string.Join(" ", notices);
            SetStatus(notices.Count == 0 ? "Included extensions restored." : string.Join(" ", notices), isError: notices.Count > 0);
        }
        catch (Exception exception)
        {
            ExtensionManagerStatusText.Text = $"Could not restore the included extensions: {exception.Message}";
        }
    }

    private async void AddBrowserExtension_Click(object sender, RoutedEventArgs e)
    {
        if (!_browserAvailable || !_extensionSupportAvailable)
        {
            ExtensionManagerStatusText.Text = "Browser extension support is not available in the current WebView2 Runtime.";
            return;
        }

        var dialog = new OpenFolderDialog { Title = "Choose an unpacked browser extension folder" };
        if (dialog.ShowDialog(this) != true) return;

        string? managedFolder = null;
        var installed = false;
        try
        {
            var manifest = BrowserExtensionImportService.Inspect(dialog.FolderName);
            var permissions = manifest.RequestedAccess.Count == 0
                ? "No required or optional permissions were declared in the manifest."
                : string.Join(Environment.NewLine, manifest.RequestedAccess.Take(15))
                  + (manifest.RequestedAccess.Count > 15 ? $"{Environment.NewLine}… and {manifest.RequestedAccess.Count - 15} more" : string.Empty);
            var description = string.IsNullOrWhiteSpace(manifest.Description)
                ? string.Empty
                : $"{manifest.Description[..Math.Min(manifest.Description.Length, 300)]}{(manifest.Description.Length > 300 ? "…" : string.Empty)}{Environment.NewLine}{Environment.NewLine}";
            var prompt = $"Install '{manifest.Name}' in X-TREME PLAY'S?{Environment.NewLine}Manifest version: {manifest.ManifestVersion}{Environment.NewLine}{Environment.NewLine}"
                         + description
                         + $"Declared access:{Environment.NewLine}{permissions}{Environment.NewLine}{Environment.NewLine}"
                         + "Extensions can run code on webpages and may read or change site data according to their permissions. Install only extensions you trust.";
            if (MessageBox.Show(this, prompt, "Review extension access", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            ExtensionManagerStatusText.Text = "Copying and installing extension…";
            managedFolder = BrowserExtensionImportService.CopyToManagedFolder(dialog.FolderName);
            var extension = await Browser.CoreWebView2.Profile.AddBrowserExtensionAsync(managedFolder);
            installed = true;
            try
            {
                BrowserExtensionImportService.RememberSource(extension.Id, managedFolder);
            }
            catch (Exception exception)
            {
                ExtensionManagerStatusText.Text = $"'{extension.Name}' installed, but its cleanup record could not be saved: {exception.Message}";
            }

            await RefreshBrowserExtensionsAsync();
            BrowserExtensionList.SelectedItem = _browserExtensions.FirstOrDefault(item => item.Id == extension.Id);
            ExtensionManagerStatusText.Text = $"'{extension.Name}' is installed and enabled. Reload a website if it was already open.";
        }
        catch (Exception exception)
        {
            if (managedFolder is not null && !installed) BrowserExtensionImportService.DiscardManagedFolder(managedFolder);
            ExtensionManagerStatusText.Text = $"Extension was not installed: {exception.Message}";
        }
    }

    private async void ToggleBrowserExtension_Click(object sender, RoutedEventArgs e)
    {
        if (GetBrowserExtensionItem(sender) is not { } item) return;
        var enabled = !item.IsEnabled;
        try
        {
            await item.Extension.EnableAsync(enabled);
            await RefreshBrowserExtensionsAsync();
            var updated = _browserExtensions.FirstOrDefault(extension => extension.Id == item.Id);
            ExtensionManagerStatusText.Text = updated?.IsEnabled == enabled
                ? $"'{item.Name}' is now {(enabled ? "enabled" : "disabled")}."
                : $"WebView2 did not confirm the requested state for '{item.Name}'. Close and reopen the Extensions page, then try again.";
        }
        catch (Exception exception)
        {
            ExtensionManagerStatusText.Text = $"Could not update '{item.Name}': {exception.Message}";
        }
    }

    private async void PinBrowserExtension_Click(object sender, RoutedEventArgs e)
    {
        if (GetBrowserExtensionItem(sender) is not { } item) return;
        try
        {
            var pinned = BrowserExtensionPreferences.TogglePinned(item.Id);
            await RefreshBrowserExtensionsAsync();
            ExtensionManagerStatusText.Text = pinned
                ? $"'{item.Name}' is pinned at the top of this list."
                : $"'{item.Name}' was unpinned.";
        }
        catch (Exception exception)
        {
            ExtensionManagerStatusText.Text = $"Could not change the pin for '{item.Name}': {exception.Message}";
        }
    }

    private async void RemoveBrowserExtension_Click(object sender, RoutedEventArgs e)
    {
        if (GetBrowserExtensionItem(sender) is not { } item) return;
        if (MessageBox.Show(this, $"Remove '{item.Name}' from X-TREME PLAY'S? This takes effect immediately.",
                "Remove browser extension", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        try
        {
            await item.Extension.RemoveAsync();
            var extensionName = item.Name;
            var cleanupWarning = string.Empty;
            try
            {
                BrowserExtensionPreferences.Forget(item.Id);
            }
            catch (Exception exception)
            {
                cleanupWarning = $" Its pin preference could not be cleared: {exception.Message}";
            }
            if (BundledBrowserExtensionService.IsBundled(item.Id))
            {
                try
                {
                    BundledBrowserExtensionService.MarkRemoved(item.Id);
                }
                catch (Exception exception)
                {
                    cleanupWarning = $" The removal preference could not be saved: {exception.Message}";
                }
            }
            try
            {
                BrowserExtensionImportService.ForgetAndDeleteSource(item.Id);
            }
            catch (Exception exception)
            {
                cleanupWarning = $" Extension files could not be cleaned up: {exception.Message}";
            }
            await RefreshBrowserExtensionsAsync();
            ExtensionManagerStatusText.Text = $"'{extensionName}' was removed.{cleanupWarning}";
        }
        catch (Exception exception)
        {
            ExtensionManagerStatusText.Text = $"Could not remove '{item.Name}': {exception.Message}";
        }
    }

    private void NavigateToService(string serviceName, string homeUrl)
    {
        if (_browserAvailable && Browser.Source is Uri currentUrl &&
            string.Equals(GetMusicService(currentUrl), serviceName, StringComparison.Ordinal))
        {
            ShowPanel(BrowserPanel);
            AddressBox.Text = currentUrl.AbsoluteUri;
            Browser.Focus();
            SetStatus($"Back to {serviceName}. The current page is still open.");
            return;
        }

        NavigateTo(homeUrl);
    }

    private static string? GetMusicService(Uri uri)
    {
        var host = uri.Host;
        if (host.Equals("music.youtube.com", StringComparison.OrdinalIgnoreCase)) return "YouTube Music";
        if (host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)) return "YouTube";
        if (host.Equals("spotify.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".spotify.com", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        return null;
    }

    private void NavigateTo(string? url)
    {
        if (_compactMode) ExitCompactMode();
        HomePanel.Visibility = Visibility.Collapsed;
        BookmarksPanel.Visibility = Visibility.Collapsed;
        AudioPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;
        AboutPanel.Visibility = Visibility.Collapsed;
        ExtensionsPanel.Visibility = Visibility.Collapsed;
        BrowserPanel.Visibility = Visibility.Visible;

        var normalizedUrl = SettingsStore.NormalizeWebUrl(url);
        if (normalizedUrl is null)
        {
            SetStatus("That website address is invalid. Use an http or https address.", isError: true);
            return;
        }

        AddressBox.Text = normalizedUrl;
        if (!_browserAvailable)
        {
            SetStatus("WebView2 Runtime is needed before a page can open.", isError: true);
            return;
        }

        Browser.CoreWebView2.Navigate(normalizedUrl);
        Browser.Focus();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_browserAvailable && Browser.CoreWebView2.CanGoBack) Browser.CoreWebView2.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (_browserAvailable && Browser.CoreWebView2.CanGoForward) Browser.CoreWebView2.GoForward();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_browserAvailable) Browser.CoreWebView2.Reload();
    }

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        ShowPanel(HomePanel);
        SetStatus("Home");
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateFromAddress();
            e.Handled = true;
        }
    }

    private void NavigateAddress_Click(object sender, RoutedEventArgs e) => NavigateFromAddress();

    private void NavigateFromAddress()
    {
        var value = AddressBox.Text.Trim();
        if (!value.Contains("://", StringComparison.Ordinal) && !value.Contains(' ')) value = "https://" + value;
        var url = SettingsStore.NormalizeWebUrl(value);
        if (url is null && value.Length > 0)
        {
            url = "https://www.google.com/search?q=" + Uri.EscapeDataString(value);
        }

        NavigateTo(url);
    }

    private void Browser_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        _pendingTopLevelNavigationUrl = e.Uri;
        BrowserLoadingOverlay.Visibility = Visibility.Visible;
        SetStatus("Loading page…");
        UpdateNavigationButtons();
    }

    private async void Browser_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        _pendingTopLevelNavigationUrl = null;
        BrowserLoadingOverlay.Visibility = Visibility.Collapsed;
        UpdateNavigationButtons();
        if (e.IsSuccess)
        {
            var currentUrl = Browser.Source?.AbsoluteUri;
            if (currentUrl is not null)
            {
                AddressBox.Text = currentUrl;
                _preferences.LastUrl = currentUrl;
                await SavePreferencesSafelyAsync();
            }

            var host = Browser.Source?.Host ?? "Website";
            SetStatus($"Opened {host}. Playback is controlled by the website.");
        }
        else
        {
            SetStatus($"Page could not finish loading ({e.WebErrorStatus}). Check the connection, then retry.", isError: true);
        }
    }

    private void Browser_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (Browser.Source is not null) AddressBox.Text = Browser.Source.AbsoluteUri;
        UpdateNavigationButtons();
    }

    private void Browser_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (SettingsStore.NormalizeWebUrl(e.Uri) is not null)
        {
            NavigateTo(e.Uri);
        }
        else
        {
            SetStatus("This page requested a link that is not a regular website address.", isError: true);
        }
    }

    private void Browser_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        BrowserLoadingOverlay.Visibility = Visibility.Collapsed;
        SetStatus("The browser page process stopped unexpectedly. Reload the page to recover.", isError: true);
    }

    private void UpdateNavigationButtons()
    {
        if (!_browserAvailable) return;
        BackButton.IsEnabled = Browser.CoreWebView2.CanGoBack;
        ForwardButton.IsEnabled = Browser.CoreWebView2.CanGoForward;
    }

    private void OpenSelectedBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (QuickBookmarkSelector.SelectedItem is Bookmark bookmark) NavigateTo(bookmark.Url);
    }

    private void AddCurrentBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (!_browserAvailable || Browser.Source is null)
        {
            SetStatus("Open a page before saving a bookmark.", isError: true);
            return;
        }

        var title = Browser.CoreWebView2.DocumentTitle;
        if (string.IsNullOrWhiteSpace(title)) title = Browser.Source.Host;
        AddBookmark(new Bookmark { Title = SettingsStore.SanitizeTitle(title), Url = Browser.Source.AbsoluteUri });
    }

    private void AddBookmark_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BookmarkDialog { Owner = this };
        if (dialog.ShowDialog() == true) AddBookmark(dialog.Result);
    }

    private void AddBookmark(Bookmark bookmark)
    {
        if (_bookmarks.Count >= 100)
        {
            SetStatus("The bookmark limit is 100.", isError: true);
            return;
        }

        if (_bookmarks.Any(existing => string.Equals(existing.Url, bookmark.Url, StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus("That page is already bookmarked.");
            return;
        }

        _bookmarks.Add(bookmark);
        BookmarkList.SelectedItem = bookmark;
        QuickBookmarkSelector.SelectedItem = bookmark;
        PersistBookmarks();
        SetStatus($"Saved bookmark: {bookmark.Title}");
    }

    private void EditBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarkList.SelectedItem is not Bookmark selected) return;
        var index = _bookmarks.IndexOf(selected);
        var dialog = new BookmarkDialog(selected) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        if (_bookmarks.Where((_, i) => i != index).Any(item => string.Equals(item.Url, dialog.Result.Url, StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus("A bookmark with that address already exists.", isError: true);
            return;
        }

        _bookmarks[index] = dialog.Result;
        BookmarkList.SelectedItem = dialog.Result;
        PersistBookmarks();
        SetStatus("Bookmark updated.");
    }

    private void RemoveBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarkList.SelectedItem is not Bookmark selected) return;
        if (MessageBox.Show(this, $"Remove the bookmark ‘{selected.Title}’?", "Remove bookmark", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _bookmarks.Remove(selected);
        PersistBookmarks();
        SetStatus("Bookmark removed.");
    }

    private void ExportBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Back up bookmarks",
            FileName = $"XtremePlays-Bookmarks-{DateTime.Now:yyyyMMdd}.json",
            DefaultExt = ".json",
            AddExtension = true,
            Filter = "X-TREME PLAY'S bookmark backup (*.json)|*.json|All files (*.*)|*.*",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var backup = new BookmarkBackup
            {
                Bookmarks = _bookmarks.Select<Bookmark, Bookmark?>(bookmark => new Bookmark { Title = bookmark.Title, Url = bookmark.Url }).ToList()
            };
            var json = JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dialog.FileName, json, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            SetStatus($"Exported {_bookmarks.Count} bookmark(s) to JSON.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            SetStatus($"The bookmark backup could not be saved: {exception.Message}", isError: true);
        }
    }

    private async void RestoreBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Restore bookmarks",
            CheckFileExists = true,
            Filter = "X-TREME PLAY'S bookmark backup (*.json)|*.json|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var fileInfo = new FileInfo(dialog.FileName);
            if (fileInfo.Length > 1_048_576) throw new InvalidDataException("The selected JSON file is larger than the 1 MB backup limit.");
            var json = await File.ReadAllTextAsync(dialog.FileName);
            var backup = JsonSerializer.Deserialize<BookmarkBackup>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (backup is null || !string.Equals(backup.Format, BookmarkBackupFormat, StringComparison.Ordinal) || backup.Version != 1 || backup.Bookmarks is null)
                throw new InvalidDataException("This file is not a supported X-TREME PLAY'S bookmark backup.");
            if (backup.Bookmarks.Count > 100) throw new InvalidDataException("The backup contains more than 100 bookmarks. Remove some entries and try again.");

            var restoredBookmarks = new List<Bookmark>(backup.Bookmarks.Count);
            var uniqueUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < backup.Bookmarks.Count; index++)
            {
                var entry = backup.Bookmarks[index] ?? throw new InvalidDataException($"Bookmark {index + 1} is empty or invalid.");
                var title = SettingsStore.SanitizeTitle(entry.Title);
                var url = SettingsStore.NormalizeWebUrl(entry.Url);
                if (title.Length == 0 || url is null) throw new InvalidDataException($"Bookmark {index + 1} needs a name and a full http:// or https:// address.");
                if (!uniqueUrls.Add(url)) throw new InvalidDataException($"The backup contains the same website more than once: {url}");
                restoredBookmarks.Add(new Bookmark { Title = title, Url = url });
            }

            if (MessageBox.Show(this,
                    $"Restore {restoredBookmarks.Count} bookmark(s) from this file? This replaces your current collection of {_bookmarks.Count} bookmark(s).",
                    "Restore bookmarks", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            var previousBookmarks = _bookmarks.Select(bookmark => new Bookmark { Title = bookmark.Title, Url = bookmark.Url }).ToList();
            _bookmarks.Clear();
            foreach (var bookmark in restoredBookmarks) _bookmarks.Add(bookmark);
            _preferences.Bookmarks = restoredBookmarks.Select(bookmark => new Bookmark { Title = bookmark.Title, Url = bookmark.Url }).ToList();
            QuickBookmarkSelector.SelectedItem = null;
            BookmarkList.SelectedItem = null;
            if (!await SavePreferencesSafelyAsync())
            {
                _bookmarks.Clear();
                foreach (var bookmark in previousBookmarks) _bookmarks.Add(bookmark);
                _preferences.Bookmarks = previousBookmarks;
                return;
            }

            SetStatus($"Restored {restoredBookmarks.Count} bookmark(s).");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            SetStatus($"The bookmark backup could not be restored: {exception.Message}", isError: true);
        }
    }

    private void MoveBookmarkUp_Click(object sender, RoutedEventArgs e) => MoveSelectedBookmark(-1);
    private void MoveBookmarkDown_Click(object sender, RoutedEventArgs e) => MoveSelectedBookmark(1);

    private void MoveSelectedBookmark(int offset)
    {
        if (BookmarkList.SelectedItem is not Bookmark selected) return;
        var currentIndex = _bookmarks.IndexOf(selected);
        var destinationIndex = currentIndex + offset;
        if (destinationIndex < 0 || destinationIndex >= _bookmarks.Count) return;
        _bookmarks.Move(currentIndex, destinationIndex);
        BookmarkList.SelectedItem = selected;
        PersistBookmarks();
    }

    private void BookmarkList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        BookmarkDetails.Text = BookmarkList.SelectedItem is Bookmark bookmark ? bookmark.Url : string.Empty;
    }

    private void PersistBookmarks()
    {
        _preferences.Bookmarks = _bookmarks.Select(bookmark => new Bookmark { Title = bookmark.Title, Url = bookmark.Url }).ToList();
        _ = SavePreferencesSafelyAsync();
    }

    private void QuickMicMute_Click(object sender, RoutedEventArgs e) => ToggleVoiceMute();
    private void QuickMusicMute_Click(object sender, RoutedEventArgs e) => ToggleMusicMute();

    private void ToggleVoiceMute()
    {
        _voiceMuted = !_voiceMuted;
        _audioMixingRouter.SetMutes(_voiceMuted, _musicMuted);
        UpdateMuteButtons();
        SetStatus(_audioMixingRouter.IsRunning
            ? (_voiceMuted ? "Microphone muted in the call output." : "Microphone unmuted in the call output.")
            : (_voiceMuted ? "Microphone will be muted the next time sharing starts." : "Microphone will be unmuted the next time sharing starts."));
    }

    private void ToggleMusicMute()
    {
        _musicMuted = !_musicMuted;
        _audioMixingRouter.SetMutes(_voiceMuted, _musicMuted);
        UpdateMuteButtons();
        SetStatus(_audioMixingRouter.IsRunning
            ? (_musicMuted ? "Music muted in the call output. Local browser playback is unchanged." : "Music unmuted in the call output.")
            : (_musicMuted ? "Music will be muted in the call output the next time sharing starts." : "Music will be unmuted in the call output the next time sharing starts."));
    }

    private void UpdateMuteButtons()
    {
        if (!IsInitialized) return;
        QuickMicMuteButton.Content = _voiceMuted ? "Mic MUTED" : "Mic ON";
        QuickMusicMuteButton.Content = _musicMuted ? "Music MUTED" : "Music ON";
        QuickMicMuteButton.Background = (Brush)FindResource(_voiceMuted ? "SecondarySurfaceBrush" : "PaleMintBrush");
        QuickMusicMuteButton.Background = (Brush)FindResource(_musicMuted ? "SecondarySurfaceBrush" : "SubtleBlueBrush");
        QuickMicMuteButton.ToolTip = $"Toggle microphone sent to the call output · {(_preferences.VoiceMuteHotkey ?? "Ctrl+Alt+M")}";
        QuickMusicMuteButton.ToolTip = $"Toggle music sent to the call output · {(_preferences.MusicMuteHotkey ?? "Ctrl+Alt+U")}";
    }

    private void InitializeMuteHotkeys()
    {
        if (!TryParseHotkey(_preferences.VoiceMuteHotkey, out _, out _)) _preferences.VoiceMuteHotkey = "Ctrl+Alt+M";
        if (!TryParseHotkey(_preferences.MusicMuteHotkey, out _, out _)) _preferences.MusicMuteHotkey = "Ctrl+Alt+U";
        if (string.Equals(_preferences.VoiceMuteHotkey, _preferences.MusicMuteHotkey, StringComparison.OrdinalIgnoreCase))
            _preferences.MusicMuteHotkey = string.Equals(_preferences.VoiceMuteHotkey, "Ctrl+Alt+U", StringComparison.OrdinalIgnoreCase)
                ? "Ctrl+Alt+M"
                : "Ctrl+Alt+U";

        var handle = new WindowInteropHelper(this).EnsureHandle();
        _windowSource = HwndSource.FromHwnd(handle);
        _windowSource?.AddHook(WindowMessageHook);
        UpdateHotkeyButtons();
        RegisterMuteHotkeys();
    }

    private void CaptureVoiceMuteHotkey_Click(object sender, RoutedEventArgs e) => BeginHotkeyCapture("Voice");
    private void CaptureMusicMuteHotkey_Click(object sender, RoutedEventArgs e) => BeginHotkeyCapture("Music");

    private void BeginHotkeyCapture(string target)
    {
        UnregisterMuteHotkeys();
        _hotkeyCaptureTarget = target;
        UpdateHotkeyButtons();
        (target == "Voice" ? VoiceMuteHotkeyButton : MusicMuteHotkeyButton).Focus();
        MuteHotkeyStatus.Text = "Press Ctrl or Alt plus another key. Press Esc to cancel.";
        SetStatus($"Choose a {target.ToLowerInvariant()} mute shortcut.");
    }

    private void UpdateHotkeyButtons()
    {
        if (!IsInitialized) return;
        VoiceMuteHotkeyButton.Content = _hotkeyCaptureTarget == "Voice" ? "Press a shortcut…" : _preferences.VoiceMuteHotkey;
        MusicMuteHotkeyButton.Content = _hotkeyCaptureTarget == "Music" ? "Press a shortcut…" : _preferences.MusicMuteHotkey;
        UpdateMuteButtons();
    }

    private bool HandleHotkeyCapture(KeyEventArgs e)
    {
        if (_hotkeyCaptureTarget is null) return false;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _hotkeyCaptureTarget = null;
            UpdateHotkeyButtons();
            RegisterMuteHotkeys();
            MuteHotkeyStatus.Text = "Shortcut change cancelled.";
            e.Handled = true;
            return true;
        }

        if (IsModifierKey(key))
        {
            e.Handled = true;
            return true;
        }

        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
        {
            MuteHotkeyStatus.Text = "Include Ctrl or Alt so the shortcut works safely in the background.";
            e.Handled = true;
            return true;
        }

        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey <= 0)
        {
            MuteHotkeyStatus.Text = "That key cannot be used as a shortcut. Try another key.";
            e.Handled = true;
            return true;
        }

        _ = CommitCapturedHotkeyAsync(_hotkeyCaptureTarget, FormatHotkey(key, modifiers));
        e.Handled = true;
        return true;
    }

    private async Task CommitCapturedHotkeyAsync(string target, string hotkey)
    {
        var isVoice = target == "Voice";
        var previous = isVoice ? _preferences.VoiceMuteHotkey : _preferences.MusicMuteHotkey;
        var other = isVoice ? _preferences.MusicMuteHotkey : _preferences.VoiceMuteHotkey;
        if (string.Equals(hotkey, other, StringComparison.OrdinalIgnoreCase))
        {
            _hotkeyCaptureTarget = null;
            UpdateHotkeyButtons();
            RegisterMuteHotkeys();
            MuteHotkeyStatus.Text = "Microphone and music need different shortcuts. Choose another combination.";
            return;
        }

        if (isVoice) _preferences.VoiceMuteHotkey = hotkey;
        else _preferences.MusicMuteHotkey = hotkey;
        _hotkeyCaptureTarget = null;
        UpdateHotkeyButtons();
        RegisterMuteHotkeys();

        var registered = isVoice ? _voiceHotkeyRegistered : _musicHotkeyRegistered;
        if (!registered)
        {
            if (isVoice) _preferences.VoiceMuteHotkey = previous;
            else _preferences.MusicMuteHotkey = previous;
            UpdateHotkeyButtons();
            RegisterMuteHotkeys();
            MuteHotkeyStatus.Text = "Windows could not reserve that shortcut. Another app may be using it; choose a different one.";
            return;
        }

        if (!await SavePreferencesSafelyAsync())
        {
            if (isVoice) _preferences.VoiceMuteHotkey = previous;
            else _preferences.MusicMuteHotkey = previous;
            UpdateHotkeyButtons();
            RegisterMuteHotkeys();
            return;
        }

        MuteHotkeyStatus.Text = $"Saved. Global shortcut active: {hotkey}.";
        SetStatus($"Saved {target.ToLowerInvariant()} mute shortcut: {hotkey}.");
    }

    private void RegisterMuteHotkeys()
    {
        UnregisterMuteHotkeys();
        if (_windowSource is null || _hotkeyCaptureTarget is not null) return;

        _voiceHotkeyRegistered = TryRegisterHotkey(VoiceMuteHotkeyId, _preferences.VoiceMuteHotkey);
        var duplicate = string.Equals(_preferences.VoiceMuteHotkey, _preferences.MusicMuteHotkey, StringComparison.OrdinalIgnoreCase);
        _musicHotkeyRegistered = !duplicate && TryRegisterHotkey(MusicMuteHotkeyId, _preferences.MusicMuteHotkey);
        UpdateMuteButtons();

        if (_voiceHotkeyRegistered && _musicHotkeyRegistered)
            MuteHotkeyStatus.Text = $"Global shortcuts active: {_preferences.VoiceMuteHotkey} (mic) · {_preferences.MusicMuteHotkey} (music).";
        else if (!_voiceHotkeyRegistered || !_musicHotkeyRegistered)
            MuteHotkeyStatus.Text = "A shortcut could not be reserved. Another app may use it; change it here. The mute buttons still work.";
    }

    private bool TryRegisterHotkey(int id, string hotkey)
    {
        if (_windowSource is null || !TryParseHotkey(hotkey, out var modifiers, out var virtualKey)) return false;
        return RegisterHotKey(_windowSource.Handle, id, modifiers | HotkeyModifierNoRepeat, virtualKey);
    }

    private void UnregisterMuteHotkeys()
    {
        if (_windowSource is null) return;
        if (_voiceHotkeyRegistered) _ = UnregisterHotKey(_windowSource.Handle, VoiceMuteHotkeyId);
        if (_musicHotkeyRegistered) _ = UnregisterHotKey(_windowSource.Handle, MusicMuteHotkeyId);
        _voiceHotkeyRegistered = false;
        _musicHotkeyRegistered = false;
    }

    private static bool TryParseHotkey(string? value, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;

        Key? key = null;
        foreach (var part in value.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control": modifiers |= HotkeyModifierControl; break;
                case "alt": modifiers |= HotkeyModifierAlt; break;
                case "shift": modifiers |= HotkeyModifierShift; break;
                case "win":
                case "windows": modifiers |= HotkeyModifierWindows; break;
                default:
                    if (key is not null || !Enum.TryParse<Key>(part, ignoreCase: true, out var parsedKey) || parsedKey == Key.None || IsModifierKey(parsedKey)) return false;
                    key = parsedKey;
                    break;
            }
        }

        if (key is null || (modifiers & (HotkeyModifierControl | HotkeyModifierAlt)) == 0) return false;
        var keyValue = KeyInterop.VirtualKeyFromKey(key.Value);
        if (keyValue <= 0) return false;
        virtualKey = (uint)keyValue;
        return true;
    }

    private static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    private static string FormatHotkey(Key key, ModifierKeys modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key.ToString());
        return string.Join('+', parts);
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WindowMessageHotKey) return IntPtr.Zero;

        switch (wParam.ToInt32())
        {
            case VoiceMuteHotkeyId: ToggleVoiceMute(); handled = true; break;
            case MusicMuteHotkeyId: ToggleMusicMute(); handled = true; break;
        }
        return IntPtr.Zero;
    }

    private async void RefreshAudioDevices_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAudioDevicesAsync();
    }

    private async Task RefreshAudioDevicesAsync()
    {
        if (_audioMixingRouter.IsRunning)
        {
            AudioRoutingStatus.Text = "Stop sharing before refreshing audio devices.";
            return;
        }

        AudioDiscoveryStatus.Text = "Checking active Windows audio endpoints…";
        AudioMicrophoneSelector.IsEnabled = false;
        AudioOutputSelector.IsEnabled = false;
        RefreshAudioDevicesButton.IsEnabled = false;
        AudioMicrophoneSelector.ItemsSource = null;
        AudioOutputSelector.ItemsSource = null;
        try
        {
            var endpoints = await AudioEndpointDiscovery.DiscoverAsync();
            var microphones = endpoints.Where(endpoint => endpoint.Direction == "Capture").ToArray();
            var virtualOutputs = endpoints.Where(IsVirtualAudioOutput).ToArray();

            AudioMicrophoneSelector.ItemsSource = microphones;
            AudioOutputSelector.ItemsSource = virtualOutputs;
            AudioMicrophoneSelector.SelectedItem = microphones.FirstOrDefault(endpoint =>
                string.Equals(endpoint.Id, _preferences.SelectedMicrophoneId, StringComparison.Ordinal))
                ?? microphones.FirstOrDefault(endpoint => endpoint.Name.Contains("Realtek", StringComparison.OrdinalIgnoreCase))
                ?? microphones.FirstOrDefault(endpoint => string.Equals(endpoint.Id,
                    AudioEndpointDiscovery.GetDefaultEndpointId(DataFlow.Capture, Role.Communications), StringComparison.Ordinal));
            AudioOutputSelector.SelectedItem = virtualOutputs.FirstOrDefault(endpoint =>
                string.Equals(endpoint.Id, _preferences.SelectedAudioOutputId, StringComparison.Ordinal))
                ?? virtualOutputs.FirstOrDefault(endpoint => endpoint.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
                ?? virtualOutputs.FirstOrDefault();

            AudioDiscoveryStatus.Text = virtualOutputs.Length == 0
                ? $"Found {microphones.Length} microphone(s), but no virtual cable output. Install VB-CABLE to send the mix to calls."
                : $"Found {microphones.Length} microphone(s) and {virtualOutputs.Length} virtual output(s). Choose the cable playback endpoint, then set its matching recording endpoint as your call microphone.";
            AudioMicrophoneSelector.IsEnabled = true;
            AudioOutputSelector.IsEnabled = true;
            RefreshAudioDevicesButton.IsEnabled = true;
            UpdateAudioControls();
            UpdateQuickAudioDeviceButton();
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            AudioDiscoveryStatus.Text = $"Windows could not list audio endpoints: {exception.Message}";
            AudioMicrophoneSelector.IsEnabled = true;
            AudioOutputSelector.IsEnabled = true;
            RefreshAudioDevicesButton.IsEnabled = true;
            AudioRoutingStatus.Text = "Could not load audio devices. Refresh to try again.";
            UpdateAudioControls();
            UpdateQuickAudioDeviceButton();
        }
        catch (Exception exception)
        {
            AudioDiscoveryStatus.Text = $"Audio endpoint discovery is unavailable: {exception.Message}";
            AudioMicrophoneSelector.IsEnabled = true;
            AudioOutputSelector.IsEnabled = true;
            RefreshAudioDevicesButton.IsEnabled = true;
            AudioRoutingStatus.Text = "Could not load audio devices. Refresh to try again.";
            UpdateAudioControls();
            UpdateQuickAudioDeviceButton();
        }
    }

    private static bool IsVirtualAudioOutput(AudioEndpointInfo endpoint) =>
        endpoint.Direction == "Render" &&
        (endpoint.Name.Contains("virtual", StringComparison.OrdinalIgnoreCase)
         || endpoint.Name.Contains("cable", StringComparison.OrdinalIgnoreCase)
         || endpoint.Name.Contains("vb-audio", StringComparison.OrdinalIgnoreCase)
         || endpoint.Name.Contains("voicemeeter", StringComparison.OrdinalIgnoreCase));

    private void AudioMicrophoneSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateAudioControls();
    }

    private void AudioOutputSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateAudioControls();
    }

    private async void SaveAudioSelection_Click(object sender, RoutedEventArgs e)
    {
        if (AudioMicrophoneSelector.SelectedItem is not AudioEndpointInfo { Direction: "Capture" } selected)
        {
            SetStatus("Choose a Capture microphone before pressing OK.", isError: true);
            return;
        }

        var previousId = _preferences.SelectedMicrophoneId;
        _preferences.SelectedMicrophoneId = selected.Id;
        var previousMicrophoneIds = _preferences.SelectedMicrophoneIds.ToList();
        _preferences.SelectedMicrophoneIds = [selected.Id];
        if (!await SavePreferencesSafelyAsync())
        {
            _preferences.SelectedMicrophoneId = previousId;
            _preferences.SelectedMicrophoneIds = previousMicrophoneIds;
            UpdateAudioControls();
            return;
        }

        UpdateAudioControls();
        UpdateQuickAudioDeviceButton();
        AudioRoutingStatus.Text = $"Saved microphone: {selected.Name}. Sharing is still stopped.";
        SetStatus("Microphone choice saved. Start sharing when you are ready.");
    }

    private void UpdateAudioControls()
    {
        bool sharing = _audioMixingRouter.IsRunning;
        var microphone = AudioMicrophoneSelector.SelectedItem as AudioEndpointInfo;
        var output = AudioOutputSelector.SelectedItem as AudioEndpointInfo;
        SaveAudioSelectionButton.IsEnabled = !sharing && microphone?.Direction == "Capture";
        AudioMicrophoneSelector.IsEnabled = !sharing;
        AudioOutputSelector.IsEnabled = !sharing;
        RefreshAudioDevicesButton.IsEnabled = !sharing;
        StartAudioRoutingButton.IsEnabled = !sharing
            && _browserAvailable
            && microphone?.Direction == "Capture"
            && output is not null
            && IsVirtualAudioOutput(output);
        StopAudioRoutingButton.IsEnabled = sharing;
        VoiceGainSlider.IsEnabled = true;
        MusicGainSlider.IsEnabled = true;
        MasterGainSlider.IsEnabled = true;

        if (!sharing)
        {
            if (microphone is null)
            {
                AudioRoutingStatus.Text = "Choose a microphone for your voice.";
            }
            else if (output is null)
            {
                AudioRoutingStatus.Text = "No virtual cable output is available. Install VB-CABLE, then refresh devices.";
            }
            else
            {
        AudioRoutingStatus.Text = $"Ready: {_preferences.SelectedMicrophoneIds.Count} microphone(s) + X-TREME PLAY'S music → {output.Name}" +
                                  (_preferences.MonitorOutputIds.Count > 0 ? $" and {_preferences.MonitorOutputIds.Count} listening device(s). Press Start sharing." : ". Press Start sharing.");
            }
        }
    }

    private async void StartAudioRouting_Click(object sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            AudioRoutingStatus.Text = "Voice and music routing requires Windows 10 version 2004 or later.";
            return;
        }

        if (AudioMicrophoneSelector.SelectedItem is not AudioEndpointInfo { Direction: "Capture" } microphone
            || AudioOutputSelector.SelectedItem is not AudioEndpointInfo output
            || !IsVirtualAudioOutput(output)
            || !_browserAvailable)
        {
            AudioRoutingStatus.Text = "Choose an active microphone and virtual cable output before starting.";
            return;
        }

        _preferences.SelectedMicrophoneId = microphone.Id;
        if (_preferences.SelectedMicrophoneIds.Count == 0 || !_preferences.SelectedMicrophoneIds.Contains(microphone.Id, StringComparer.Ordinal))
            _preferences.SelectedMicrophoneIds = [microphone.Id];
        _preferences.SelectedAudioOutputId = output.Id;
        if (!await SavePreferencesSafelyAsync()) return;

        await StartAudioSharingCoreAsync();
    }

    private async Task RestartAudioSharingAsync()
    {
        if (!_browserAvailable || AudioMicrophoneSelector.SelectedItem is not AudioEndpointInfo { Direction: "Capture" }
            || AudioOutputSelector.SelectedItem is not AudioEndpointInfo output || !IsVirtualAudioOutput(output))
        {
            SetStatus("Choose a microphone and VB-CABLE output before restarting Audio Sharing.", isError: true);
            UpdateAudioControls();
            return;
        }

        await StartAudioSharingCoreAsync();
    }

    private async Task StartAudioSharingCoreAsync()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            AudioRoutingStatus.Text = "Voice and music routing requires Windows 10 version 2004 or later.";
            return;
        }

        if (AudioOutputSelector.SelectedItem is not AudioEndpointInfo output)
            return;

        var microphoneIds = _preferences.SelectedMicrophoneIds.Count > 0
            ? _preferences.SelectedMicrophoneIds
            : AudioMicrophoneSelector.SelectedItem is AudioEndpointInfo microphone ? [microphone.Id] : [];
        if (microphoneIds.Count == 0)
        {
            AudioRoutingStatus.Text = "Choose at least one microphone before starting.";
            UpdateAudioControls();
            return;
        }

        AudioRoutingStatus.Text = "Starting microphone and browser audio capture…";
        StartAudioRoutingButton.IsEnabled = false;
        try
        {
            await _audioMixingRouter.StartAsync(
                microphoneIds,
                output.Id,
                _preferences.MonitorOutputIds,
                Browser.CoreWebView2.BrowserProcessId,
                (float)(VoiceGainSlider.Value / 100),
                (float)(MusicGainSlider.Value / 100),
                (float)(MasterGainSlider.Value / 100),
                _voiceMuted,
                _musicMuted);
            UpdateAudioControls();
            _audioMeterTimer.Start();
            AudioRoutingStatus.Text = $"SHARING ON · {microphoneIds.Count} microphone(s) + browser music → {output.Name}" +
                                      (_preferences.MonitorOutputIds.Count > 0 ? $" + {_preferences.MonitorOutputIds.Count} listening device(s)." : ".") +
                                      " Press Stop to end microphone capture.";
            SetStatus("Audio sharing is on. Your microphone and browser music are mixed to the selected call output.");
        }
        catch (Exception exception)
        {
            _audioMixingRouter.Stop();
            UpdateAudioControls();
            AudioRoutingStatus.Text = $"Could not start audio sharing: {exception.Message}";
            SetStatus("Audio sharing could not start. Check the microphone and virtual cable, then retry.", isError: true);
        }
    }

    private void UpdateQuickAudioDeviceButton()
    {
        var inputCount = Math.Max(_preferences.SelectedMicrophoneIds.Count, _preferences.SelectedMicrophoneId is null ? 0 : 1);
        var outputCount = _preferences.MonitorOutputIds.Count;
        QuickAudioDevicesButton.Content = inputCount == 0
            ? "Choose audio devices"
            : $"Audio devices · {inputCount} input · {outputCount} output";
    }

    private void StopAudioRouting_Click(object sender, RoutedEventArgs e)
    {
        _audioMeterTimer.Stop();
        _audioMixingRouter.Stop();
        VoiceLevelMeter.Value = 0;
        MusicLevelMeter.Value = 0;
        OutputLevelMeter.Value = 0;
        UpdateAudioControls();
        AudioRoutingStatus.Text = "Sharing stopped. Microphone capture and routing are off.";
        SetStatus("Audio sharing stopped. Microphone capture is off.");
    }

    private void MixerGainSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized) return;
        UpdateMixerGainLabels();
        _audioMixingRouter.SetGains(
            (float)(VoiceGainSlider.Value / 100),
            (float)(MusicGainSlider.Value / 100),
            (float)(MasterGainSlider.Value / 100));

        if (_settingsLoaded)
        {
            _preferences.VoiceVolumePercent = (int)Math.Round(VoiceGainSlider.Value);
            _preferences.MusicVolumePercent = (int)Math.Round(MusicGainSlider.Value);
            _preferences.MasterVolumePercent = (int)Math.Round(MasterGainSlider.Value);
        }
    }

    private void UpdateMixerGainLabels()
    {
        VoiceGainValue.Text = $"{VoiceGainSlider.Value:0}%";
        MusicGainValue.Text = $"{MusicGainSlider.Value:0}%";
        MasterGainValue.Text = $"{MasterGainSlider.Value:0}%";
    }

    private async void MixerGainSlider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_settingsLoaded) await SavePreferencesSafelyAsync();
    }

    private async void MixerGainSlider_KeyUp(object sender, KeyEventArgs e)
    {
        if (_settingsLoaded) await SavePreferencesSafelyAsync();
    }

    private void AudioMeterTimer_Tick(object? sender, EventArgs e)
    {
        VoiceLevelMeter.Value = Math.Clamp(_audioMixingRouter.VoiceLevel * 100, 0, 100);
        MusicLevelMeter.Value = Math.Clamp(_audioMixingRouter.MusicLevel * 100, 0, 100);
        OutputLevelMeter.Value = Math.Clamp(_audioMixingRouter.OutputLevel * 100, 0, 100);
    }

    private void PreferencesChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded || _isFinishingClose) return;
        _preferences.DarkTheme = DarkThemeCheckBox.IsChecked == true;
        _preferences.AlwaysOnTop = AlwaysOnTopCheckBox.IsChecked == true;
        Topmost = _preferences.AlwaysOnTop;
        ApplyTheme(_preferences.DarkTheme);
        _ = SavePreferencesSafelyAsync();
    }

    private async void AdBlockingChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded || _isFinishingClose) return;

        if (AdBlockingCheckBox.IsChecked == true)
        {
            await EnableAdBlockingAsync(savePreference: true);
            return;
        }

        DisableAdBlocking();
        _preferences.AdBlockingEnabled = false;
        UpdateAdBlockStatusText();
        SetStatus("Ad and tracker blocking is off.");
        await SavePreferencesSafelyAsync();
    }

    private async Task EnableAdBlockingAsync(bool savePreference)
    {
        if (_isFinishingClose) return;
        var wasEnabled = _preferences.AdBlockingEnabled;
        if (!_browserAvailable)
        {
            _preferences.AdBlockingEnabled = false;
            AdBlockingCheckBox.IsChecked = false;
            AdBlockStatusText.Text = "The browser is not ready yet.";
            return;
        }

        AdBlockingCheckBox.IsEnabled = false;
        AdBlockStatusText.Text = "Loading local rules or downloading the filter lists…";
        try
        {
            var enginePath = PluginPackageInstaller.GetPayloadFile("brave-adblock", "xtreme_adblock_bridge.dll");
            if (enginePath is null)
                throw new FileNotFoundException("Install Brave Adblock Engine from Plugins before enabling this setting.");
            var ruleCount = await _adBlockService.EnableAsync(enginePath);
            if (!_adBlockFilterRegistered)
            {
                Browser.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
                Browser.CoreWebView2.WebResourceRequested += Browser_WebResourceRequested;
                _adBlockFilterRegistered = true;
            }

            _preferences.AdBlockingEnabled = true;
            AdBlockingCheckBox.IsChecked = true;
            AdBlockStatusText.Text = $"On · about {ruleCount:N0} network rules loaded · {_blockedAdRequestCount:N0} requests blocked this session.";
            SetStatus("Ad and tracker blocking is on for new browser requests. Reload the current page if you want to filter its existing content.");
            if (savePreference || wasEnabled) await SavePreferencesSafelyAsync();
        }
        catch (Exception exception)
        {
            if (_isFinishingClose) return;
            UnregisterAdBlockFilter();
            _adBlockService.Disable();
            _preferences.AdBlockingEnabled = false;
            AdBlockingCheckBox.IsChecked = false;
            var reason = exception is FileNotFoundException or DllNotFoundException or BadImageFormatException
                ? "Install Brave Adblock Engine from Plugins, then turn this setting on again."
                : exception is HttpRequestException or TaskCanceledException or IOException
                    ? "Could not load the filter lists. Check your internet connection and try again."
                    : "The ad-block engine could not be started.";
            AdBlockStatusText.Text = reason;
            SetStatus(reason, isError: true);
            if (savePreference || wasEnabled) await SavePreferencesSafelyAsync();
        }
        finally
        {
            AdBlockingCheckBox.IsEnabled = true;
        }
    }

    private void DisableAdBlocking()
    {
        UnregisterAdBlockFilter();
        _adBlockService.Disable();
    }

    private void UnregisterAdBlockFilter()
    {
        if (!_adBlockFilterRegistered || !_browserAvailable) return;
        try
        {
            Browser.CoreWebView2.WebResourceRequested -= Browser_WebResourceRequested;
            Browser.CoreWebView2.RemoveWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        }
        catch (InvalidOperationException)
        {
            // A WebView that is already shutting down no longer needs an active request filter.
        }
        catch (COMException)
        {
            // A WebView that is already shutting down no longer needs an active request filter.
        }
        finally
        {
            _adBlockFilterRegistered = false;
        }
    }

    private void Browser_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var request = e.Request;
            var requestUrl = request.Uri;
            var sourceUrl = _pendingTopLevelNavigationUrl ?? Browser.Source?.AbsoluteUri ?? requestUrl;
            if (!_adBlockService.ShouldBlock(requestUrl, sourceUrl, GetAdBlockRequestType(e, requestUrl), request.Method)) return;

            e.Response = Browser.CoreWebView2.Environment.CreateWebResourceResponse(
                new MemoryStream(), 204, "Blocked", "Content-Length: 0\r\nCache-Control: no-store\r\n");
            _blockedAdRequestCount++;
            if (_blockedAdRequestCount == 1 || _blockedAdRequestCount % 10 == 0) UpdateAdBlockStatusText();
        }
        catch (Exception)
        {
            // A failed filter decision should leave the request untouched.
        }
    }

    private string GetAdBlockRequestType(CoreWebView2WebResourceRequestedEventArgs e, string requestUrl) => e.ResourceContext switch
    {
        CoreWebView2WebResourceContext.Document => IsCurrentTopLevelRequest(requestUrl) ? "document" : "subdocument",
        CoreWebView2WebResourceContext.Stylesheet => "stylesheet",
        CoreWebView2WebResourceContext.Image => "image",
        CoreWebView2WebResourceContext.Media => "media",
        CoreWebView2WebResourceContext.Font => "font",
        CoreWebView2WebResourceContext.Script => "script",
        CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch or CoreWebView2WebResourceContext.EventSource => "xmlhttprequest",
        CoreWebView2WebResourceContext.CspViolationReport => "csp_report",
        CoreWebView2WebResourceContext.TextTrack => "media",
        CoreWebView2WebResourceContext.Websocket => "websocket",
        CoreWebView2WebResourceContext.Ping => "ping",
        _ => "other"
    };

    private bool IsCurrentTopLevelRequest(string requestUrl)
    {
        if (Uri.TryCreate(_pendingTopLevelNavigationUrl, UriKind.Absolute, out var pending) &&
            Uri.TryCreate(requestUrl, UriKind.Absolute, out var requested) &&
            Uri.Compare(pending, requested, UriComponents.HttpRequestUrl, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0)
        {
            return true;
        }

        return Uri.TryCreate(Browser.Source?.AbsoluteUri, UriKind.Absolute, out var current) &&
               Uri.TryCreate(requestUrl, UriKind.Absolute, out var currentRequest) &&
               Uri.Compare(current, currentRequest, UriComponents.HttpRequestUrl, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
    }

    private void UpdateAdBlockStatusText()
    {
        if (_adBlockService.IsEnabled)
        {
            AdBlockStatusText.Text = $"On · {_blockedAdRequestCount:N0} requests blocked this session. Filter lists refresh automatically.";
            return;
        }

        AdBlockStatusText.Text = PluginPackageInstaller.GetPayloadFile("brave-adblock", "xtreme_adblock_bridge.dll") is null
            ? "Install Brave Adblock Engine from Plugins first. Filter rules download when you enable it."
            : "Off. Filter rules download when you turn this on.";
    }

    private void ApplyTheme(bool dark)
    {
        ThemeManager.Apply(_preferences.ThemePaletteId, dark, _preferences.GlowIntensity, _preferences.AnimationsEnabled);
        // Legacy brush keys still used across the existing XAML follow the palette.
        var palette = ThemeManager.Palettes.FirstOrDefault(item => item.Id == _preferences.ThemePaletteId)
            ?? ThemeManager.Palettes[0];
        SetBrush("AccentPurpleBrush", palette.Primary);
        SetBrush("AccentCyanBrush", palette.Secondary);
        SetBrush("AccentBlueBrush", palette.Secondary);
        SetBrush("AccentGreenBrush", palette.Tertiary);
        SetBrush("SurfaceBrush", dark ? "#14101F" : "#FFFFFF");
        SetBrush("SecondarySurfaceBrush", dark ? "#1D1830" : "#F4F2F8");
        SetBrush("MainTextBrush", dark ? "#F5F5F7" : "#17151D");
        SetBrush("SecondaryTextBrush", dark ? "#D4D4D8" : "#494651");
        SetBrush("MutedTextBrush", dark ? "#A1A1AA" : "#6B6875");
        SetBrush("SubtleBorderBrush", dark ? "#2E2A44" : "#E1DEE8");
        SetBrush("NavigationActiveBrush", dark ? "#322248" : "#E9DEFF");
        SetBrush("PurpleTintBrush", dark ? "#251A37" : "#F1EAFE");
        SetBrush("PaleMintBrush", dark ? "#251A37" : "#F0EAFE");
        SetBrush("SubtleBlueBrush", dark ? "#171B27" : "#ECF7FA");
        SetBrush("AccentDangerBrush", dark ? "#EF4444" : "#DC2626");
        SetBrush("AccentWarningBrush", dark ? "#F59E0B" : "#D97706");
    }

    private static void SetBrush(string key, string hex)
    {
        if (ColorConverter.ConvertFromString(hex) is Color color)
        {
            Application.Current.Resources[key] = new SolidColorBrush(color);
        }
    }

    private async void ClearBrowserData_Click(object sender, RoutedEventArgs e)
    {
        if (!_browserAvailable)
        {
            SetStatus("Browser data can be cleared once WebView2 is available.", isError: true);
            return;
        }

        var confirmation = MessageBox.Show(this,
            "This clears website cookies, sign-ins, local storage, and cached data for X-TREME PLAY'S. You will be signed out of music websites. Continue?",
            "Clear browser data", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes) return;

        try
        {
            SetStatus("Clearing browser data…");
            await Browser.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
            SetStatus("Browser data cleared. Websites may ask you to sign in again.");
        }
        catch (Exception exception)
        {
            SetStatus($"Browser data could not be cleared: {exception.Message}", isError: true);
        }
    }

    private async void ResetPreferences_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Reset theme, bookmarks, audio devices, and mixer levels to their defaults? Saved website sign-ins will remain.",
                "Reset app preferences", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        _preferences = new AppPreferences();
        _bookmarks.Clear();
        foreach (var bookmark in _preferences.Bookmarks) _bookmarks.Add(bookmark);
        DarkThemeCheckBox.IsChecked = _preferences.DarkTheme;
        AnimationsCheckBox.IsChecked = _preferences.AnimationsEnabled;
        MiniPlayerCheckBox.IsChecked = _preferences.MiniPlayerEnabled;
        GlowSlider.Value = _preferences.GlowIntensity * 100;
        PaletteSelector.SelectedItem = ThemeManager.Palettes.FirstOrDefault(item => item.Id == _preferences.ThemePaletteId) ?? ThemeManager.Palettes[0];
        AlwaysOnTopCheckBox.IsChecked = false;
        AdBlockingCheckBox.IsChecked = false;
        DisableAdBlocking();
        UpdateAdBlockStatusText();
        VoiceGainSlider.Value = 100;
        MusicGainSlider.Value = 100;
        MasterGainSlider.Value = 100;
        _hotkeyCaptureTarget = null;
        UpdateHotkeyButtons();
        RegisterMuteHotkeys();
        Topmost = false;
        ApplyTheme(_preferences.DarkTheme);
        if (!_compactMode)
        {
            Width = _preferences.WindowWidth;
            Height = _preferences.WindowHeight;
            Left = Math.Max(0, (SystemParameters.PrimaryScreenWidth - Width) / 2);
            Top = Math.Max(0, (SystemParameters.PrimaryScreenHeight - Height) / 2);
        }

        await SavePreferencesSafelyAsync();
        SetStatus("App preferences reset. Website sign-ins were kept.");
    }

    private void ToggleCompactMode_Click(object sender, RoutedEventArgs e)
    {
        if (_compactMode) ExitCompactMode();
        else EnterCompactMode();
    }

    private void EnterCompactMode()
    {
        if (!_browserAvailable)
        {
            NavigateTo(_preferences.LastUrl);
            return;
        }

        _normalWidth = Width;
        _normalHeight = Height;
        _compactMode = true;
        _topmostBeforeCompact = _preferences.AlwaysOnTop;
        Topmost = true;
        SideNavigation.Visibility = Visibility.Collapsed;
        NavigationColumn.Width = new GridLength(0);
        BrandHeader.Visibility = Visibility.Collapsed;
        FooterPanel.Visibility = Visibility.Collapsed;
        BrowserPanel.Visibility = Visibility.Visible;
        HomePanel.Visibility = Visibility.Collapsed;
        BookmarksPanel.Visibility = Visibility.Collapsed;
        AudioPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;
        AboutPanel.Visibility = Visibility.Collapsed;
        ExtensionsPanel.Visibility = Visibility.Collapsed;
        Width = 560;
        Height = 430;
        MinWidth = 420;
        MinHeight = 340;
        CompactButtonText.Text = "Expand";
        if (Browser.Source is null) Browser.CoreWebView2.Navigate(_preferences.LastUrl);
        SetStatus("Compact view · always on top");
    }

    private void ExitCompactMode()
    {
        _compactMode = false;
        SideNavigation.Visibility = Visibility.Visible;
        NavigationColumn.Width = new GridLength(208);
        BrandHeader.Visibility = Visibility.Visible;
        FooterPanel.Visibility = Visibility.Visible;
        MinWidth = 920;
        MinHeight = 600;
        Width = _normalWidth < MinWidth ? 1180 : _normalWidth;
        Height = _normalHeight < MinHeight ? 760 : _normalHeight;
        Topmost = _topmostBeforeCompact;
        CompactButtonText.Text = "Mini";
        _ = SavePreferencesSafelyAsync();
    }

    private void InstallRuntime_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(RuntimeDownloadUrl) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            SetStatus($"Could not open the WebView2 download page: {exception.Message}", isError: true);
        }
    }


    private int ReadExtraSamples(float[] buffer)
    {
        var read = _sfxService.ReadSamples(buffer, 0, buffer.Length);
        var downloadBuffer = new float[buffer.Length];
        var downloadRead = _downloadService.ReadSamples(downloadBuffer, 0, downloadBuffer.Length);
        var total = Math.Max(read, downloadRead);
        for (var i = 0; i < downloadRead; i++)
            buffer[i] = Math.Clamp(buffer[i] + downloadBuffer[i], -1f, 1f);
        // Local speakers only when the bridge is not already carrying the mix.
        if (!_audioMixingRouter.IsRunning && (_sfxService.HasActiveSounds || _downloadService.HasActiveSounds))
            Dispatcher.BeginInvoke(() => { if (!_localMonitor.IsPlaying) _localMonitor.Start(); });
        return total;
    }

    private void PaletteSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingsLoaded || PaletteSelector.SelectedItem is not ThemePalette palette) return;
        _preferences.ThemePaletteId = palette.Id;
        ApplyTheme(_preferences.DarkTheme);
        _ = SavePreferencesSafelyAsync();
    }

    private void AppearanceChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded || _isFinishingClose) return;
        _preferences.AnimationsEnabled = AnimationsCheckBox.IsChecked == true;
        _preferences.MiniPlayerEnabled = MiniPlayerCheckBox.IsChecked == true;
        if (!_preferences.MiniPlayerEnabled) _miniPlayer?.Hide();
        ApplyTheme(_preferences.DarkTheme);
        _ = SavePreferencesSafelyAsync();
    }

    private void GlowSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_settingsLoaded) return;
        _preferences.GlowIntensity = Math.Clamp(GlowSlider.Value / 100.0, 0, 1);
        ApplyTheme(_preferences.DarkTheme);
        _ = SavePreferencesSafelyAsync();
    }

    private void ShellWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Responsive sidebar: full labels, then icon-only, then hidden.
        if (e.NewSize.Width >= 1024)
        {
            NavigationColumn.Width = new GridLength(208);
            SideNavigation.Visibility = Visibility.Visible;
        }
        else if (e.NewSize.Width >= 860)
        {
            NavigationColumn.Width = new GridLength(64);
            SideNavigation.Visibility = Visibility.Visible;
        }
        else
        {
            NavigationColumn.Width = new GridLength(0);
            SideNavigation.Visibility = Visibility.Collapsed;
        }
    }

    private void ShellWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _preferences.MiniPlayerEnabled && _settingsLoaded)
        {
            _miniPlayer ??= CreateMiniPlayer();
            _miniPlayer.SetTrack(_downloadService.CurrentTrack?.Title ?? "X-TREME PLAY'S");
            _miniPlayer.SetPlaying(_downloadService.IsPlaying);
            _miniPlayer.SetAnimationEnabled(_preferences.AnimationsEnabled);
            _miniPlayer.Show();
        }
        else if (WindowState != WindowState.Minimized)
        {
            _miniPlayer?.Hide();
        }
    }

    private MiniPlayerWindow CreateMiniPlayer()
    {
        var mini = new MiniPlayerWindow();
        mini.RestoreRequested += (_, _) =>
        {
            WindowState = WindowState.Normal;
            Show();
            Activate();
        };
        mini.PlayPauseClicked += (_, _) => _ = ToggleBrowserPlaybackAsync();
        mini.NextClicked += (_, _) => _ = BrowserMediaCommandAsync("next");
        mini.PrevClicked += (_, _) => _ = BrowserMediaCommandAsync("prev");
        return mini;
    }

    private async Task ToggleBrowserPlaybackAsync()
    {
        if (_downloadService.CurrentTrack is not null)
        {
            _downloadService.TogglePlayPause();
            _miniPlayer?.SetPlaying(_downloadService.IsPlaying);
            return;
        }
        await BrowserMediaCommandAsync("toggle");
    }

    private async Task BrowserMediaCommandAsync(string command)
    {
        if (!_browserAvailable || Browser.CoreWebView2 is null) return;
        var script = command switch
        {
            "next" => "document.querySelector('.ytp-next-button')?.click();",
            "prev" => "document.querySelector('.ytp-prev-button')?.click();",
            _ => "(()=>{const v=document.querySelector('video,audio');if(v){v.paused?v.play():v.pause();}})();"
        };
        try { await Browser.CoreWebView2.ExecuteScriptAsync(script); } catch { }
    }

    private async Task SyncDeveloperAvatarAsync()
    {
        // Profile photo stays in sync with aburayhan.pro.bd; bundled avatar is the offline fallback.
        try
        {
            var cachePath = Path.Combine(AppPaths.DataDirectory, "developer-avatar-cache.jpg");
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var bytes = await client.GetByteArrayAsync("https://aburayhan.pro.bd/profile.jpg");
            if (bytes.Length is > 1024 and < 5 * 1024 * 1024)
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                await File.WriteAllBytesAsync(cachePath, bytes);
            }
            if (File.Exists(cachePath))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(cachePath);
                image.EndInit();
                DeveloperAvatarBrush.ImageSource = image;
                DeveloperAvatarBrush.Viewbox = new Rect(0, 0, 1, 1);
            }
        }
        catch { /* Offline: bundled DeveloperAvatar.jpg stays. */ }
    }

    private void RefreshSfxList()
    {
        SfxList.ItemsSource = null;
        SfxList.ItemsSource = _sfxService.Sounds;
        SfxStatusText.Text = _sfxService.Sounds.Count == 0
            ? "No SFX yet. Add your own files or download a pack from Plugins."
            : $"{_sfxService.Sounds.Count} sound(s). Play mixes through the bridge and your speakers.";
    }

    private void AddSfx_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add New SFX",
            Filter = "Audio files|*.mp3;*.wav;*.m4a;*.ogg|All files|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;
        var added = 0;
        foreach (var file in dialog.FileNames)
            if (_sfxService.Import(file) is not null) added++;
        RefreshSfxList();
        SetStatus(added > 0 ? $"Added {added} SFX file(s)." : "No SFX file could be added.", isError: added == 0);
    }

    private void DownloadSfxFromPlugins_Click(object sender, RoutedEventArgs e) => ShowPluginStore("SFX");

    private void PlaySfx_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SfxSound sound })
        {
            _sfxService.Play(sound.Id);
            if (!_audioMixingRouter.IsRunning && !_localMonitor.IsPlaying) _localMonitor.Start();
        }
    }

    private void StopAllSfx_Click(object sender, RoutedEventArgs e) => _sfxService.StopAll();

    private void SfxVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_settingsLoaded) return;
        _preferences.SfxVolumePercent = Math.Clamp(SfxVolumeSlider.Value, 0, 200);
        _sfxService.Volume = (float)(_preferences.SfxVolumePercent / 100.0);
        _ = SavePreferencesSafelyAsync();
    }

    private void RefreshDownloadsList()
    {
        _downloadService.RefreshLibrary();
        DownloadsList.ItemsSource = null;
        DownloadsList.ItemsSource = _downloadService.Tracks;
        var installed = _downloadService.IsToolInstalled;
        DownloadsPluginPrompt.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        DownloadsToolsRow.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        DownloadsStatusText.Text = installed
            ? $"{_downloadService.Tracks.Count} downloaded track(s), playable offline."
            : "Downloads plugin is not installed yet.";
    }

    private void GetDownloadsPlugin_Click(object sender, RoutedEventArgs e) => ShowPluginStore("Tools");

    private async void DownloadMusic_Click(object sender, RoutedEventArgs e)
    {
        var url = DownloadUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url)) { SetStatus("Paste a music link first.", isError: true); return; }
        try
        {
            DownloadsStatusText.Text = "Downloading…";
            var track = await _downloadService.DownloadAsync(url);
            RefreshDownloadsList();
            SetStatus(track is not null ? $"Downloaded {track.Title}" : "Download finished.");
        }
        catch (Exception exception)
        {
            DownloadsStatusText.Text = exception.Message;
            SetStatus($"Download failed: {exception.Message}", isError: true);
        }
    }

    private void PlayDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadedTrack track })
        {
            _downloadService.Play(track);
            if (!_audioMixingRouter.IsRunning && !_localMonitor.IsPlaying) _localMonitor.Start();
            DownloadsStatusText.Text = $"Playing {track.Title} (offline)";
        }
    }

    private void DownloadsPlayPause_Click(object sender, RoutedEventArgs e)
    {
        _downloadService.TogglePlayPause();
        if (_downloadService.IsPlaying && !_audioMixingRouter.IsRunning && !_localMonitor.IsPlaying)
            _localMonitor.Start();
    }

    private void OpenDeveloperLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string target } ||
            !Uri.TryCreate(target, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            SetStatus($"Opened {uri.Host}");
        }
        catch (Exception exception)
        {
            SetStatus($"Could not open {uri.Host}: {exception.Message}", isError: true);
        }
    }

    private void ShellWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleHotkeyCapture(e))
        {
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.L && BrowserPanel.Visibility == Visibility.Visible)
        {
            AddressBox.Focus();
            AddressBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && _browserAvailable && BrowserPanel.Visibility == Visibility.Visible)
        {
            Browser.CoreWebView2.Reload();
            e.Handled = true;
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isFinishingClose)
        {
            DisableAdBlocking();
            _miniPlayer?.ForceClose();
            _localMonitor.Dispose();
            _sfxService.Dispose();
            _downloadService.Dispose();
            _adBlockService.Dispose();
            UnregisterMuteHotkeys();
            DownloadProgressHub.Changed -= TransferProgressChanged;
            _windowSource?.RemoveHook(WindowMessageHook);
            _windowSource = null;
            return;
        }
        e.Cancel = true;
        _isFinishingClose = true;
        _audioMeterTimer.Stop();
        _audioMixingRouter.Stop();
        if (!_compactMode)
        {
            _preferences.WindowWidth = Width;
            _preferences.WindowHeight = Height;
            _preferences.WindowLeft = Left;
            _preferences.WindowTop = Top;
        }
        else
        {
            _preferences.AlwaysOnTop = _topmostBeforeCompact;
        }

        _preferences.Bookmarks = _bookmarks.Select(bookmark => new Bookmark { Title = bookmark.Title, Url = bookmark.Url }).ToList();
        try
        {
            await _settingsStore.SaveAsync(_preferences);
        }
        catch
        {
            // Preserve normal window shutdown if the preferences folder became unavailable.
        }

        Close();
    }

    private async Task<bool> SavePreferencesSafelyAsync()
    {
        try
        {
            var snapshot = new AppPreferences
            {
                DarkTheme = _preferences.DarkTheme,
                AlwaysOnTop = _preferences.AlwaysOnTop,
                WindowWidth = _preferences.WindowWidth,
                WindowHeight = _preferences.WindowHeight,
                WindowLeft = _preferences.WindowLeft,
                WindowTop = _preferences.WindowTop,
                LastUrl = _preferences.LastUrl,
                SelectedMicrophoneId = _preferences.SelectedMicrophoneId,
                SelectedAudioOutputId = _preferences.SelectedAudioOutputId,
                SelectedMicrophoneIds = _preferences.SelectedMicrophoneIds.ToList(),
                MonitorOutputIds = _preferences.MonitorOutputIds.ToList(),
                VoiceVolumePercent = _preferences.VoiceVolumePercent,
                MusicVolumePercent = _preferences.MusicVolumePercent,
                MasterVolumePercent = _preferences.MasterVolumePercent,
                AdBlockingEnabled = _preferences.AdBlockingEnabled,
                VoiceMuteHotkey = _preferences.VoiceMuteHotkey,
                MusicMuteHotkey = _preferences.MusicMuteHotkey,
                Bookmarks = _preferences.Bookmarks.Select(bookmark => new Bookmark { Title = bookmark.Title, Url = bookmark.Url }).ToList()
            };
            await _settingsStore.SaveAsync(snapshot);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            SetStatus("Could not save preferences. Check that the data folder is writable.", isError: true);
            return false;
        }
    }

    private void SetStatus(string message, bool isError = false)
    {
        StatusText.Text = message;
        StatusText.Foreground = (Brush)FindResource(isError ? "AccentBlueBrush" : "MutedTextBrush");
        StatusDot.Fill = (Brush)FindResource(isError ? "AccentBlueBrush" : "AccentGreenBrush");
    }

    private static bool IsValidRestorePosition(double? left, double? top)
    {
        if (left is null || top is null) return false;
        return left.Value > -SystemParameters.PrimaryScreenWidth && left.Value < SystemParameters.VirtualScreenWidth
               && top.Value > -SystemParameters.PrimaryScreenHeight && top.Value < SystemParameters.VirtualScreenHeight;
    }

    private sealed class BookmarkBackup
    {
        public string Format { get; set; } = BookmarkBackupFormat;
        public int Version { get; set; } = 1;
        public List<Bookmark?>? Bookmarks { get; set; } = [];
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr windowHandle, int hotkeyId, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr windowHandle, int hotkeyId);
}
