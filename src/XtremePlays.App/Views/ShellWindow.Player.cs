using System.Windows;
using System.Windows.Controls;
using XtremePlays.App.Models;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

public partial class ShellWindow
{
    private bool _seeking;
    private string? _playerArtworkUrl;

    private void UpdateNowPlaying()
    {
        var download = _downloads.CurrentTrack is { } track
            ? (track.Title, track.Artist) : ((string, string?)?)null;
        var api = _apiTrack is { } a ? (a.Title, a.Artist, a.ServiceName) : ((string, string, string)?)null;
        var browser = ActiveWebView()?.CoreWebView2 is { } core
            ? (core.DocumentTitle, MusicServices.ById(_activeServiceId).Name)
            : ((string, string)?)null;
        var playing = _downloads.IsPlaying || _browserPlaying;
        _nowPlaying = TitleResolver.Resolve(download, api, _mediaSession, browser, playing);
        if (_apiTrack?.ArtworkUrl is { } artwork)
            _nowPlaying = _nowPlaying with { ArtworkUrl = artwork };
        PlayerTitleText.Text = _nowPlaying.Title;
        PlayerCaptionText.Text = _nowPlaying.SourceCaption;
        PlayPauseButton.Content = playing ? "⏸" : "▶";
        if (!string.IsNullOrWhiteSpace(_nowPlaying.ArtworkUrl))
        {
            // Only reload when the artwork actually changed; this runs
            // on every play-state/title update.
            if (_playerArtworkUrl != _nowPlaying.ArtworkUrl)
            {
                _playerArtworkUrl = _nowPlaying.ArtworkUrl;
                try
                {
                    PlayerArtwork.Source = DecodeSizedImage(_nowPlaying.ArtworkUrl, 112);
                    PlayerArtwork.Visibility = Visibility.Visible;
                    PlayerLogoFallback.Visibility = Visibility.Collapsed;
                }
                catch { PlayerArtwork.Visibility = Visibility.Collapsed; PlayerLogoFallback.Visibility = Visibility.Visible; }
            }
        }
        else
        {
            _playerArtworkUrl = null;
            PlayerArtwork.Visibility = Visibility.Collapsed;
            PlayerLogoFallback.Visibility = Visibility.Visible;
        }
        // Mini pill shows the SFX while one is playing; music display
        // returns when it ends/stops.
        _mini?.SetTrack(_sfx.CurrentSound is { } sfx
            ? new NowPlayingInfo(sfx.Name, "SFX · Soundboard — tap ⏸ to stop", true)
            : _nowPlaying);
        if (_tray is not null)
            _tray.Text = _nowPlaying.Title.Length > 60 ? _nowPlaying.Title[..60] : _nowPlaying.Title;
    }

    private double CurrentLevel()
    {
        // Real level only: what the user hears (WASAPI peak), the sharing
        // mix, or local playback peaks — whichever is actually sounding.
        var level = Math.Max(_levelMeter.Peak, _localMonitor.PeakLevel);
        if (_sharing) level = Math.Max(level, Math.Max(_router.MusicLevel, _router.OutputLevel));
        level = Math.Max(level, Math.Max(_sfx.PeakLevel, _downloads.PeakLevel));
        return Math.Clamp(level, 0, 1);
    }

