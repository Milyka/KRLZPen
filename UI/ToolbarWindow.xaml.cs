using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Layers;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Core.Online;
using KRLZPen.UI.Popovers;

namespace KRLZPen.UI;

public partial class ToolbarWindow : Window
{
    private readonly AppState _state;
    private readonly LayerManager _layerManager;
    private readonly OverlayWindow _overlayWindow;
    private readonly PopoverWindow _popover;
    private readonly SideSlidersWindow _sideSliders;
    private readonly OnlineAuthService? _onlineAuth;
    private readonly LobbySyncService? _lobbySync;
    private readonly double? _initialLeft;
    private readonly double? _initialTop;
    private readonly Action? _onSaveSettings;
    private readonly Action<SettingsHubWindow.HubTab>? _onOpenSettingsHub;
    private readonly Action? _onGuestLobbyJoined;

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private bool _isDragging;
    private NativeMethods.POINT _dragStartCursorPhys;
    private int _windowStartLeftPhys;
    private int _windowStartTopPhys;
    private uint? _lastAffinity;
    private (bool SignedIn, string? Handle, bool Connected, string? LobbyCode, int MemberCount) _lastOnlineDockState;

    public IntPtr Handle => _hwnd;
    public PopoverWindow Popover => _popover;

    public ToolbarWindow(
        AppState state,
        LayerManager layerManager,
        OverlayWindow overlayWindow,
        PopoverWindow popover,
        SideSlidersWindow sideSliders,
        double? initialLeft = null,
        double? initialTop = null,
        Action? onSaveSettings = null,
        OnlineAuthService? onlineAuth = null,
        LobbySyncService? lobbySync = null,
        Action<SettingsHubWindow.HubTab>? onOpenSettingsHub = null,
        Action? onGuestLobbyJoined = null)
    {
        _state = state;
        _layerManager = layerManager;
        _overlayWindow = overlayWindow;
        _popover = popover;
        _sideSliders = sideSliders;
        _onlineAuth = onlineAuth;
        _lobbySync = lobbySync;
        _initialLeft = initialLeft;
        _initialTop = initialTop;
        _onSaveSettings = onSaveSettings;
        _onOpenSettingsHub = onOpenSettingsHub;
        _onGuestLobbyJoined = onGuestLobbyJoined;
        InitializeComponent();

        if (_onlineAuth is not null)
            _onlineAuth.SessionChanged += OnOnlineStateChanged;
        if (_lobbySync is not null)
            _lobbySync.LobbyStateChanged += OnOnlineStateChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnWindowClosed;
        _state.PropertyChanged += OnStatePropertyChanged;
        _state.KeyBindings.BindingsChanged += OnKeyBindingsChanged;
        L.LanguageChanged += OnLanguageChanged;

        ApplyOrientation(_state.IsToolbarVertical);
        RefreshVisualStates();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyCompactDockSizing();
        var workArea = NativeMethods.GetMonitorWorkAreaDip(this);
        if (_initialLeft.HasValue && _initialTop.HasValue &&
            double.IsFinite(_initialLeft.Value) && double.IsFinite(_initialTop.Value))
        {
            Left = _initialLeft.Value;
            Top = _initialTop.Value;
        }
        else if (_state.IsToolbarVertical)
        {
            Left = workArea.Left + 14;
            Top = workArea.Top + Math.Max(14, (workArea.Height - ActualHeight) * 0.42);
        }
        else
        {
            Left = workArea.Left + Math.Max(12, (workArea.Width - ActualWidth) * 0.5);
            Top = workArea.Top + 14;
        }
        ClampToMonitorWorkArea();
        _sideSliders.PositionBesideDock(this);
        _sideSliders.UpdateVisibilityForMode(IsVisible);
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnLanguageChanged);
            return;
        }
        RefreshVisualStates();
    }

    private void OnKeyBindingsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnKeyBindingsChanged);
            return;
        }
        RefreshVisualStates();
    }

    private void OnOnlineStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnOnlineStateChanged);
            return;
        }

        var snapshot = (
            _onlineAuth is { IsSignedIn: true },
            _onlineAuth?.CurrentSession?.Handle,
            _lobbySync is { IsConnected: true },
            _lobbySync?.Meta?.Code,
            _lobbySync?.Members.Count ?? 0);

        if (snapshot == _lastOnlineDockState)
            return;

        _lastOnlineDockState = snapshot;
        RefreshVisualStates();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        NativeMethods.ApplyToolWindowStyle(_hwnd, noActivate: true, clickThrough: false);
        OuterShell.CornerRadius = FluentBackdropHelper.IsWindows11OrNewer ? new CornerRadius(8) : new CornerRadius(0);
        bool acrylic = FluentBackdropHelper.Apply(this, !_state.IsLightTheme);
        FluentThemeManager.ApplyTheme(_state, acrylic);
        ApplyObsStealth();
    }

    public void RefreshThemeBackdrop()
    {
        bool isDark = !_state.IsLightTheme;
        bool acrylic = _hwnd != IntPtr.Zero
            ? FluentBackdropHelper.RefreshTheme(this, isDark)
            : FluentBackdropHelper.IsAcrylicAvailable();

        FluentThemeManager.ApplyTheme(_state, acrylic);
        _popover.RefreshThemeBackdrop();
        _sideSliders.RefreshThemeBackdrop();
        RefreshVisualStates();
        _overlayWindow.RequestRedraw();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        if (_onlineAuth is not null)
            _onlineAuth.SessionChanged -= OnOnlineStateChanged;
        if (_lobbySync is not null)
            _lobbySync.LobbyStateChanged -= OnOnlineStateChanged;
        _state.PropertyChanged -= OnStatePropertyChanged;
        _state.KeyBindings.BindingsChanged -= OnKeyBindingsChanged;
        L.LanguageChanged -= OnLanguageChanged;
        _popover.HidePopover(immediate: true);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX > 0.2 ? dpi.DpiScaleX : 1.0;
            double sy = dpi.DpiScaleY > 0.2 ? dpi.DpiScaleY : 1.0;
            var mmi = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.X = (int)Math.Round(36 * sx);
            mmi.ptMinTrackSize.Y = (int)Math.Round(36 * sy);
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
            Dispatcher.BeginInvoke(() =>
            {
                ApplyCompactDockSizing();
                ClampToMonitorWorkArea();
                _sideSliders.PositionBesideDock(this);
            });
        }
        return IntPtr.Zero;
    }

    public void ClampToMonitorWorkArea()
    {
        if (!IsLoaded)
            return;

        UpdateLayout();
        if (_hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(_hwnd, out var rect))
        {
            NativeMethods.MoveWindowClampedPhysical(_hwnd, rect.Left, rect.Top);
            return;
        }

        var workArea = NativeMethods.GetMonitorWorkAreaDip(this);
        double w = ActualWidth > 1 ? ActualWidth : 48;
        double h = ActualHeight > 1 ? ActualHeight : 510;

        double minLeft = workArea.Left + 4;
        double maxLeft = Math.Max(minLeft, workArea.Right - w - 4);
        double minTop = workArea.Top + 4;
        double maxTop = Math.Max(minTop, workArea.Bottom - h - 4);

        Left = Math.Clamp(Left, minLeft, maxLeft);
        Top = Math.Clamp(Top, minTop, maxTop);
    }

    public void ClosePopover(bool immediate = false)
    {
        _popover.HidePopover(immediate);
        RefreshVisualStates();
    }

    public void ShowTextStylePopoverIfNeeded()
    {
        if (!IsVisible)
            return;
        OpenPopover("text", BtnText);
    }

    public void SyncSideSlidersVisibility()
    {
        _sideSliders.UpdateVisibilityForMode(IsVisible);
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => HandleStateChanged(e.PropertyName));
            return;
        }
        HandleStateChanged(e.PropertyName);
    }

    private static bool AffectsDockVisuals(string? propName) => propName is null or
        nameof(AppState.IsDrawMode) or
        nameof(AppState.ActiveTool) or
        nameof(AppState.ActiveBrush) or
        nameof(AppState.LastPencilKind) or
        nameof(AppState.LastPaintBrushKind) or
        nameof(AppState.LastEraserTool) or
        nameof(AppState.LastShapeTool) or
        nameof(AppState.LastMarkTool) or
        nameof(AppState.LastPresentationTool) or
        nameof(AppState.StampMode) or
        nameof(AppState.CounterFormat) or
        nameof(AppState.ActiveStampText) or
        nameof(AppState.ActiveVectorMark) or
        nameof(AppState.NextStepNumber) or
        nameof(AppState.PrimaryColor) or
        nameof(AppState.SecondaryColor) or
        nameof(AppState.ActiveColorSlot) or
        nameof(AppState.IsNoFill) or
        nameof(AppState.CanUndo) or
        nameof(AppState.CanRedo) or
        nameof(AppState.IsSpotlightActive) or
        nameof(AppState.IsZoomActive) or
        nameof(AppState.BackdropMode) or
        nameof(AppState.IsObsStealthEnabled) or
        nameof(AppState.IsWindowPinEnabled) or
        nameof(AppState.IsGamingSafeModeEnabled) or
        nameof(AppState.IsCompactDockEnabled) or
        nameof(AppState.IsDrawingsHidden) or
        nameof(AppState.IsToolbarVertical) or
        nameof(AppState.IsLightTheme) or
        nameof(AppState.UseSystemAccentColor) or
        nameof(AppState.LanguageCode);

    private void HandleStateChanged(string? propName)
    {
        if (propName == nameof(AppState.IsCompactDockEnabled))
            ApplyCompactDockSizing();

        if (AffectsDockVisuals(propName))
            RefreshVisualStates();

        if (propName == nameof(AppState.IsDrawMode))
            _sideSliders.UpdateVisibilityForMode(IsVisible);

        if (propName == nameof(AppState.IsSelectedItemText))
        {
            if (!_state.IsSelectedItemText && _popover.ActivePopoverKey == "text" && _state.ActiveTool != ToolType.Text)
                ClosePopover();
        }
    }

    public void RefreshVisualStates()
    {
        bool capturing = _state.IsDrawMode;
        var primaryText = FluentThemeManager.GetBrush("FluentTextPrimary", Brushes.White);
        var mutedText = FluentThemeManager.GetBrush("FluentTextMuted", Brushes.Gray);
        var dangerBrush = FluentThemeManager.GetBrush("FluentDanger", Brushes.Crimson);
        var dangerSoft = FluentThemeManager.GetBrush("FluentDangerSoft", Brushes.Transparent);
        var subtleBorder = FluentThemeManager.GetBrush("FluentSubtleBorder", Brushes.Gray);
        var swatchGap = FluentThemeManager.GetBrush("FluentSwatchGap", Brushes.Black);

        if (capturing)
        {
            ModePill.Background = dangerSoft;
            ModePill.BorderBrush = dangerBrush;
            ModeDot.Fill = dangerBrush;
            ModeDot.Stroke = null;
            ModeDot.StrokeThickness = 0;
            ModeHalo.Visibility = Visibility.Visible;
        }
        else
        {
            ModePill.Background = Brushes.Transparent;
            ModePill.BorderBrush = subtleBorder;
            ModeDot.Fill = Brushes.Transparent;
            ModeDot.Stroke = mutedText;
            ModeDot.StrokeThickness = 1.4;
            ModeHalo.Visibility = Visibility.Collapsed;
        }

        var kb = _state.KeyBindings;
        DragGrip.ToolTip = L.T("dock.drag_tip");
        BtnMode.ToolTip = $"{(capturing ? L.T("dock.mode.draw_tip") : L.T("dock.mode.pass_tip"))} [{kb.GetDisplay(HotkeyAction.ToggleDrawMode)}]";
        BtnSelect.ToolTip = $"{(L.IsRussian ? "Выбор / перемещение" : "Select / Move")} [{kb.GetDisplay(HotkeyAction.ToolSelect)}]";

        bool selectActive = capturing && _state.ActiveTool == ToolType.Select;
        bool pencilActive = capturing && _state.ActiveTool == ToolType.Brush && _state.ActiveBrush.IsPencil();
        bool paintBrushActive = capturing && _state.ActiveTool == ToolType.Brush && !_state.ActiveBrush.IsPencil();
        bool eraserActive = capturing && _state.ActiveTool.IsEraserTool();
        bool shapeActive = capturing && _state.ActiveTool.IsShapeTool();
        bool markActive = capturing && _state.ActiveTool.IsMarkTool();
        bool textActive = capturing && _state.ActiveTool == ToolType.Text;
        bool presActive = (capturing && _state.ActiveTool.IsPresentationTool()) ||
                          _state.IsSpotlightActive || _state.IsZoomActive ||
                          _state.BackdropMode != CanvasBackdropMode.Transparent;

        SetDockButtonState(BtnSelect, selectActive);
        SetDockButtonState(BtnPencil, pencilActive || _popover.ActivePopoverKey == "pencil");
        SetDockButtonState(BtnPaintBrush, paintBrushActive || _popover.ActivePopoverKey == "paintbrush");
        SetDockButtonState(BtnEraser, eraserActive || _popover.ActivePopoverKey == "eraser", isDanger: true);
        SetDockButtonState(BtnForms, shapeActive || _popover.ActivePopoverKey == "forms");
        SetDockButtonState(BtnMarks, markActive || _popover.ActivePopoverKey == "marks");
        SetDockButtonState(BtnText, textActive || _popover.ActivePopoverKey == "text");
        SetDockButtonState(BtnPresentation, presActive || _popover.ActivePopoverKey == "pres");
        SetDockButtonState(BtnColor, _popover.ActivePopoverKey == "color");
        SetDockButtonState(BtnClear, _popover.ActivePopoverKey == "clear", isDanger: true);
        SetDockButtonState(BtnOnline, (_lobbySync is { IsConnected: true }) || _popover.ActivePopoverKey == "online");
        SetDockButtonState(BtnSettings, _popover.ActivePopoverKey == "settings");

        _lastOnlineDockState = (
            _onlineAuth is { IsSignedIn: true },
            _onlineAuth?.CurrentSession?.Handle,
            _lobbySync is { IsConnected: true },
            _lobbySync?.Meta?.Code,
            _lobbySync?.Members.Count ?? 0);

        OnlineIndicatorDot.Visibility = (_lobbySync is { IsConnected: true } || _onlineAuth is { IsSignedIn: true })
            ? Visibility.Visible
            : Visibility.Collapsed;
        OnlineIndicatorDot.Fill = _lobbySync is { IsConnected: true }
            ? FluentThemeManager.GetBrush("FluentGreen", Brushes.LimeGreen)
            : FluentThemeManager.GetBrush("FluentAccent", Brushes.DeepSkyBlue);
        BtnOnline.ToolTip = _lobbySync is { IsConnected: true, Meta: not null }
            ? $"{L.T("dock.online_tip")} · {_lobbySync.Meta.Code} ({_lobbySync.Members.Count})"
            : _onlineAuth is { IsSignedIn: true, CurrentSession: not null }
                ? $"{L.T("dock.online_tip")} · {_onlineAuth.CurrentSession.Handle}"
                : L.T("dock.online_tip");

        BtnPencil.ToolTip = $"{L.BrushName(_state.LastPencilKind)} [{kb.GetDisplay(HotkeyAction.ToolPencil)}]";
        BtnPaintBrush.ToolTip = $"{L.BrushName(_state.LastPaintBrushKind)} [{kb.GetDisplay(HotkeyAction.ToolPaintBrush)}]";
        string eraserName = _state.LastEraserTool == ToolType.AreaEraser ? L.T("eraser.area_short") : L.T("eraser.object_short");
        BtnEraser.ToolTip = $"{eraserName} [{kb.GetDisplay(HotkeyAction.ToolEraser)}]";
        BtnForms.ToolTip = $"{(L.IsRussian ? "Фигуры и свои штампы" : "Shapes & Custom Stamps")} [{kb.GetDisplay(HotkeyAction.ToolShape)}]";
        BtnMarks.ToolTip = $"{(L.IsRussian ? "Штампы, номера и размытие" : "Stamps, Counters & Blur")} [{kb.GetDisplay(HotkeyAction.ToolMarks)}]";
        BtnText.ToolTip = $"{(L.IsRussian ? "Текст" : "Text")} [{kb.GetDisplay(HotkeyAction.ToolText)}]";
        BtnPresentation.ToolTip = $"{(L.IsRussian ? "Лазер / Прожектор / Лупа / Скриншот" : "Laser / Spotlight / Zoom / Screenshot")} [{kb.GetDisplay(HotkeyAction.ToolLaser)}]";
        BtnColor.ToolTip = L.IsRussian ? "Палитра цветов (ЛКМ — открыть, X — поменять местами)" : "Color Palette (Click to open, X to swap)";
        BtnUndo.ToolTip = L.T("dock.undo_tip");
        BtnRedo.ToolTip = L.T("dock.redo_tip");
        BtnClear.ToolTip = $"{(L.IsRussian ? "Очистить слой" : "Clear Layer")} [{kb.GetDisplay(HotkeyAction.ClearLayer)}]";
        BtnSettings.ToolTip = L.IsRussian ? "Настройки, справочник клавиш и свои фигуры" : "Settings, Shortcuts Guide & Custom Shapes";

        BtnSelect.Content = IconFactory.CreateToolIcon(ToolType.Select, BtnSelect.Foreground, 15.5);
        BtnPencil.Content = IconFactory.CreatePencilIcon(BtnPencil.Foreground, 15.5);
        BtnPaintBrush.Content = IconFactory.CreatePaintBrushIcon(BtnPaintBrush.Foreground, 15.5);
        BtnEraser.Content = IconFactory.CreateToolIcon(_state.LastEraserTool, BtnEraser.Foreground, 15.5);
        BtnForms.Content = IconFactory.CreateToolIcon(_state.LastShapeTool, BtnForms.Foreground, 15.5);

        if (_state.LastMarkTool == ToolType.BlurRedact)
        {
            BtnMarks.Content = IconFactory.CreateToolIcon(ToolType.BlurRedact, BtnMarks.Foreground, 15.5);
        }
        else if (_state.LastMarkTool == ToolType.Stamp)
        {
            string badgeLabel = _state.StampMode == StampCategoryMode.Counter
                ? MarkStampItem.FormatCounterValue(_state.NextStepNumber, _state.CounterFormat)
                : _state.ActiveStampText;
            if (badgeLabel.Length > 2)
                badgeLabel = badgeLabel[..2];
            BtnMarks.Content = IconFactory.MakeStepBadgeIcon(badgeLabel, BtnMarks.Foreground, 15.5);
        }
        else
        {
            BtnMarks.Content = IconFactory.CreateVectorMarkIcon(_state.ActiveVectorMark, BtnMarks.Foreground, 15.5);
        }

        BtnText.Content = IconFactory.CreateToolIcon(ToolType.Text, BtnText.Foreground, 15.5);

        UIElement presIcon = _state.IsZoomActive
            ? IconFactory.CreateZoomIcon(BtnPresentation.Foreground, 15.5)
            : _state.IsSpotlightActive
                ? IconFactory.CreateSpotlightIcon(BtnPresentation.Foreground, 15.5)
                : IconFactory.CreateToolIcon(_state.LastPresentationTool, BtnPresentation.Foreground, 15.5);
        BtnPresentation.Content = presIcon;

        // Dual Overlapping Color 1 (Stroke) & Color 2 (Fill) circular swatches
        var c1 = _state.PrimaryColor;
        var c2 = _state.SecondaryColor;
        Color1Ring.Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(c1.Red, c1.Green, c1.Blue));
        Color2Ring.Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(c2.Red, c2.Green, c2.Blue));
        Color2Ring.Opacity = _state.IsNoFill ? 0.28 : 1.0;
        ColorNoFillSlash.Visibility = _state.IsNoFill ? Visibility.Visible : Visibility.Collapsed;

        bool primaryActive = _state.ActiveColorSlot == ColorSlot.Primary;
        Color1Ring.Stroke = primaryActive ? primaryText : swatchGap;
        Color2Ring.Stroke = !primaryActive ? primaryText : swatchGap;

        BtnUndo.IsEnabled = _state.CanUndo;
        BtnRedo.IsEnabled = _state.CanRedo;

        StealthIndicatorDot.Visibility = (_state.IsObsStealthEnabled || _state.IsWindowPinEnabled || _state.IsGamingSafeModeEnabled)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplyCompactDockSizing()
    {
        var workArea = NativeMethods.GetMonitorWorkAreaDip(this);
        bool compact = _state.IsCompactDockEnabled || workArea.Height < 740.0;
        bool vert = _state.IsToolbarVertical;
        double btnH = compact ? 28.0 : 34.0;
        double btnW = compact ? 32.0 : 36.0;
        var margin = vert
            ? (compact ? new Thickness(0, 0.5, 0, 0.5) : new Thickness(0, 1.5, 0, 1.5))
            : (compact ? new Thickness(0.5, 0, 0.5, 0) : new Thickness(1.5, 0, 1.5, 0));

        Button[] mainButtons =
        [
            BtnMode, BtnSelect, BtnPencil, BtnPaintBrush, BtnEraser,
            BtnForms, BtnMarks, BtnText, BtnPresentation, BtnColor,
            BtnOnline, BtnSettings
        ];
        foreach (var b in mainButtons)
        {
            b.Width = btnW;
            b.Height = btnH;
            b.Margin = margin;
        }

        double miniSize = compact ? 26.0 : 28.0;
        Button[] miniButtons = [BtnUndo, BtnRedo, BtnClear];
        foreach (var b in miniButtons)
        {
            b.Width = miniSize;
            b.Height = miniSize;
            b.Margin = margin;
        }
        ClampToMonitorWorkArea();
    }

    private void SetDockButtonState(Button btn, bool active, bool isDanger = false)
    {
        FluentDockProps.SetIsVerticalDock(btn, _state.IsToolbarVertical);
        FluentDockProps.SetIsActiveTool(btn, active);
        FluentDockProps.SetIsDangerActive(btn, active && isDanger);

        if (active)
        {
            btn.Background = isDanger
                ? FluentThemeManager.GetBrush("FluentDangerSoft", Brushes.Transparent)
                : FluentThemeManager.GetBrush("FluentControlActive", Brushes.Transparent);
            btn.BorderBrush = Brushes.Transparent;
            btn.Foreground = FluentThemeManager.GetBrush("FluentTextPrimary", Brushes.White);
        }
        else
        {
            btn.Background = Brushes.Transparent;
            btn.BorderBrush = Brushes.Transparent;
            btn.Foreground = FluentThemeManager.GetBrush("FluentTextSecondary", Brushes.LightGray);
        }
    }

    public void ApplyObsStealth()
    {
        if (_hwnd != IntPtr.Zero)
        {
            uint affinity = _state.IsObsStealthEnabled
                ? NativeMethods.WDA_EXCLUDEFROMCAPTURE
                : NativeMethods.WDA_NONE;
            if (_lastAffinity != affinity)
            {
                _lastAffinity = affinity;
                NativeMethods.SetWindowDisplayAffinity(_hwnd, affinity);
            }
        }
        _popover.ApplyObsStealth();
        _sideSliders.ApplyObsStealth();
    }

    private void OnSuppressContextMenu(object sender, ContextMenuEventArgs e) => e.Handled = true;

    private void OnRightButtonDownSuppress(object sender, MouseButtonEventArgs e)
    {
        // Prevent Windows / WPF from stealing focus or opening default context menus
        e.Handled = true;
    }

    // === INSTANT LEFT-CLICK = IMMEDIATE EXECUTION / TOOL ACTIVATION ===

    private void OnToggleModeClick(object sender, RoutedEventArgs e)
    {
        _popover.HidePopover();
        _state.IsDrawMode = !_state.IsDrawMode;
        RefreshVisualStates();
    }

    private void OnSelectToolClick(object sender, RoutedEventArgs e)
    {
        _popover.HidePopover();
        _state.ActiveTool = ToolType.Select;
        if (!_state.IsDrawMode) _state.IsDrawMode = true;
        RefreshVisualStates();
    }

    private void OnPencilButtonClick(object sender, RoutedEventArgs e)
    {
        bool alreadyActive = _state.IsDrawMode && _state.ActiveTool == ToolType.Brush && _state.ActiveBrush.IsPencil();
        if (alreadyActive)
        {
            TogglePopover("pencil", BtnPencil);
            return;
        }
        _popover.HidePopover();
        _state.ActiveBrush = _state.LastPencilKind;
        _state.ActiveTool = ToolType.Brush;
        if (!_state.IsDrawMode) _state.IsDrawMode = true;
        RefreshVisualStates();
    }

    private void OnPaintBrushButtonClick(object sender, RoutedEventArgs e)
    {
        bool alreadyActive = _state.IsDrawMode && _state.ActiveTool == ToolType.Brush && !_state.ActiveBrush.IsPencil();
        if (alreadyActive)
        {
            TogglePopover("paintbrush", BtnPaintBrush);
            return;
        }
        _popover.HidePopover();
        _state.ActiveBrush = _state.LastPaintBrushKind;
        _state.ActiveTool = ToolType.Brush;
        if (!_state.IsDrawMode) _state.IsDrawMode = true;
        RefreshVisualStates();
    }

    private void OnEraserButtonClick(object sender, RoutedEventArgs e)
    {
        bool alreadyActive = _state.IsDrawMode && _state.ActiveTool.IsEraserTool();
        if (alreadyActive)
        {
            TogglePopover("eraser", BtnEraser);
            return;
        }
        _popover.HidePopover();
        _state.ActiveTool = _state.LastEraserTool;
        if (!_state.IsDrawMode) _state.IsDrawMode = true;
        RefreshVisualStates();
    }

    private void OnFormsButtonClick(object sender, RoutedEventArgs e)
    {
        bool alreadyActive = _state.IsDrawMode && (_state.ActiveTool.IsShapeTool() || _state.ActiveTool == ToolType.CustomStamp);
        if (alreadyActive)
        {
            TogglePopover("forms", BtnForms);
            return;
        }
        _popover.HidePopover();
        _state.ActiveTool = _state.LastShapeTool;
        if (!_state.IsDrawMode) _state.IsDrawMode = true;
        RefreshVisualStates();
    }

    private void OnMarksButtonClick(object sender, RoutedEventArgs e)
    {
        bool alreadyActive = _state.IsDrawMode && _state.ActiveTool.IsMarkTool();
        if (alreadyActive)
        {
            TogglePopover("marks", BtnMarks);
            return;
        }
        _popover.HidePopover();
        _state.ActiveTool = _state.LastMarkTool;
        if (!_state.IsDrawMode) _state.IsDrawMode = true;
        RefreshVisualStates();
    }

    private void OnTextButtonClick(object sender, RoutedEventArgs e)
    {
        bool alreadyActive = _state.IsDrawMode && _state.ActiveTool == ToolType.Text;
        if (alreadyActive)
        {
            TogglePopover("text", BtnText);
            return;
        }
        _popover.HidePopover();
        _state.ActiveTool = ToolType.Text;
        if (!_state.IsDrawMode) _state.IsDrawMode = true;
        RefreshVisualStates();
    }

    private void OnPresentationButtonClick(object sender, RoutedEventArgs e)
    {
        bool alreadyActive = _state.IsDrawMode && _state.ActiveTool.IsPresentationTool();
        if (alreadyActive)
        {
            TogglePopover("pres", BtnPresentation);
            return;
        }
        _popover.HidePopover();
        _state.ActiveTool = _state.LastPresentationTool;
        if (!_state.IsDrawMode) _state.IsDrawMode = true;
        RefreshVisualStates();
    }

    private void OnColorButtonClick(object sender, RoutedEventArgs e)
    {
        // Left-click directly opens Color Palette for intuitive discovery (X or swap button flips Color 1 <-> Color 2)
        TogglePopover("color", BtnColor);
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs e)
    {
        TogglePopover("settings", BtnSettings);
    }

    // === RIGHT-CLICK = OPEN DEDICATED OPTIONS POPOVER ===

    private void OnPencilRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("pencil", BtnPencil);
    }

    private void OnPaintBrushRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("paintbrush", BtnPaintBrush);
    }

    private void OnEraserRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("eraser", BtnEraser);
    }

    private void OnFormsRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("forms", BtnForms);
    }

    private void OnMarksRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("marks", BtnMarks);
    }

    private void OnTextRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("text", BtnText);
    }

    private void OnPresentationRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("pres", BtnPresentation);
    }

    private void OnColorRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("color", BtnColor);
    }

    private void OnClearRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("clear", BtnClear);
    }

    private void OnOnlineButtonClick(object sender, RoutedEventArgs e)
    {
        TogglePopover("online", BtnOnline);
    }

    private void OnOnlineRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("online", BtnOnline);
    }

    private void OnSettingsRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TogglePopover("settings", BtnSettings);
    }

    private void TogglePopover(string key, FrameworkElement anchor)
    {
        if (_popover.IsEffectivelyOpen && _popover.ActivePopoverKey == key)
        {
            _popover.HidePopover();
            RefreshVisualStates();
            return;
        }
        OpenPopover(key, anchor, isInPlaceRefresh: false);
    }

    private void OpenPopover(string key, FrameworkElement anchor, bool isInPlaceRefresh = false)
    {
        // Critical gaming safety: an in-place refresh MUST NEVER pop open a closed popover!
        if (isInPlaceRefresh && (!_popover.IsEffectivelyOpen || !string.Equals(_popover.ActivePopoverKey, key, StringComparison.Ordinal)))
            return;

        UIElement content = BuildPopoverContent(key, anchor);
        _popover.ShowPopover(key, content, anchor, _state.IsToolbarVertical, isInPlaceRefresh);
        RefreshVisualStates();
    }

    private UIElement BuildPopoverContent(string key, FrameworkElement anchor) => key switch
    {
        "color" => new ColorPopoverView(
            _state,
            col =>
            {
                _overlayWindow.ApplyColorToSelection(col, _state.ActiveColorSlot);
                RefreshVisualStates();
                _onSaveSettings?.Invoke();
            },
            () =>
            {
                _overlayWindow.ApplyStyleChangesToSelection();
                _onSaveSettings?.Invoke();
                OpenPopover("color", anchor, isInPlaceRefresh: true);
            },
            () => _overlayWindow.ApplyLiveStylePreviewToSelection(),
            () =>
            {
                _popover.HidePopover(immediate: true);
                _state.ActiveTool = ToolType.Eyedropper;
                _state.IsDrawMode = true;
            },
            () => OpenPopover("color", anchor, isInPlaceRefresh: true),
            onBeginLiveDrag: () => _overlayWindow.BeginLiveStyleAdjustment(),
            onLiveColorPreview: col =>
            {
                _overlayWindow.ApplyLiveColorPreviewToSelection(col, _state.ActiveColorSlot);
                RefreshVisualStates();
            },
            onCommitLiveDrag: () =>
            {
                _overlayWindow.CommitLiveStyleAdjustment();
                RefreshVisualStates();
                _onSaveSettings?.Invoke();
            }),

        "pencil" => new PencilPopoverView(
            _state,
            pencil =>
            {
                _state.ActiveBrush = pencil;
                _state.ActiveTool = ToolType.Brush;
                _state.IsDrawMode = true;
                _onSaveSettings?.Invoke();
            },
            () => OpenPopover("pencil", anchor, isInPlaceRefresh: true),
            () => _onSaveSettings?.Invoke()),

        "paintbrush" => new BrushPopoverView(
            _state,
            brush =>
            {
                _state.ActiveBrush = brush;
                _state.ActiveTool = ToolType.Brush;
                _state.IsDrawMode = true;
                _onSaveSettings?.Invoke();
            },
            () => OpenPopover("paintbrush", anchor, isInPlaceRefresh: true),
            () => _onSaveSettings?.Invoke()),

        "eraser" => ToolPopovers.BuildEraserPopover(
            _state,
            eraserTool =>
            {
                _state.ActiveTool = eraserTool;
                _state.IsDrawMode = true;
                _onSaveSettings?.Invoke();
            },
            () => OpenPopover("eraser", anchor, isInPlaceRefresh: true)),

        "forms" => ToolPopovers.BuildFormsPopover(
            _state,
            tool =>
            {
                _state.ActiveTool = tool;
                _state.IsDrawMode = true;
                _onSaveSettings?.Invoke();
            },
            () =>
            {
                _overlayWindow.ApplyStyleChangesToSelection();
                _onSaveSettings?.Invoke();
            },
            () => OpenPopover("forms", anchor, isInPlaceRefresh: true),
            onOpenCustomShapesStudio: _onOpenSettingsHub is not null
                ? () => _onOpenSettingsHub(SettingsHubWindow.HubTab.CustomShapes)
                : null),

        "marks" => new MarksPopoverView(
            _state,
            _layerManager,
            tool =>
            {
                _state.ActiveTool = tool;
                _state.IsDrawMode = true;
                _onSaveSettings?.Invoke();
            },
            () =>
            {
                _overlayWindow.ApplyStyleChangesToSelection();
                _onSaveSettings?.Invoke();
            },
            () => OpenPopover("marks", anchor, isInPlaceRefresh: true),
            onBeginSliderDrag: () => _overlayWindow.BeginLiveStyleAdjustment(),
            onLiveSliderPreview: () => _overlayWindow.ApplyLiveStylePreviewToSelection(asyncRedact: true),
            onCommitSliderDrag: () =>
            {
                _overlayWindow.CommitLiveStyleAdjustment();
                _onSaveSettings?.Invoke();
            }),

        "text" => new TextStylePopoverView(
            _state,
            () =>
            {
                _overlayWindow.ApplyTextStyleToSelectionAndEditor();
                _onSaveSettings?.Invoke();
            },
            () => OpenPopover("text", anchor, isInPlaceRefresh: true),
            onBeginSliderDrag: () => _overlayWindow.BeginLiveStyleAdjustment(),
            onLiveSliderPreview: () => _overlayWindow.ApplyLiveTextStylePreviewToSelectionAndEditor(),
            onCommitSliderDrag: () =>
            {
                _overlayWindow.CommitLiveStyleAdjustment();
                _onSaveSettings?.Invoke();
            }),

        "pres" => ToolPopovers.BuildPresentationPopover(
            _state,
            _layerManager,
            tool =>
            {
                _state.ActiveTool = tool;
                _state.IsDrawMode = true;
                _onSaveSettings?.Invoke();
            },
            () =>
            {
                _popover.HidePopover();
                RefreshVisualStates();
            },
            () => OpenPopover("pres", anchor, isInPlaceRefresh: true)),

        "clear" => ToolPopovers.BuildClearPopover(
            _state,
            _layerManager,
            () =>
            {
                _popover.HidePopover();
                RefreshVisualStates();
            },
            () => OpenPopover("clear", anchor, isInPlaceRefresh: true)),

        "settings" => ToolPopovers.BuildSettingsPopover(
            _state,
            _layerManager,
            () =>
            {
                _state.IsObsStealthEnabled = !_state.IsObsStealthEnabled;
                ApplyObsStealth();
                _onSaveSettings?.Invoke();
            },
            () =>
            {
                _state.IsLightTheme = !_state.IsLightTheme;
                RefreshThemeBackdrop();
                _onSaveSettings?.Invoke();
            },
            () =>
            {
                _state.UseSystemAccentColor = !_state.UseSystemAccentColor;
                RefreshThemeBackdrop();
                _onSaveSettings?.Invoke();
            },
            lang =>
            {
                _state.LanguageCode = lang;
                L.SetLanguage(lang);
                _onSaveSettings?.Invoke();
                OpenPopover("settings", anchor, isInPlaceRefresh: true);
            },
            () =>
            {
                _state.SmoothAnimationsEnabled = !_state.SmoothAnimationsEnabled;
                _onSaveSettings?.Invoke();
            },
            () =>
            {
                _popover.HidePopover(immediate: true);
                FlipOrientation();
                _onSaveSettings?.Invoke();
            },
            () =>
            {
                _popover.HidePopover(immediate: true);
                Hide();
                _sideSliders.UpdateVisibilityForMode(false);
            },
            () => Application.Current.Shutdown(),
            () =>
            {
                _onSaveSettings?.Invoke();
                OpenPopover("settings", anchor, isInPlaceRefresh: true);
            },
            onSaveSettings: () => _onSaveSettings?.Invoke(),
            onOpenSettingsHub: _onOpenSettingsHub),

        "online" => (_onlineAuth is not null && _lobbySync is not null)
            ? new OnlinePopoverView(
                _onlineAuth,
                _lobbySync,
                _overlayWindow,
                () => OpenPopover("online", anchor, isInPlaceRefresh: true),
                RefreshVisualStates,
                _onGuestLobbyJoined)
            : new Border(),

        _ => new Border()
    };

    private void OnUndoClick(object sender, RoutedEventArgs e)
    {
        _popover.HidePopover();
        _layerManager.Undo();
        RefreshVisualStates();
    }

    private void OnRedoClick(object sender, RoutedEventArgs e)
    {
        _popover.HidePopover();
        _layerManager.Redo();
        RefreshVisualStates();
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        _popover.HidePopover();
        _layerManager.ClearActiveLayer();
        RefreshVisualStates();
    }

    public void FlipOrientation()
    {
        _state.IsToolbarVertical = !_state.IsToolbarVertical;
        ApplyOrientation(_state.IsToolbarVertical);
        ApplyCompactDockSizing();
        RefreshVisualStates();
        Dispatcher.BeginInvoke(() =>
        {
            ClampToMonitorWorkArea();
            _sideSliders.PositionBesideDock(this);
        });
    }

    private void ApplyOrientation(bool vertical)
    {
        var orient = vertical ? Orientation.Vertical : Orientation.Horizontal;
        RootStack.Orientation = orient;
        HistoryCluster.Orientation = orient;
        OuterShell.Padding = new Thickness(5);

        if (vertical)
        {
            SizeToContent = SizeToContent.Height;
            Width = 48;
            Height = double.NaN;
            DragGrip.Margin = new Thickness(0, 0, 0, 3);
            GripPath.Data = Geometry.Parse("M2,2 A1.2,1.2 0 1 1 2,4.4 A1.2,1.2 0 1 1 2,2 M7,2 A1.2,1.2 0 1 1 7,4.4 A1.2,1.2 0 1 1 7,2 M12,2 A1.2,1.2 0 1 1 12,4.4 A1.2,1.2 0 1 1 12,2");
            GripPath.Width = 14;
            GripPath.Height = 4.5;
        }
        else
        {
            SizeToContent = SizeToContent.Width;
            Height = 48;
            Width = double.NaN;
            DragGrip.Margin = new Thickness(0, 0, 3, 0);
            GripPath.Data = Geometry.Parse("M2,2 A1.2,1.2 0 1 1 2,4.4 A1.2,1.2 0 1 1 2,2 M2,7 A1.2,1.2 0 1 1 2,9.4 A1.2,1.2 0 1 1 2,7 M2,12 A1.2,1.2 0 1 1 2,14.4 A1.2,1.2 0 1 1 2,12");
            GripPath.Width = 4.5;
            GripPath.Height = 14;
        }

        Border[] seps = [Sep1, Sep2, Sep3, Sep4];
        foreach (var sep in seps)
        {
            if (vertical)
            {
                sep.Width = 20;
                sep.Height = 1;
                sep.Margin = new Thickness(0, 4, 0, 4);
            }
            else
            {
                sep.Width = 1;
                sep.Height = 20;
                sep.Margin = new Thickness(4, 0, 4, 0);
            }
        }
    }

    private void OnDragGripMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        _popover.HidePopover();
        if (_hwnd == IntPtr.Zero || !NativeMethods.GetCursorPos(out _dragStartCursorPhys) ||
            !NativeMethods.GetWindowRect(_hwnd, out var rect))
            return;

        _isDragging = true;
        _windowStartLeftPhys = rect.Left;
        _windowStartTopPhys = rect.Top;
        DragGrip.LostMouseCapture -= OnDragGripLostMouseCapture;
        DragGrip.LostMouseCapture += OnDragGripLostMouseCapture;
        DragGrip.CaptureMouse();
        e.Handled = true;
    }

    private void OnDragGripLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
            return;
        _isDragging = false;
        _onSaveSettings?.Invoke();
    }

    private void OnDragGripMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging || _hwnd == IntPtr.Zero || !NativeMethods.GetCursorPos(out var cur))
            return;

        int nextX = _windowStartLeftPhys + (cur.X - _dragStartCursorPhys.X);
        int nextY = _windowStartTopPhys + (cur.Y - _dragStartCursorPhys.Y);
        NativeMethods.MoveWindowClampedPhysical(_hwnd, nextX, nextY, cur);
    }

    private void OnDragGripMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
            return;

        _isDragging = false;
        DragGrip.ReleaseMouseCapture();
        if (_hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(_hwnd, out var rect))
            NativeMethods.MoveWindowClampedPhysical(_hwnd, rect.Left, rect.Top);
        _onSaveSettings?.Invoke();
        e.Handled = true;
    }
}
