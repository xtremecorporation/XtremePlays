using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Velopack;
using XtremePlays.App.Models;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

public partial class ShellWindow
{
    private string _updateStatus = "Updates check automatically at launch.";
    private UpdateInfo? _pendingUpdate;
    // Live About developer-photo control, so a finished photo sync can swap
    // the fresh website photo in place without rebuilding the panel.
    private Image? _aboutAvatarImage;

    private void BuildSettingsPanel()
    {
        SettingsContent.Children.Clear();
        var panel = new StackPanel();
        panel.Children.Add(Text("General", "CardTitle"));
        panel.Children.Add(SettingRow("Always on top", "Keep the main window above other apps.",
            Toggle(_prefs.AlwaysOnTop, v => { _prefs.AlwaysOnTop = v; Topmost = v; QueueSave(); })));
        panel.Children.Add(SettingRow("Start with Windows", "Launch X-TREME PLAY'S when you sign in.",
            Toggle(_prefs.StartWithWindows, v => { _prefs.StartWithWindows = v; SetStartWithWindows(v); QueueSave(); })));
        panel.Children.Add(SettingRow("Launch to mini player", "Start as the floating pill instead of the full window.",
            Toggle(_prefs.LaunchToMiniPlayer, v => { _prefs.LaunchToMiniPlayer = v; QueueSave(); })));
        panel.Children.Add(SettingRow("Ad blocking", "Native Brave engine with EasyList + EasyPrivacy.",
            Toggle(_prefs.AdBlockingEnabled, v => _ = SetAdBlockingAsync(v))));
        SettingsContent.Children.Add(Card(panel));

        var recording = new StackPanel();
        recording.Children.Add(Text("Recording", "CardTitle"));
        recording.Children.Add(SettingRow(
            "Hide from screen recording / screen share",
            "The SFX pop-out and mini player stay visible to you but are hidden from " +
            "OBS, screen share and most recorders. The main window stays visible. " +
            "Needs Windows 10 version 2004 or newer; some capture methods may still see them.",
            Toggle(_prefs.HideFromRecording, v =>
            {
                _prefs.HideFromRecording = v;
                var applied = ApplyCapturePrivacy();
                QueueSave();
                if (v && !applied)
                    ShowToast("This Windows version cannot hide windows from capture " +
                              "(needs Windows 10 version 2004 or newer).");
                else
                    ShowToast(v
                        ? "Pop-out and mini player are now hidden from screen recording / share."
                        : "Pop-out and mini player are visible in recordings again.");
            })));
        SettingsContent.Children.Add(Card(recording));

        var hotkeys = new StackPanel();
        hotkeys.Children.Add(Text("Hotkeys", "CardTitle"));
        hotkeys.Children.Add(Text("Click a hotkey, then press a new combination with Ctrl or Alt. Esc cancels; a conflict keeps the old binding.", "CaptionText"));
        hotkeys.Children.Add(SettingRow("Mute voice", "Global hotkey for the microphone mix.",
            HotkeyButton(_prefs.VoiceMuteHotkey, value =>
            {
                _prefs.VoiceMuteHotkey = value;
                RegisterHotkeys();
                QueueSave();
                BuildSettingsPanel();
            })));
        hotkeys.Children.Add(SettingRow("Mute music", "Global hotkey for the music mix.",
            HotkeyButton(_prefs.MusicMuteHotkey, value =>
            {
                _prefs.MusicMuteHotkey = value;
                RegisterHotkeys();
                QueueSave();
                BuildSettingsPanel();
            })));
        SettingsContent.Children.Add(Card(hotkeys));

        var services = new StackPanel();
        services.Children.Add(Text("Service API", "CardTitle"));
        services.Children.Add(Text(
            "Jamendo search needs a free client_id from developer.jamendo.com. Without it, Jamendo " +
            "opens as a WebView service. Audius and Internet Archive need no key. SoundCloud stays " +
            "WebView until its API approval arrives.", "CaptionText"));
        var jamendoBox = new TextBox
        {
            Style = (Style)FindResource("AuroraTextBox"), Text = _prefs.JamendoClientId ?? string.Empty,
            Margin = new Thickness(0, 10, 0, 10)
        };
        services.Children.Add(jamendoBox);
        services.Children.Add(Row(Btn("Save client_id", () =>
        {
            _prefs.JamendoClientId = string.IsNullOrWhiteSpace(jamendoBox.Text) ? null : jamendoBox.Text.Trim();
            QueueSave();
            ShowToast(_prefs.JamendoClientId is null
                ? "Jamendo client_id cleared. WebView fallback is active."
                : "Jamendo client_id saved. API search is active.");
        }, "PrimaryButton")));
        SettingsContent.Children.Add(Card(services));

        var data = new StackPanel();
        data.Children.Add(Text("Data", "CardTitle"));
        data.Children.Add(Text(
            $"Data folder: {AppPaths.DataDirectory}" +
            (AppPaths.IsPortable ? " (portable mode — self-update is off; use Full Setup to update)" : string.Empty)));
        data.Children.Add(Row(
            Btn("Open data folder", () => OpenExternal(AppPaths.DataDirectory)),
            Btn("Export settings backup", ExportSettingsBackup),
            Btn("Clear browser data", ClearBrowserData, "DangerButton"),
            Btn("Reset preferences", ResetPreferences, "DangerButton")));
        SettingsContent.Children.Add(Card(data));


        SettingsContent.Children.Add(UpdateCard());
    }