    private long _lastRenderTick;
    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_loaded) return;
        // ~30 fps is plenty for bars/seek; every-frame UI work steals
        // cycles from WebView playback on low-end PCs (music lag).
        var now = Environment.TickCount64;
        if (now - _lastRenderTick < 33) return;
        _lastRenderTick = now;
        // Skip visualizer/seek UI work for windows nobody can see
        // (main minimized/hidden to tray, mini hidden). Audio and the
        // keep-alive WebViews are untouched.
        var mainVisible = IsVisible && WindowState != WindowState.Minimized;
        var miniVisible = _mini is { IsVisible: true };
        if (!mainVisible && !miniVisible) return;
        var playing = _downloads.IsPlaying || _browserPlaying || _sfx.HasActiveSounds;
        var level = playing ? CurrentLevel() : 0;
        var sensitivity = _prefs.VisualizerSensitivity / 100.0;
        if (mainVisible)
        {
            PlayerVisualizer.Sensitivity = sensitivity;
            PlayerVisualizer.ReduceMotion = _prefs.ReduceMotion;
            PlayerVisualizer.SetLevel(level, playing);
        }
        if (miniVisible) _mini!.SetLevel(level, playing, sensitivity, _prefs.ReduceMotion);
        if (!mainVisible) return;
        // Seek/time for offline playback.
        if (_downloads.CurrentTrack is not null && !_seeking)
        {
            var duration = _downloads.Duration;
            var position = _downloads.Position;
            SeekSlider.Value = duration.TotalSeconds > 0 ? position.TotalSeconds / duration.TotalSeconds * 100 : 0;
            PlayerTimeText.Text = $"{position:mm\\:ss} / {duration:mm\\:ss}";
        }
        else if (_downloads.CurrentTrack is null)
        {
            PlayerTimeText.Text = string.Empty;
        }
    }

    private void TogglePlayPause()
    {
        if (_downloads.CurrentTrack is not null)
        {
            _downloads.TogglePlayPause();
            UpdateNowPlaying();
            return;
        }
        // Browser transport via media keys script on the active service.
        _ = SendBrowserMediaKeyAsync("playpause");
        _ = PollBrowserStateSoonAsync();
    }

    private void StepTrack(int direction)
    {
        if (_downloads.CurrentTrack is not null || _downloads.Tracks.Count > 0 && _apiTrack is null && !_browserPlaying)
        {
            if (direction > 0) _downloads.Next(); else _downloads.Previous();
            UpdateNowPlaying();
            return;
        }
        _ = SendBrowserMediaKeyAsync(direction > 0 ? "next" : "previous");
    }

    private async Task SendBrowserMediaKeyAsync(string action)
    {
        var webView = ActiveWebView();
        if (webView?.CoreWebView2 is null)
        {
            ShowToast("Open a service or a downloaded track first.");
            return;
        }
        var script = action switch
        {
            "playpause" => "(function(){var m=document.querySelector('video,audio');if(m){m.paused?m.play():m.pause();return 'ok';}return 'none';})()",
            "next" => "(function(){var b=document.querySelector('[aria-label=\"Next\" i],[title=\"Next\" i],.ytp-next-button');if(b){b.click();return 'ok';}return 'none';})()",
            _ => "(function(){var b=document.querySelector('[aria-label=\"Previous\" i],[title=\"Previous\" i],.ytp-prev-button');if(b){b.click();return 'ok';}return 'none';})()"
        };
        try { await webView.CoreWebView2.ExecuteScriptAsync(script); }
        catch (Exception ex) { CrashLog.Write("BrowserTransport", ex); }
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlayPause();
    private void Next_Click(object sender, RoutedEventArgs e) => StepTrack(+1);
    private void Previous_Click(object sender, RoutedEventArgs e) => StepTrack(-1);

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        _downloads.Shuffle = !_downloads.Shuffle;
        ShuffleButton.Content = _downloads.Shuffle ? "⇄✓" : "⇄";
        ShowToast(_downloads.Shuffle ? "Shuffle on (Downloads)" : "Shuffle off");
    }

    private void Repeat_Click(object sender, RoutedEventArgs e)
    {
        _downloads.RepeatMode = _downloads.RepeatMode switch
        {
            DownloadRepeatMode.Off => DownloadRepeatMode.All,
            DownloadRepeatMode.All => DownloadRepeatMode.One,
            _ => DownloadRepeatMode.Off
        };
        RepeatButton.Content = _downloads.RepeatMode switch
        {
            DownloadRepeatMode.All => "↻A",
            DownloadRepeatMode.One => "↻1",
            _ => "↻"
        };
        ShowToast($"Repeat: {_downloads.RepeatMode}");
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loaded || _downloads.CurrentTrack is null) return;
        if (System.Windows.Input.Mouse.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
        _seeking = true;
        var duration = _downloads.Duration;
        if (duration.TotalSeconds > 0)
            _downloads.Seek(TimeSpan.FromSeconds(duration.TotalSeconds * e.NewValue / 100));
        _seeking = false;
    }

    private void SfxVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loaded || _syncingSfxVolume) return;
        SetSfxVolumePercent((int)e.NewValue);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loaded) return;
        _prefs.PlayerVolumePercent = (int)e.NewValue;
        _downloads.Volume = (float)(e.NewValue / 100);
        _ = SetBrowserVolumeAsync(e.NewValue / 100);
        QueueSave();
    }

    private async Task SetBrowserVolumeAsync(double volume)
    {
        var webView = ActiveWebView();
        if (webView?.CoreWebView2 is null) return;
        try
        {
            await webView.CoreWebView2.ExecuteScriptAsync(
                $"document.querySelectorAll('video,audio').forEach(m=>m.volume={volume.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)})");
        }
        catch { /* page may not allow it; player volume still applies to downloads */ }
    }

    // ------------------------------------------------------------ mini pill
    private void MiniPlayerButton_Click(object sender, RoutedEventArgs e) => ToggleMini();

    private void ToggleMini()
    {
        if (_mini is { IsVisible: true })
        {
            _prefs.MiniLeft = _mini.Left;
            _prefs.MiniTop = _mini.Top;
            _mini.Hide();
            QueueSave();
        }
        else ShowMini();
    }

    private void ShowMini()
    {
        if (_mini is null)
        {
            _mini = new MiniPlayerWindow();
            _mini.PlayPauseRequested += (_, _) =>
            {
                if (_sfx.HasActiveSounds) { _sfx.StopAll(); UpdateNowPlaying(); }
                else TogglePlayPause();
            };
            _mini.NextRequested += (_, _) => StepTrack(+1);
            _mini.PreviousRequested += (_, _) => StepTrack(-1);
            _mini.ExpandRequested += (_, _) => RestoreFromTrayOrMini();
            _mini.HideRequested += (_, _) => ToggleMini();
            _mini.LocationChanged += (_, _) =>
            {
                if (_mini is not null)
                {
                    _prefs.MiniLeft = _mini.Left;
                    _prefs.MiniTop = _mini.Top;
                }
            };
        }
        if (_prefs.MiniLeft is { } left && _prefs.MiniTop is { } top)
        {
            _mini.Left = Math.Clamp(left, 0, SystemParameters.VirtualScreenWidth - 200);
            _mini.Top = Math.Clamp(top, 0, SystemParameters.VirtualScreenHeight - 100);
        }
        else
        {
            _mini.Left = SystemParameters.WorkArea.Right - _mini.Width - 24;
            _mini.Top = SystemParameters.WorkArea.Bottom - _mini.Height - 24;
        }
        _mini.SetTrack(_nowPlaying);
        _mini.Show();
        ApplyCapturePrivacy();
    }
}
