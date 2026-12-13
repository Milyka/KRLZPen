using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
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

        SizeSlider.LostMouseCapture += (_, _) =>
        {
            if (_isDraggingSize)
            {
                _isDraggingSize = false;
                LiveBadgePopup.IsOpen = false;
                _overlayWindow.CommitLiveStyleAdjustment();
            }
        };
        OpacitySlider.LostMouseCapture += (_, _) =>
        {
            if (_isDraggingOpacity)
            {
                _isDraggingOpacity = false;
                LiveBadgePopup.IsOpen = false;
                _overlayWindow.CommitLiveStyleAdjustment();
            }
        };
        SizeSlider.MouseLeave += (_, _) => { if (!_isDraggingSize) LiveBadgePopup.IsOpen = false; };
        OpacitySlider.MouseLeave += (_, _) => { if (!_isDraggingOpacity) LiveBadgePopup.IsOpen = false; };
        DragGrip.LostMouseCapture += (_, _) => _isDraggingWindow = false;
        IsVisibleChanged += (_, _) => { if (!IsVisible) LiveBadgePopup.IsOpen = false; };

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

    /// <summary>
    /// Quadratic mapping: t in [0, 1] -> size in [1, 60].
    /// Lower half [0..0.42] covers 1px..11px with fine pixel control.
    /// </summary>
    public static float SliderToSizePx(double t)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        double raw = MinSizePx + (MaxSizePx - MinSizePx) * (clamped * clamped);
        return raw < 10.0
            ? (float)Math.Round(raw * 2.0) / 2f // 0.5px precision below 10px (1, 1.5, 2, 2.5, 3...)
            : (float)Math.Round(raw);
    }

    public static double SizePxToSlider(float sizePx)
    {
        double norm = Math.Clamp((sizePx - MinSizePx) / (MaxSizePx - MinSizePx), 0.0, 1.0);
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
            var mmi = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.X = 34;
            mmi.ptMinTrackSize.Y = 180;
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
            // Horizontal dock: snap cleanly to left or right screen edge vertically centered, avoiding overlap
            Left = workArea.Left + 10;
            Top = dock.Top + dock.ActualHeight + 10;
            if (Top + Height > workArea.Bottom - 6)
                Top = Math.Max(workArea.Top + 10, dock.Top - Height - 10);
        }
        double minLeft = workArea.Left + 4;
        double maxLeft = Math.Max(minLeft, workArea.Right - myW - 4);
        double minTop = workArea.Top + 4;
        double maxTop = Math.Max(minTop, workArea.Bottom - Height - 4);

        Left = Math.Clamp(Left, minLeft, maxLeft);
        Top = Math.Clamp(Top, minTop, maxTop);
    }

    public void ClampToMonitorWorkArea()
    {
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
            if (!_isDraggingSize)
                SizeSlider.Value = SizePxToSlider(_state.StrokeWidth);
            if (!_isDraggingOpacity)
                OpacitySlider.Value = Math.Clamp(_state.StrokeOpacity * 100.0, 10.0, 100.0);
        }
        finally
        {
            _suppressSync = false;
        }
    }

    private void OnSizeSliderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSize = true;
        _overlayWindow.BeginLiveStyleAdjustment();
        ShowLiveBadge(FormatSize(_state.StrokeWidth), SizeSlider);
    }

    private void OnSizeSliderMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSize)
            return;

        _isDraggingSize = false;
        LiveBadgePopup.IsOpen = false;
        _overlayWindow.CommitLiveStyleAdjustment();
    }

    private void OnSizeValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSync)
            return;

        float sizePx = SliderToSizePx(e.NewValue);
        _state.StrokeWidth = sizePx;
        _overlayWindow.ApplyLiveStylePreviewToSelection();
        if (_isDraggingSize || SizeSlider.IsMouseOver)
            ShowLiveBadge(FormatSize(sizePx), SizeSlider);
    }

    private void OnOpacitySliderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingOpacity = true;
        _overlayWindow.BeginLiveStyleAdjustment();
        ShowLiveBadge($"{(int)Math.Round(OpacitySlider.Value)}%", OpacitySlider);
    }

    private void OnOpacitySliderMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingOpacity)
            return;

        _isDraggingOpacity = false;
        LiveBadgePopup.IsOpen = false;
        _overlayWindow.CommitLiveStyleAdjustment();
    }

    private void OnOpacityValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSync)
            return;

        _state.StrokeOpacity = (float)(e.NewValue / 100.0);
        _overlayWindow.ApplyLiveStylePreviewToSelection();
        if (_isDraggingOpacity || OpacitySlider.IsMouseOver)
            ShowLiveBadge($"{(int)Math.Round(e.NewValue)}%", OpacitySlider);
    }

    private void ShowLiveBadge(string text, UIElement target)
    {
        LiveBadgeText.Text = text;
        LiveBadgePopup.PlacementTarget = target;
        var workArea = NativeMethods.GetMonitorWorkAreaDip(this);
        bool nearRightEdge = Left > workArea.Left + workArea.Width * 0.7;
        LiveBadgePopup.Placement = nearRightEdge ? System.Windows.Controls.Primitives.PlacementMode.Left : System.Windows.Controls.Primitives.PlacementMode.Right;
        LiveBadgePopup.VerticalOffset = 22;
        LiveBadgePopup.IsOpen = true;

        if (_state.IsObsStealthEnabled && LiveBadgePopup.Child is System.Windows.Media.Visual v && PresentationSource.FromVisual(v) is HwndSource popupSrc && popupSrc.Handle != IntPtr.Zero)
            NativeMethods.SetWindowDisplayAffinity(popupSrc.Handle, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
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
