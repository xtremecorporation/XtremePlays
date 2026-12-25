using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using XtremePlays.App.Controls;
using XtremePlays.App.Models;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

public partial class ShellWindow
{
    private void BuildAppearancePanel()
    {
        AppearanceContent.Children.Clear();

        // Palettes
        var palettePanel = new StackPanel();
        palettePanel.Children.Add(Text("Palette", "CardTitle"));
        palettePanel.Children.Add(Text("12 palettes. Switching is instant, animated and saved automatically.", "CaptionText"));
        var grid = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var palette in ThemeService.Palettes)
        {
            var captured = palette;
            var selected = ThemeService.ResolvePalette(_prefs.ThemePaletteId).Id == palette.Id;
            var inner = new StackPanel();
            var orb = new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(21),
                Background = new LinearGradientBrush(
                    ThemeService.C(palette.Primary), ThemeService.C(palette.Secondary),
                    new Point(0, 0), new Point(1, 1)),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            inner.Children.Add(orb);
            inner.Children.Add(new TextBlock
            {
                Text = palette.Name + (selected ? "  ✓" : string.Empty),
                FontSize = 12, FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextBrush"), Margin = new Thickness(0, 8, 0, 0)
            });
            var card = new Border
            {
                Width = 158, Height = 104, CornerRadius = new CornerRadius(20),
                Padding = new Thickness(14), Margin = new Thickness(0, 0, 12, 12),
                Background = (Brush)FindResource(selected ? "GlassRaisedBrush" : "GlassBrush"),
                BorderBrush = (Brush)FindResource(selected ? "SecondaryBrush" : "GlassStrokeBrush"),
                BorderThickness = new Thickness(selected ? 1.6 : 1),
                Child = inner, Cursor = System.Windows.Input.Cursors.Hand
            };
            card.MouseLeftButtonUp += (_, _) =>
            {
                _prefs.ThemePaletteId = captured.Id;
                ThemeService.Apply(_prefs);
                QueueSave();
                BuildAppearancePanel();
                ShowToast($"{captured.Name} applied.");
            };
            grid.Children.Add(card);
        }
        palettePanel.Children.Add(grid);
        AppearanceContent.Children.Add(Card(palettePanel));

