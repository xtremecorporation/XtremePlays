using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using XtremePlays.App.Models;

namespace XtremePlays.App.Services;

public sealed record Palette(string Id, string Name, string Primary, string Secondary, string Accent);

/// <summary>Aurora Stage tokens: 12 palettes x dark/light/system, applied
/// live by swapping brush resources (views only use DynamicResource).</summary>
public static class ThemeService
{
    // iPhone-style premium palettes (Apple system-colour family): rich
    // accent hues used sparingly on a deep neutral graphite base with
    // glossy glass surfaces — never flooding the whole app one colour.
    public static readonly IReadOnlyList<Palette> Palettes =
    [
        new("aurora-violet", "Aurora Violet", "#5E5CE6", "#BF5AF2", "#64D2FF"),
        new("neon-cyan", "Pacific Blue", "#0A84FF", "#30B0C7", "#64D2FF"),
        new("sunset-coral", "Sunset Coral", "#FF375F", "#FF9F0A", "#FFD60A"),
        new("emerald-pulse", "Emerald Pulse", "#30D158", "#63E6BE", "#30B0C7"),
        new("royal-gold", "Royal Gold", "#D9A441", "#AC8E68", "#FF9F0A"),
        new("rose-quartz", "Rose Quartz", "#FF6482", "#BF5AF2", "#FF375F"),
        new("ocean-deep", "Ocean Deep", "#0A84FF", "#5E5CE6", "#64D2FF"),
        new("crimson-beat", "Crimson Beat", "#FF453A", "#FF375F", "#FF9F0A"),
        new("lime-volt", "Sage Lime", "#A8C256", "#30D158", "#FFD60A"),
        new("peach-sorbet", "Apricot Glow", "#FF8A5C", "#FF6482", "#BF5AF2"),
        new("mono-graphite", "Mono Graphite", "#8E8E93", "#636366", "#30B0C7"),
        new("sakura-dream", "Sakura Dream", "#F28BB4", "#BF5AF2", "#FF6482"),
    ];

    // 2.x palette ids -> nearest 3.0 palette, so old settings keep their colour.
    private static readonly Dictionary<string, string> LegacyIds = new()
    {
        ["neon-violet"] = "aurora-violet", ["ocean-blue"] = "ocean-deep",
        ["emerald"] = "emerald-pulse", ["crimson"] = "crimson-beat",
        ["amber-gold"] = "royal-gold", ["sakura"] = "sakura-dream",
        ["lime-punch"] = "lime-volt", ["tangerine"] = "peach-sorbet",
        ["ice-silver"] = "mono-graphite", ["rosewood"] = "rose-quartz",
        ["midnight-teal"] = "neon-cyan", ["royal-magenta"] = "rose-quartz",
    };

    public static Palette ResolvePalette(string? id)
    {
        if (id is not null && LegacyIds.TryGetValue(id, out var mapped)) id = mapped;
        return Palettes.FirstOrDefault(p => p.Id == id) ?? Palettes[0];
    }

    public static bool IsDark(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        _ => SystemUsesDarkTheme()
    };