    private Button HotkeyButton(string current, Action<string> onCaptured)
    {
        var button = Btn(current, () => { });
        button.Click += (_, _) =>
        {
            button.Content = "Press keys… (Esc cancels)";
            button.Focus();
            void Handler(object sender, KeyEventArgs e)
            {
                e.Handled = true;
                button.PreviewKeyDown -= Handler;
                if (e.Key == Key.Escape)
                {
                    button.Content = current;
                    return;
                }
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
                    Key.LeftShift or Key.RightShift)
                {
                    button.PreviewKeyDown += Handler;
                    return;
                }
                var text = HotkeyService.Format(key, Keyboard.Modifiers);
                if (!HotkeyService.TryParse(text, out _, out _))
                {
                    ShowToast("Hotkeys must include Ctrl or Alt. Old binding kept.");
                    button.Content = current;
                    return;
                }
                button.Content = text;
                onCaptured(text);
                ShowToast($"Hotkey set to {text}.");
            }
            button.PreviewKeyDown += Handler;
        };
        return button;
    }

    private static void SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            if (enabled)
                key.SetValue("XtremePlays", $"\"{Environment.ProcessPath}\"");
            else
                key.DeleteValue("XtremePlays", throwOnMissingValue: false);
        }
        catch (Exception ex) { CrashLog.Write("StartWithWindows", ex); }
    }

    private async void ExportSettingsBackup()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export settings backup",
            FileName = $"XtremePlays-Settings-{DateTime.Now:yyyyMMdd}.json",
            Filter = "JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await SavePreferencesAsync();
            await _settingsStore.ExportBackupAsync(dialog.FileName);
            ShowToast("Settings backup exported.");
        }
        catch (Exception ex)
        {
            // async void: an unhandled throw here would crash the app.
            CrashLog.Write("ExportSettingsBackup", ex);
            ShowToast($"Could not export settings backup: {ex.Message}");
        }
    }

    private void ClearBrowserData()
    {
        ConfirmDialog("Clear browser data",
            "This signs you out of every service in the app browser. Bookmarks, downloads, " +
            "plugins and settings stay.",
            "Clear browser data", async () =>
            {
                try
                {
                    foreach (var webView in _webViews.Values)
                    {
                        if (webView.CoreWebView2 is { } core)
                            await core.Profile.ClearBrowsingDataAsync();
                    }
                    ShowToast("Browser data cleared. Sign-ins were removed.");
                }
                catch (Exception ex)
                {
                    CrashLog.Write("ClearBrowserData", ex);
                    ShowToast($"Could not clear browser data: {ex.Message}");
                }
            }, danger: true);
    }

    private void ResetPreferences()
    {
        ConfirmDialog("Reset preferences",
            "Appearance, hotkeys and behaviour return to Aurora Violet dark defaults. " +
            "Bookmarks, downloads and plugins stay.",
            "Reset", () =>
            {
                var bookmarks = _prefs.Bookmarks;
                _prefs = new AppPreferences { Bookmarks = bookmarks };
                ThemeService.Apply(_prefs);
                Topmost = false;
                ApplyCapturePrivacy();
                InvalidateSfxPanelCache();
                _sfxPopOut?.RefreshSounds();
                _sfxPopOut?.RefreshVolume();
                RegisterHotkeys();
                QueueSave();
                BuildNavigation();
                BuildSettingsPanel();
                ShowToast("Preferences reset to Aurora Stage defaults.");
            }, danger: true);
    }

    // ------------------------------------------------------------ About + update
    private Border UpdateCard()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Updates", "CardTitle"));
        panel.Children.Add(Text(
            $"Current version 3.0.6. {_updateStatus}" +
            (AppPaths.IsPortable ? " Portable mode never self-updates — download Full Setup for a new version." : string.Empty)));
        var actions = Row(Btn("Check for updates", () => _ = CheckForUpdatesAsync(quiet: false), "PrimaryButton"));
        if (_pendingUpdate is not null)
            actions.Children.Add(Btn("Install & restart", () => _ = DownloadAndApplyUpdateAsync()));
        panel.Children.Add(actions);
        return Card(panel);
    }

    private async Task CheckForUpdatesAsync(bool quiet)
    {
        if (AppPaths.IsPortable)
        {
            _updateStatus = "Portable mode: use Full Setup to update.";
            if (!quiet) ShowToast(_updateStatus);
            return;
        }
        try
        {
            _updateStatus = "Checking…";
            var update = await _updateService.CheckAsync();
            if (update is null)
            {
                _updateStatus = "You are up to date.";
                if (!quiet) ShowToast("X-TREME PLAY'S is up to date.");
            }
            else
            {
                _pendingUpdate = update;
                _updateStatus = $"Version {update.TargetFullRelease.Version} is available.";
                ShowUpdateDialog(update);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("UpdateCheck", ex);
            _updateStatus = $"Update check failed: {ex.Message}";
            if (!quiet) ShowToast(_updateStatus);
        }
        if (_currentPanel == "settings") BuildSettingsPanel();
        if (_currentPanel == "about") BuildAboutPanel();
    }

    private void ShowUpdateDialog(UpdateInfo update)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Update available", "SectionTitle"));
        panel.Children.Add(Text(
            $"X-TREME PLAY'S {update.TargetFullRelease.Version} is ready. The download is verified " +
            "by Velopack before anything is installed."));
        var notes = update.TargetFullRelease.NotesMarkdown;
        if (!string.IsNullOrWhiteSpace(notes))
            panel.Children.Add(Card(Text(notes.Length > 1200 ? notes[..1200] + "…" : notes)));
        var buttons = Row(
            Btn("Later", CloseDialog),
            Btn("Install & restart", () => { CloseDialog(); _ = DownloadAndApplyUpdateAsync(); }, "PrimaryButton"));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 16, 0, 0);
        panel.Children.Add(buttons);
        ShowDialog(panel);
    }

    private async Task DownloadAndApplyUpdateAsync()
    {
        if (_pendingUpdate is null) return;
        try
        {
            ShowToast("Downloading update…");
            await _updateService.DownloadAsync(_pendingUpdate,
                new Progress<int>(p => _updateStatus = $"Downloading update: {p}%"));
            _updateService.ApplyAndRestart(_pendingUpdate);
        }
        catch (Exception ex)
        {
            CrashLog.Write("UpdateDownload", ex);
            ShowToast($"Update failed: {ex.Message}");
        }
    }


    private void BuildAboutPanel()
    {
        AboutContent.Children.Clear();
        // Crisp text: ClearType + display formatting, solid colours and
        // whole-pixel font sizes. Translucent white / fractional sizes on
        // the gradient hero were what made About look blurry ("ghola").
        System.Windows.Media.TextOptions.SetTextRenderingMode(
            AboutContent, System.Windows.Media.TextRenderingMode.ClearType);
        System.Windows.Media.TextOptions.SetTextFormattingMode(
            AboutContent, System.Windows.Media.TextFormattingMode.Display);
        var textBrush = (Brush)FindResource("TextBrush");
        var secondaryBrush = (Brush)FindResource("TextSecondaryBrush");

        TextBlock Crisp(string text, double size, FontWeight weight, Brush brush, Thickness margin)
            => new()
            {
                Text = text, FontSize = size, FontWeight = weight, Foreground = brush,
                TextWrapping = TextWrapping.Wrap, Margin = margin, LineHeight = size + 6
            };

        // Compact hero: logo tile + name/tagline side by side, no chips,
        // no translucent text over the gradient.
        var hero = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(18),
            Background = (Brush)FindResource("HeroGradientBrush"),
            Margin = new Thickness(0, 0, 0, 14)
        };
        var heroRow = new StackPanel { Orientation = Orientation.Horizontal };
        heroRow.Children.Add(new Border
        {
            Width = 56, Height = 56, CornerRadius = new CornerRadius(12),
            Background = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
            Child = new Image
            {
                // 512px source shown at 56px: decode near display size.
                Source = DecodeSizedImage("pack://application:,,,/Assets/BrandLogo.png", 128),
                Margin = new Thickness(4), Stretch = Stretch.Uniform
            }
        });
        var heroText = new StackPanel
        {
            Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        heroText.Children.Add(Crisp("X-TREME PLAY'S", 22, FontWeights.ExtraBold,
            Brushes.White, new Thickness(0)));
        heroText.Children.Add(Crisp("Your Music. Your Space. Your Play.  ·  Version 3.0.6",
            13, FontWeights.SemiBold, Brushes.White, new Thickness(0, 3, 0, 0)));
        heroRow.Children.Add(heroText);
        hero.Child = heroRow;
        AboutContent.Children.Add(hero);

        // Developer: photo synced fresh from aburayhan.pro.bd on every
        // About open (SyncAvatarAsync); cached/bundled shows instantly
        // and stays if offline. Ellipse + ImageBrush truly clips round —
        // Border.ClipToBounds does not clip to its CornerRadius in WPF.
        var developer = new StackPanel();
        var devRow = new StackPanel { Orientation = Orientation.Horizontal };
        var avatarImage = new Image { Width = 64, Height = 64, Stretch = Stretch.UniformToFill };
        avatarImage.Source = DeveloperPhotoService.CurrentOrBundled();
        _aboutAvatarImage = avatarImage;
        var avatar = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(32),
            Child = avatarImage
        };
        avatar.Clip = new EllipseGeometry(new Point(32, 32), 32, 32);
        devRow.Children.Add(avatar);
        var devText = new StackPanel
        {
            Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        devText.Children.Add(Crisp("Abu Rayhan", 16, FontWeights.Bold, textBrush, new Thickness(0)));
        devText.Children.Add(Crisp("Founder & CEO, X-TREME CORPORATION", 13,
            FontWeights.SemiBold, secondaryBrush, new Thickness(0, 2, 0, 0)));
        devRow.Children.Add(devText);
        developer.Children.Add(devRow);
        developer.Children.Add(new WrapPanel
        {
            Margin = new Thickness(0, 14, 0, 0),
            Children =
            {
                Btn("Website", () => OpenExternal("https://aburayhan.pro.bd")),
                Btn("X-TREME CORPORATION", () => OpenExternal("https://xtcorp.pro.bd")),
                Btn("GitHub", () => OpenExternal("https://github.com/xtremecorporation/XtremePlays")),
            }
        });
        AboutContent.Children.Add(Card(developer));
        AboutContent.Children.Add(UpdateCard());

        // Credits live on the product page; About keeps only this button
        // (no visible URL text).
        var footer = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var creditsButton = Btn("Credits & Licenses",
            () => OpenExternal("https://xtcorp.pro.bd/products/x-treme-plays"), "PrimaryButton");
        creditsButton.HorizontalAlignment = HorizontalAlignment.Center;
        footer.Children.Add(creditsButton);
        footer.Children.Add(Crisp("Made with ❤️ in Bangladesh", 13, FontWeights.SemiBold,
            secondaryBrush, new Thickness(0, 8, 0, 0)));
        AboutContent.Children.Add(footer);
    }

}
