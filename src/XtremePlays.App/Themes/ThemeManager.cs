using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace XtremePlays.App.Themes
{
    /// <summary>
    /// One selectable colour palette. Layout and control styles never change;
    /// only the brush resources derived from these colours change.
    /// Hex values are "#RRGGBB" strings so they can be stored in settings
    /// and shown in the Appearance panel without conversion.
    /// </summary>
    public sealed record ThemePalette(
        string Id,
        string Name,
        string Primary,
        string Secondary,
        string Tertiary,
        string DarkBackground)
    {
        // Brush properties are computed on each get (frozen, cheap) rather
        // than cached in fields, so record equality stays purely value-based.

        /// <summary>Primary accent as a frozen brush, for XAML binding.</summary>
        public Brush PrimaryBrush => FrozenBrush(Primary);

        /// <summary>Secondary accent as a frozen brush, for XAML binding.</summary>
        public Brush SecondaryBrush => FrozenBrush(Secondary);

        /// <summary>Tertiary accent as a frozen brush, for XAML binding.</summary>
        public Brush TertiaryBrush => FrozenBrush(Tertiary);

        /// <summary>Dark-mode background as a frozen brush, for XAML binding.</summary>
        public Brush BackgroundBrush => FrozenBrush(DarkBackground);

        /// <summary>
        /// Three-stop gradient (primary to secondary to tertiary) for the
        /// palette swatch shown in the Appearance dropdown/list.
        /// </summary>
        public Brush SwatchBrush
        {
            get
            {
                var gradient = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                };
                gradient.GradientStops.Add(
                    new GradientStop(ThemeManager.ParseColor(Primary), 0.0));
                gradient.GradientStops.Add(
                    new GradientStop(ThemeManager.ParseColor(Secondary), 0.55));
                gradient.GradientStops.Add(
                    new GradientStop(ThemeManager.ParseColor(Tertiary), 1.0));
                gradient.Freeze();
                return gradient;
            }
        }

        private static Brush FrozenBrush(string hex)
        {
            var brush = new SolidColorBrush(ThemeManager.ParseColor(hex));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// Owns every theme brush resource. Call <see cref="Apply"/> once at
    /// startup and again whenever the Appearance settings change; all XAML
    /// that references the brush keys through DynamicResource updates live.
    /// </summary>
    public static class ThemeManager
    {
        public const string DefaultPaletteId = "neon-violet";

        /// <summary>
        /// The twelve palettes. Each one is a deliberately different hue
        /// family (no near-duplicate pairs such as blue + sky-blue).
        /// </summary>
        public static IReadOnlyList<ThemePalette> Palettes { get; } = new[]
        {
            //            Id                Name             Primary    Secondary  Tertiary   DarkBackground
            new ThemePalette("neon-violet",  "Neon Violet",   "#7C5CFF", "#22D3EE", "#F472B6", "#080B18"),
            new ThemePalette("ocean-blue",   "Ocean Blue",    "#0B84FF", "#00E5A0", "#FFD166", "#04101F"),
            new ThemePalette("emerald",      "Emerald Green", "#10B981", "#A3E635", "#F59E0B", "#04150E"),
            new ThemePalette("crimson",      "Crimson Red",   "#DC2626", "#F97316", "#FACC15", "#180608"),
            new ThemePalette("amber-gold",   "Amber Gold",    "#FFB020", "#FF5C38", "#7C5CFF", "#171006"),
            new ThemePalette("sakura",       "Sakura Pink",   "#EC4899", "#A78BFA", "#67E8F9", "#1A0812"),
            new ThemePalette("lime-punch",   "Lime Punch",    "#A3E635", "#FACC15", "#06B6D4", "#0E1604"),
            new ThemePalette("tangerine",    "Tangerine",     "#F97316", "#EF4444", "#FACC15", "#180B04"),
            new ThemePalette("ice-silver",   "Ice Silver",    "#9FB3C8", "#E2E8F0", "#38BDF8", "#0B0F14"),
            new ThemePalette("rosewood",     "Rosewood",      "#9F1239", "#C08497", "#EAB308", "#170A0E"),
            new ThemePalette("midnight-teal", "Midnight Teal", "#14B8A6", "#818CF8", "#FBBF24", "#041414"),
            new ThemePalette("royal-magenta", "Royal Magenta", "#D946EF", "#7C3AED", "#FACC15", "#16061C"),
        };

        /// <summary>Palette applied most recently (default until Apply runs).</summary>
        public static ThemePalette Current { get; private set; } = Palettes[0];

        /// <summary>True when the most recent Apply used dark mode.</summary>
        public static bool IsDarkMode { get; private set; } = true;

        /// <summary>
        /// Applies a palette to Application.Current.Resources.
        /// </summary>
        /// <param name="paletteId">
        /// One of <see cref="ThemePalette.Id"/>; unknown ids fall back to
        /// Neon Violet instead of throwing, so a stale settings file can
        /// never stop the app from starting.
        /// </param>
        /// <param name="darkMode">
        /// True for the palette's dark background; false derives a light
        /// background and dark text from the same accents.
        /// </param>
        /// <param name="glowIntensity">
        /// 0.0 (no glow) to 1.0 (strongest glow). Values outside the range
        /// are clamped. Drives AccentSoftBrush opacity and the shared
        /// AccentGlowEffect drop shadow.
        /// </param>
        /// <param name="animationsEnabled">
        /// False sets the AnimationDuration resource to zero, which turns
        /// the control-template storyboards into instant state changes.
        /// </param>
        public static void Apply(
            string paletteId,
            bool darkMode,
            double glowIntensity,
            bool animationsEnabled)
        {
            ThemePalette palette = FindPalette(paletteId);
            Current = palette;
            IsDarkMode = darkMode;

            double glow = Math.Clamp(glowIntensity, 0.0, 1.0);

            Color primary = ParseColor(palette.Primary);
            Color secondary = ParseColor(palette.Secondary);
            Color tertiary = ParseColor(palette.Tertiary);
            Color darkBackground = ParseColor(palette.DarkBackground);

            Color background;
            Color panel;
            Color panelBorder;
            Color primaryText;
            Color secondaryText;
            Color input;
            Color hover;
            Color danger;

            if (darkMode)
            {
                background = darkBackground;
                // Frosted glass: background lifted slightly toward white,
                // kept translucent so the animated orbs show through.
                panel = WithAlpha(Blend(darkBackground, Colors.White, 0.07), 0.88);
                panelBorder = WithAlpha(primary, 0.28);
                primaryText = Blend(Colors.White, primary, 0.06);
                secondaryText = Blend(primaryText, darkBackground, 0.42);
                input = WithAlpha(Blend(darkBackground, Colors.Black, 0.35), 0.78);
                hover = WithAlpha(primary, 0.16);
                danger = ParseColor("#F43F5E");
            }
            else
            {
                // Same accents, light surfaces: near-white background tinted
                // with the primary, dark text tinted the same way.
                background = Blend(Colors.White, primary, 0.07);
                panel = WithAlpha(Blend(Colors.White, primary, 0.04), 0.86);
                panelBorder = WithAlpha(primary, 0.32);
                primaryText = Blend(Colors.Black, primary, 0.14);
                secondaryText = Blend(primaryText, Colors.White, 0.42);
                input = WithAlpha(Colors.White, 0.92);
                hover = WithAlpha(primary, 0.13);
                danger = ParseColor("#DC2626");
            }

            // Soft accent wash behind selected items; stronger with glow.
            Color accentSoft = WithAlpha(primary, 0.10 + (0.24 * glow));

            ResourceDictionary resources = Application.Current.Resources;
            resources["AppBackgroundBrush"] = FrozenBrush(background);
            resources["PanelBrush"] = FrozenBrush(panel);
            resources["PanelBorderBrush"] = FrozenBrush(panelBorder);
            resources["PrimaryTextBrush"] = FrozenBrush(primaryText);
            resources["SecondaryTextBrush"] = FrozenBrush(secondaryText);
            resources["AccentBrush"] = FrozenBrush(primary);
            resources["Accent2Brush"] = FrozenBrush(secondary);
            resources["Accent3Brush"] = FrozenBrush(tertiary);
            resources["AccentSoftBrush"] = FrozenBrush(accentSoft);
            resources["InputBrush"] = FrozenBrush(input);
            resources["HoverBrush"] = FrozenBrush(hover);
            resources["DangerBrush"] = FrozenBrush(danger);

            resources["AccentGlowEffect"] = new DropShadowEffect
            {
                Color = primary,
                BlurRadius = 8.0 + (32.0 * glow),
                ShadowDepth = 0.0,
                Direction = 0.0,
                Opacity = glow <= 0.0 ? 0.0 : 0.18 + (0.62 * glow),
                RenderingBias = RenderingBias.Quality,
            };

            resources["AnimationDuration"] = animationsEnabled
                ? new Duration(TimeSpan.FromMilliseconds(180))
                : new Duration(TimeSpan.Zero);
        }

        /// <summary>Finds a palette by id, or returns the default palette.</summary>
        public static ThemePalette FindPalette(string? paletteId)
        {
            if (!string.IsNullOrWhiteSpace(paletteId))
            {
                foreach (ThemePalette palette in Palettes)
                {
                    if (string.Equals(palette.Id, paletteId, StringComparison.OrdinalIgnoreCase))
                    {
                        return palette;
                    }
                }
            }

            return Palettes[0];
        }

        internal static Color ParseColor(string hex)
        {
            // Palette hex values are authored in this file, so a parse
            // failure is a programming error and should surface loudly.
            return (Color)ColorConverter.ConvertFromString(hex);
        }

        private static SolidColorBrush FrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        /// <summary>Linear blend: amount 0 returns <paramref name="from"/>, 1 returns <paramref name="to"/>.</summary>
        private static Color Blend(Color from, Color to, double amount)
        {
            double t = Math.Clamp(amount, 0.0, 1.0);
            return Color.FromRgb(
                (byte)Math.Round(from.R + ((to.R - from.R) * t)),
                (byte)Math.Round(from.G + ((to.G - from.G) * t)),
                (byte)Math.Round(from.B + ((to.B - from.B) * t)));
        }

        private static Color WithAlpha(Color color, double opacity)
        {
            byte alpha = (byte)Math.Round(Math.Clamp(opacity, 0.0, 1.0) * 255.0);
            return Color.FromArgb(alpha, color.R, color.G, color.B);
        }
    }
}