    private static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch { return true; }
    }

    public static void Apply(AppPreferences prefs, bool animate = true)
    {
        var dark = IsDark(prefs.AppThemeMode);
        prefs.DarkTheme = dark;
        var palette = ResolvePalette(prefs.ThemePaletteId);
        prefs.ThemePaletteId = palette.Id;
        var res = Application.Current.Resources;
        var duration = animate && !prefs.ReduceMotion ? TimeSpan.FromMilliseconds(300) : TimeSpan.Zero;

        SetBrush(res, "PrimaryBrush", C(palette.Primary), duration);
        SetBrush(res, "SecondaryBrush", C(palette.Secondary), duration);
        SetBrush(res, "AccentBrush", C(palette.Accent), duration);
        res["PrimaryColor"] = C(palette.Primary);
        res["SecondaryColor"] = C(palette.Secondary);
        res["AccentColor"] = C(palette.Accent);

        // Filled-control text: ink on very light palettes, white otherwise.
        var lightPalette = Luminance(C(palette.Primary)) > 0.72;
        SetBrush(res, "OnGradientBrush", lightPalette ? C("#12142A") : Colors.White, duration);
        var gradientPrimary = dark || !lightPalette ? C(palette.Primary) : C("#12142A");
        res["GradientBrush"] = Gradient(gradientPrimary, C(palette.Secondary));
        res["GradientBrushSoft"] = Gradient(WithAlpha(C(palette.Primary), 0x59), WithAlpha(C(palette.Secondary), 0x59));
        res["HeroGradientBrush"] = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Darken(C(palette.Primary), 0.48), 0),
                new(Darken(C(palette.Secondary), 0.52), 0.6),
                new(Darken(C(palette.Accent), 0.58), 1)
            }, new Point(0, 0), new Point(1, 1));
        res["VisualizerBrush"] = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(C(palette.Accent), 0), new(C(palette.Primary), 0.55), new(C(palette.Secondary), 1)
            }, new Point(0, 1), new Point(0, 0));

        // Premium neutral surfaces (iOS dark/light): near-black graphite
        // or soft system grey, glossy glass, accent only as a whisper of
        // tint here — rich colour lives in buttons, active nav and hero.
        var primary = C(palette.Primary); var secondary = C(palette.Secondary); var accent = C(palette.Accent);
        if (dark)
        {
            res["BackgroundBrush"] = new LinearGradientBrush(new GradientStopCollection
            {
                new(Mix(C("#0B0B0F"), primary, 0.10), 0),
                new(Mix(C("#101014"), secondary, 0.07), 0.55),
                new(Mix(C("#0B0B0F"), accent, 0.06), 1)
            }, new Point(0, 0), new Point(1, 1));
            SetBrush(res, "GlassBrush", WithAlpha(Mix(C("#1C1C1E"), primary, 0.06), 0xE6), duration);
            SetBrush(res, "GlassRaisedBrush", WithAlpha(Mix(C("#2C2C2E"), primary, 0.08), 0xF2), duration);
            SetBrush(res, "GlassStrokeBrush", WithAlpha(Mix(Colors.White, primary, 0.30), 0x2E), duration);
            SetBrush(res, "TextBrush", Colors.White, duration);
            SetBrush(res, "TextSecondaryBrush", C("#C7C7CC"), duration);
            SetBrush(res, "TextMutedBrush", C("#8E8E93"), duration);
            SetBrush(res, "TrackBrush", WithAlpha(Mix(Colors.White, primary, 0.20), 0x24), duration);
            SetBrush(res, "SuccessBrush", C("#30D158"), duration);
            SetBrush(res, "DangerBrush", C("#FF453A"), duration);
            SetBrush(res, "MiniGlassBrush", WithAlpha(Mix(C("#1C1C1E"), primary, 0.08), 0xF5), duration);
        }
        else
        {
            res["BackgroundBrush"] = new LinearGradientBrush(new GradientStopCollection
            {
                new(Mix(C("#F2F2F7"), primary, 0.07), 0),
                new(Mix(C("#F2F2F7"), secondary, 0.05), 0.55),
                new(Mix(C("#F2F2F7"), accent, 0.04), 1)
            }, new Point(0, 0), new Point(1, 1));
            SetBrush(res, "GlassBrush", WithAlpha(Mix(Colors.White, primary, 0.03), 0xD9), duration);
            SetBrush(res, "GlassRaisedBrush", WithAlpha(Colors.White, 0xF2), duration);
            SetBrush(res, "GlassStrokeBrush", WithAlpha(Mix(C("#3C3C43"), primary, 0.25), 0x29), duration);
            SetBrush(res, "TextBrush", C("#1C1C1E"), duration);
            SetBrush(res, "TextSecondaryBrush", C("#3C3C43"), duration);
            SetBrush(res, "TextMutedBrush", C("#8E8E93"), duration);
            SetBrush(res, "TrackBrush", WithAlpha(Mix(C("#3C3C43"), primary, 0.20), 0x1F), duration);
            SetBrush(res, "SuccessBrush", C("#248A3D"), duration);
            SetBrush(res, "DangerBrush", C("#D70015"), duration);
            SetBrush(res, "MiniGlassBrush", WithAlpha(Colors.White, 0xF2), duration);
        }

        var glow = Math.Clamp(prefs.GlowIntensity, 0, 1);
        res["AuroraPrimaryBrush"] = new SolidColorBrush(WithAlpha(C(palette.Primary), (byte)(dark ? 26 + glow * 34 : 18 + glow * 26)));
        res["AuroraSecondaryBrush"] = new SolidColorBrush(WithAlpha(C(palette.Secondary), (byte)(dark ? 18 + glow * 26 : 12 + glow * 20)));
        res["AuroraAccentBrush"] = new SolidColorBrush(WithAlpha(C(palette.Accent), (byte)(dark ? 12 + glow * 20 : 9 + glow * 16)));
        res["CardRadius"] = new CornerRadius(16 * prefs.CornerRadiusScale);
        res["PanelRadius"] = new CornerRadius(18 * prefs.CornerRadiusScale);
        res["InnerRadius"] = new CornerRadius(12 * prefs.CornerRadiusScale);
    }

    private static void SetBrush(ResourceDictionary res, string key, Color color, TimeSpan duration)
    {
        if (res[key] is SolidColorBrush existing && !existing.IsFrozen && duration > TimeSpan.Zero)
        {
            var animation = new ColorAnimation(color, new Duration(duration))
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            existing.BeginAnimation(SolidColorBrush.ColorProperty, animation);
        }
        else
        {
            res[key] = new SolidColorBrush(color);
        }
    }

    private static LinearGradientBrush Gradient(Color a, Color b) => new(
        new GradientStopCollection { new(a, 0), new(b, 1) }, new Point(0, 0), new Point(1, 1));

    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    public static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
    public static Color Darken(Color color, double amount) => Color.FromRgb(
        (byte)(color.R * (1 - amount) + 0x0D * amount),
        (byte)(color.G * (1 - amount) + 0x0F * amount),
        (byte)(color.B * (1 - amount) + 0x22 * amount));
    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    private static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
}
