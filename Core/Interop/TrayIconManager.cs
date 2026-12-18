using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using KRLZPen.Core.Localization;
using SkiaSharp;

namespace KRLZPen.Core.Interop;

/// <summary>
/// Pure Win32 Shell_NotifyIcon tray manager with a programmatically generated vector HICON
/// and a sleek dark WPF context menu (zero WinForms dependency).
/// Uses a dedicated hidden message-only HWND so right-clicking the tray never calls
/// SetForegroundWindow on the fullscreen OverlayWindow (preventing game minimization!).
/// Also handles Explorer TaskbarCreated broadcasts so the icon recovers automatically.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private const uint TrayIconId = 0x4B52; // "KR"
    private const uint TrayCallbackMsg = NativeMethods.WM_USER + 0x55;

    private HwndSource? _trayHost;
    private IntPtr _hwnd;
    private uint _taskbarCreatedMsg;
    private IntPtr _hIconIdle;
    private IntPtr _hIconDrawMode;
    private bool _isDrawModeIconActive;
    private string? _lastTooltip;
    private ContextMenu? _activeMenu;
    private bool _added;
    private bool _disposed;

    public event Action? ToggleToolbarRequested;
    public event Action? ToggleDrawModeRequested;
    public event Action? ToggleGamingSafeModeRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ToggleSpotlightRequested;
    public event Action? ToggleZoomRequested;
    public event Action? ClearLayerRequested;
    public event Action? ExitRequested;

    public bool IsGamingSafeModeEnabled { get; set; }

    public void Attach(IntPtr fallbackHwnd = default)
    {
        if (_trayHost is not null || _disposed)
            return;

        _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated");

        // Dedicated tiny hidden host window so SetForegroundWindow for ContextMenu never focuses OverlayWindow!
        var parameters = new HwndSourceParameters("KRLZPenTrayHost")
        {
            Width = 0,
            Height = 0,
            PositionX = -32000,
            PositionY = -32000,
            WindowStyle = 0x00000000 // WS_OVERLAPPED (hidden, non-visible)
        };
        _trayHost = new HwndSource(parameters);
        _trayHost.AddHook(WndProc);
        _hwnd = _trayHost.Handle != IntPtr.Zero ? _trayHost.Handle : fallbackHwnd;

        if (_hwnd == IntPtr.Zero)
            return;

        _hIconIdle = CreateAppHIcon(32, showDrawStatusDot: false);
        _hIconDrawMode = CreateAppHIcon(32, showDrawStatusDot: true);

        AddTrayIcon();
    }

    private void AddTrayIcon()
    {
        if (_hwnd == IntPtr.Zero || _disposed)
            return;

        string tip = string.IsNullOrEmpty(_lastTooltip) ? L.T("tray.tip_default") : _lastTooltip;
        var nid = new NativeMethods.NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
            uCallbackMessage = TrayCallbackMsg,
            hIcon = _isDrawModeIconActive ? _hIconDrawMode : _hIconIdle,
            szTip = tip.Length > 127 ? tip[..127] : tip
        };

        _added = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref nid);
    }

    public void UpdateDrawModeStatus(bool isDrawMode)
    {
        bool changed = _isDrawModeIconActive != isDrawMode;
        _isDrawModeIconActive = isDrawMode;

        if (!_added || _disposed || _hwnd == IntPtr.Zero || !changed)
            return;

        IntPtr nextIcon = isDrawMode ? _hIconDrawMode : _hIconIdle;
        if (nextIcon == IntPtr.Zero)
            return;

        var nid = new NativeMethods.NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = NativeMethods.NIF_ICON,
            hIcon = nextIcon
        };

        _ = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref nid);
    }

    public void UpdateTooltip(string tip)
    {
        _lastTooltip = tip;
        if (!_added || _disposed || _hwnd == IntPtr.Zero)
            return;

        var nid = new NativeMethods.NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = NativeMethods.NIF_TIP,
            szTip = tip.Length > 127 ? tip[..127] : tip
        };

        _ = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref nid);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            _added = false;
            AddTrayIcon();
            if (!string.IsNullOrEmpty(_lastTooltip))
                UpdateTooltip(_lastTooltip);
            return IntPtr.Zero;
        }

        if (msg == (int)TrayCallbackMsg)
        {
            int mouseMsg = unchecked((int)(long)lParam) & 0xFFFF;
            if (mouseMsg == NativeMethods.WM_LBUTTONUP)
            {
                ToggleToolbarRequested?.Invoke();
                handled = true;
            }
            else if (mouseMsg == NativeMethods.WM_RBUTTONUP)
            {
                ShowContextMenu();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private static readonly SolidColorBrush MenuBgBrush = FreezeBrush(Color.FromRgb(0x14, 0x15, 0x1A));
    private static readonly SolidColorBrush MenuFgBrush = FreezeBrush(Color.FromRgb(0xE8, 0xEA, 0xF0));
    private static readonly SolidColorBrush MenuBorderBrush = FreezeBrush(Color.FromRgb(0x2A, 0x2D, 0x36));

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private void ShowContextMenu()
    {
        if (_activeMenu is not null)
        {
            _activeMenu.IsOpen = false;
            _activeMenu = null;
        }

        // Record prior external foreground window so dismissing the tray menu never strands Win32 focus on _trayHost
        IntPtr prevFg = NativeMethods.GetForegroundWindow();
        if (prevFg != IntPtr.Zero && NativeMethods.IsOwnProcessWindow(prevFg))
            prevFg = IntPtr.Zero;

        if (_hwnd != IntPtr.Zero)
            _ = NativeMethods.SetForegroundWindow(_hwnd);

        var menu = new ContextMenu
        {
            Background = MenuBgBrush,
            Foreground = MenuFgBrush,
            BorderBrush = MenuBorderBrush,
            BorderThickness = new Thickness(1)
        };

        menu.Items.Add(MakeMenuItem(L.T("tray.show_hide"), () => ToggleToolbarRequested?.Invoke()));
        menu.Items.Add(MakeMenuItem(L.T("tray.toggle_draw"), () => ToggleDrawModeRequested?.Invoke()));
        string gamingLabel = IsGamingSafeModeEnabled
            ? $"✓ {L.T("tray.gaming_safe_mode")}"
            : L.T("tray.gaming_safe_mode");
        menu.Items.Add(MakeMenuItem(gamingLabel, () => ToggleGamingSafeModeRequested?.Invoke()));
        menu.Items.Add(MakeMenuItem(L.T("tray.settings_hub"), () => OpenSettingsRequested?.Invoke()));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem(L.T("tray.toggle_spotlight"), () => ToggleSpotlightRequested?.Invoke()));
        menu.Items.Add(MakeMenuItem(L.T("tray.toggle_zoom"), () => ToggleZoomRequested?.Invoke()));
        menu.Items.Add(MakeMenuItem(L.T("tray.clear_layer"), () => ClearLayerRequested?.Invoke()));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem(L.T("tray.exit"), () => ExitRequested?.Invoke()));

        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeMenu, menu))
                _activeMenu = null;
            if (!_disposed && prevFg != IntPtr.Zero && NativeMethods.IsWindow(prevFg) &&
                NativeMethods.GetForegroundWindow() == _hwnd)
            {
                _ = NativeMethods.SetForegroundWindow(prevFg);
            }
        };

        _activeMenu = menu;
        menu.IsOpen = true;
    }

    private static MenuItem MakeMenuItem(string header, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            Foreground = MenuFgBrush,
            Background = Brushes.Transparent
        };
        item.Click += (_, _) => action();
        return item;
    }

    private static IntPtr CreateAppHIcon(int size, bool showDrawStatusDot)
    {
        using var bmp = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);

            bool drewEmbedded = false;
            try
            {
                var uri = new Uri("pack://application:,,,/Assets/krlzpen_icon.png", UriKind.Absolute);
                var sri = Application.GetResourceStream(uri);
                if (sri?.Stream is not null)
                {
                    using var stream = sri.Stream;
                    using var srcBmp = SKBitmap.Decode(stream);
                    if (srcBmp is not null)
                    {
                        srcBmp.SetImmutable();
                        using var srcImg = SKImage.FromBitmap(srcBmp);
                        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
                        canvas.DrawImage(srcImg, new SKRect(0, 0, size, size), sampling);
                        drewEmbedded = true;
                    }
                }
            }
            catch
            {
                // Fall back to crisp vector icon if resource stream is unavailable
            }

            if (!drewEmbedded)
            {
                using var bgPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0x11, 0x12, 0x15) };
                canvas.DrawRoundRect(new SKRect(1, 1, size - 1, size - 1), 8, 8, bgPaint);

                using var borderPaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.6f,
                    Color = new SKColor(0x60, 0xCD, 0xFF)
                };
                canvas.DrawRoundRect(new SKRect(2, 2, size - 2, size - 2), 7, 7, borderPaint);

                using var nibPath = new SKPath();
                nibPath.MoveTo(9, 23);
                nibPath.LineTo(12, 14);
                nibPath.LineTo(21, 7);
                nibPath.LineTo(25, 11);
                nibPath.LineTo(18, 20);
                nibPath.Close();

                using var nibPaint = new SKPaint { IsAntialias = true, Color = SKColors.White };
                canvas.DrawPath(nibPath, nibPaint);
            }

            if (showDrawStatusDot)
            {
                float r = size * 0.19f;
                float cx = size - r - 1.5f;
                float cy = size - r - 1.5f;
                using var ringPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0x11, 0x14, 0x1B, 245) };
                using var dotPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0xFF, 0x4D, 0x5E) };
                canvas.DrawCircle(cx, cy, r + 1.8f, ringPaint);
                canvas.DrawCircle(cx, cy, r, dotPaint);
            }
        }

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return IntPtr.Zero;

        IntPtr colorBmp = IntPtr.Zero;
        IntPtr maskBmp = IntPtr.Zero;
        IntPtr zeroMaskPtr = IntPtr.Zero;
        try
        {
            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = size,
                    biHeight = -size,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                }
            };

            colorBmp = NativeMethods.CreateDIBSection(screenDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
            if (colorBmp == IntPtr.Zero || bits == IntPtr.Zero)
                return IntPtr.Zero;

            unsafe
            {
                long byteCount = (long)size * size * 4;
                Buffer.MemoryCopy(bmp.GetPixels().ToPointer(), bits.ToPointer(), byteCount, byteCount);
            }

            // Explicitly zero-initialized 1bpp AND mask so no random heap garbage appears in tray icon alpha
            int maskBytes = ((size + 15) / 16) * 2 * size;
            zeroMaskPtr = Marshal.AllocHGlobal(maskBytes);
            unsafe
            {
                new Span<byte>(zeroMaskPtr.ToPointer(), maskBytes).Clear();
            }

            maskBmp = NativeMethods.CreateBitmap(size, size, 1, 1, zeroMaskPtr);
            var iconInfo = new NativeMethods.ICONINFO
            {
                fIcon = true,
                xHotspot = 0,
                yHotspot = 0,
                hbmColor = colorBmp,
                hbmMask = maskBmp
            };

            return NativeMethods.CreateIconIndirect(ref iconInfo);
        }
        finally
        {
            if (zeroMaskPtr != IntPtr.Zero) Marshal.FreeHGlobal(zeroMaskPtr);
            if (colorBmp != IntPtr.Zero) _ = NativeMethods.DeleteObject(colorBmp);
            if (maskBmp != IntPtr.Zero) _ = NativeMethods.DeleteObject(maskBmp);
            _ = NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_activeMenu is not null)
        {
            try { _activeMenu.IsOpen = false; } catch { }
            _activeMenu = null;
        }
        if (_added && _hwnd != IntPtr.Zero)
        {
            var nid = new NativeMethods.NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = TrayIconId
            };
            _ = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref nid);
            _added = false;
        }

        if (_hIconIdle != IntPtr.Zero)
        {
            _ = NativeMethods.DestroyIcon(_hIconIdle);
            _hIconIdle = IntPtr.Zero;
        }

        if (_hIconDrawMode != IntPtr.Zero)
        {
            _ = NativeMethods.DestroyIcon(_hIconDrawMode);
            _hIconDrawMode = IntPtr.Zero;
        }

        if (_trayHost is not null)
        {
            _trayHost.RemoveHook(WndProc);
            _trayHost.Dispose();
            _trayHost = null;
        }

        _hwnd = IntPtr.Zero;
    }
}
