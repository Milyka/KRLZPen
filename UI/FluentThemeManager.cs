using System.Windows;
using System.Windows.Media;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.UI;

/// <summary>
/// Attached properties for WinUI 3 dock buttons so active pill indicators smoothly adapt
/// between Vertical (left-edge 3px pill) and Horizontal (bottom-edge 3px pill) orientations.
/// </summary>
public static class FluentDockProps
{
    public static readonly DependencyProperty IsActiveToolProperty =
        DependencyProperty.RegisterAttached(
            "IsActiveTool",
            typeof(bool),
            typeof(FluentDockProps),
            new FrameworkPropertyMetadata(false));

    public static bool GetIsActiveTool(DependencyObject obj) => (bool)obj.GetValue(IsActiveToolProperty);
    public static void SetIsActiveTool(DependencyObject obj, bool value) => obj.SetValue(IsActiveToolProperty, value);

    public static readonly DependencyProperty IsVerticalDockProperty =
        DependencyProperty.RegisterAttached(
            "IsVerticalDock",
            typeof(bool),
            typeof(FluentDockProps),
            new FrameworkPropertyMetadata(true));

    public static bool GetIsVerticalDock(DependencyObject obj) => (bool)obj.GetValue(IsVerticalDockProperty);
    public static void SetIsVerticalDock(DependencyObject obj, bool value) => obj.SetValue(IsVerticalDockProperty, value);

    public static readonly DependencyProperty IsDangerActiveProperty =
        DependencyProperty.RegisterAttached(
            "IsDangerActive",
            typeof(bool),
            typeof(FluentDockProps),
            new FrameworkPropertyMetadata(false));

    public static bool GetIsDangerActive(DependencyObject obj) => (bool)obj.GetValue(IsDangerActiveProperty);
    public static void SetIsDangerActive(DependencyObject obj, bool value) => obj.SetValue(IsDangerActiveProperty, value);
}

/// <summary>
/// Manages the live Windows 11 Fluent Frosted Glass token palette in Application.Current.Resources
/// (Dark Frosted Glass default, optional Light Frosted Glass, optional Windows System Accent sync).
/// </summary>
public static class FluentThemeManager
{
    private static readonly Color DefaultDarkAccent = Color.FromRgb(0x60, 0xCD, 0xFF);
    private static readonly Color DefaultLightAccent = Color.FromRgb(0x00, 0x5F, 0xB8);

    public static Color CurrentAccentColor { get; private set; } = DefaultDarkAccent;
    public static SKColor CurrentAccentSkColor => new(CurrentAccentColor.R, CurrentAccentColor.G, CurrentAccentColor.B);
    public static bool IsAcrylicActive { get; private set; } = true;

    public static event Action? ThemeChanged;

    public static Color ResolveAccentColor(AppState state)
    {
        if (state.UseSystemAccentColor)
        {
            try
            {
                var sys = SystemParameters.WindowGlassColor;
                if (sys.A > 0)
                {
                    double lum = (0.299 * sys.R + 0.587 * sys.G + 0.114 * sys.B) / 255.0;
                    if (!state.IsLightTheme)
                    {
                        // Lighten very dark system accents slightly so they stay legible on Dark Frosted Glass
                        if (lum < 0.42)
                        {
                            byte r = (byte)Math.Clamp(sys.R + (255 - sys.R) * 0.42, 0, 255);
                            byte g = (byte)Math.Clamp(sys.G + (255 - sys.G) * 0.42, 0, 255);
                            byte b = (byte)Math.Clamp(sys.B + (255 - sys.B) * 0.42, 0, 255);
                            return Color.FromRgb(r, g, b);
                        }
                    }
                    else if (lum > 0.56)
                    {
                        // Darken overly bright system accents (yellow/mint/cyan) so text & borders stay legible on Light Glass
                        byte r = (byte)Math.Clamp(sys.R * 0.58, 0, 255);
                        byte g = (byte)Math.Clamp(sys.G * 0.58, 0, 255);
                        byte b = (byte)Math.Clamp(sys.B * 0.58, 0, 255);
                        return Color.FromRgb(r, g, b);
                    }
                    return Color.FromRgb(sys.R, sys.G, sys.B);
                }
            }
            catch
            {
                // Fall back to default Win11 Sky Blue / Fluent Blue
            }
        }

        return state.IsLightTheme ? DefaultLightAccent : DefaultDarkAccent;
    }

    public static void ApplyTheme(AppState state, bool? acrylicOverride = null)
    {
        bool acrylic = acrylicOverride ?? FluentBackdropHelper.IsAcrylicAvailable();
        IsAcrylicActive = acrylic;

        bool light = state.IsLightTheme;
        var accent = ResolveAccentColor(state);
        CurrentAccentColor = accent;

        var res = Application.Current?.Resources;
        if (res is null)
            return;

        if (!light)
        {
            // Dark Fluent Frosted Glass Tokens
            res["FluentAcrylicTint"] = FrozenBrush(acrylic
                ? Color.FromArgb(0x9E, 0x1C, 0x1D, 0x21)
                : Color.FromArgb(0xEB, 0x1F, 0x20, 0x24));
            res["FluentCardFill"] = FrozenBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            res["FluentCardFillStrong"] = FrozenBrush(Color.FromArgb(0x1B, 0xFF, 0xFF, 0xFF));
            res["FluentElevationRim"] = FrozenVerticalGradient(
                Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
            res["FluentSubtleBorder"] = FrozenBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            res["FluentDivider"] = FrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            res["FluentControlHover"] = FrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            res["FluentControlPressed"] = FrozenBrush(Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF));
            res["FluentControlActive"] = FrozenBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));