        // Theme
        var themePanel = new StackPanel();
        themePanel.Children.Add(Text("Theme", "CardTitle"));
        var themeRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (mode, label) in new[]
                 { (AppThemeMode.Dark, "Dark"), (AppThemeMode.Light, "Light"), (AppThemeMode.System, "System") })
        {
            var captured = mode;
            themeRow.Children.Add(Btn(label, () =>
            {
                _prefs.AppThemeMode = captured;
                ThemeService.Apply(_prefs);
                QueueSave();
                BuildAppearancePanel();
            }, _prefs.AppThemeMode == mode ? "ChipButtonSelected" : "ChipButton"));
        }
        themePanel.Children.Add(themeRow);
        AppearanceContent.Children.Add(Card(themePanel));

        // Glass / glow / shape
        var glassPanel = new StackPanel();
        glassPanel.Children.Add(Text("Glass, glow and shape", "CardTitle"));
        glassPanel.Children.Add(SliderSetting("Glow intensity", "Aurora light behind the glass",
            _prefs.GlowIntensity * 100, 0, 100, v =>
            {
                _prefs.GlowIntensity = v / 100;
                ThemeService.Apply(_prefs, animate: false);
                QueueSave();
            }));
        glassPanel.Children.Add(SliderSetting("Glass blur", "Frosting strength of panels",
            _prefs.GlassBlur, 0, 48, v =>
            {
                _prefs.GlassBlur = v;
                QueueSave();
            }));
        glassPanel.Children.Add(SliderSetting("Corner radius", "Roundness of cards and panels",
            _prefs.CornerRadiusScale * 100, 40, 160, v =>
            {
                _prefs.CornerRadiusScale = v / 100;
                ThemeService.Apply(_prefs, animate: false);
                QueueSave();
            }));
        glassPanel.Children.Add(SliderSetting("Visualizer sensitivity", "How strongly bars follow the real level",
            _prefs.VisualizerSensitivity, 10, 150, v =>
            {
                _prefs.VisualizerSensitivity = (int)v;
                QueueSave();
            }));
        AppearanceContent.Children.Add(Card(glassPanel));

        // Motion
        var motion = new StackPanel();
        motion.Children.Add(Text("Motion", "CardTitle"));
        motion.Children.Add(SettingRow("Animations", "Screen transitions, hover lift and aurora drift.",
            Toggle(_prefs.AnimationsEnabled, v => { _prefs.AnimationsEnabled = v; QueueSave(); })));
        motion.Children.Add(SettingRow("Floating mini player", "Show the mini pill when the window minimises or closes.",
            Toggle(_prefs.MiniPlayerEnabled, v =>
            {
                _prefs.MiniPlayerEnabled = v;
                QueueSave();
                if (!v) _mini?.Hide();
            })));
        motion.Children.Add(SettingRow("Dynamic accent", "Blend the palette toward the current artwork colour.",
            Toggle(_prefs.DynamicAccent, v => { _prefs.DynamicAccent = v; QueueSave(); })));
        motion.Children.Add(SettingRow("Reduce motion", "Instant fades, static aurora, calmer visualizer.",
            Toggle(_prefs.ReduceMotion, v =>
            {
                _prefs.ReduceMotion = v;
                ThemeService.Apply(_prefs, animate: false);
                QueueSave();
            })));
        AppearanceContent.Children.Add(Card(motion));

        // Live preview
        var preview = new StackPanel();
        preview.Children.Add(Text("Live preview", "CardTitle"));
        var mock = new Border
        {
            CornerRadius = new CornerRadius(20), Padding = new Thickness(16),
            Background = (Brush)FindResource("BackgroundBrush"),
            BorderBrush = (Brush)FindResource("GlassStrokeBrush"), BorderThickness = new Thickness(1)
        };
        var mockGrid = new Grid();
        mockGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        mockGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mockSide = new Border
        {
            CornerRadius = new CornerRadius(16), Padding = new Thickness(10),
            Background = (Brush)FindResource("GlassBrush"),
            Child = new StackPanel
            {
                Children =
                {
                    new Border
                    {
                        CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 5, 8, 5),
                        Background = (Brush)FindResource("GradientBrush"),
                        Child = new TextBlock { Text = "Home", FontSize = 11, FontWeight = FontWeights.Bold,
                            Foreground = (Brush)FindResource("OnGradientBrush") }
                    },
                    new TextBlock { Text = "SFX Board", FontSize = 11, Margin = new Thickness(8, 8, 0, 0),
                        Foreground = (Brush)FindResource("TextSecondaryBrush") },
                    new TextBlock { Text = "Plugins", FontSize = 11, Margin = new Thickness(8, 6, 0, 0),
                        Foreground = (Brush)FindResource("TextSecondaryBrush") }
                }
            }
        };
        mockGrid.Children.Add(mockSide);
        var mockMain = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        mockMain.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(16), Padding = new Thickness(14),
            Background = (Brush)FindResource("HeroGradientBrush"),
            Child = new TextBlock
            {
                Text = "Your Music. Your Space. Your Play.", FontSize = 15,
                FontWeight = FontWeights.ExtraBold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap
            }
        });
        mockMain.Children.Add(new VisualizerControl { BarCount = 12, Height = 34, Margin = new Thickness(0, 12, 0, 0) });
        mockMain.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(0, 12, 0, 0),
            Background = (Brush)FindResource("MiniGlassBrush"),
            Child = new TextBlock
            {
                Text = _nowPlaying.Title, FontSize = 12, FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextBrush"), TextTrimming = TextTrimming.CharacterEllipsis
            }
        });
        Grid.SetColumn(mockMain, 1);
        mockGrid.Children.Add(mockMain);
        mock.Child = mockGrid;
        preview.Children.Add(mock);
        AppearanceContent.Children.Add(Card(preview));
    }

    private Grid SliderSetting(string title, string caption, double value, double min, double max,
        Action<double> onChanged)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        var labels = new StackPanel();
        labels.Children.Add(new TextBlock
        {
            Text = title, FontSize = 13.5, FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextBrush")
        });
        labels.Children.Add(Text(caption, "CaptionText"));
        grid.Children.Add(labels);
        var slider = new Slider
        {
            Style = (Style)FindResource("AuroraSlider"), Minimum = min, Maximum = max, Value = value,
            VerticalAlignment = VerticalAlignment.Center
        };
        var valueText = new TextBlock
        {
            Text = $"{value:0}", FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("SecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
        };
        slider.ValueChanged += (_, e) =>
        {
            valueText.Text = $"{e.NewValue:0}";
            if (!_refreshing) onChanged(e.NewValue);
        };
        Grid.SetColumn(slider, 1);
        grid.Children.Add(slider);
        Grid.SetColumn(valueText, 2);
        grid.Children.Add(valueText);
        return grid;
    }
}
