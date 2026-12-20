using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace XtremePlays.App.Views;

/// <summary>
/// Floating mini player pill (Dynamic Island style).
///
/// Behaviour:
///  * Always on top, borderless, not in the taskbar, drag anywhere to move.
///  * It has NO Owner window, so minimizing the main app does not hide it.
///  * Double-click (or closing it, e.g. Alt+F4) asks Shell to restore the
///    main window via RestoreRequested instead of destroying the pill.
///    Shell calls ForceClose() when the app really shuts down.
///  * The pill owns no playback logic: Shell feeds it SetTrack/SetPlaying
///    and listens to the click events, routing them to whichever source is
///    active (browser media keys, Downloads player, ...).
///  * Equalizer bars animate only while playing AND animation is enabled
///    in Appearance (SetAnimationEnabled). Off = fixed bar heights.
/// </summary>
public partial class MiniPlayerWindow : Window
{
    private readonly Storyboard _equalizerStoryboard = new();
    private bool _isPlaying;
    private bool _animationEnabled = true;
    private bool _forceClose;

    public MiniPlayerWindow()
    {
        InitializeComponent();
        BuildEqualizerAnimation();
        PositionBottomRight();
    }

    public event EventHandler? PlayPauseClicked;
    public event EventHandler? NextClicked;
    public event EventHandler? PrevClicked;

    /// <summary>Double-click / close attempt: Shell should restore and
    /// foreground the main window (and usually hide this pill).</summary>
    public event EventHandler? RestoreRequested;

    public bool IsPlaying => _isPlaying;

    /// <summary>Shows the current track name. Null/empty = idle state.</summary>
    public void SetTrack(string? title, string? subtitle = null)
    {
        TrackTitleText.Text = string.IsNullOrWhiteSpace(title)
            ? "Nothing playing"
            : title.Trim();
        TrackStateText.Text = string.IsNullOrWhiteSpace(subtitle)
            ? (_isPlaying ? "Now playing" : "X-TREME PLAY'S")
            : subtitle.Trim();
        ToolTip = string.IsNullOrWhiteSpace(title)
            ? "X-TREME PLAY'S mini player — double-click to open the app"
            : $"{title.Trim()} — double-click to open the app";
    }

    /// <summary>Switches play/pause glyph and equalizer motion.</summary>
    public void SetPlaying(bool isPlaying)
    {
        _isPlaying = isPlaying;
        PlayGlyph.Visibility = isPlaying ? Visibility.Collapsed : Visibility.Visible;
        PauseGlyph.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;
        UpdateEqualizer();
    }

    /// <summary>Appearance animation toggle. Off = static equalizer bars.</summary>
    public void SetAnimationEnabled(bool enabled)
    {
        _animationEnabled = enabled;
        UpdateEqualizer();
    }

    /// <summary>Real shutdown path (app exit). Normal Close() only hides.</summary>
    public void ForceClose()
    {
        _forceClose = true;
        _equalizerStoryboard.Stop(this);
        Close();
    }

    /// <summary>Default spot: bottom-right of the working area. Shell may
    /// restore a saved Left/Top after constructing instead.</summary>
    public void PositionBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 18;
        Top = area.Bottom - Height - 18;
    }

    private void UpdateEqualizer()
    {
        if (_isPlaying && _animationEnabled)
        {
            _equalizerStoryboard.Begin(this, isControllable: true);
        }
        else
        {
            _equalizerStoryboard.Stop(this);
            // Stop() returns bars to their XAML heights: the static look.
        }
    }

    private void BuildEqualizerAnimation()
    {
        // Different period/phase per bar so it reads as music, not a metronome.
        AddBarAnimation(EqBar1, from: 0.45, to: 1.35, milliseconds: 420);
        AddBarAnimation(EqBar2, from: 1.25, to: 0.5, milliseconds: 340);
        AddBarAnimation(EqBar3, from: 0.55, to: 1.5, milliseconds: 510);
        AddBarAnimation(EqBar4, from: 1.1, to: 0.45, milliseconds: 380);
    }

    private void AddBarAnimation(Border bar, double from, double to, int milliseconds)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(animation, bar);
        Storyboard.SetTargetProperty(
            animation, new PropertyPath("RenderTransform.ScaleY"));
        _equalizerStoryboard.Children.Add(animation);
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) =>
        PlayPauseClicked?.Invoke(this, EventArgs.Empty);

    private void NextButton_Click(object sender, RoutedEventArgs e) =>
        NextClicked?.Invoke(this, EventArgs.Empty);

    private void PrevButton_Click(object sender, RoutedEventArgs e) =>
        PrevClicked?.Invoke(this, EventArgs.Empty);

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Buttons handle their own clicks; anywhere else drags the pill.
        // A double-click is handled separately and must not start a drag.
        if (e.ClickCount == 1 && e.ButtonState == MouseButtonState.Pressed &&
            !IsInsideButton(e.OriginalSource))
        {
            try { DragMove(); } catch { /* mouse released mid-drag */ }
        }
    }

    private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource))
            return;
        RestoreRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>OriginalSource is usually the glyph Path inside a button,
    /// not the button itself, so walk up the visual tree.</summary>
    private static bool IsInsideButton(object? source)
    {
        var current = source as DependencyObject;
        while (current is not null)
        {
            if (current is Button)
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_forceClose)
        {
            // Alt+F4 / system close = "bring the app back", not destroy.
            e.Cancel = true;
            Hide();
            RestoreRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        base.OnClosing(e);
    }
}