            res["FluentTextPrimary"] = FrozenBrush(Color.FromRgb(0xF3, 0xF3, 0xF3));
            res["FluentTextSecondary"] = FrozenBrush(Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF));
            res["FluentTextMuted"] = FrozenBrush(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF));
            res["FluentTextDisabled"] = FrozenBrush(Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF));
            res["FluentOptionDot"] = FrozenBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));

            res["FluentSliderTrack"] = FrozenBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            res["FluentSliderThumbOuter"] = FrozenBrush(Color.FromRgb(0x3A, 0x3B, 0x40));
            res["FluentSliderThumbBorder"] = FrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            res["FluentScrollbarThumb"] = FrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            res["FluentScrollbarThumbHover"] = FrozenBrush(Color.FromArgb(0x62, 0xFF, 0xFF, 0xFF));
            res["FluentInputBg"] = FrozenBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            res["FluentDropdownPopupBg"] = FrozenBrush(Color.FromArgb(0xEE, 0x1E, 0x20, 0x26));
            res["FluentSwatchGap"] = FrozenBrush(Color.FromRgb(0x1C, 0x1D, 0x21));
            res["FluentSwatchRing"] = FrozenBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF));
        }
        else
        {
            // Light Fluent Frosted Glass Tokens
            res["FluentAcrylicTint"] = FrozenBrush(acrylic
                ? Color.FromArgb(0xB8, 0xF6, 0xF7, 0xFA)
                : Color.FromArgb(0xF0, 0xF3, 0xF5, 0xF9));
            res["FluentCardFill"] = FrozenBrush(Color.FromArgb(0x0D, 0x00, 0x00, 0x00));
            res["FluentCardFillStrong"] = FrozenBrush(Color.FromArgb(0x16, 0x00, 0x00, 0x00));
            res["FluentElevationRim"] = FrozenVerticalGradient(
                Color.FromArgb(0x26, 0x00, 0x00, 0x00),
                Color.FromArgb(0x14, 0x00, 0x00, 0x00));
            res["FluentSubtleBorder"] = FrozenBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00));
            res["FluentDivider"] = FrozenBrush(Color.FromArgb(0x18, 0x00, 0x00, 0x00));
            res["FluentControlHover"] = FrozenBrush(Color.FromArgb(0x10, 0x00, 0x00, 0x00));
            res["FluentControlPressed"] = FrozenBrush(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            res["FluentControlActive"] = FrozenBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00));

            res["FluentTextPrimary"] = FrozenBrush(Color.FromRgb(0x1A, 0x1B, 0x1E));
            res["FluentTextSecondary"] = FrozenBrush(Color.FromArgb(0xB8, 0x1A, 0x1B, 0x1E));
            res["FluentTextMuted"] = FrozenBrush(Color.FromArgb(0x88, 0x1A, 0x1B, 0x1E));
            res["FluentTextDisabled"] = FrozenBrush(Color.FromArgb(0x55, 0x1A, 0x1B, 0x1E));
            res["FluentOptionDot"] = FrozenBrush(Color.FromArgb(0x66, 0x1A, 0x1B, 0x1E));

            res["FluentSliderTrack"] = FrozenBrush(Color.FromArgb(0x26, 0x00, 0x00, 0x00));
            res["FluentSliderThumbOuter"] = FrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["FluentSliderThumbBorder"] = FrozenBrush(Color.FromArgb(0x30, 0x00, 0x00, 0x00));
            res["FluentScrollbarThumb"] = FrozenBrush(Color.FromArgb(0x36, 0x00, 0x00, 0x00));
            res["FluentScrollbarThumbHover"] = FrozenBrush(Color.FromArgb(0x5C, 0x00, 0x00, 0x00));
            res["FluentInputBg"] = FrozenBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
            res["FluentDropdownPopupBg"] = FrozenBrush(Color.FromArgb(0xF6, 0xF6, 0xF7, 0xFA));
            res["FluentSwatchGap"] = FrozenBrush(Color.FromRgb(0xF6, 0xF7, 0xFA));
            res["FluentSwatchRing"] = FrozenBrush(Color.FromArgb(0x45, 0x00, 0x00, 0x00));
        }

        double accentLum = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255.0;
        res["FluentAccent"] = FrozenBrush(accent);
        res["FluentOnAccent"] = FrozenBrush(accentLum > 0.58 ? Color.FromRgb(0x11, 0x13, 0x18) : Colors.White);
        res["FluentAccentSoft"] = FrozenBrush(Color.FromArgb(light ? (byte)0x28 : (byte)0x32, accent.R, accent.G, accent.B));
        res["FluentAccentBorder"] = FrozenBrush(Color.FromArgb(0xAA, accent.R, accent.G, accent.B));
        res["FluentDanger"] = FrozenBrush(light ? Color.FromRgb(0xD9, 0x2D, 0x3E) : Color.FromRgb(0xFF, 0x5F, 0x6D));
        res["FluentDangerSoft"] = FrozenBrush(Color.FromArgb(light ? (byte)0x24 : (byte)0x32, 0xFF, 0x5F, 0x6D));
        res["FluentGreen"] = FrozenBrush(light ? Color.FromRgb(0x0E, 0x8A, 0x4E) : Color.FromRgb(0x4C, 0xE0, 0x9B));

        Popovers.PopoverAnimator.GlobalSmoothAnimations = state.SmoothAnimationsEnabled;
        ThemeChanged?.Invoke();
    }

    public static Brush GetBrush(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    private static SolidColorBrush FrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush FrozenVerticalGradient(Color top, Color bottom)
    {
        var g = new LinearGradientBrush(top, bottom, new Point(0.5, 0), new Point(0.5, 1));
        g.Freeze();
        return g;
    }
}
