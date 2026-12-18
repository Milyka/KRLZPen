using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;

namespace KRLZPen.UI;

/// <summary>
/// Slim Paint-style floating vertical sliders with a smooth non-linear (quadratic) size curve
/// so the lower half gives ultra-fine control over 1px, 2px, 3px, 4px, 5px, 6px, 8px, 10px.
/// Appears only in Draw Mode, obeys OBS Stealth Mode, and clamps inside monitor WorkArea.
/// </summary>
public partial class SideSlidersWindow : Window
{
    private const double MinSizePx = 1.0;
    private const double MaxSizePx = 60.0;

    private readonly AppState _state;
    private readonly OverlayWindow _overlayWindow;
    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private bool _suppressSync;
    private bool _isDraggingWindow;
    private bool _isDraggingSize;
    private bool _isDraggingOpacity;
    private NativeMethods.POINT _dragStartCursorPhys;
    private int _windowStartLeftPhys;
    private int _windowStartTopPhys;
    private uint? _lastAffinity;

    public IntPtr Handle => _hwnd;

    public SideSlidersWindow(AppState state, OverlayWindow overlayWindow)
    {
        _state = state;
        _overlayWindow = overlayWindow;
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        Closed += OnWindowClosed;
        _state.PropertyChanged += OnStatePropertyChanged;
        L.LanguageChanged += OnLanguageChanged;

        SizeSlider.LostMouseCapture += (_, _) => FinishSizeDrag();
        SizeSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => FinishSizeDrag()));
        OpacitySlider.LostMouseCapture += (_, _) => FinishOpacityDrag();
        OpacitySlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => FinishOpacityDrag()));
        SizeSlider.MouseLeave += (_, _) => { if (!_isDraggingSize) LiveBadgePopup.IsOpen = false; };
        OpacitySlider.MouseLeave += (_, _) => { if (!_isDraggingOpacity) LiveBadgePopup.IsOpen = false; };
        DragGrip.LostMouseCapture += (_, _) => _isDraggingWindow = false;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                FinishSizeDrag();
                FinishOpacityDrag();
                LiveBadgePopup.IsOpen = false;
            }
        };

        SyncFromState();
        RefreshLocalizedTooltips();
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshLocalizedTooltips);
            return;
        }
        RefreshLocalizedTooltips();
    }

    private void RefreshLocalizedTooltips()
    {
        DragGrip.ToolTip = L.T("sliders.drag_tip");
        SizeSlider.ToolTip = L.T("sliders.size_tip");
        OpacitySlider.ToolTip = L.T("sliders.opacity_tip");
    }

    private (double MinPx, double MaxPx) GetActiveSizeRange()
    {
        var p = _state.ActiveProfile;
        return (Math.Max(0.5, p.MinSize), Math.Max(p.MinSize + 1.0, p.MaxSize));
    }

    /// <summary>
    /// Quadratic mapping: t in [0, 1] -> size in [minPx, maxPx].
    /// Lower half gives fine pixel control over thin stroke sizes while reaching 120px on Area Eraser.
    /// </summary>
    public static float SliderToSizePx(double t, double minPx = MinSizePx, double maxPx = MaxSizePx)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        double raw = minPx + (maxPx - minPx) * (clamped * clamped);
        return raw < 10.0
            ? (float)Math.Round(raw * 2.0) / 2f // 0.5px precision below 10px (1, 1.5, 2, 2.5, 3...)
            : (float)Math.Round(raw);
    }

    public static double SizePxToSlider(float sizePx, double minPx = MinSizePx, double maxPx = MaxSizePx)
    {
        double norm = Math.Clamp((sizePx - minPx) / Math.Max(1.0, maxPx - minPx), 0.0, 1.0);
        return Math.Sqrt(norm);
    }

    private static string FormatSize(float px) =>
        Math.Abs(px - MathF.Round(px)) < 0.05f ? $"{px:0} px" : $"{px:0.0} px";

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        NativeMethods.ApplyToolWindowStyle(_hwnd, noActivate: true, clickThrough: false);
        Capsule.CornerRadius = FluentBackdropHelper.IsWindows11OrNewer ? new CornerRadius(8) : new CornerRadius(0);
        FluentBackdropHelper.Apply(this, !_state.IsLightTheme);
        ApplyObsStealth();
    }

    public void RefreshThemeBackdrop()
    {
        if (_hwnd != IntPtr.Zero)
            FluentBackdropHelper.RefreshTheme(this, !_state.IsLightTheme);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _state.PropertyChanged -= OnStatePropertyChanged;
        L.LanguageChanged -= OnLanguageChanged;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX > 0.2 ? dpi.DpiScaleX : 1.0;
            double sy = dpi.DpiScaleY > 0.2 ? dpi.DpiScaleY : 1.0;
            var mmi = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.X = (int)Math.Round(34 * sx);
            mmi.ptMinTrackSize.Y = (int)Math.Round(180 * sy);
            Marshal.StructureToPtr(mmi, lParam, true);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }

        if (msg == NativeMethods.WM_DISPLAYCHANGE || msg == NativeMethods.WM_DPICHANGED)
        {
            Dispatcher.BeginInvoke(ClampToMonitorWorkArea);
        }

        return IntPtr.Zero;
    }

    public void ApplyObsStealth()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        uint affinity = _state.IsObsStealthEnabled
            ? NativeMethods.WDA_EXCLUDEFROMCAPTURE
            : NativeMethods.WDA_NONE;
        if (_lastAffinity == affinity)
            return;
        _lastAffinity = affinity;
        NativeMethods.SetWindowDisplayAffinity(_hwnd, affinity);
    }

    public void PositionBesideDock(ToolbarWindow dock)
    {
        if (_hwnd != IntPtr.Zero && dock.Handle != IntPtr.Zero &&
            NativeMethods.GetWindowRect(dock.Handle, out var dockRect))
        {
            var (workPhys, scaleX, scaleY) = NativeMethods.GetMonitorWorkAreaPhysical(dock.Handle);
            var myDpi = VisualTreeHelper.GetDpi(this);
            double myScaleX = myDpi.DpiScaleX > 0.2 ? myDpi.DpiScaleX : scaleX;
            double myScaleY = myDpi.DpiScaleY > 0.2 ? myDpi.DpiScaleY : scaleY;

            int myWPhys = Math.Max(34, (int)Math.Round((ActualWidth > 1 ? ActualWidth : Width) * myScaleX));
            int myHPhys = Math.Max(180, (int)Math.Round((ActualHeight > 1 ? ActualHeight : Height) * myScaleY));
            if (NativeMethods.GetWindowRect(_hwnd, out var myRect))
            {
                int rw = myRect.Right - myRect.Left;
                int rh = myRect.Bottom - myRect.Top;
                if (rw >= 30) myWPhys = rw;
                if (rh >= 150) myHPhys = rh;
            }

            int gapX = (int)Math.Round(8.0 * scaleX);
            int gapY = (int)Math.Round(10.0 * scaleY);
            int targetX;
            int targetY;

            if (_state.IsToolbarVertical)
            {
                int midWorkX = workPhys.Left + (workPhys.Right - workPhys.Left) / 2;
                targetX = dockRect.Left < midWorkX
                    ? dockRect.Right + gapX
                    : dockRect.Left - myWPhys - gapX;

                int dockH = dockRect.Bottom - dockRect.Top;
                targetY = dockRect.Top + Math.Max(0, (dockH - myHPhys) / 2);
            }
            else
            {
                targetX = workPhys.Left + (int)Math.Round(10.0 * scaleX);
                targetY = dockRect.Bottom + gapY;
                if (targetY + myHPhys > workPhys.Bottom - (int)Math.Round(6.0 * scaleY))
                    targetY = Math.Max(workPhys.Top + gapY, dockRect.Top - myHPhys - gapY);
            }

            var probe = new NativeMethods.POINT
            {
                X = (dockRect.Left + dockRect.Right) / 2,
                Y = (dockRect.Top + dockRect.Bottom) / 2
            };
            NativeMethods.MoveWindowClampedPhysical(_hwnd, targetX, targetY, probe);
            return;
        }

        var workArea = NativeMethods.GetMonitorWorkAreaDip(dock);
        double myW = ActualWidth > 1 ? ActualWidth : Width;
        if (_state.IsToolbarVertical)
        {
            if (dock.Left < workArea.Left + workArea.Width * 0.5)
                Left = dock.Left + dock.ActualWidth + 8;
            else
                Left = dock.Left - myW - 8;

            Top = dock.Top + Math.Max(0, (dock.ActualHeight - Height) * 0.5);
        }
        else
        {
            Left = workArea.Left + 10;
            Top = dock.Top + dock.ActualHeight + 10;
            if (Top + Height > workArea.Bottom - 6)
                Top = Math.Max(workArea.Top + 10, dock.Top - Height - 10);
        }
        ClampToMonitorWorkArea();
    }

    public void ClampToMonitorWorkArea()
    {
        if (_hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(_hwnd, out var rect))
        {
            NativeMethods.MoveWindowClampedPhysical(_hwnd, rect.Left, rect.Top);
            return;
        }

        var workArea = NativeMethods.GetMonitorWorkAreaDip(this);
        double myW = ActualWidth > 1 ? ActualWidth : Width;
        double minLeft = workArea.Left + 4;
        double maxLeft = Math.Max(minLeft, workArea.Right - myW - 4);
        double minTop = workArea.Top + 4;
        double maxTop = Math.Max(minTop, workArea.Bottom - Height - 4);

        Left = Math.Clamp(Left, minLeft, maxLeft);
        Top = Math.Clamp(Top, minTop, maxTop);
    }

    public void UpdateVisibilityForMode(bool dockVisible)
    {
        bool shouldShow = dockVisible && _state.IsDrawMode;
        if (shouldShow)
        {
            if (!IsVisible)
            {
                Show();
                ApplyObsStealth();
                ClampToMonitorWorkArea();
            }
        }
        else if (IsVisible)
        {
            Hide();
        }
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(AppState.StrokeWidth) or nameof(AppState.StrokeOpacity) or nameof(AppState.ActiveTool) or nameof(AppState.ActiveBrush)))
            return;

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(SyncFromState);
            return;
        }
        SyncFromState();
    }

    private void SyncFromState()
    {
        _suppressSync = true;
        try
        {
            var (minPx, maxPx) = GetActiveSizeRange();
            if (!_isDraggingSize)
                SizeSlider.Value = SizePxToSlider(_state.StrokeWidth, minPx, maxPx);
            if (!_isDraggingOpacity)
                OpacitySlider.Value = Math.Clamp(_state.StrokeOpacity * 100.0, 10.0, 100.0);
        }
        finally
        {
            _suppressSync = false;
        }
    }

    private void FinishSizeDrag()
    {
        if (!_isDraggingSize)
            return;

        _isDraggingSize = false;
        if (!SizeSlider.IsMouseOver)
            LiveBadgePopup.IsOpen = false;
        _overlayWindow.CommitLiveStyleAdjustment();
    }

    private void FinishOpacityDrag()
    {
        if (!_isDraggingOpacity)
            return;

        _isDraggingOpacity = false;
        if (!OpacitySlider.IsMouseOver)
            LiveBadgePopup.IsOpen = false;
        _overlayWindow.CommitLiveStyleAdjustment();
    }

    private void OnSizeSliderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSize = true;
        _overlayWindow.BeginLiveStyleAdjustment();
        ShowLiveBadge(FormatSize(_state.StrokeWidth), SizeSlider);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_isDraggingSize && Mouse.LeftButton == MouseButtonState.Released)
                FinishSizeDrag();
        });
    }

    private void OnSizeSliderMouseUp(object sender, MouseButtonEventArgs e)
    {
        FinishSizeDrag();
        LiveBadgePopup.IsOpen = false;
    }

    private void OnSizeValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSync)
            return;

        var (minPx, maxPx) = GetActiveSizeRange();
        float sizePx = SliderToSizePx(e.NewValue, minPx, maxPx);
        _state.StrokeWidth = sizePx;
        _overlayWindow.ApplyLiveStylePreviewToSelection();
        if (_isDraggingSize || SizeSlider.IsMouseOver)
            ShowLiveBadge(FormatSize(sizePx), SizeSlider);
        if (_isDraggingSize && Mouse.Captured is null && Mouse.LeftButton == MouseButtonState.Released)
            FinishSizeDrag();
    }

    private void OnOpacitySliderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingOpacity = true;
        _overlayWindow.BeginLiveStyleAdjustment();
        ShowLiveBadge($"{(int)Math.Round(OpacitySlider.Value)}%", OpacitySlider);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_isDraggingOpacity && Mouse.LeftButton == MouseButtonState.Released)
                FinishOpacityDrag();
        });
    }

    private void OnOpacitySliderMouseUp(object sender, MouseButtonEventArgs e)
    {
        FinishOpacityDrag();
        LiveBadgePopup.IsOpen = false;
    }

    private void OnOpacityValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSync)
            return;

        _state.StrokeOpacity = (float)(e.NewValue / 100.0);
        _overlayWindow.ApplyLiveStylePreviewToSelection();
        if (_isDraggingOpacity || OpacitySlider.IsMouseOver)
            ShowLiveBadge($"{(int)Math.Round(e.NewValue)}%", OpacitySlider);
        if (_isDraggingOpacity && Mouse.Captured is null && Mouse.LeftButton == MouseButtonState.Released)
            FinishOpacityDrag();
    }

    private void ShowLiveBadge(string text, UIElement target)
    {
        LiveBadgeText.Text = text;
        LiveBadgePopup.PlacementTarget = target;

        bool nearRightEdge;
        if (_hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(_hwnd, out var myRect))
        {
            var (workPhys, _, _) = NativeMethods.GetMonitorWorkAreaPhysical(_hwnd);
            nearRightEdge = myRect.Left > workPhys.Left + (workPhys.Right - workPhys.Left) * 0.7;
        }
        else
        {
            var workArea = NativeMethods.GetMonitorWorkAreaDip(this);
            nearRightEdge = Left > workArea.Left + workArea.Width * 0.7;
        }

        LiveBadgePopup.Placement = nearRightEdge ? PlacementMode.Left : PlacementMode.Right;
        LiveBadgePopup.VerticalOffset = 22;
        LiveBadgePopup.IsOpen = true;

        if (LiveBadgePopup.Child is Visual v && PresentationSource.FromVisual(v) is HwndSource popupSrc && popupSrc.Handle != IntPtr.Zero)
        {
            uint affinity = _state.IsObsStealthEnabled ? NativeMethods.WDA_EXCLUDEFROMCAPTURE : NativeMethods.WDA_NONE;
            NativeMethods.SetWindowDisplayAffinity(popupSrc.Handle, affinity);
        }
    }

    private void OnDragMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (_hwnd == IntPtr.Zero || !NativeMethods.GetCursorPos(out _dragStartCursorPhys) ||
            !NativeMethods.GetWindowRect(_hwnd, out var rect))
            return;

        _isDraggingWindow = true;
        _windowStartLeftPhys = rect.Left;
        _windowStartTopPhys = rect.Top;
        DragGrip.CaptureMouse();
        e.Handled = true;
    }

    private void OnDragMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingWindow || _hwnd == IntPtr.Zero || !NativeMethods.GetCursorPos(out var cur))
            return;

        int nextX = _windowStartLeftPhys + (cur.X - _dragStartCursorPhys.X);
        int nextY = _windowStartTopPhys + (cur.Y - _dragStartCursorPhys.Y);
        NativeMethods.MoveWindowClampedPhysical(_hwnd, nextX, nextY, cur);
    }

    private void OnDragMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingWindow)
            return;

        _isDraggingWindow = false;
        DragGrip.ReleaseMouseCapture();
        if (_hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(_hwnd, out var rect))
            NativeMethods.MoveWindowClampedPhysical(_hwnd, rect.Left, rect.Top);
        e.Handled = true;
    }
}
