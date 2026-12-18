using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Models;
using KRLZPen.UI.Popovers;

namespace KRLZPen.UI;

/// <summary>
/// Reusable topmost Windows 11 Fluent Acrylic flyout card anchored beside a clicked dock button,
/// clamped strictly within the active monitor's DPI-aware WorkArea, honoring OBS Stealth Mode,
/// with Motion-style 220ms entrance + staggered section cascade and cancellable 110ms smooth close.
/// </summary>
public partial class PopoverWindow : Window
{
    private readonly AppState _state;
    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private FrameworkElement? _lastAnchor;
    private bool _lastDockVertical;
    private bool _openedOnRightSide = true;
    private bool _openedBelow = true;
    private int _animationGeneration;
    private bool _isClosingAnimated;
    private uint? _lastAffinity;

    public IntPtr Handle => _hwnd;
    public string? ActivePopoverKey { get; private set; }
    public bool IsEffectivelyOpen => IsVisible && !_isClosingAnimated && !string.IsNullOrEmpty(ActivePopoverKey);

    public PopoverWindow(AppState state)
    {
        _state = state;
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        Closed += OnWindowClosed;
        SizeChanged += (_, _) =>
        {
            if (IsVisible && !_isClosingAnimated && _lastAnchor is not null)
                PositionNearAnchor(_lastAnchor, _lastDockVertical);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                HidePopover();
                e.Handled = true;
            }
        };
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        // Keep WS_EX_NOACTIVATE off so clicking a TextBox/ComboBox inside a popover can activate for typing;
        // WndProc's WM_MOUSEACTIVATE returning MA_NOACTIVATE keeps all non-TextBox clicks non-focus-stealing.
        NativeMethods.ApplyToolWindowStyle(_hwnd, noActivate: false, clickThrough: false);
        CardBorder.CornerRadius = FluentBackdropHelper.IsWindows11OrNewer ? new CornerRadius(8) : new CornerRadius(0);
        FluentBackdropHelper.Apply(this, !_state.IsLightTheme);
        ApplyObsStealth();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }

    public void RefreshThemeBackdrop()
    {
        if (_hwnd != IntPtr.Zero)
            FluentBackdropHelper.RefreshTheme(this, !_state.IsLightTheme);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            if (IsMouseOverTextBox())
            {
                handled = true;
                return new IntPtr(1); // MA_ACTIVATE
            }

            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    private bool IsMouseOverTextBox()
    {
        if (_isClosingAnimated || !IsVisible)
            return false;

        DependencyObject? hit = null;

        // Accurate hit-test from live screen cursor so first click from external apps activates TextBox immediately
        if (NativeMethods.GetCursorPos(out var curPhys) && PresentationSource.FromVisual(this) is not null)
        {
            try
            {
                Point localPt = PointFromScreen(new Point(curPhys.X, curPhys.Y));
                var result = VisualTreeHelper.HitTest(this, localPt);
                hit = result?.VisualHit;
            }
            catch
            {
                hit = null;
            }
        }

        hit ??= Mouse.DirectlyOver as DependencyObject;

        while (hit is not null)
        {
            if (hit is TextBox or PasswordBox)
                return true;

            if (hit is Visual or System.Windows.Media.Media3D.Visual3D)
                hit = VisualTreeHelper.GetParent(hit);
            else
                hit = LogicalTreeHelper.GetParent(hit);
        }
        return false;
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

    public event Action? PopoverHidden;

    public void ShowPopover(string key, UIElement content, FrameworkElement anchor, bool dockIsVertical, bool isInPlaceRefresh = false)
    {
        bool shouldAnimate = !isInPlaceRefresh && (!IsEffectivelyOpen || !string.Equals(ActivePopoverKey, key, StringComparison.Ordinal));

        _animationGeneration++;
        _isClosingAnimated = false;
        PopoverHost.IsHitTestVisible = true;
        ActivePopoverKey = key;
        _lastAnchor = anchor;
        _lastDockVertical = dockIsVertical;

        PopoverAnimator.CancelAll(PopoverHost, HostScale, HostTranslate);
        PopoverHost.Opacity = 1.0;
        HostScale.ScaleX = 1.0;
        HostScale.ScaleY = 1.0;
        HostTranslate.X = 0.0;
        HostTranslate.Y = 0.0;

        PopoverHost.Content = content;
        ApplyObsStealth();

        if (!IsVisible)
            Show();

        UpdateLayout();
        PositionNearAnchor(anchor, dockIsVertical);

        if (shouldAnimate)
        {
            bool openedRightOrBelow = dockIsVertical ? _openedOnRightSide : _openedBelow;
            PopoverAnimator.PlayOpen(
                PopoverHost,
                HostScale,
                HostTranslate,
                content,
                dockIsVertical,
                openedRightOrBelow,
                PopoverAnimator.ShouldAnimate(_state));
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible && !_isClosingAnimated && _lastAnchor is not null)
                PositionNearAnchor(_lastAnchor, _lastDockVertical);
        });
    }

    public void HidePopover(bool immediate = false)
    {
        ActivePopoverKey = null;
        _lastAnchor = null;

        if (!IsVisible)
        {
            _isClosingAnimated = false;
            PopoverHost.Content = null;
            PopoverHidden?.Invoke();
            return;
        }

        int gen = ++_animationGeneration;
        bool animate = !immediate && PopoverAnimator.ShouldAnimate(_state);

        if (!animate)
        {
            _isClosingAnimated = false;
            PopoverHost.IsHitTestVisible = true;
            PopoverAnimator.CancelAll(PopoverHost, HostScale, HostTranslate);
            PopoverHost.Content = null;
            Hide();
            PopoverHidden?.Invoke();
            return;
        }

        _isClosingAnimated = true;
        PopoverHost.IsHitTestVisible = false;
        PopoverHidden?.Invoke();
        PopoverAnimator.PlayClose(PopoverHost, HostScale, HostTranslate, animate: true, () =>
        {
            if (_animationGeneration != gen)
                return;

            _isClosingAnimated = false;
            PopoverHost.IsHitTestVisible = true;
            PopoverAnimator.CancelAll(PopoverHost, HostScale, HostTranslate);
            PopoverHost.Content = null;
            if (IsVisible)
                Hide();
        });
    }

    public void PositionNearAnchor(FrameworkElement anchor, bool dockIsVertical)
    {
        var ownerWin = Window.GetWindow(anchor);
        if (ownerWin is null || PresentationSource.FromVisual(anchor) is null)
            return;

        IntPtr ownerHwnd = new WindowInteropHelper(ownerWin).Handle;
        var (workPhys, scaleX, scaleY) = NativeMethods.GetMonitorWorkAreaPhysical(ownerHwnd);
        double workHeightDip = Math.Max(360.0, (workPhys.Bottom - workPhys.Top) / Math.Max(0.5, scaleY));
        MaxHeight = Math.Max(300, workHeightDip - 24);
        PopoverScroll.MaxHeight = Math.Max(260, workHeightDip - 50);

        if (_hwnd == IntPtr.Zero || ownerHwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(ownerHwnd, out var ownerRect))
            return;

        Point anchorTopLeftPhys;
        Point anchorBottomRightPhys;
        try
        {
            anchorTopLeftPhys = anchor.PointToScreen(new Point(0, 0));
            anchorBottomRightPhys = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
        }
        catch
        {
            anchorTopLeftPhys = new Point(ownerRect.Left, ownerRect.Top);
            anchorBottomRightPhys = new Point(ownerRect.Right, ownerRect.Bottom);
        }

        var myDpi = VisualTreeHelper.GetDpi(this);
        double myScaleX = myDpi.DpiScaleX > 0.2 ? myDpi.DpiScaleX : scaleX;
        double myScaleY = myDpi.DpiScaleY > 0.2 ? myDpi.DpiScaleY : scaleY;

        double popWDip = ActualWidth > 1 ? ActualWidth : DesiredSize.Width;
        double popHDip = ActualHeight > 1 ? ActualHeight : DesiredSize.Height;
        if (popWDip < 10) popWDip = 260;
        if (popHDip < 10) popHDip = 200;

        int popWPhys = Math.Max(40, (int)Math.Round(popWDip * myScaleX));
        int popHPhys = Math.Max(40, (int)Math.Round(popHDip * myScaleY));
        if (NativeMethods.GetWindowRect(_hwnd, out var popRect))
        {
            int rectW = popRect.Right - popRect.Left;
            int rectH = popRect.Bottom - popRect.Top;
            if (ActualWidth <= 1 && rectW > 20) popWPhys = rectW;
            if (ActualHeight <= 1 && rectH > 20) popHPhys = rectH;
        }

        int gapX = (int)Math.Round(8.0 * scaleX);
        int gapY = (int)Math.Round(8.0 * scaleY);
        int marginX = (int)Math.Round(6.0 * scaleX);
        int marginY = (int)Math.Round(6.0 * scaleY);

        int targetLeftPhys;
        int targetTopPhys;

        if (dockIsVertical)
        {
            int rightCandidate = ownerRect.Right + gapX;
            int leftCandidate = ownerRect.Left - popWPhys - gapX;

            _openedOnRightSide = rightCandidate + popWPhys <= workPhys.Right - marginX;
            targetLeftPhys = _openedOnRightSide ? rightCandidate : leftCandidate;
            targetTopPhys = (int)Math.Round(anchorTopLeftPhys.Y - 12.0 * scaleY);
        }
        else
        {
            int belowCandidate = ownerRect.Bottom + gapY;
            int aboveCandidate = ownerRect.Top - popHPhys - gapY;

            _openedBelow = belowCandidate + popHPhys <= workPhys.Bottom - marginY;
            double anchorCenterX = (anchorTopLeftPhys.X + anchorBottomRightPhys.X) * 0.5;
            targetLeftPhys = (int)Math.Round(anchorCenterX - popWPhys * 0.5);
            targetTopPhys = _openedBelow ? belowCandidate : aboveCandidate;
        }

        int minLeft = workPhys.Left + marginX;
        int maxLeft = Math.Max(minLeft, workPhys.Right - popWPhys - marginX);
        int minTop = workPhys.Top + marginY;
        int maxTop = Math.Max(minTop, workPhys.Bottom - popHPhys - marginY);

        int clampedX = Math.Clamp(targetLeftPhys, minLeft, maxLeft);
        int clampedY = Math.Clamp(targetTopPhys, minTop, maxTop);
        _ = NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            clampedX,
            clampedY,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }
}
