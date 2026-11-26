using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace KRLZPen.Core.Interop;

/// <summary>
/// Enables genuine Windows 11 hardware-accelerated Fluent Acrylic (DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_TRANSIENTWINDOW)
/// with native DWM rounded corners (DWMWCP_ROUND) and native elevation shadows on floating WPF chrome windows.
/// Avoids SetWindowCompositionAttribute (which causes severe drag lag) and gracefully falls back on older Windows
/// builds or when Transparency Effects are disabled in Windows Settings.
/// </summary>
public static class FluentBackdropHelper
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_ROUND = 2;

    private const int DWMSBT_TRANSIENTWINDOW = 3; // Genuine Win11 Acrylic

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(
        IntPtr hwnd,
        ref MARGINS pMarInset);

    /// <summary>
    /// True when running on Windows 11 22H2+ (build 22621+) with system Transparency Effects enabled.
    /// </summary>
    public static bool IsAcrylicAvailable()
    {
        if (Environment.OSVersion.Version.Build < 22621)
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                writable: false);
            if (key?.GetValue("EnableTransparency") is int enabled && enabled == 0)
                return false;
        }
        catch
        {
            // If registry cannot be read, assume transparency is enabled on Win11 22H2+
        }

        return true;
    }

    /// <summary>
    /// Configures WindowChrome for borderless native DWM Acrylic glass before the window handle is created.
    /// </summary>
    public static void ConfigureWindowChrome(Window window)
    {
        window.WindowStyle = WindowStyle.None;
        window.AllowsTransparency = false;
        window.Background = Brushes.Transparent;

        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            GlassFrameThickness = new Thickness(-1),
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });
    }

    /// <summary>
    /// Applies DWM dark/light mode, native rounded corners, extended glass frame, and Win11 Acrylic backdrop.
    /// Returns true if genuine hardware-accelerated Acrylic was applied; false if fallback tint should be used.
    /// </summary>
    public static bool Apply(Window window, bool isDarkMode)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return false;

        var hwndSource = HwndSource.FromHwnd(hwnd);
        if (hwndSource?.CompositionTarget is not null)
            hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;

        // Extend DWM glass across the entire client area so WPF Transparent background reveals Acrylic
        var margins = new MARGINS
        {
            cxLeftWidth = -1,
            cxRightWidth = -1,
            cyTopHeight = -1,
            cyBottomHeight = -1
        };
        _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

        int darkValue = isDarkMode ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkValue, sizeof(int));

        int cornerPref = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        bool win11Supported = Environment.OSVersion.Version.Build >= 22621;
        if (win11Supported)
        {
            int backdropType = DWMSBT_TRANSIENTWINDOW;
            int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
            return hr == 0 && IsAcrylicAvailable();
        }

        return false;
    }

    /// <summary>
    /// Updates dark/light DWM chrome theme dynamically when the user toggles Dark/Light Frosted Glass.
    /// </summary>
    public static bool RefreshTheme(Window window, bool isDarkMode)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return false;

        return Apply(window, isDarkMode);
    }
}
