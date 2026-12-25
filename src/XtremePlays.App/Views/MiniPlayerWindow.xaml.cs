using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

/// <summary>Floating mini pill: song name always clear (marquee when long),
/// real-level visualizer, drag anywhere, position remembered by the shell.</summary>
public partial class MiniPlayerWindow : Window
{
    private Storyboard? _marquee;
    private string? _artworkUrl;

    public event EventHandler? PlayPauseRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? PreviousRequested;
    public event EventHandler? ExpandRequested;
    public event EventHandler? HideRequested;

    public MiniPlayerWindow()
    {
        InitializeComponent();
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                FindAncestor<System.Windows.Controls.Button>(source) is null)
            {
                try { DragMove(); } catch { }
            }
        };
        MouseDoubleClick += (_, _) => ExpandRequested?.Invoke(this, EventArgs.Empty);
    }

    public void SetTrack(NowPlayingInfo info)
    {
        MiniTitleText.Text = info.Title;
        MiniCaptionText.Text = info.SourceCaption;
        MiniPlayPauseButton.Content = info.IsPlaying ? "⏸" : "▶";
        if (!string.IsNullOrWhiteSpace(info.ArtworkUrl))
        {
            // Reload only on change (SetTrack runs on every shell
            // play-state update); decode near the 40px tile size.
            if (_artworkUrl != info.ArtworkUrl)
            {
                _artworkUrl = info.ArtworkUrl;
                try
                {
                    MiniArtwork.Source = ShellWindow.DecodeSizedImage(info.ArtworkUrl, 96);
                    MiniArtwork.Visibility = Visibility.Visible;
                    MiniLogoFallback.Visibility = Visibility.Collapsed;
                }
                catch { MiniArtwork.Visibility = Visibility.Collapsed; MiniLogoFallback.Visibility = Visibility.Visible; }
            }
        }
        else
        {
            _artworkUrl = null;
            MiniArtwork.Visibility = Visibility.Collapsed;
            MiniLogoFallback.Visibility = Visibility.Visible;
        }
        Dispatcher.BeginInvoke(StartMarqueeIfNeeded, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void SetLevel(double level, bool playing, double sensitivity, bool reduceMotion)
    {
        foreach (var visualizer in new[] { MiniVisualizer })
        {
            visualizer.Sensitivity = sensitivity;
            visualizer.ReduceMotion = reduceMotion;
            visualizer.SetLevel(level, playing);
        }
    }

    private void StartMarqueeIfNeeded()
    {
        _marquee?.Stop();
        MiniTitleText.RenderTransform = new TranslateTransform();
        MiniTitleText.Measure(new Size(double.PositiveInfinity, 19));
        var overflow = MiniTitleText.DesiredSize.Width - TitleCanvas.ActualWidth;
        if (overflow <= 4 || TitleCanvas.ActualWidth <= 0) return;
        var seconds = overflow / 40.0; // 40 px/s per spec
        var animation = new DoubleAnimation
        {
            From = 0, To = -overflow,
            Duration = TimeSpan.FromSeconds(seconds),
            BeginTime = TimeSpan.FromSeconds(1.2),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        };
        _marquee = new Storyboard();
        _marquee.Children.Add(animation);
        Storyboard.SetTarget(animation, MiniTitleText);
        Storyboard.SetTargetProperty(animation,
            new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
        _marquee.Begin();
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

    private void PlayPause_Click(object sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke(this, EventArgs.Empty);
    private void Next_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke(this, EventArgs.Empty);
    private void Previous_Click(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke(this, EventArgs.Empty);
    private void Expand_Click(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke(this, EventArgs.Empty);
    private void Close_Click(object sender, RoutedEventArgs e) => HideRequested?.Invoke(this, EventArgs.Empty);
}
