using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace XtremePlays.App.Controls;

/// <summary>Real-level visualizer bars. Level comes from WASAPI/router/local
/// peaks (set by the shell each frame); smoothing is fast-attack /
/// slow-release per spec. Paused or silent audio rests near-flat — the bars
/// never dance on a timer.</summary>
public sealed class VisualizerControl : FrameworkElement
{
    public static readonly DependencyProperty BarCountProperty = DependencyProperty.Register(
        nameof(BarCount), typeof(int), typeof(VisualizerControl),
        new FrameworkPropertyMetadata(10, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SensitivityProperty = DependencyProperty.Register(
        nameof(Sensitivity), typeof(double), typeof(VisualizerControl),
        new FrameworkPropertyMetadata(0.7));
    public static readonly DependencyProperty ReduceMotionProperty = DependencyProperty.Register(
        nameof(ReduceMotion), typeof(bool), typeof(VisualizerControl),
        new FrameworkPropertyMetadata(false));

    private double[] _bars = [];
    private double _level;
    private bool _playing;

    public int BarCount { get => (int)GetValue(BarCountProperty); set => SetValue(BarCountProperty, value); }
    public double Sensitivity { get => (double)GetValue(SensitivityProperty); set => SetValue(SensitivityProperty, value); }
    public bool ReduceMotion { get => (bool)GetValue(ReduceMotionProperty); set => SetValue(ReduceMotionProperty, value); }

    /// <summary>Called by the shell on CompositionTarget.Rendering.</summary>
    public void SetLevel(double level, bool playing)
    {
        // Idle: no repaint churn when silent and bars already flat.
        if (!playing && level <= 0 && _bars.All(b => b <= 0)) return;
        _level = Math.Clamp(level, 0, 1);
        _playing = playing;
        if (_bars.Length != BarCount) _bars = new double[BarCount];
        var amplitude = ReduceMotion ? 0.5 : 1.0;
        for (var i = 0; i < _bars.Length; i++)
        {
            // Per-bar profile so a single level still looks musical.
            var profile = 0.55 + 0.45 * Math.Sin(Math.PI * (i + 0.5) / _bars.Length);
            var target = _playing ? Math.Clamp(_level * Sensitivity * 1.6 * profile * amplitude, 0, 1) : 0;
            var coefficient = target > _bars[i] ? 0.55 : 0.10; // fast attack, slow release
            _bars[i] += (target - _bars[i]) * coefficient;
            if (_bars[i] < 0.001) _bars[i] = 0;
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_bars.Length != BarCount) _bars = new double[BarCount];
        var brush = TryFindResource("VisualizerBrush") as Brush ?? Brushes.MediumPurple;
        var gap = 4.5;
        var barWidth = Math.Max(3, (ActualWidth - gap * (BarCount - 1)) / BarCount);
        for (var i = 0; i < BarCount; i++)
        {
            var height = Math.Max(3, _bars[i] * ActualHeight);
            var x = i * (barWidth + gap);
            var y = ActualHeight - height;
            dc.DrawRoundedRectangle(brush, null,
                new Rect(x, y, barWidth, height), barWidth / 2, barWidth / 2);
        }
    }
}
