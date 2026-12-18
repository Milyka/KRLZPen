using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KRLZPen.Core.Diagnostics;
using KRLZPen.Core.Interop;
using KRLZPen.Core.Layers;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using KRLZPen.Core.Online;
using KRLZPen.Core.Recognition;
using KRLZPen.Core.Smoothing;
using KRLZPen.Rendering;
using KRLZPen.UI.Popovers;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace KRLZPen.UI;

public partial class OverlayWindow : Window
{
    private static readonly SolidColorBrush HitCaptureBrush = new(Color.FromArgb(1, 0, 0, 0));

    private readonly AppState _state;
    private readonly LayerManager _layerManager;
    private readonly CanvasRenderer _renderer = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private OneEuroFilter2D _penFilter = new(minCutoff: 1.5, beta: 0.012, dCutoff: 1.0);
    private readonly List<LaserSample> _laserSamples = [];
    private readonly List<SKPoint> _rawStrokeHistory = [];

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private bool _isAnimationLoopRunning;
    private double _lastFrameTime;
    private double _lastLobbyCursorCheckTime;
    private readonly HashSet<Guid> _redactReprocessInFlight = [];
    private readonly HashSet<Guid> _redactReprocessDirty = [];
    private CanvasItem? _temporarilyHiddenForCapture;
    private bool _suppressChromeForCapture;

    // Active drawing state
    private bool _isPointerDown;
    private SKPoint _dragStart;
    private SKPoint _lastDragPoint;
    private SKPoint _lastFilteredPoint;
    private double _lastSampleTime;
    private float _smoothedPenRadius;
    private CanvasItem? _activePreviewItem;

    // Hold-to-Snap smart shape & curve recognition state
    private const float HoldSnapStillRadius = 6.0f;
    private const double HoldSnapRingDelaySeconds = 0.25;
    private const float HoldSnapMinStrokeLength = 20.0f;

    private SKPoint _holdStillAnchor;
    private double _holdStillStartTime;
    private float _holdStrokeTotalLength;
    private float _holdSnapProgress;
    private bool _holdSnapAttemptedForCurrentStroke;
    private FreehandStrokeItem? _rawStrokeBeforeSnap;
    private CanvasItem? _snappedItem;
    private object? _snappedBaseSnapshot;
    private SKRect _snappedBaseBounds;
    private SKPoint _snappedBaseCenter;
    private double _snappedBaseAngle;
    private float _snappedBaseDist;
    private double _snappedBaseRotation;

    // Two-Mode Eraser state (Object Eraser + Area/Partial Eraser)
    private CanvasItem? _hoveredEraseItem;
    private List<CanvasItem>? _eraseBeforeItems;
    private bool _eraseModified;

    // Live slider adjustment snapshot (1 undo command per slider drag)
    private object? _liveSliderBeforeSnapshot;

    // Eyedropper state
    private SKBitmap? _eyedropperBitmap;
    private SKColor _eyedropperColor = SKColors.White;

    // Screenshot marquee & toast state
    private SKRect? _screenshotSelectionRect;
    private string? _toastMessage;
    private double _toastExpiresAt;

    // Selection & manipulation state (with Godot-style Move / Rotate / Scale modes)
    private CanvasItem? _selectedItem;
    private TransformMode _transformMode = TransformMode.Move;
    private SelectionHandle _activeHandle = SelectionHandle.None;
    private object? _dragBeforeSnapshot;
    private SKRect _dragOriginalBounds;
    private SKPoint _dragOriginalCenter;
    private bool _dragOriginalFlipH;
    private bool _dragOriginalFlipV;
    private double _dragOriginalRotation;
    private SKPoint _dragStartLocal;
    private double _dragStartAngle;
    private float _dragStartDist;
    private bool _hasDraggedSelection;
    private Border? _selectionContextBar;

    // Cursor tracking for Spotlight, Magnifier & Area Eraser
    private SKPoint _cursorLogical = new(400, 300);
    private SKBitmap? _zoomCaptureBitmap;
    private Func<SKPoint, float, float, SKBitmap?>? _zoomCaptureProvider;

    // Inline text editor state
    private Border? _textEditorBorder;
    private TextBox? _textEditorBox;
    private TextCalloutItem? _editingExistingText;
    private object? _editingTextBeforeSnapshot;
    private LayerContext? _editingTextContext;
    private LayerData? _editingTextLayer;

    // Collaborative online screen lobby sync
    private OnlineAuthService? _onlineAuth;
    private LobbySyncService? _lobbySync;
    private uint? _lastDisplayAffinity;
    private IntPtr _previousForegroundHwnd;
    private bool _wasOverlayInteractive;
    private readonly Dictionary<CanvasItem, string> _publishedLobbyStrokes = new();

    public void AttachOnlineServices(OnlineAuthService auth, LobbySyncService lobbySync)
    {
        _onlineAuth = auth;
        _lobbySync = lobbySync;
        _lobbySync.LobbyStateChanged += OnLobbyStateChanged;
        _lobbySync.LobbyEndedWithNotice += OnLobbyEndedWithNotice;
    }

    private void OnLobbyStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnLobbyStateChanged);
            return;
        }
        if (_lobbySync is not { IsConnected: true })
            _publishedLobbyStrokes.Clear();
        UpdateCaptureExclusionAffinity();
        UpdateAnimationLoopState();
        SkiaCanvas.InvalidateVisual();
    }

    private void OnLobbyEndedWithNotice(string reason)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnLobbyEndedWithNotice(reason));
            return;
        }
        _publishedLobbyStrokes.Clear();
        if (IsVisible)
        {
            string key = reason == "kicked" ? "online.toast_kicked" : "online.toast_closed";
            ShowToast(L.T(key), 3.0);
        }
        UpdateCaptureExclusionAffinity();
        SkiaCanvas.InvalidateVisual();
    }

    private void SyncRemovedLobbyStrokes()
    {
        if (_publishedLobbyStrokes.Count == 0 || _lobbySync is not { IsConnected: true })
            return;

        var live = new HashSet<CanvasItem>();
        foreach (var ctx in _layerManager.EnumerateAllContexts())
        {
            foreach (var layer in ctx.Layers)
            {
                foreach (var it in layer.Items)
                    live.Add(it);
            }
        }

        List<CanvasItem>? removed = null;
        foreach (var kv in _publishedLobbyStrokes)
        {
            if (!live.Contains(kv.Key))
            {
                removed ??= [];
                removed.Add(kv.Key);
            }
        }

        if (removed is null) return;
        foreach (var item in removed)
        {
            if (_publishedLobbyStrokes.Remove(item, out var strokeId))
                _ = _lobbySync.DeleteStrokeAsync(strokeId);
        }
    }

    private void SyncLobbyStrokesForActiveLayer()
    {
        if (_lobbySync is not { IsConnected: true })
            return;

        SyncRemovedLobbyStrokes();
        if (!_lobbySync.SyncLocalStrokesToLobby)
            return;

        foreach (var item in _layerManager.ActiveLayer.Items)
        {
            if (!_publishedLobbyStrokes.ContainsKey(item))
                TryPublishItemToLobby(item);
        }
    }

    private bool HasFreshRemoteLobbyCursors()
    {
        if (_lobbySync is not { IsConnected: true })
            return false;

        var cursors = _lobbySync.RemoteCursors;
        if (cursors.Count == 0)
            return false;

        string? ownUid = _onlineAuth?.CurrentSession?.Uid;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (int i = 0; i < cursors.Count; i++)
        {
            var c = cursors[i];
            if (!string.IsNullOrEmpty(ownUid) && string.Equals(c.Uid, ownUid, StringComparison.Ordinal))
                continue;
            if (c.UpdatedAt <= 0 || nowMs - c.UpdatedAt <= 13_000)
                return true;
        }
        return false;
    }

    private void TryPublishItemToLobby(CanvasItem item)
    {
        if (_lobbySync is not { IsConnected: true, SyncLocalStrokesToLobby: true })
            return;

        var target = _lobbySync.ResolveTargetBounds(this);
        if (target.Width < 10f || target.Height < 10f)
            return;

        // Do not clamp & smear strokes drawn completely on a different monitor
        var itemBounds = item.GetBounds();
        if (!itemBounds.IntersectsWith(target))
            return;

        SKPoint ToNorm(SKPoint p) => new(
            Math.Clamp((p.X - target.Left) / target.Width, 0f, 1f),
            Math.Clamp((p.Y - target.Top) / target.Height, 0f, 1f));

        float opacity = Math.Clamp(item.Opacity / 255f, 0.05f, 1f);

        switch (item)
        {
            case FreehandStrokeItem stroke when stroke.Samples.Count >= 2:
            {
                string tool = stroke.Brush == BrushKind.Marker ? "highlighter" : "pen";
                var pts = stroke.Samples.Select(s => ToNorm(new SKPoint(s.X, s.Y))).ToList();
                string sid = LobbySyncService.GenerateStrokeId();
                _publishedLobbyStrokes[item] = sid;
                _ = _lobbySync.PublishLiveStrokeAsync(sid, tool, stroke.Color, stroke.StrokeWidth, pts, opacity);
                break;
            }
            case LineShapeItem line:
            {
                string tool = line.Kind is LineShapeKind.Arrow or LineShapeKind.DoubleArrow or LineShapeKind.CurvedArrow or LineShapeKind.ElbowArrow
                    ? "arrow" : "pen";
                string sid = LobbySyncService.GenerateStrokeId();
                _publishedLobbyStrokes[item] = sid;
                _ = _lobbySync.PublishLiveStrokeAsync(sid, tool, line.Color, line.StrokeWidth, [ToNorm(line.Start), ToNorm(line.End)], opacity);
                break;
            }
            case GeometricShapeItem shape:
            {
                var r = shape.Rect.Standardized;
                string tool = shape.Kind == GeometricShapeKind.Ellipse ? "ellipse" : "rect";
                string sid = LobbySyncService.GenerateStrokeId();
                _publishedLobbyStrokes[item] = sid;
                _ = _lobbySync.PublishLiveStrokeAsync(sid, tool, shape.Color, shape.StrokeWidth,
                    [ToNorm(new SKPoint(r.Left, r.Top)), ToNorm(new SKPoint(r.Right, r.Bottom))], opacity);
                break;
            }
            case VectorPathItem vp when vp.Points.Count >= 2:
            {
                var pts = vp.Points.Select(ToNorm).ToList();
                if (vp.IsClosed && pts.Count >= 3)
                    pts.Add(pts[0]);
                string sid = LobbySyncService.GenerateStrokeId();
                _publishedLobbyStrokes[item] = sid;
                _ = _lobbySync.PublishLiveStrokeAsync(sid, "pen", vp.Color, vp.StrokeWidth, pts, opacity);
                break;
            }
        }
    }
    private SKPoint _editingTextPosition;
    private bool _isCommittingText;

    public IntPtr Handle => _hwnd;
    public CanvasItem? SelectedItem => _selectedItem;

    public event Action? CanvasInteractionStarted;

    public OverlayWindow(AppState state, LayerManager layerManager)
    {
        _state = state;
        _layerManager = layerManager;
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => SyncVirtualScreenBounds();
        Closed += OnWindowClosed;

        _state.StateVisualChanged += OnStateVisualChanged;
        _layerManager.ActiveLayerChanged += OnActiveLayerChanged;

        MouseLeftButtonDown += OnOverlayMouseLeftButtonDown;
        MouseMove += OnOverlayMouseMove;
        MouseLeftButtonUp += OnOverlayMouseLeftButtonUp;
        MouseRightButtonDown += OnOverlayMouseRightButtonDown;
        MouseWheel += OnOverlayMouseWheel;
        PreviewKeyDown += OnOverlayKeyDown;
        LostMouseCapture += OnOverlayLostMouseCapture;
    }

    private void CancelActivePointerGesture()
    {
        if (!_isPointerDown && _activePreviewItem is null && !_screenshotSelectionRect.HasValue && _activeHandle == SelectionHandle.None)
            return;

        if (_selectedItem is not null && _activeHandle != SelectionHandle.None && _dragBeforeSnapshot is not null)
        {
            _selectedItem.RestoreSnapshot(_dragBeforeSnapshot);
            UpdateSelectionContextBarPosition();
        }

        if (_eraseModified && _eraseBeforeItems is not null)
        {
            var layer = _layerManager.ActiveLayer;
            layer.Items.Clear();
            layer.Items.AddRange(_eraseBeforeItems);
        }

        _isPointerDown = false;
        _activeHandle = SelectionHandle.None;
        _dragBeforeSnapshot = null;
        _hasDraggedSelection = false;
        _activePreviewItem = null;
        _screenshotSelectionRect = null;
        _eraseBeforeItems = null;
        _eraseModified = false;
        ResetHoldToSnapState();

        if (IsMouseCaptured)
            ReleaseMouseCapture();

        UpdateAnimationLoopState();
        SkiaCanvas.InvalidateVisual();
    }

    private void OnOverlayLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isPointerDown)
            return;

        CancelActivePointerGesture();
    }

    public void SetZoomCaptureProvider(Func<SKPoint, float, float, SKBitmap?> provider)
    {
        _zoomCaptureProvider = provider;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        SyncVirtualScreenBounds();
        UpdateWindowInteractivity();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        StopAnimationLoop();
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _eyedropperBitmap?.Dispose();
        _eyedropperBitmap = null;
        _state.StateVisualChanged -= OnStateVisualChanged;
        _layerManager.ActiveLayerChanged -= OnActiveLayerChanged;
        if (_lobbySync is not null)
        {
            _lobbySync.LobbyStateChanged -= OnLobbyStateChanged;
            _lobbySync.LobbyEndedWithNotice -= OnLobbyEndedWithNotice;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_DPICHANGED)
        {
            // Prevent WPF/OS from resizing OverlayWindow using single-monitor suggested rect on mixed-DPI setups
            handled = true;
            Dispatcher.BeginInvoke(SyncVirtualScreenBounds);
            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WM_DISPLAYCHANGE)
        {
            Dispatcher.BeginInvoke(SyncVirtualScreenBounds);
        }
        return IntPtr.Zero;
    }

    public void SyncVirtualScreenBounds()
    {
        int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int vw = Math.Max(64, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
        int vh = Math.Max(64, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));

        if (_hwnd != IntPtr.Zero)
        {
            _ = NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                vx,
                vy,
                vw,
                vh,
                NativeMethods.SWP_NOACTIVATE);
        }
        else
        {
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;
        }

        _lobbySync?.InvalidateMonitorCache();
        SkiaCanvas.InvalidateVisual();
    }

    private void OnActiveLayerChanged()
    {
        if (_isPointerDown)
            CancelActivePointerGesture();
        ClearSelection();
        _hoveredEraseItem = null;
        CommitInlineTextEditor();
        SyncLobbyStrokesForActiveLayer();
        UpdateCaptureExclusionAffinity();
        UpdateAnimationLoopState();
        SkiaCanvas.InvalidateVisual();
    }

    private void OnStateVisualChanged()
    {
        if (!_state.IsDrawMode)
        {
            if (_isPointerDown)
                CancelActivePointerGesture();
            if (_textEditorBorder is not null)
                CommitInlineTextEditor();
            if (_selectedItem is not null)
                ClearSelection();
            _hoveredEraseItem = null;
        }

        if (_state.ActiveTool != ToolType.Select && _selectedItem is not null)
            ClearSelection();

        if (_state.ActiveTool != ToolType.ObjectEraser)
            _hoveredEraseItem = null;

        if (!_state.IsZoomActive)
            _zoomCaptureBitmap = null;

        if (_state.ActiveTool != ToolType.Eyedropper)
        {
            _eyedropperBitmap?.Dispose();
            _eyedropperBitmap = null;
        }

        EditorLayer.Visibility = (_state.IsDrawingsHidden || !_state.IsDrawMode)
            ? Visibility.Collapsed
            : Visibility.Visible;

        UpdateWindowInteractivity();
        UpdateCursor();
        UpdateCaptureExclusionAffinity();

        if (_state.IsSpotlightActive || _state.IsZoomActive || _state.ActiveTool is ToolType.Eyedropper or ToolType.AreaEraser)
        {
            SyncCursorFromSystem();
            if (_state.IsDrawMode && _state.ActiveTool == ToolType.Eyedropper)
                SampleEyedropperPixel();
        }

        UpdateAnimationLoopState();
        SkiaCanvas.InvalidateVisual();
    }

    public void UpdateWindowInteractivity()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        // Pass-Through Mode (IsDrawMode == false && Transparent backdrop) MUST keep WS_EX_TRANSPARENT active
        // even when Spotlight or Zoom is enabled so mouse clicks & scroll wheels pass through to slides/apps/games!
        bool captureInput = _state.IsDrawMode || _state.BackdropMode != CanvasBackdropMode.Transparent;
        if (captureInput && !_wasOverlayInteractive)
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero && !NativeMethods.IsOwnProcessWindow(fg) && NativeMethods.IsWindow(fg))
                _previousForegroundHwnd = fg;
        }
        _wasOverlayInteractive = captureInput;

        RootGrid.Background = captureInput ? HitCaptureBrush : Brushes.Transparent;
        NativeMethods.ApplyToolWindowStyle(_hwnd, noActivate: !captureInput, clickThrough: !captureInput);

        // Return Win32 keyboard focus to the underlying game/window whenever overlay stops capturing input
        if (!captureInput && NativeMethods.IsOwnProcessWindow(NativeMethods.GetForegroundWindow()))
        {
            IntPtr targetHwnd = (_state.PinnedWindowHandle != IntPtr.Zero && NativeMethods.IsWindow(_state.PinnedWindowHandle))
                ? _state.PinnedWindowHandle
                : (_previousForegroundHwnd != IntPtr.Zero && NativeMethods.IsWindow(_previousForegroundHwnd) ? _previousForegroundHwnd : IntPtr.Zero);

            if (targetHwnd != IntPtr.Zero)
                _ = NativeMethods.SetForegroundWindow(targetHwnd);
        }
    }

    private static uint ComputeDesiredDisplayAffinity()
    {
        // CRIT-02 fix: Never set WDA_EXCLUDEFROMCAPTURE on OverlayWindow — keeping WDA_NONE ensures
        // Blur/Pixelate redactions, annotations, and the callout Zoom Magnifier remain 100% visible
        // in OBS, Zoom, Discord, Teams, and Online Screen Lobbies with zero privacy exposure.
        return NativeMethods.WDA_NONE;
    }

    private void UpdateCaptureExclusionAffinity()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        uint affinity = ComputeDesiredDisplayAffinity();
        if (_lastDisplayAffinity == affinity)
            return;

        _lastDisplayAffinity = affinity;
        NativeMethods.SetWindowDisplayAffinity(_hwnd, affinity);
    }

    private void UpdateCursor()
    {
        bool captureInput = _state.IsDrawMode || _state.BackdropMode != CanvasBackdropMode.Transparent;
        if (!captureInput)
        {
            Cursor = Cursors.Arrow;
            return;
        }

        if (_state.IsZoomActive || (_state.IsDrawMode && _state.ActiveTool == ToolType.AreaEraser))
        {
            Cursor = Cursors.None;
            return;
        }

        Cursor = _state.ActiveTool switch
        {
            ToolType.Select => Cursors.Arrow,
            ToolType.Text => Cursors.IBeam,
            ToolType.ObjectEraser => Cursors.Hand,
            ToolType.Stamp or ToolType.CustomStamp or ToolType.Checkmark or ToolType.Cross or ToolType.Question or ToolType.Exclamation or ToolType.StarPin => Cursors.Hand,
            _ => Cursors.Cross
        };
    }

    public void ApplyColorToSelection(SKColor newColor, ColorSlot slot)
    {
        if (_selectedItem is not null)
        {
            var before = _selectedItem.CaptureSnapshot();
            if (slot == ColorSlot.Primary)
                _selectedItem.Color = newColor;
            else
                _selectedItem.FillColor = newColor;
            var after = _selectedItem.CaptureSnapshot();

            _layerManager.ActiveContext.Undo.PushExecuted(new ModifyItemCommand(_selectedItem, before, after));
            _layerManager.SyncStateFromActiveLayer();
        }

        if (_textEditorBox is not null)
            SyncInlineEditorStyle();

        SkiaCanvas.InvalidateVisual();
    }

    public void ApplyLiveColorPreviewToSelection(SKColor newColor, ColorSlot slot)
    {
        if (_selectedItem is not null)
        {
            if (slot == ColorSlot.Primary)
                _selectedItem.Color = newColor;
            else
                _selectedItem.FillColor = newColor;
        }

        if (_textEditorBox is not null)
            SyncInlineEditorStyle();

        SkiaCanvas.InvalidateVisual();
    }

    public void BeginLiveStyleAdjustment()
    {
        _liveSliderBeforeSnapshot = _selectedItem?.CaptureSnapshot();
    }

    public void ApplyLiveStylePreviewToSelection(bool asyncRedact = false)
    {
        if (_textEditorBox is not null)
            SyncInlineEditorStyle();

        if (_selectedItem is null)
            return;

        ApplyCurrentStyleFieldsTo(_selectedItem, asyncRedact);
        SkiaCanvas.InvalidateVisual();
    }

    public void ApplyLiveTextStylePreviewToSelectionAndEditor()
    {
        if (_textEditorBox is not null)
            SyncInlineEditorStyle();

        if (_selectedItem is TextCalloutItem text)
        {
            ApplyStateTextFormattingTo(text);
            UpdateSelectionContextBarPosition();
            SkiaCanvas.InvalidateVisual();
        }
    }

    public void CommitLiveStyleAdjustment()
    {
        if (_selectedItem is not null && _liveSliderBeforeSnapshot is not null)
        {
            var after = _selectedItem.CaptureSnapshot();
            _layerManager.ActiveContext.Undo.PushExecuted(new ModifyItemCommand(_selectedItem, _liveSliderBeforeSnapshot, after));
            _layerManager.SyncStateFromActiveLayer();
        }
        _liveSliderBeforeSnapshot = null;
    }

    public void ApplyStyleChangesToSelection()
    {
        if (_textEditorBox is not null)
            SyncInlineEditorStyle();

        if (_selectedItem is null)
            return;

        var before = _selectedItem.CaptureSnapshot();
        ApplyCurrentStyleFieldsTo(_selectedItem, asyncRedact: false);
        var after = _selectedItem.CaptureSnapshot();

        _layerManager.ActiveContext.Undo.PushExecuted(new ModifyItemCommand(_selectedItem, before, after));
        _layerManager.SyncStateFromActiveLayer();
        SkiaCanvas.InvalidateVisual();
    }

    private void ApplyCurrentStyleFieldsTo(CanvasItem item, bool asyncRedact = false)
    {
        item.Opacity = _state.EffectiveAlpha;
        switch (item)
        {
            case FreehandStrokeItem stroke:
                stroke.RescaleThickness(_state.StrokeWidth);
                break;
            case LineShapeItem line:
                line.StrokeWidth = _state.StrokeWidth;
                line.OutlineStyle = _state.ShapeOutlineStyle;
                line.ArrowheadStyle = _state.ArrowheadStyle;
                break;
            case GeometricShapeItem shape:
                shape.StrokeWidth = _state.StrokeWidth;
                shape.OutlineStyle = _state.ShapeOutlineStyle;
                shape.FillStyle = _state.ShapeFillStyle;
                shape.FillColor = _state.SecondaryColor;
                break;
            case VectorPathItem vp:
                vp.StrokeWidth = _state.StrokeWidth;
                vp.OutlineStyle = _state.ShapeOutlineStyle;
                vp.FillStyle = vp.IsClosed ? _state.ShapeFillStyle : ShapeFillStyle.NoFill;
                vp.FillColor = _state.SecondaryColor;
                break;
            case TextCalloutItem text:
                ApplyStateTextFormattingTo(text);
                break;
            case MarkStampItem mark:
                mark.FillColor = (mark.IsVectorMark && _state.IsNoFill) ? SKColors.Empty : _state.SecondaryColor;
                mark.VisualStyle = _state.StampVisualStyle;
                mark.RotationDegrees = _state.StampDefaultTiltDegrees;
                if (mark.IsVectorMark)
                {
                    mark.MarkFrame = _state.MarkFrameStyle;
                    mark.Radius = Math.Clamp(18f * _state.MarkScale, 12f, 68f);
                }
                else
                {
                    mark.ContainerShape = _state.CounterContainerShape;
                    mark.CounterFormat = _state.CounterFormat;
                    if (mark.IsTextStamp)
                        mark.StampText = _state.ActiveStampText;
                    mark.Radius = Math.Clamp(18f * _state.StampScale, 12f, 68f);
                }
                break;
            case BlurRedactItem redact:
                redact.Color = _state.PrimaryColor;
                redact.FillColor = _state.SecondaryColor;
                redact.Mode = _state.RedactMode;
                if (!redact.IsFreehandPath && _state.RedactShape != RedactShapeKind.Freehand)
                    redact.Shape = _state.RedactShape;
                redact.Strength = _state.RedactStrength;
                redact.CornerRadius = _state.RedactCornerRadius;
                redact.ShowBorder = _state.RedactShowBorder;
                redact.SolidOverlay = _state.RedactSolidOverlay;
                redact.IsLiveCapture = _state.RedactLiveCapture;
                redact.FreehandEffect = _state.RedactFreehandEffect;
                if (asyncRedact)
                    ScheduleLiveRedactReprocess(redact);
                else
                    ReprocessRedactBitmap(redact);
                UpdateCaptureExclusionAffinity();
                UpdateAnimationLoopState();
                break;
            default:
                item.StrokeWidth = _state.StrokeWidth;
                break;
        }
    }

    public void ApplyTextStyleToSelectionAndEditor()
    {
        if (_textEditorBox is not null)
            SyncInlineEditorStyle();

        if (_selectedItem is TextCalloutItem text)
        {
            var before = text.CaptureSnapshot();
            ApplyStateTextFormattingTo(text);
            var after = text.CaptureSnapshot();
            _layerManager.ActiveContext.Undo.PushExecuted(new ModifyItemCommand(text, before, after));
            _layerManager.SyncStateFromActiveLayer();
            UpdateSelectionContextBarPosition();
            SkiaCanvas.InvalidateVisual();
        }
    }

    private void ApplyStateTextFormattingTo(TextCalloutItem text)
    {
        text.Preset = _state.TextPreset;
        text.FontFamilyName = _state.TextFontFamily;
        text.FontSize = _state.TextFontSize;
        text.IsBold = _state.TextBold;
        text.IsItalic = _state.TextItalic;
        text.IsUnderline = _state.TextUnderline;
        text.IsStrikethrough = _state.TextStrikethrough;
        text.CaseMode = _state.TextCase;
        text.TextAlign = _state.TextAlign;
        text.OutlineEnabled = _state.TextOutlineEnabled;
        text.OutlineWidth = _state.TextOutlineWidth;
        text.DropShadow = _state.TextDropShadow;
        text.LetterSpacing = _state.TextLetterSpacing;
        text.LineHeightMultiplier = _state.TextLineHeight;
        text.BackgroundOpacity = _state.TextBackgroundOpacity;
        text.CornerRadius = _state.TextCornerRadius;
        text.FillColor = _state.SecondaryColor;
        text.Opacity = _state.EffectiveAlpha;
    }

    private void SyncStateFromTextItem(TextCalloutItem text)
    {
        _state.TextPreset = text.Preset;
        _state.TextFontFamily = text.FontFamilyName;
        _state.TextFontSize = text.FontSize;
        _state.TextBold = text.IsBold;
        _state.TextItalic = text.IsItalic;
        _state.TextUnderline = text.IsUnderline;
        _state.TextStrikethrough = text.IsStrikethrough;
        _state.TextCase = text.CaseMode;
        _state.TextAlign = text.TextAlign;
        _state.TextOutlineEnabled = text.OutlineEnabled;
        _state.TextOutlineWidth = text.OutlineWidth;
        _state.TextDropShadow = text.DropShadow;
        _state.TextLetterSpacing = text.LetterSpacing;
        _state.TextLineHeight = text.LineHeightMultiplier;
        _state.TextBackgroundOpacity = text.BackgroundOpacity;
        _state.TextCornerRadius = text.CornerRadius;
        _state.SecondaryColor = text.FillColor;
    }

    public void DeleteSelection()
    {
        if (_selectedItem is null)
            return;

        var layer = _layerManager.ActiveLayer;
        if (layer.IsLocked)
        {
            ShowToast(L.F("toast.layer_locked", layer.Name), 1.5);
            return;
        }

        layer.Undo.ExecuteAndPush(new RemoveItemCommand(layer, _selectedItem));
        ClearSelection();
        _layerManager.SyncStateFromActiveLayer();
        UpdateCaptureExclusionAffinity();
        UpdateAnimationLoopState();
        SkiaCanvas.InvalidateVisual();
    }

    public void ClearSelection()
    {
        _selectedItem = null;
        _transformMode = TransformMode.Move;
        _activeHandle = SelectionHandle.None;
        _state.HasSelection = false;
        _state.IsSelectedItemText = false;
        HideSelectionContextBar();
    }

    public void ShowToast(string message, double durationSeconds = 2.0)
    {
        _toastMessage = message;
        _toastExpiresAt = _clock.Elapsed.TotalSeconds + durationSeconds;
        UpdateAnimationLoopState();
        SkiaCanvas.InvalidateVisual();
    }

    public void RequestRedraw() => SkiaCanvas.InvalidateVisual();

    private void SyncCursorFromSystem()
    {
        if (!IsLoaded || PresentationSource.FromVisual(this) is null)
            return;

        if (!NativeMethods.GetCursorPos(out var pt))
            return;

        try
        {
            var local = PointFromScreen(new Point(pt.X, pt.Y));
            if (double.IsFinite(local.X) && double.IsFinite(local.Y))
                _cursorLogical = new SKPoint((float)local.X, (float)local.Y);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private SKPoint GetPointerPosition(MouseEventArgs e)
    {
        var p = e.GetPosition(SkiaCanvas);
        return new SKPoint((float)p.X, (float)p.Y);
    }

    private bool EnsureActiveLayerEditable()
    {
        var layer = _layerManager.ActiveLayer;
        if (layer.IsLocked)
        {
            ShowToast(L.F("toast.layer_locked_hint", layer.Name), 1.8);
            return false;
        }
        if (!layer.IsVisible)
        {
            ShowToast(L.F("toast.layer_hidden_hint", layer.Name), 1.8);
            return false;
        }
        return true;
    }

    private void OnOverlayMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_state.IsOverlayInteractive)
            return;

        if (_selectionContextBar is not null && _selectionContextBar.IsMouseOver)
            return;

        if (_state.ActiveTool != ToolType.Text)
            CanvasInteractionStarted?.Invoke();

        if (_textEditorBorder is not null)
        {
            if (!_textEditorBorder.IsMouseOver)
            {
                CommitInlineTextEditor();
                e.Handled = true;
            }
            return;
        }

        var pt = GetPointerPosition(e);
        _cursorLogical = pt;

        if (!_state.IsDrawMode)
        {
            SkiaCanvas.InvalidateVisual();
            return;
        }

        if (_state.ActiveTool == ToolType.Eyedropper)
        {
            SampleEyedropperPixel();
            if (_state.ActiveColorSlot == ColorSlot.Secondary)
                _state.IsNoFill = false;
            _state.ActiveColor = _eyedropperColor;
            string slotLabel = _state.ActiveColorSlot == ColorSlot.Primary ? L.T("color.c1") : L.T("color.c2");
            ShowToast(L.F("toast.sampled", ColorPaletteData.ToHex(_eyedropperColor), slotLabel), 1.8);
            _state.ActiveTool = _state.PreviousToolBeforeUtility;
            e.Handled = true;
            return;
        }

        Focus();
        _isPointerDown = true;
        _dragStart = pt;
        _lastDragPoint = pt;
        _rawStrokeHistory.Clear();

        if (_state.ActiveTool == ToolType.RegionScreenshot)
        {
            _screenshotSelectionRect = new SKRect(pt.X, pt.Y, pt.X, pt.Y);
            CaptureMouse();
            SkiaCanvas.InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_state.ActiveTool == ToolType.Laser)
        {
            AddLaserPoint(pt);
            CaptureMouse();
            SkiaCanvas.InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (!EnsureActiveLayerEditable())
        {
            _isPointerDown = false;
            e.Handled = true;
            return;
        }

        switch (_state.ActiveTool)
        {
            case ToolType.Select:
                HandleSelectMouseDown(pt, e.ClickCount);
                break;

            case ToolType.Brush:
                StartFreehandStroke(pt);
                CaptureMouse();
                break;

            case ToolType.ObjectEraser:
                _eraseBeforeItems = [.. _layerManager.ActiveLayer.Items];
                _eraseModified = false;
                ApplyObjectEraserAt(pt);
                CaptureMouse();
                break;

            case ToolType.AreaEraser:
                _eraseBeforeItems = [.. _layerManager.ActiveLayer.Items];
                _eraseModified = false;
                ApplyAreaEraserAt(pt);
                CaptureMouse();
                break;

            case var tool when tool.IsLineBasedShape():
                var lineKind = ShapeGeometryBuilder.MapLineKind(tool);
                _activePreviewItem = new LineShapeItem
                {
                    Kind = lineKind,
                    Color = _state.PrimaryColor,
                    FillColor = _state.SecondaryColor,
                    Opacity = _state.EffectiveAlpha,
                    StrokeWidth = _state.StrokeWidth,
                    OutlineStyle = lineKind == LineShapeKind.DashedLine
                        ? ShapeOutlineStyle.Dashed
                        : (_state.ShapeOutlineStyle == ShapeOutlineStyle.NoOutline ? ShapeOutlineStyle.Solid : _state.ShapeOutlineStyle),
                    ArrowheadStyle = _state.ArrowheadStyle,
                    Start = pt,
                    End = pt
                };
                CaptureMouse();
                break;

            case var tool when tool.IsGeometricShape():
                _activePreviewItem = new GeometricShapeItem
                {
                    Kind = ShapeGeometryBuilder.MapGeometricKind(tool),
                    Color = _state.PrimaryColor,
                    FillColor = _state.SecondaryColor,
                    Opacity = _state.EffectiveAlpha,
                    StrokeWidth = _state.StrokeWidth,
                    OutlineStyle = _state.ShapeOutlineStyle,
                    FillStyle = _state.ShapeFillStyle,
                    Rect = new SKRect(pt.X, pt.Y, pt.X, pt.Y)
                };
                CaptureMouse();
                break;

            case ToolType.CustomStamp:
            {
                var def = Core.Persistence.CustomStampStore.GetById(_state.SelectedCustomStampId)
                          ?? Core.Persistence.CustomStampStore.GetAll().FirstOrDefault();
                if (def is not null)
                {
                    _state.SelectedCustomStampId = def.Id;
                    float baseSize = 80f * _state.StampScale;
                    float aspect = def.Height > 0 ? Math.Clamp((float)def.Width / def.Height, 0.25f, 4f) : 1f;
                    float halfW = (aspect >= 1f ? baseSize : baseSize * aspect) * 0.5f;
                    float halfH = (aspect >= 1f ? baseSize / aspect : baseSize) * 0.5f;
                    _activePreviewItem = new CustomStampItem
                    {
                        StampId = def.Id,
                        IsPixelArt = def.IsPixelArt,
                        TintWithBrushColor = def.TintWithBrushColor,
                        Color = _state.PrimaryColor,
                        Opacity = _state.EffectiveAlpha,
                        Rect = new SKRect(pt.X - halfW, pt.Y - halfH, pt.X + halfW, pt.Y + halfH)
                    };
                    CaptureMouse();
                }
                else
                {
                    _isPointerDown = false;
                }
                break;
            }

            case ToolType.BlurRedact:
            {
                bool isFreehand = _state.RedactMode == RedactMode.FreehandBrush || _state.RedactShape == RedactShapeKind.Freehand;
                var redact = new BlurRedactItem
                {
                    Color = _state.PrimaryColor,
                    FillColor = _state.SecondaryColor,
                    Opacity = 255,
                    StrokeWidth = 1f,
                    Mode = isFreehand ? RedactMode.FreehandBrush : _state.RedactMode,
                    Shape = isFreehand ? RedactShapeKind.Freehand : _state.RedactShape,
                    Strength = _state.RedactStrength,
                    CornerRadius = _state.RedactCornerRadius,
                    ShowBorder = _state.RedactShowBorder,
                    SolidOverlay = _state.RedactSolidOverlay,
                    IsLiveCapture = _state.RedactLiveCapture,
                    FreehandEffect = _state.RedactFreehandEffect,
                    BrushDiameter = Math.Clamp(_state.StrokeWidth * 2.2f, 18f, 72f),
                    Rect = new SKRect(pt.X, pt.Y, pt.X, pt.Y)
                };
                if (isFreehand)
                {
                    redact.BrushPoints.Add(pt);
                    redact.Rect = redact.GetBounds();
                }
                _activePreviewItem = redact;
                CaptureMouse();
                break;
            }

            case ToolType.Text:
                _isPointerDown = false;
                OpenInlineTextEditor(pt, existingItem: null);
                break;

            case ToolType.Stamp:
            case ToolType.Checkmark:
            case ToolType.Cross:
            case ToolType.Question:
            case ToolType.Exclamation:
            case ToolType.StarPin:
                _activePreviewItem = CreateMarkStampPreview(pt, _state.ActiveTool);
                CaptureMouse();
                break;
        }

        SkiaCanvas.InvalidateVisual();
        e.Handled = true;
    }

    private void OnOverlayMouseMove(object sender, MouseEventArgs e)
    {
        if (!_state.IsOverlayInteractive)
            return;

        var pt = GetPointerPosition(e);
        _cursorLogical = pt;

        if (!_isPointerDown)
        {
            if (_state.IsDrawMode && _state.ActiveTool == ToolType.Eyedropper)
            {
                SampleEyedropperPixel();
                SkiaCanvas.InvalidateVisual();
                return;
            }

            if (_state.IsDrawMode && _state.ActiveTool == ToolType.AreaEraser)
            {
                SkiaCanvas.InvalidateVisual();
                return;
            }

            if (_state.IsDrawMode && _state.ActiveTool == ToolType.ObjectEraser)
            {
                var layer = _layerManager.ActiveLayer;
                var hit = (layer.IsVisible && !layer.IsLocked)
                    ? HitTestService.HitTestTopmost(layer.Items, pt)
                    : null;
                if (!ReferenceEquals(hit, _hoveredEraseItem))
                {
                    _hoveredEraseItem = hit;
                    SkiaCanvas.InvalidateVisual();
                }
                return;
            }

            if (_state.IsSpotlightActive || _state.IsZoomActive)
            {
                SkiaCanvas.InvalidateVisual();
            }
            else if (_state.IsDrawMode && _state.ActiveTool == ToolType.Select)
            {
                UpdateSelectHoverCursor(pt);
            }
            return;
        }

        bool shiftHeld = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
        bool altHeld = Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt);

        switch (_state.ActiveTool)
        {
            case ToolType.Select:
                HandleSelectMouseMove(pt, shiftHeld, altHeld);
                UpdateSelectionContextBarPosition();
                break;

            case ToolType.Brush:
                if (_snappedItem is not null)
                    AdjustSnappedItemLive(pt, shiftHeld);
                else
                    ExtendFreehandStroke(pt);
                break;

            case ToolType.ObjectEraser:
                ApplyObjectEraserAt(pt);
                break;

            case ToolType.AreaEraser:
                ApplyAreaEraserAt(pt);
                break;

            case var tool when tool.IsLineBasedShape():
                if (_activePreviewItem is LineShapeItem line)
                    line.End = shiftHeld ? SnapTo15Degrees(line.Start, pt) : pt;
                break;

            case var tool when tool.IsGeometricShape():
                if (_activePreviewItem is GeometricShapeItem shape)
                {
                    var drag = TransformMath.ComputeNormalizedDragRect(_dragStart, pt, shiftHeld);
                    shape.Rect = drag.Rect;
                    shape.FlipHorizontal = drag.NegativeX && ShapeGeometryBuilder.SupportsDirectionalFlipH(shape.Kind);
                    shape.FlipVertical = drag.NegativeY && ShapeGeometryBuilder.SupportsDirectionalFlipV(shape.Kind);
                }
                break;

            case ToolType.CustomStamp when _activePreviewItem is CustomStampItem custom:
            {
                float dist = HitTestService.Distance(_dragStart, pt);
                if (dist >= 12f)
                {
                    var drag = TransformMath.ComputeNormalizedDragRect(_dragStart, pt, shiftHeld);
                    custom.Rect = drag.Rect;
                }
                break;
            }

            case ToolType.BlurRedact when _activePreviewItem is BlurRedactItem redact:
                if (redact.IsFreehandPath)
                {
                    if (redact.BrushPoints.Count == 0 || HitTestService.Distance(redact.BrushPoints[^1], pt) >= 3f)
                    {
                        redact.BrushPoints.Add(pt);
                        redact.Rect = redact.GetBounds();
                    }
                }
                else
                {
                    redact.Rect = TransformMath.ComputeNormalizedDragRect(_dragStart, pt, shiftHeld).Rect;
                }
                break;

            case ToolType.Stamp:
            case ToolType.Checkmark:
            case ToolType.Cross:
            case ToolType.Question:
            case ToolType.Exclamation:
            case ToolType.StarPin:
                if (_activePreviewItem is MarkStampItem previewMark)
                {
                    float dx = pt.X - _dragStart.X;
                    float dy = pt.Y - _dragStart.Y;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    if (dist >= 6f)
                    {
                        previewMark.Radius = Math.Clamp(dist, 12f, 88f);
                        double deg = Math.Atan2(dy, dx) * (180.0 / Math.PI);
                        if (shiftHeld)
                            deg = Math.Round(deg / 15.0) * 15.0;
                        previewMark.RotationDegrees = deg;
                    }
                }
                break;

            case ToolType.RegionScreenshot:
                _screenshotSelectionRect = TransformMath.ComputeNormalizedDragRect(_dragStart, pt, lockSquare: false).Rect;
                break;

            case ToolType.Laser:
                AddLaserPoint(pt);
                break;
        }

        _lastDragPoint = pt;
        SkiaCanvas.InvalidateVisual();
    }

    private void OnOverlayMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPointerDown)
            return;

        _isPointerDown = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();

        var layer = _layerManager.ActiveLayer;

        switch (_state.ActiveTool)
        {
            case ToolType.Select:
                FinishSelectDrag();
                break;

            case ToolType.Brush:
                _holdSnapProgress = 0f;
                if (_snappedItem is not null && _rawStrokeBeforeSnap is not null)
                {
                    // Two-step smart Undo: 1st Ctrl+Z restores original raw freehand stroke, 2nd Ctrl+Z removes it completely
                    layer.Undo.ExecuteAndPush(new AddItemCommand(layer, _rawStrokeBeforeSnap));
                    layer.Undo.ExecuteAndPush(new ReplaceSingleItemCommand(layer, _rawStrokeBeforeSnap, _snappedItem));
                    _layerManager.SyncStateFromActiveLayer();
                    TryPublishItemToLobby(_snappedItem);
                }
                else if (_activePreviewItem is FreehandStrokeItem stroke && stroke.Samples.Count > 0)
                {
                    if (stroke.Brush == BrushKind.RibbonPencil && _state.RibbonTaperStrength > 0.05f)
                        ApplyEndTaper(stroke, _state.RibbonTaperStrength);
                    layer.Undo.ExecuteAndPush(new AddItemCommand(layer, stroke));
                    _layerManager.SyncStateFromActiveLayer();
                    TryPublishItemToLobby(stroke);
                }
                ResetHoldToSnapState();
                _activePreviewItem = null;
                break;

            case ToolType.ObjectEraser:
            case ToolType.AreaEraser:
                if (_eraseModified && _eraseBeforeItems is not null)
                {
                    var afterItems = new List<CanvasItem>(layer.Items);
                    layer.Undo.PushExecuted(new ReplaceLayerItemsCommand(layer, _eraseBeforeItems, afterItems));
                    _layerManager.SyncStateFromActiveLayer();
                    SyncLobbyStrokesForActiveLayer();
                }
                _eraseBeforeItems = null;
                _eraseModified = false;
                _hoveredEraseItem = null;
                break;

            case var tool when tool.IsLineBasedShape():
                if (_activePreviewItem is LineShapeItem line && HitTestService.Distance(line.Start, line.End) >= 3f)
                {
                    if (line.UsesControlPoint)
                        line.ControlPoint = line.GetEffectiveControlPoint();
                    layer.Undo.ExecuteAndPush(new AddItemCommand(layer, line));
                    _layerManager.SyncStateFromActiveLayer();
                    TryPublishItemToLobby(line);
                }
                _activePreviewItem = null;
                break;

            case var tool when tool.IsGeometricShape():
                if (_activePreviewItem is GeometricShapeItem shape &&
                    (Math.Abs(shape.Rect.Width) >= 4f || Math.Abs(shape.Rect.Height) >= 4f))
                {
                    shape.Rect = shape.Rect.Standardized;
                    layer.Undo.ExecuteAndPush(new AddItemCommand(layer, shape));
                    _layerManager.SyncStateFromActiveLayer();
                    TryPublishItemToLobby(shape);
                }
                _activePreviewItem = null;
                break;

            case ToolType.CustomStamp:
                if (_activePreviewItem is CustomStampItem custom)
                {
                    custom.Rect = custom.Rect.Standardized;
                    if (custom.Rect.Width >= 8f && custom.Rect.Height >= 8f)
                    {
                        layer.Undo.ExecuteAndPush(new AddItemCommand(layer, custom));
                        _layerManager.SyncStateFromActiveLayer();
                    }
                }
                _activePreviewItem = null;
                break;

            case ToolType.BlurRedact:
                if (_activePreviewItem is BlurRedactItem redact)
                {
                    _activePreviewItem = null;
                    bool valid = false;
                    if (redact.IsFreehandPath)
                    {
                        if (redact.BrushPoints.Count == 1)
                            redact.BrushPoints.Add(new SKPoint(redact.BrushPoints[0].X + 1f, redact.BrushPoints[0].Y));
                        redact.Rect = redact.GetBounds();
                        valid = redact.Rect.Width >= 8f && redact.Rect.Height >= 8f;
                    }
                    else
                    {
                        redact.Rect = redact.Rect.Standardized;
                        valid = redact.Rect.Width >= 10f && redact.Rect.Height >= 10f;
                    }

                    if (valid)
                    {
                        PopulateBlurRedactBitmap(redact);
                        layer.Undo.ExecuteAndPush(new AddItemCommand(layer, redact));
                        _layerManager.SyncStateFromActiveLayer();
                        UpdateCaptureExclusionAffinity();
                    }
                }
                _activePreviewItem = null;
                break;

            case ToolType.Stamp:
            case ToolType.Checkmark:
            case ToolType.Cross:
            case ToolType.Question:
            case ToolType.Exclamation:
            case ToolType.StarPin:
                if (_activePreviewItem is MarkStampItem mark)
                {
                    bool consume = !mark.IsVectorMark && !mark.IsTextStamp && mark.Kind == MarkKind.StepStamp && _state.CounterAutoIncrement;
                    _layerManager.PeekAndAdvanceStepNumber(out int stepBefore, out int stepAfter);
                    _layerManager.AddStampItemUndoable(layer, mark, consume, stepBefore, stepAfter);
                }
                _activePreviewItem = null;
                break;

            case ToolType.RegionScreenshot:
                if (_screenshotSelectionRect.HasValue)
                {
                    var r = _screenshotSelectionRect.Value.Standardized;
                    _screenshotSelectionRect = null;
                    if (r.Width >= 8f && r.Height >= 8f)
                        CaptureAnnotatedRegionToClipboard(r);
                    _state.ActiveTool = _state.PreviousToolBeforeUtility;
                }
                break;

            case ToolType.Laser:
                break;
        }

        UpdateAnimationLoopState();
        SkiaCanvas.InvalidateVisual();
    }

    private void OnOverlayMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_state.IsDrawMode)
            return;

        if (_state.ActiveTool == ToolType.Select && _selectedItem is not null)
        {
            var pt = GetPointerPosition(e);
            if (HitTestService.HitTestHandles(_selectedItem, pt, _transformMode) != SelectionHandle.None)
            {
                bool shift = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
                FlipSelection(horizontal: !shift);
                ShowToast(shift ? L.T("ctx.flip_v") : L.T("ctx.flip_h"), 1.1);
                e.Handled = true;
                return;
            }
        }

        if (_state.ActiveTool == ToolType.Stamp)
        {
            _layerManager.ResetStepCounter(1);
            ShowToast(L.T("toast.step_reset"), 1.4);
            e.Handled = true;
        }
        else if (_state.ActiveTool == ToolType.Eyedropper)
        {
            _state.ActiveTool = _state.PreviousToolBeforeUtility;
            e.Handled = true;
        }
    }

    private void OnOverlayMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_state.IsZoomActive)
        {
            _state.ZoomFactor += e.Delta > 0 ? 0.25f : -0.25f;
            e.Handled = true;
            return;
        }

        if (_state.IsSpotlightActive)
        {
            _state.SpotlightRadius += e.Delta > 0 ? 22f : -22f;
            e.Handled = true;
            return;
        }

        bool ctrl = Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl);
        if (ctrl && _state.IsDrawMode)
        {
            var profile = _state.ActiveProfile;
            float step = _state.StrokeWidth >= 16f ? 3f : (_state.StrokeWidth >= 6f ? 1.5f : 0.5f);
            _state.StrokeWidth = Math.Clamp(_state.StrokeWidth + (e.Delta > 0 ? step : -step), profile.MinSize, profile.MaxSize);
            ShowToast($"{_state.StrokeWidth:0.#} px", 0.8);
            e.Handled = true;
        }
    }

    private void OnOverlayKeyDown(object sender, KeyEventArgs e)
    {
        if (_textEditorBox is not null && _textEditorBox.IsKeyboardFocused)
            return;

        bool ctrl = Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl);
        bool shift = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
        bool alt = Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt);

        if (e.Key == Key.Escape)
        {
            HandleEscapeAction();
            e.Handled = true;
            return;
        }

        if (ctrl && !shift && !alt && e.Key == Key.Z)
        {
            _layerManager.Undo();
            SyncLobbyStrokesForActiveLayer();
            e.Handled = true;
            return;
        }

        if (ctrl && !shift && !alt && e.Key == Key.Y)
        {
            _layerManager.Redo();
            SyncLobbyStrokesForActiveLayer();
            e.Handled = true;
            return;
        }

        if (!ctrl && !shift && !alt && e.Key == Key.X && _state.IsDrawMode)
        {
            _state.SwapColors();
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.Delete || e.Key == Key.Back) && _selectedItem is not null)
        {
            DeleteSelection();
            SyncRemovedLobbyStrokes();
            e.Handled = true;
            return;
        }

        if (!ctrl && _selectedItem is not null)
        {
            if (e.Key == Key.W)
            {
                SetTransformMode(TransformMode.Move);
                e.Handled = true;
            }
            else if (e.Key == Key.E)
            {
                SetTransformMode(TransformMode.Rotate);
                e.Handled = true;
            }
            else if (e.Key == Key.S)
            {
                SetTransformMode(TransformMode.Scale);
                e.Handled = true;
            }
            else if (e.Key == Key.H)
            {
                FlipSelection(horizontal: true);
                e.Handled = true;
            }
            else if (e.Key == Key.V)
            {
                FlipSelection(horizontal: false);
                e.Handled = true;
            }
        }
    }

    public void HandleEscapeAction()
    {
        if (_textEditorBorder is not null)
        {
            CancelInlineTextEditor();
            return;
        }

        if (_screenshotSelectionRect.HasValue)
        {
            CancelActivePointerGesture();
            _state.ActiveTool = _state.PreviousToolBeforeUtility;
            return;
        }

        if (_isPointerDown)
        {
            CancelActivePointerGesture();
            return;
        }

        if (_state.ActiveTool == ToolType.Eyedropper)
        {
            _state.ActiveTool = _state.PreviousToolBeforeUtility;
            return;
        }

        if (_state.IsZoomActive || _state.IsSpotlightActive)
        {
            _state.IsZoomActive = false;
            _state.IsSpotlightActive = false;
            return;
        }

        if (_state.BackdropMode != CanvasBackdropMode.Transparent)
        {
            _state.BackdropMode = CanvasBackdropMode.Transparent;
            return;
        }

        if (_selectedItem is not null)
        {
            ClearSelection();
            SkiaCanvas.InvalidateVisual();
            return;
        }

        if (_state.IsDrawMode)
            _state.IsDrawMode = false;
    }

    private void StartFreehandStroke(SKPoint pt)
    {
        var brush = _state.ActiveBrush;
        // Exact pixel-accurate radius = StrokeWidth / 2f
        float baseWidth = _state.StrokeWidth;
        float baseRadius = baseWidth * 0.5f;

        double minCutoff = 5.5 - _state.StabilizerSmoothing * 4.8;
        double beta = 0.025 - _state.StabilizerSmoothing * 0.018;
        _penFilter = new OneEuroFilter2D(minCutoff: minCutoff, beta: beta, dCutoff: 1.0);

        double now = _clock.Elapsed.TotalSeconds;
        var filtered = _state.StabilizerSmoothing > 0.02f ? _penFilter.Filter(pt, now) : pt;

        _lastFilteredPoint = filtered;
        _lastSampleTime = now;
        _smoothedPenRadius = baseRadius;
        _rawStrokeHistory.Add(filtered);

        var stroke = new FreehandStrokeItem
        {
            Brush = brush,
            Color = _state.PrimaryColor,
            FillColor = _state.SecondaryColor,
            Opacity = _state.EffectiveAlpha,
            StrokeWidth = baseWidth,
            PixelSnap = brush == BrushKind.StandardPencil && _state.StandardPencilPixelSnap,
            LeadHardness = _state.SketchLeadHardness,
            GrainIntensity = _state.SketchGrainIntensity,
            Flow = _state.PaintBrushFlow,
            NibAngleDegrees = _state.BrushNibAngleDegrees,
            Softness = _state.BrushSoftness,
            Texture = _state.BrushTexture
        };
        stroke.Samples.Add(new StrokeSample(filtered.X, filtered.Y, _smoothedPenRadius));
        _activePreviewItem = stroke;

        ResetHoldToSnapState();
        _holdStillAnchor = pt;
        _holdStillStartTime = now;
        UpdateAnimationLoopState();
    }

    private void ResetHoldToSnapState()
    {
        _holdStrokeTotalLength = 0f;
        _holdSnapProgress = 0f;
        _holdSnapAttemptedForCurrentStroke = false;
        _rawStrokeBeforeSnap = null;
        _snappedItem = null;
        _snappedBaseSnapshot = null;
    }

    private void AdjustSnappedItemLive(SKPoint pt, bool shiftHeld)
    {
        if (_snappedItem is LineShapeItem line)
        {
            line.End = shiftHeld ? SnapTo15Degrees(line.Start, pt) : pt;
            return;
        }

        if (_snappedItem is null || _snappedBaseSnapshot is null)
            return;

        _snappedItem.RestoreSnapshot(_snappedBaseSnapshot);

        float currDist = HitTestService.Distance(_snappedBaseCenter, pt);
        float scale = Math.Clamp(currDist / Math.Max(12f, _snappedBaseDist), 0.25f, 4.0f);

        float halfW = Math.Max(6f, _snappedBaseBounds.Width * 0.5f * scale);
        float halfH = Math.Max(6f, _snappedBaseBounds.Height * 0.5f * scale);
        var targetBounds = new SKRect(
            _snappedBaseCenter.X - halfW,
            _snappedBaseCenter.Y - halfH,
            _snappedBaseCenter.X + halfW,
            _snappedBaseCenter.Y + halfH);

        _snappedItem.ResizeToBounds(_snappedBaseBounds, targetBounds);

        if (currDist >= 10f)
        {
            double curAngle = Math.Atan2(pt.Y - _snappedBaseCenter.Y, pt.X - _snappedBaseCenter.X);
            double deltaDeg = (curAngle - _snappedBaseAngle) * (180.0 / Math.PI);
            double newRot = _snappedBaseRotation + deltaDeg;
            if (shiftHeld)
                newRot = Math.Round(newRot / 15.0) * 15.0;
            _snappedItem.RotationDegrees = newRot;
        }
    }

    private void ExtendFreehandStroke(SKPoint rawPt)
    {
        if (_activePreviewItem is not FreehandStrokeItem stroke)
            return;

        double now = _clock.Elapsed.TotalSeconds;
        if (HitTestService.Distance(rawPt, _holdStillAnchor) > HoldSnapStillRadius)
        {
            _holdStillAnchor = rawPt;
            _holdStillStartTime = now;
            _holdSnapProgress = 0f;
            if (_holdSnapAttemptedForCurrentStroke)
            {
                _holdSnapAttemptedForCurrentStroke = false;
                UpdateAnimationLoopState();
            }
        }

        var filtered = _state.StabilizerSmoothing > 0.02f ? _penFilter.Filter(rawPt, now) : rawPt;
        float dist = HitTestService.Distance(filtered, _lastFilteredPoint);
        if (dist < 1.0f)
            return;

        _holdStrokeTotalLength += dist;

        double dt = Math.Max(now - _lastSampleTime, 1e-4);
        float speedPxPerSec = (float)(dist / dt);

        float baseRadius = stroke.StrokeWidth * 0.5f;
        float targetRadius = baseRadius;

        if (stroke.Brush == BrushKind.RibbonPencil)
        {
            // Strictly proportional taper in [0.45x .. 1.0x] of chosen StrokeWidth — NEVER inflates above 1.0x!
            float fastThreshold = 1900f - _state.RibbonVelocitySensitivity * 1100f; // 800..1800 px/s
            float t = Math.Clamp((speedPxPerSec - 80f) / Math.Max(200f, fastThreshold - 80f), 0f, 1f);
            t = t * t * (3f - 2f * t);
            float minMult = 1.0f - 0.55f * _state.RibbonTaperStrength; // down to 0.45x
            float mult = 1.0f + (minMult - 1.0f) * t;
            targetRadius = Math.Max(0.25f, baseRadius * mult);
        }
        else if (stroke.Brush == BrushKind.CalligraphyBrush)
        {
            float angle = MathF.Atan2(filtered.Y - _lastFilteredPoint.Y, filtered.X - _lastFilteredPoint.X);
            float nibAxis = -_state.BrushNibAngleDegrees * (MathF.PI / 180f);
            float mult = 0.36f + 0.64f * MathF.Abs(MathF.Sin(angle - nibAxis)); // strictly within [0.36x .. 1.0x]
            targetRadius = Math.Max(0.25f, baseRadius * mult);
        }

        float prevRadius = _smoothedPenRadius;
        _smoothedPenRadius += (targetRadius - _smoothedPenRadius) * 0.30f;
        _rawStrokeHistory.Add(filtered);

        int steps = dist > 5.0f ? Math.Clamp((int)MathF.Ceiling(dist / 3.0f), 2, 10) : 1;
        if (steps > 1 && _rawStrokeHistory.Count >= 3)
        {
            int n = _rawStrokeHistory.Count;
            var beforePrev = _rawStrokeHistory[n - 3];

            for (int s = 1; s <= steps; s++)
            {
                float frac = (float)s / steps;
                var interp = CatmullRomResampler.EvaluateLiveSegment(beforePrev, _lastFilteredPoint, filtered, frac);
                float r = prevRadius + (_smoothedPenRadius - prevRadius) * frac;
                stroke.Samples.Add(new StrokeSample(interp.X, interp.Y, r));
            }
        }
        else if (steps > 1)
        {
            for (int s = 1; s <= steps; s++)
            {
                float frac = (float)s / steps;
                float x = _lastFilteredPoint.X + (filtered.X - _lastFilteredPoint.X) * frac;
                float y = _lastFilteredPoint.Y + (filtered.Y - _lastFilteredPoint.Y) * frac;
                float r = prevRadius + (_smoothedPenRadius - prevRadius) * frac;
                stroke.Samples.Add(new StrokeSample(x, y, r));
            }
        }
        else
        {
            stroke.Samples.Add(new StrokeSample(filtered.X, filtered.Y, _smoothedPenRadius));
        }

        stroke.InvalidateGeometry();
        _lastFilteredPoint = filtered;
        _lastSampleTime = now;
    }

    private void ApplyObjectEraserAt(SKPoint pt)
    {
        var layer = _layerManager.ActiveLayer;
        if (layer.IsLocked || !layer.IsVisible)
            return;

        for (int i = layer.Items.Count - 1; i >= 0; i--)
        {
            if (HitTestService.HitTestItem(layer.Items[i], pt))
            {
                if (ReferenceEquals(_selectedItem, layer.Items[i]))
                    ClearSelection();
                if (ReferenceEquals(_hoveredEraseItem, layer.Items[i]))
                    _hoveredEraseItem = null;
                layer.Items.RemoveAt(i);
                _eraseModified = true;
            }
        }
    }

    /// <summary>
    /// Precision Area / Partial Eraser: carves out ONLY the touched portion of freehand strokes
    /// using the exact circular eraser radius (respecting stroke rotation & flip!) while keeping
    /// everything 100% vector, transparent over desktop, and cleanly Undo/Redo-able.
    /// </summary>
    private void ApplyAreaEraserAt(SKPoint worldPt)
    {
        var layer = _layerManager.ActiveLayer;
        if (layer.IsLocked || !layer.IsVisible)
            return;

        float eraseRadius = Math.Max(2f, _state.StrokeWidth * 0.5f);
        var updated = new List<CanvasItem>(layer.Items.Count);
        bool changed = false;

        foreach (var item in layer.Items)
        {
            if (item is FreehandStrokeItem stroke)
            {
                var localPt = stroke.WorldToLocal(worldPt, includeFlip: true);
                var bounds = SKRect.Inflate(stroke.GetBounds(), eraseRadius + 2f, eraseRadius + 2f);
                if (!bounds.Contains(localPt))
                {
                    updated.Add(stroke);
                    continue;
                }

                bool hitAny = false;
                var currentRun = new List<StrokeSample>();
                var splits = new List<List<StrokeSample>>();

                foreach (var s in stroke.Samples)
                {
                    if (HitTestService.Distance(localPt, new SKPoint(s.X, s.Y)) <= eraseRadius + s.Radius * 0.5f)
                    {
                        hitAny = true;
                        if (currentRun.Count >= 2)
                            splits.Add(currentRun);
                        currentRun = [];
                    }
                    else
                    {
                        currentRun.Add(s);
                    }
                }

                if (!hitAny)
                {
                    updated.Add(stroke);
                }
                else
                {
                    changed = true;
                    if (currentRun.Count >= 2)
                        splits.Add(currentRun);

                    bool hadTransform = Math.Abs(stroke.RotationDegrees) >= 1e-4 || stroke.FlipHorizontal || stroke.FlipVertical;
                    foreach (var run in splits)
                    {
                        var piece = new FreehandStrokeItem
                        {
                            Brush = stroke.Brush,
                            Color = stroke.Color,
                            FillColor = stroke.FillColor,
                            Opacity = stroke.Opacity,
                            StrokeWidth = stroke.StrokeWidth,
                            PixelSnap = stroke.PixelSnap,
                            LeadHardness = stroke.LeadHardness,
                            GrainIntensity = stroke.GrainIntensity,
                            Flow = stroke.Flow,
                            NibAngleDegrees = stroke.NibAngleDegrees,
                            Softness = stroke.Softness,
                            Texture = stroke.Texture,
                            RotationDegrees = hadTransform ? 0.0 : stroke.RotationDegrees,
                            FlipHorizontal = !hadTransform && stroke.FlipHorizontal,
                            FlipVertical = !hadTransform && stroke.FlipVertical
                        };
                        if (hadTransform)
                        {
                            // Bake world transform into each split piece so new centroids never teleport the stroke!
                            foreach (var sample in run)
                            {
                                var wp = stroke.LocalToWorld(new SKPoint(sample.X, sample.Y), includeFlip: true);
                                piece.Samples.Add(new StrokeSample(wp.X, wp.Y, sample.Radius));
                            }
                        }
                        else
                        {
                            piece.Samples.AddRange(run);
                        }
                        updated.Add(piece);
                    }
                }
            }
            else
            {
                // Preserve non-freehand vector objects unless user uses Object Eraser
                updated.Add(item);
            }
        }

        if (changed)
        {
            layer.Items.Clear();
            layer.Items.AddRange(updated);
            _eraseModified = true;
        }
    }

    private static void ApplyEndTaper(FreehandStrokeItem stroke, float taperStrength)
    {
        int n = stroke.Samples.Count;
        if (n < 5)
            return;

        int tailCount = Math.Min(4, n / 3);
        float minEnd = 1.0f - 0.50f * taperStrength;
        for (int i = 0; i < tailCount; i++)
        {
            int idx = n - 1 - i;
            float factor = minEnd + (1.0f - minEnd) * ((float)i / tailCount);
            var s = stroke.Samples[idx];
            stroke.Samples[idx] = new StrokeSample(s.X, s.Y, Math.Max(0.25f, s.Radius * factor));
        }
        stroke.InvalidateGeometry();
    }

    private MarkStampItem CreateMarkStampPreview(SKPoint pt, ToolType tool)
    {
        if (tool == ToolType.Stamp)
        {
            bool isTextStamp = _state.StampMode == StampCategoryMode.TextStamp;
            float radius = Math.Clamp(18f * _state.StampScale, 12f, 68f);

            return new MarkStampItem
            {
                Kind = MarkKind.StepStamp,
                Color = _state.PrimaryColor,
                FillColor = _state.SecondaryColor,
                Opacity = _state.EffectiveAlpha,
                StrokeWidth = _state.StrokeWidth,
                Center = pt,
                Number = _state.NextStepNumber,
                Radius = radius,
                RotationDegrees = _state.StampDefaultTiltDegrees,
                IsTextStamp = isTextStamp,
                StampText = _state.ActiveStampText,
                CounterFormat = _state.CounterFormat,
                ContainerShape = _state.CounterContainerShape,
                VisualStyle = _state.StampVisualStyle,
                IsVectorMark = false
            };
        }

        var vectorKind = _state.ActiveVectorMark;
        var legacyKind = tool switch
        {
            ToolType.Checkmark => MarkKind.Checkmark,
            ToolType.Cross => MarkKind.Cross,
            ToolType.Question => MarkKind.Question,
            ToolType.Exclamation => MarkKind.Exclamation,
            ToolType.StarPin => MarkKind.StarPin,
            _ => MarkKind.Checkmark
        };

        return new MarkStampItem
        {
            Kind = legacyKind,
            Color = _state.PrimaryColor,
            FillColor = _state.IsNoFill ? SKColors.Empty : _state.SecondaryColor,
            Opacity = _state.EffectiveAlpha,
            StrokeWidth = _state.StrokeWidth,
            Center = pt,
            Number = 0,
            Radius = Math.Clamp(18f * _state.MarkScale, 12f, 68f),
            RotationDegrees = 0,
            IsVectorMark = true,
            VectorMark = vectorKind,
            MarkFrame = _state.MarkFrameStyle,
            VisualStyle = _state.StampVisualStyle
        };
    }

    private void SampleEyedropperPixel()
    {
        if (!NativeMethods.GetCursorPos(out var cur))
            return;

        const int patchSize = 15;
        var captured = ScreenCaptureService.CaptureDesktopRegion(
            cur.X - patchSize / 2,
            cur.Y - patchSize / 2,
            patchSize,
            patchSize);

        if (captured is null)
            return;

        _eyedropperBitmap?.Dispose();
        _eyedropperBitmap = captured;
        _eyedropperColor = captured.GetPixel(patchSize / 2, patchSize / 2).WithAlpha(255);
    }

    private void ReprocessRedactBitmap(BlurRedactItem redact)
    {
        if (redact.Mode == RedactMode.SolidBar)
        {
            redact.RedactedBitmap?.Dispose();
            redact.RedactedBitmap = null;
            return;
        }

        if (redact.RawCaptureBitmap is not null)
        {
            var processed = ScreenCaptureService.CreateProcessedRedactBitmap(
                redact.RawCaptureBitmap,
                redact.Mode,
                redact.FreehandEffect,
                redact.Strength);
            if (processed is not null)
            {
                redact.RedactedBitmap?.Dispose();
                redact.RedactedBitmap = processed;
            }
        }
        else
        {
            PopulateBlurRedactBitmap(redact);
        }
    }

    private void FlushCanvasToCompositorForCapture()
    {
        SkiaCanvas.InvalidateVisual();
        SkiaCanvas.UpdateLayout();
        Dispatcher.Invoke(static () => { }, DispatcherPriority.Render);
        _ = NativeMethods.DwmFlush();
    }

    private void PopulateBlurRedactBitmap(BlurRedactItem redact)
    {
        if (redact.Mode == RedactMode.SolidBar)
        {
            // Keep RawCaptureBitmap intact so pressing Ctrl+Z restores Pixelate/FrostedBlur instantaneously
            redact.RedactedBitmap = null;
            return;
        }

        if (PresentationSource.FromVisual(this) is null || _hwnd == IntPtr.Zero)
            return;

        try
        {
            var r = redact.Rect.Standardized;
            var tlPhys = PointToScreen(new Point(r.Left, r.Top));
            var brPhys = PointToScreen(new Point(r.Right, r.Bottom));
            int px = (int)Math.Round(tlPhys.X);
            int py = (int)Math.Round(tlPhys.Y);
            int pw = Math.Max(4, (int)Math.Round(brPhys.X - tlPhys.X));
            int ph = Math.Max(4, (int)Math.Round(brPhys.Y - tlPhys.Y));

            // Temporarily hide only THIS redact item & active chrome (keeping all other existing redactions
            // 100% visible to OBS/Zoom/Discord!) and flush DWM before capturing underlying pixels.
            _temporarilyHiddenForCapture = redact;
            _suppressChromeForCapture = true;
            try
            {
                FlushCanvasToCompositorForCapture();
                var raw = ScreenCaptureService.CaptureDesktopRegion(px, py, pw, ph);
                if (raw is not null)
                {
                    var processed = ScreenCaptureService.CreateProcessedRedactBitmap(
                        raw,
                        redact.Mode,
                        redact.FreehandEffect,
                        redact.Strength);
                    redact.RawCaptureBitmap = raw;
                    redact.RedactedBitmap = processed;
                }
            }
            finally
            {
                _temporarilyHiddenForCapture = null;
                _suppressChromeForCapture = false;
                SkiaCanvas.InvalidateVisual();
            }
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("PopulateBlurRedactBitmap", ex);
        }
    }

    private bool IsItemInAnyLayer(CanvasItem target)
    {
        foreach (var layer in _layerManager.Layers)
        {
            if (layer.Items.Contains(target))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Offloads heavy Gaussian blur / Pixelate reprocessing onto a background worker during live
    /// slider drags (e.g. Redact Strength) with dirty-flag coalescing so the UI thread stays smooth.
    /// </summary>
    private void ScheduleLiveRedactReprocess(BlurRedactItem redact)
    {
        if (redact.IsDisposed)
            return;

        if (redact.Mode == RedactMode.SolidBar)
        {
            redact.RedactedBitmap = null;
            return;
        }

        if (redact.RawCaptureBitmap is null)
        {
            PopulateBlurRedactBitmap(redact);
            return;
        }

        if (!_redactReprocessInFlight.Add(redact.Id))
        {
            _redactReprocessDirty.Add(redact.Id);
            return;
        }

        SKBitmap? rawCopy = null;
        try
        {
            rawCopy = redact.RawCaptureBitmap.Copy();
            if (rawCopy is null)
            {
                _redactReprocessInFlight.Remove(redact.Id);
                return;
            }

            var mode = redact.Mode;
            var freehandEffect = redact.FreehandEffect;
            float strength = redact.Strength;

            _ = Task.Run(() =>
            {
                SKBitmap? processed = null;
                try
                {
                    processed = ScreenCaptureService.CreateProcessedRedactBitmap(rawCopy, mode, freehandEffect, strength);
                }
                catch
                {
                    processed?.Dispose();
                    processed = null;
                }
                finally
                {
                    rawCopy.Dispose();
                }

                Dispatcher.BeginInvoke(() =>
                {
                    _redactReprocessInFlight.Remove(redact.Id);
                    bool rerun = _redactReprocessDirty.Remove(redact.Id);

                    if (IsLoaded &&
                        !redact.IsDisposed &&
                        redact.Mode != RedactMode.SolidBar &&
                        IsItemInAnyLayer(redact) &&
                        processed is not null)
                    {
                        redact.RedactedBitmap = processed;
                        SkiaCanvas.InvalidateVisual();
                    }
                    else
                    {
                        processed?.Dispose();
                    }

                    if (rerun && IsLoaded && !redact.IsDisposed && redact.Mode != RedactMode.SolidBar && IsItemInAnyLayer(redact))
                        ScheduleLiveRedactReprocess(redact);
                });
            });
        }
        catch (Exception ex)
        {
            rawCopy?.Dispose();
            _redactReprocessInFlight.Remove(redact.Id);
            CrashLogger.LogException("ScheduleLiveRedactReprocess", ex);
        }
    }

    private void CaptureAnnotatedRegionToClipboard(SKRect logicalRect)
    {
        if (PresentationSource.FromVisual(this) is null || _hwnd == IntPtr.Zero)
            return;

        try
        {
            var r = logicalRect.Standardized;
            var tlPhys = PointToScreen(new Point(r.Left, r.Top));
            var brPhys = PointToScreen(new Point(r.Right, r.Bottom));
            int px = (int)Math.Round(tlPhys.X);
            int py = (int)Math.Round(tlPhys.Y);
            int pw = Math.Max(4, (int)Math.Round(brPhys.X - tlPhys.X));
            int ph = Math.Max(4, (int)Math.Round(brPhys.Y - tlPhys.Y));
            float dpiX = pw / Math.Max(1f, r.Width);
            float dpiY = ph / Math.Max(1f, r.Height);

            SKBitmap? bgCapture = null;
            if (_state.BackdropMode == CanvasBackdropMode.Transparent)
            {
                // Suppress marquee & gizmo chrome and flush DWM so BitBlt captures desktop + visible annotations
                // in a single pass with zero double-compositing and zero WDA_EXCLUDEFROMCAPTURE leak!
                _suppressChromeForCapture = true;
                try
                {
                    FlushCanvasToCompositorForCapture();
                    bgCapture = ScreenCaptureService.CaptureDesktopRegion(px, py, pw, ph);
                }
                finally
                {
                    _suppressChromeForCapture = false;
                    SkiaCanvas.InvalidateVisual();
                }
            }

            using var composite = new SKBitmap(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using (var c = new SKCanvas(composite))
            {
                c.Clear(new SKColor(0x11, 0x12, 0x15));
                if (_state.BackdropMode == CanvasBackdropMode.Whiteboard)
                    c.Clear(new SKColor(0xF8, 0xF9, 0xFA));
                else if (_state.BackdropMode == CanvasBackdropMode.Blackboard)
                    c.Clear(new SKColor(0x12, 0x13, 0x18));
                else if (bgCapture is not null)
                    c.DrawBitmap(bgCapture, 0, 0);

                if (_state.BackdropMode != CanvasBackdropMode.Transparent || bgCapture is null)
                {
                    c.Save();
                    c.Scale(dpiX, dpiY);
                    c.Translate(-r.Left, -r.Top);
                    foreach (var layer in _layerManager.Layers)
                    {
                        if (!layer.IsVisible) continue;
                        foreach (var item in layer.Items)
                            _renderer.DrawItem(c, item);
                    }
                    c.Restore();
                }
            }
            bgCapture?.Dispose();

            bool saveToFile = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool copied = ScreenCaptureService.CopySkBitmapToClipboard(composite);
            if (saveToFile)
            {
                string picsDir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    "KRLZPen");
                System.IO.Directory.CreateDirectory(picsDir);
                string filePath = System.IO.Path.Combine(picsDir, $"KRLZPen_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                if (ScreenCaptureService.SavePngWithMetadata(composite, filePath))
                    ShowToast(L.F("toast.screenshot_saved", System.IO.Path.GetFileName(filePath)), 2.8);
                else if (copied)
                    ShowToast(L.F("toast.screenshot_copied", (int)MathF.Round(r.Width), (int)MathF.Round(r.Height)), 2.2);
            }
            else if (copied)
            {
                ShowToast(L.F("toast.screenshot_copied", (int)MathF.Round(r.Width), (int)MathF.Round(r.Height)), 2.2);
            }
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("CaptureAnnotatedRegionToClipboard", ex);
            ShowToast(L.T("toast.screenshot_failed"), 2.4);
        }
    }

    private void AddLaserPoint(SKPoint pt)
    {
        double now = _clock.Elapsed.TotalSeconds;
        _laserSamples.Add(new LaserSample(pt.X, pt.Y, now));
        UpdateAnimationLoopState();
    }

    private void SetTransformMode(TransformMode mode)
    {
        if (_transformMode == mode)
            return;

        _transformMode = mode;
        ShowSelectionContextBar();
        SkiaCanvas.InvalidateVisual();
    }

    private void BeginSelectionHandleDrag(CanvasItem item, SelectionHandle handle, SKPoint worldPt)
    {
        _activeHandle = handle;
        _dragBeforeSnapshot = item.CaptureSnapshot();
        _dragOriginalBounds = item.GetBounds();
        _dragOriginalCenter = item.GetCenter();
        _dragOriginalFlipH = item.FlipHorizontal;
        _dragOriginalFlipV = item.FlipVertical;
        _dragOriginalRotation = item.RotationDegrees;
        _dragStartLocal = item.WorldToLocal(worldPt, includeFlip: false);
        var center = item.GetCenter();
        _dragStartAngle = Math.Atan2(worldPt.Y - center.Y, worldPt.X - center.X) * (180.0 / Math.PI);
        _dragStartDist = HitTestService.Distance(center, worldPt);
        _hasDraggedSelection = false;
        CaptureMouse();
    }

    private void HandleSelectMouseDown(SKPoint pt, int clickCount)
    {
        var layer = _layerManager.ActiveLayer;

        if (_selectedItem is not null)
        {
            var handle = HitTestService.HitTestHandles(_selectedItem, pt, _transformMode);
            if (handle != SelectionHandle.None)
            {
                if (clickCount == 2 && _selectedItem is TextCalloutItem textItem)
                {
                    _isPointerDown = false;
                    OpenInlineTextEditor(textItem.Position, textItem);
                    return;
                }

                BeginSelectionHandleDrag(_selectedItem, handle, pt);
                return;
            }
        }

        var hit = HitTestService.HitTestTopmost(layer.Items, pt);
        if (hit is not null)
        {
            _selectedItem = hit;
            _transformMode = TransformMode.Move;
            _state.HasSelection = true;

            if (hit is TextCalloutItem selectedText)
            {
                SyncStateFromTextItem(selectedText);
                _state.IsSelectedItemText = true;
            }
            else
            {
                _state.IsSelectedItemText = false;
            }

            ShowSelectionContextBar();

            if (clickCount == 2 && hit is TextCalloutItem textItem)
            {
                _isPointerDown = false;
                OpenInlineTextEditor(textItem.Position, textItem);
                return;
            }

            BeginSelectionHandleDrag(hit, SelectionHandle.Body, pt);
        }
        else
        {
            ClearSelection();
            _isPointerDown = false;
        }
    }

    private void HandleSelectMouseMove(SKPoint pt, bool shiftHeld, bool altHeld)
    {
        if (_selectedItem is null || _activeHandle == SelectionHandle.None)
            return;

        _hasDraggedSelection = true;

        // 1. Godot Move Mode X / Y axis-locked arrows
        if (_activeHandle is SelectionHandle.GizmoMoveX or SelectionHandle.GizmoMoveY)
        {
            if (_dragBeforeSnapshot is not null)
                _selectedItem.RestoreSnapshot(_dragBeforeSnapshot);

            float dx = pt.X - _dragStart.X;
            float dy = pt.Y - _dragStart.Y;
            double rad = _dragOriginalRotation * Math.PI / 180.0;
            float cos = (float)Math.Cos(rad);
            float sin = (float)Math.Sin(rad);

            if (_activeHandle == SelectionHandle.GizmoMoveX)
            {
                float proj = dx * cos + dy * sin;
                _selectedItem.Translate(proj * cos, proj * sin);
            }
            else
            {
                // Local Y axis (-sin, cos)
                float proj = dx * (-sin) + dy * cos;
                _selectedItem.Translate(proj * (-sin), proj * cos);
            }
            return;
        }

        // 2. Rotate Handle OR Rotate Mode drag anywhere on/around object
        if (_activeHandle is SelectionHandle.Rotate or SelectionHandle.GizmoRotateRing ||
            (_activeHandle == SelectionHandle.Body && _transformMode == TransformMode.Rotate))
        {
            var center = _selectedItem.GetCenter();
            double curAngle = Math.Atan2(pt.Y - center.Y, pt.X - center.X) * (180.0 / Math.PI);
            double newRot = _activeHandle == SelectionHandle.Rotate
                ? curAngle + 90.0
                : _dragOriginalRotation + (curAngle - _dragStartAngle);
            if (shiftHeld)
                newRot = Math.Round(newRot / 15.0) * 15.0;
            _selectedItem.RotationDegrees = ((newRot % 360.0) + 360.0) % 360.0;
            return;
        }

        // 3. Scale Mode free-body drag -> smooth uniform scale around pivot center
        if (_activeHandle == SelectionHandle.Body && _transformMode == TransformMode.Scale)
        {
            if (_dragBeforeSnapshot is not null)
                _selectedItem.RestoreSnapshot(_dragBeforeSnapshot);

            var orig = _dragOriginalBounds;
            var center = new SKPoint(orig.MidX, orig.MidY);
            float curDist = HitTestService.Distance(center, pt);
            float scale = Math.Clamp(curDist / MathF.Max(14f, _dragStartDist), 0.12f, 6.0f);
            float halfW = MathF.Max(TransformMath.MinVisualExtent * 0.5f, orig.Width * 0.5f * scale);
            float halfH = MathF.Max(TransformMath.MinVisualExtent * 0.5f, orig.Height * 0.5f * scale);
            var target = new SKRect(center.X - halfW, center.Y - halfH, center.X + halfW, center.Y + halfH);
            _selectedItem.ResizeToBounds(orig, target);
            return;
        }

        // 4. Move Mode free body drag (Shift locks cleanly to horizontal or vertical axis)
        if (_activeHandle == SelectionHandle.Body)
        {
            if (_dragBeforeSnapshot is not null)
                _selectedItem.RestoreSnapshot(_dragBeforeSnapshot);

            float dx = pt.X - _dragStart.X;
            float dy = pt.Y - _dragStart.Y;
            if (shiftHeld)
            {
                if (MathF.Abs(dx) >= MathF.Abs(dy)) dy = 0f;
                else dx = 0f;
            }
            _selectedItem.Translate(dx, dy);
            return;
        }

        // 5. Line endpoints & curved arrow bend control handle (pinned against world-space pivot drift)
        if (_selectedItem is LineShapeItem line &&
            _activeHandle is SelectionHandle.LineStart or SelectionHandle.LineEnd or SelectionHandle.LineControl)
        {
            if (_dragBeforeSnapshot is not null)
                line.RestoreSnapshot(_dragBeforeSnapshot);

            var anchoredWorld = _activeHandle == SelectionHandle.LineStart
                ? line.LocalToWorld(line.End, includeFlip: true)
                : line.LocalToWorld(line.Start, includeFlip: true);

            var localPt = line.WorldToLocalAboutCenter(pt, _dragOriginalCenter, includeFlip: true);
            if (_activeHandle == SelectionHandle.LineStart)
                line.Start = shiftHeld ? SnapTo15Degrees(line.End, localPt) : localPt;
            else if (_activeHandle == SelectionHandle.LineEnd)
                line.End = shiftHeld ? SnapTo15Degrees(line.Start, localPt) : localPt;
            else if (_activeHandle == SelectionHandle.LineControl)
                line.ControlPoint = localPt;

            var currentAnchoredWorld = _activeHandle == SelectionHandle.LineStart
                ? line.LocalToWorld(line.End, includeFlip: true)
                : line.LocalToWorld(line.Start, includeFlip: true);

            float driftX = anchoredWorld.X - currentAnchoredWorld.X;
            float driftY = anchoredWorld.Y - currentAnchoredWorld.Y;
            if (MathF.Abs(driftX) > 1e-4f || MathF.Abs(driftY) > 1e-4f)
                line.Translate(driftX, driftY);
            return;
        }

        // 6. All 8 bounding-box handles + Godot Scale X/Y axis handles with smooth crossover mirroring
        if (_dragBeforeSnapshot is not null)
            _selectedItem.RestoreSnapshot(_dragBeforeSnapshot);

        var localCursor = _selectedItem.WorldToLocalAboutCenter(pt, _dragOriginalCenter, includeFlip: false);
        var res = TransformMath.ComputeCrossoverResize(
            _dragOriginalBounds,
            _dragOriginalFlipH,
            _dragOriginalFlipV,
            _dragOriginalRotation,
            _activeHandle,
            localCursor,
            _dragStartLocal,
            shiftHeld,
            altHeld);

        _selectedItem.ResizeToBounds(_dragOriginalBounds, res.TargetLocalBounds);
        _selectedItem.FlipHorizontal = res.NewFlipHorizontal;
        _selectedItem.FlipVertical = res.NewFlipVertical;

        var actualCorrection = TransformMath.ComputeWorldCenterCorrection(
            _dragOriginalBounds,
            _selectedItem.GetBounds(),
            _dragOriginalRotation);
        if (actualCorrection.X != 0f || actualCorrection.Y != 0f)
            _selectedItem.Translate(actualCorrection.X, actualCorrection.Y);
    }

    private void FinishSelectDrag()
    {
        if (_selectedItem is not null && _hasDraggedSelection && _dragBeforeSnapshot is not null)
        {
            if (_selectedItem is BlurRedactItem redact)
                PopulateBlurRedactBitmap(redact);

            var after = _selectedItem.CaptureSnapshot();
            _layerManager.ActiveContext.Undo.PushExecuted(new ModifyItemCommand(_selectedItem, _dragBeforeSnapshot, after));
            _layerManager.SyncStateFromActiveLayer();
            ShowSelectionContextBar();
        }

        _activeHandle = SelectionHandle.None;
        _dragBeforeSnapshot = null;
        _hasDraggedSelection = false;
    }

    private void UpdateSelectHoverCursor(SKPoint pt)
    {
        if (_selectedItem is not null)
        {
            var handle = HitTestService.HitTestHandles(_selectedItem, pt, _transformMode);
            Cursor = handle switch
            {
                SelectionHandle.TopLeft or SelectionHandle.BottomRight => Cursors.SizeNWSE,
                SelectionHandle.TopRight or SelectionHandle.BottomLeft => Cursors.SizeNESW,
                SelectionHandle.TopCenter or SelectionHandle.BottomCenter or SelectionHandle.GizmoMoveY or SelectionHandle.GizmoScaleY => Cursors.SizeNS,
                SelectionHandle.MiddleLeft or SelectionHandle.MiddleRight or SelectionHandle.GizmoMoveX or SelectionHandle.GizmoScaleX => Cursors.SizeWE,
                SelectionHandle.Rotate or SelectionHandle.GizmoRotateRing => Cursors.Hand,
                SelectionHandle.LineStart or SelectionHandle.LineEnd or SelectionHandle.LineControl => Cursors.Cross,
                SelectionHandle.Body => _transformMode switch
                {
                    TransformMode.Rotate => Cursors.Hand,
                    TransformMode.Scale => Cursors.SizeNWSE,
                    _ => Cursors.SizeAll
                },
                _ => Cursors.Arrow
            };
            return;
        }

        var hit = HitTestService.HitTestTopmost(_layerManager.ActiveLayer.Items, pt);
        Cursor = hit is not null ? Cursors.Hand : Cursors.Arrow;
    }

    private void ShowSelectionContextBar()
    {
        HideSelectionContextBar();
        if (_selectedItem is null)
            return;

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var activeAccent = new SolidColorBrush(Color.FromRgb(0x60, 0xCD, 0xFF));
        var activeBg = new SolidColorBrush(Color.FromArgb(48, 0x60, 0xCD, 0xFF));

        bool isMove = _transformMode == TransformMode.Move;
        bool isRotate = _transformMode == TransformMode.Rotate;
        bool isScale = _transformMode == TransformMode.Scale;

        row.Children.Add(MakeContextPillBtn(
            IconFactory.CreateMoveModeIcon(isMove ? activeAccent : PopoverUi.TextPrimary, 14),
            L.T("ctx.move_mode"),
            () => SetTransformMode(TransformMode.Move),
            isActive: isMove,
            activeBg: activeBg,
            activeBorder: activeAccent));

        row.Children.Add(MakeContextPillBtn(
            IconFactory.CreateRotateModeIcon(isRotate ? activeAccent : PopoverUi.TextPrimary, 14),
            L.T("ctx.rotate_mode"),
            () => SetTransformMode(TransformMode.Rotate),
            isActive: isRotate,
            activeBg: activeBg,
            activeBorder: activeAccent));

        row.Children.Add(MakeContextPillBtn(
            IconFactory.CreateScaleModeIcon(isScale ? activeAccent : PopoverUi.TextPrimary, 14),
            L.T("ctx.scale_mode"),
            () => SetTransformMode(TransformMode.Scale),
            isActive: isScale,
            activeBg: activeBg,
            activeBorder: activeAccent));

        // Subtle vertical divider separating transform modes from Delete
        row.Children.Add(new Border
        {
            Width = 1,
            Height = 14,
            Margin = new Thickness(4, 0, 4, 0),
            Background = FluentThemeManager.GetBrush("FluentDivider", PopoverUi.BorderSubtle),
            VerticalAlignment = VerticalAlignment.Center
        });

        if (Math.Abs(_selectedItem.RotationDegrees) > 0.5)
        {
            var angleBtn = PopoverUi.CreatePillToggle($"{(int)Math.Round(_selectedItem.RotationDegrees)}°", false, () =>
            {
                if (_selectedItem is null) return;
                var before = _selectedItem.CaptureSnapshot();
                _selectedItem.RotationDegrees = 0;
                var after = _selectedItem.CaptureSnapshot();
                _layerManager.ActiveContext.Undo.PushExecuted(new ModifyItemCommand(_selectedItem, before, after));
                _layerManager.SyncStateFromActiveLayer();
                ShowSelectionContextBar();
                SkiaCanvas.InvalidateVisual();
            }, L.T("ctx.reset_rot"));
            angleBtn.Height = 24;
            angleBtn.FontSize = 10.5;
            row.Children.Add(angleBtn);
        }

        row.Children.Add(MakeContextPillBtn(
            IconFactory.MakeStrokePath("M4.5,4.5 L13.5,13.5 M13.5,4.5 L4.5,13.5", PopoverUi.Danger, 11, 1.6),
            L.T("ctx.delete"),
            DeleteSelection));

        _selectionContextBar = new Border
        {
            Background = FluentThemeManager.GetBrush("FluentDropdownPopupBg", new SolidColorBrush(Color.FromArgb(238, 0x1C, 0x1D, 0x21))),
            BorderBrush = FluentThemeManager.GetBrush("FluentElevationRim", PopoverUi.BorderSubtle),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4, 3, 4, 3),
            Child = row
        };

        EditorLayer.Children.Add(_selectionContextBar);
        UpdateSelectionContextBarPosition();
    }

    private void UpdateSelectionContextBarPosition()
    {
        if (_selectionContextBar is null || _selectedItem is null)
            return;

        var b = HitTestService.GetSelectionBox(_selectedItem);
        double minY = b.Top;
        double maxY = b.Bottom;
        if (Math.Abs(_selectedItem.RotationDegrees) >= 1e-4)
        {
            SKPoint[] corners =
            [
                _selectedItem.LocalToWorld(new SKPoint(b.Left, b.Top)),
                _selectedItem.LocalToWorld(new SKPoint(b.Right, b.Top)),
                _selectedItem.LocalToWorld(new SKPoint(b.Left, b.Bottom)),
                _selectedItem.LocalToWorld(new SKPoint(b.Right, b.Bottom))
            ];
            minY = corners.Min(c => c.Y);
            maxY = corners.Max(c => c.Y);
        }

        double barW = _selectionContextBar.ActualWidth > 1 ? _selectionContextBar.ActualWidth : 130;
        double x = Math.Clamp(b.MidX - barW * 0.5, 8, Math.Max(8, ActualWidth - barW - 8));
        double y = maxY + 12;
        if (y + 36 > ActualHeight - 8)
            y = Math.Max(8, minY - 64);

        Canvas.SetLeft(_selectionContextBar, x);
        Canvas.SetTop(_selectionContextBar, y);
    }

    private void HideSelectionContextBar()
    {
        if (_selectionContextBar is not null)
        {
            EditorLayer.Children.Remove(_selectionContextBar);
            _selectionContextBar = null;
        }
    }

    private void FlipSelection(bool horizontal)
    {
        if (_selectedItem is null)
            return;

        var before = _selectedItem.CaptureSnapshot();
        if (horizontal) _selectedItem.FlipHorizontal = !_selectedItem.FlipHorizontal;
        else _selectedItem.FlipVertical = !_selectedItem.FlipVertical;
        var after = _selectedItem.CaptureSnapshot();

        _layerManager.ActiveContext.Undo.PushExecuted(new ModifyItemCommand(_selectedItem, before, after));
        _layerManager.SyncStateFromActiveLayer();
        SkiaCanvas.InvalidateVisual();
    }

    private static Button MakeContextPillBtn(
        UIElement icon,
        string tooltip,
        Action onClick,
        bool isActive = false,
        Brush? activeBg = null,
        Brush? activeBorder = null)
    {
        var btn = new Button
        {
            Width = 26,
            Height = 24,
            Margin = new Thickness(1.5, 0, 1.5, 0),
            Background = isActive ? (activeBg ?? PopoverUi.AccentSoft) : Brushes.Transparent,
            BorderBrush = isActive ? (activeBorder ?? PopoverUi.Accent) : Brushes.Transparent,
            BorderThickness = new Thickness(isActive ? 1 : 0),
            Cursor = Cursors.Hand,
            Focusable = false,
            ToolTip = tooltip,
            Content = icon,
            Template = PopoverUi.BuildRoundedButtonTemplate(6)
        };
        btn.Click += (_, e) => { onClick(); e.Handled = true; };
        return btn;
    }

    private void OpenInlineTextEditor(SKPoint position, TextCalloutItem? existingItem)
    {
        CommitInlineTextEditor();

        double clampedX = Math.Clamp(position.X, 6.0, Math.Max(6.0, ActualWidth - 170.0));
        double clampedY = Math.Clamp(position.Y, 6.0, Math.Max(6.0, ActualHeight - 64.0));

        _editingExistingText = existingItem;
        _editingTextBeforeSnapshot = existingItem?.CaptureSnapshot();
        _editingTextContext = _layerManager.ActiveContext;
        _editingTextLayer = _layerManager.ActiveLayer;
        _editingTextPosition = existingItem is not null ? position : new SKPoint((float)clampedX, (float)clampedY);

        if (existingItem is not null)
            SyncStateFromTextItem(existingItem);

        var textBox = new TextBox
        {
            Text = existingItem?.Text ?? string.Empty,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            AcceptsReturn = true,
            MinWidth = 110,
            MaxWidth = 760,
            TextWrapping = TextWrapping.NoWrap,
            Padding = new Thickness(2, 0, 2, 0)
        };

        textBox.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter && !Keyboard.IsKeyDown(Key.LeftShift) && !Keyboard.IsKeyDown(Key.RightShift))
            {
                args.Handled = true;
                CommitInlineTextEditor();
            }
            else if (args.Key == Key.Escape)
            {
                args.Handled = true;
                CancelInlineTextEditor();
            }
        };

        var border = new Border { Child = textBox };

        Canvas.SetLeft(border, clampedX);
        Canvas.SetTop(border, clampedY);
        EditorLayer.Children.Add(border);

        _textEditorBorder = border;
        _textEditorBox = textBox;
        SyncInlineEditorStyle();

        if (existingItem is not null)
        {
            existingItem.Text = string.Empty;
            SkiaCanvas.InvalidateVisual();
        }

        Activate();
        Dispatcher.BeginInvoke(() =>
        {
            textBox.Focus();
            textBox.SelectAll();
        });
    }

    private static SolidColorBrush MakeFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private void SyncInlineEditorStyle()
    {
        if (_textEditorBox is null || _textEditorBorder is null)
            return;

        var skColor = _editingExistingText?.Color ?? _state.PrimaryColor;
        var fillCol = _editingExistingText?.FillColor ?? _state.SecondaryColor;
        var wpfColor = Color.FromRgb(skColor.Red, skColor.Green, skColor.Blue);
        var wpfFill = Color.FromRgb(fillCol.Red, fillCol.Green, fillCol.Blue);
        byte bgAlpha = (byte)Math.Clamp((int)(_state.TextBackgroundOpacity * _state.EffectiveAlpha), 0, 255);
        var fgBrush = MakeFrozenBrush(wpfColor);

        try
        {
            _textEditorBox.FontFamily = new FontFamily(string.IsNullOrWhiteSpace(_state.TextFontFamily) ? "Segoe UI" : _state.TextFontFamily);
        }
        catch
        {
            _textEditorBox.FontFamily = new FontFamily("Segoe UI");
        }
        _textEditorBox.FontSize = _state.TextFontSize;
        _textEditorBox.FontWeight = _state.TextBold ? FontWeights.Bold : FontWeights.Normal;
        _textEditorBox.FontStyle = _state.TextItalic ? FontStyles.Italic : FontStyles.Normal;
        _textEditorBox.CharacterCasing = _state.TextCase == TextCaseMode.AllCaps ? CharacterCasing.Upper : CharacterCasing.Normal;
        _textEditorBox.TextAlignment = _state.TextAlign switch
        {
            TextAlignMode.Center => TextAlignment.Center,
            TextAlignMode.Right => TextAlignment.Right,
            _ => TextAlignment.Left
        };

        var decos = new TextDecorationCollection();
        if (_state.TextUnderline) decos.Add(TextDecorations.Underline);
        if (_state.TextStrikethrough) decos.Add(TextDecorations.Strikethrough);
        _textEditorBox.TextDecorations = decos;

        _textEditorBorder.CornerRadius = new CornerRadius(_state.TextCornerRadius);

        switch (_state.TextPreset)
        {
            case TextStylePreset.VividBadge:
            case TextStylePreset.BannerHeader:
                _textEditorBorder.Background = MakeFrozenBrush(Color.FromArgb(bgAlpha > 0 ? bgAlpha : (byte)255, wpfFill.R, wpfFill.G, wpfFill.B));
                _textEditorBorder.BorderBrush = Brushes.White;
                _textEditorBorder.BorderThickness = new Thickness(1);
                _textEditorBorder.Padding = new Thickness(TextCalloutItem.PaddingX - 2, TextCalloutItem.PaddingY - 2, TextCalloutItem.PaddingX - 2, TextCalloutItem.PaddingY - 2);
                float lum = (0.299f * fillCol.Red + 0.587f * fillCol.Green + 0.114f * fillCol.Blue) / 255f;
                var contrastBrush = MakeFrozenBrush(lum > 0.60f ? Color.FromRgb(0x11, 0x12, 0x15) : Colors.White);
                _textEditorBox.Foreground = contrastBrush;
                _textEditorBox.CaretBrush = contrastBrush;
                break;

            case TextStylePreset.StickyNote:
                _textEditorBorder.Background = MakeFrozenBrush(Color.FromArgb(bgAlpha > 0 ? bgAlpha : (byte)245, 0xFE, 0xF0, 0x8A));
                _textEditorBorder.BorderBrush = MakeFrozenBrush(Color.FromRgb(0xEA, 0xC9, 0x4B));
                _textEditorBorder.BorderThickness = new Thickness(1.2);
                _textEditorBorder.Padding = new Thickness(TextCalloutItem.PaddingX, TextCalloutItem.PaddingY, TextCalloutItem.PaddingX, TextCalloutItem.PaddingY);
                var noteInk = MakeFrozenBrush(Color.FromRgb(0x18, 0x1A, 0x20));
                _textEditorBox.Foreground = noteInk;
                _textEditorBox.CaretBrush = noteInk;
                break;

            case TextStylePreset.Keycap:
                _textEditorBorder.Background = MakeFrozenBrush(Color.FromArgb(bgAlpha > 0 ? bgAlpha : (byte)245, 0x23, 0x26, 0x31));
                _textEditorBorder.BorderBrush = MakeFrozenBrush(Color.FromRgb(0x4A, 0x50, 0x64));
                _textEditorBorder.BorderThickness = new Thickness(1.5, 1.5, 1.5, 3.5);
                _textEditorBorder.Padding = new Thickness(TextCalloutItem.PaddingX - 2, TextCalloutItem.PaddingY - 2, TextCalloutItem.PaddingX - 2, TextCalloutItem.PaddingY - 2);
                _textEditorBox.Foreground = fgBrush;
                _textEditorBox.CaretBrush = fgBrush;
                break;

            case TextStylePreset.CodeSnippet:
                _textEditorBorder.Background = MakeFrozenBrush(Color.FromArgb(bgAlpha > 0 ? bgAlpha : (byte)240, 0x0D, 0x0F, 0x14));
                _textEditorBorder.BorderBrush = fgBrush;
                _textEditorBorder.BorderThickness = new Thickness(4, 1, 1, 1);
                _textEditorBorder.Padding = new Thickness(TextCalloutItem.PaddingX, TextCalloutItem.PaddingY, TextCalloutItem.PaddingX, TextCalloutItem.PaddingY);
                _textEditorBox.Foreground = fgBrush;
                _textEditorBox.CaretBrush = fgBrush;
                break;

            case TextStylePreset.Plain:
            case TextStylePreset.BoldVideoTitle:
            case TextStylePreset.NeonGlow:
            case TextStylePreset.WatermarkStamp:
                _textEditorBorder.Background = MakeFrozenBrush(Color.FromArgb(Math.Max((byte)35, bgAlpha), 0x11, 0x12, 0x15));
                _textEditorBorder.BorderBrush = MakeFrozenBrush(Color.FromArgb(145, 0x6E, 0x56, 0xCF));
                _textEditorBorder.BorderThickness = new Thickness(1);
                _textEditorBorder.Padding = new Thickness(6, 4, 6, 4);
                _textEditorBox.Foreground = fgBrush;
                _textEditorBox.CaretBrush = fgBrush;
                break;

            default:
                _textEditorBorder.Background = MakeFrozenBrush(Color.FromArgb(bgAlpha > 0 ? bgAlpha : (byte)224, 0x11, 0x12, 0x15));
                _textEditorBorder.BorderBrush = fgBrush;
                _textEditorBorder.BorderThickness = new Thickness(1.5);
                _textEditorBorder.Padding = new Thickness(TextCalloutItem.PaddingX - 2, TextCalloutItem.PaddingY - 2, TextCalloutItem.PaddingX - 2, TextCalloutItem.PaddingY - 2);
                _textEditorBox.Foreground = fgBrush;
                _textEditorBox.CaretBrush = fgBrush;
                break;
        }
    }

    public void CommitInlineTextEditor()
    {
        if (_isCommittingText || _textEditorBorder is null || _textEditorBox is null)
            return;

        _isCommittingText = true;
        try
        {
            string value = _textEditorBox.Text.TrimEnd('\r', '\n');
            EditorLayer.Children.Remove(_textEditorBorder);
            _textEditorBorder = null;
            _textEditorBox = null;

            var targetCtx = _editingTextContext ?? _layerManager.ActiveContext;
            var layer = _editingTextLayer ?? targetCtx.ActiveLayer;

            if (_editingExistingText is not null)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    if (_editingTextBeforeSnapshot is not null)
                        _editingExistingText.RestoreSnapshot(_editingTextBeforeSnapshot);
                    targetCtx.Undo.ExecuteAndPush(new RemoveItemCommand(layer, _editingExistingText));
                    if (ReferenceEquals(_selectedItem, _editingExistingText))
                        ClearSelection();
                }
                else
                {
                    _editingExistingText.Text = value;
                    ApplyStateTextFormattingTo(_editingExistingText);
                    if (_editingTextBeforeSnapshot is not null)
                    {
                        var after = _editingExistingText.CaptureSnapshot();
                        targetCtx.Undo.PushExecuted(new ModifyItemCommand(_editingExistingText, _editingTextBeforeSnapshot, after));
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(value))
            {
                var item = new TextCalloutItem
                {
                    Color = _state.PrimaryColor,
                    FillColor = _state.SecondaryColor,
                    Opacity = _state.EffectiveAlpha,
                    StrokeWidth = _state.StrokeWidth,
                    Position = _editingTextPosition,
                    Text = value
                };
                ApplyStateTextFormattingTo(item);
                targetCtx.Undo.ExecuteAndPush(new AddItemCommand(layer, item));
            }

            _editingExistingText = null;
            _editingTextBeforeSnapshot = null;
            _editingTextContext = null;
            _editingTextLayer = null;
            _layerManager.SyncStateFromActiveLayer();
            SkiaCanvas.InvalidateVisual();
        }
        finally
        {
            _isCommittingText = false;
        }
    }

    private void CancelInlineTextEditor()
    {
        if (_textEditorBorder is null)
            return;

        EditorLayer.Children.Remove(_textEditorBorder);
        _textEditorBorder = null;
        _textEditorBox = null;

        if (_editingExistingText is not null && _editingTextBeforeSnapshot is not null)
            _editingExistingText.RestoreSnapshot(_editingTextBeforeSnapshot);

        _editingExistingText = null;
        _editingTextBeforeSnapshot = null;
        _editingTextContext = null;
        _editingTextLayer = null;
        SkiaCanvas.InvalidateVisual();
    }

    private static SKPoint SnapTo15Degrees(SKPoint origin, SKPoint target)
    {
        float dx = target.X - origin.X;
        float dy = target.Y - origin.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1f)
            return target;

        double angle = Math.Atan2(dy, dx);
        double step = Math.PI / 12.0;
        double snapped = Math.Round(angle / step) * step;
        return new SKPoint(
            origin.X + (float)(Math.Cos(snapped) * len),
            origin.Y + (float)(Math.Sin(snapped) * len));
    }

    private void UpdateAnimationLoopState()
    {
        bool toastActive = !string.IsNullOrEmpty(_toastMessage) && _clock.Elapsed.TotalSeconds < _toastExpiresAt;
        bool trackingHoldSnap = _isPointerDown &&
                                _state.ActiveTool == ToolType.Brush &&
                                _state.HoldToSnapEnabled &&
                                _snappedItem is null &&
                                !_holdSnapAttemptedForCurrentStroke &&
                                _activePreviewItem is FreehandStrokeItem;
        bool hasFreshCursors = HasFreshRemoteLobbyCursors();
        bool needsLoop = _laserSamples.Count > 0 ||
                         _state.IsZoomActive ||
                         _state.IsSpotlightActive ||
                         toastActive ||
                         trackingHoldSnap ||
                         hasFreshCursors;

        if (needsLoop && !_isAnimationLoopRunning)
        {
            _isAnimationLoopRunning = true;
            _lastFrameTime = 0;
            CompositionTarget.Rendering += OnCompositionRendering;
        }
        else if (!needsLoop && _isAnimationLoopRunning)
        {
            StopAnimationLoop();
        }
    }

    private void StopAnimationLoop()
    {
        if (!_isAnimationLoopRunning)
            return;

        CompositionTarget.Rendering -= OnCompositionRendering;
        _isAnimationLoopRunning = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        if (now - _lastFrameTime < 0.0155)
            return;
        _lastFrameTime = now;

        bool needsRedraw = false;

        if (_laserSamples.Count > 0)
        {
            _laserSamples.RemoveAll(s => now - s.TimestampSeconds > CanvasRenderer.LaserLifetimeSeconds);
            needsRedraw = true;
        }

        if (!string.IsNullOrEmpty(_toastMessage))
        {
            if (now >= _toastExpiresAt)
                _toastMessage = null;
            needsRedraw = true;
        }

        if (_state.IsZoomActive || _state.IsSpotlightActive)
        {
            var prevCursor = _cursorLogical;
            SyncCursorFromSystem();
            if (_state.IsZoomActive || HitTestService.Distance(prevCursor, _cursorLogical) >= 0.5f)
                needsRedraw = true;
        }

        if (now - _lastLobbyCursorCheckTime >= 1.0 && _lobbySync is { IsConnected: true, RemoteCursors.Count: > 0 })
        {
            _lastLobbyCursorCheckTime = now;
            needsRedraw = true;
        }

        if (_isPointerDown &&
            _state.ActiveTool == ToolType.Brush &&
            _state.HoldToSnapEnabled &&
            _snappedItem is null &&
            !_holdSnapAttemptedForCurrentStroke &&
            _activePreviewItem is FreehandStrokeItem rawStroke)
        {
            if (_holdStrokeTotalLength >= HoldSnapMinStrokeLength)
            {
                double stillElapsed = now - _holdStillStartTime;
                double triggerSec = Math.Clamp(_state.HoldToSnapSeconds, 0.5, 4.0);
                double delaySec = Math.Min(HoldSnapRingDelaySeconds, triggerSec * 0.45);

                if (stillElapsed >= triggerSec)
                {
                    _holdSnapAttemptedForCurrentStroke = true;
                    _holdSnapProgress = 0f;
                    TriggerHoldToSnap(rawStroke);
                    needsRedraw = true;
                }
                else if (stillElapsed >= delaySec)
                {
                    _holdSnapProgress = (float)Math.Clamp((stillElapsed - delaySec) / Math.Max(0.1, triggerSec - delaySec), 0.0, 1.0);
                    needsRedraw = true;
                }
                else if (_holdSnapProgress > 0f)
                {
                    _holdSnapProgress = 0f;
                    needsRedraw = true;
                }
            }
        }
        else if (_holdSnapProgress > 0f)
        {
            _holdSnapProgress = 0f;
            needsRedraw = true;
        }

        if (needsRedraw)
            SkiaCanvas.InvalidateVisual();

        UpdateAnimationLoopState();
    }

    private void TriggerHoldToSnap(FreehandStrokeItem rawStroke)
    {
        var recognized = ShapeRecognizer.Recognize(rawStroke);
        if (recognized is null)
            return;

        if (rawStroke.Brush == BrushKind.RibbonPencil && _state.RibbonTaperStrength > 0.05f)
            ApplyEndTaper(rawStroke, _state.RibbonTaperStrength);

        _rawStrokeBeforeSnap = rawStroke;
        _snappedItem = recognized.Item;
        _activePreviewItem = recognized.Item;

        _snappedBaseSnapshot = recognized.Item.CaptureSnapshot();
        _snappedBaseBounds = recognized.Item.GetBounds();
        _snappedBaseCenter = recognized.Item.GetCenter();
        _snappedBaseRotation = recognized.Item.RotationDegrees;
        _snappedBaseDist = Math.Max(12f, HitTestService.Distance(_snappedBaseCenter, _cursorLogical));
        _snappedBaseAngle = Math.Atan2(_cursorLogical.Y - _snappedBaseCenter.Y, _cursorLogical.X - _snappedBaseCenter.X);

        ShowToast(L.F("snap.toast", L.RecognitionLabel(recognized.Label)), 1.35);
    }

    private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        try
        {
            var canvas = e.Surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            if (e.Info.Width <= 0 || e.Info.Height <= 0 || SkiaCanvas.ActualWidth <= 0 || SkiaCanvas.ActualHeight <= 0)
                return;

            // DPI scaling applied ONCE cleanly from logical DIPs to physical surface pixels
            float scaleX = (float)(e.Info.Width / SkiaCanvas.ActualWidth);
            float scaleY = (float)(e.Info.Height / SkiaCanvas.ActualHeight);
            if (!float.IsFinite(scaleX) || !float.IsFinite(scaleY) || scaleX <= 0f || scaleY <= 0f)
                return;

            if (_state.IsZoomActive && _zoomCaptureProvider is not null)
                _zoomCaptureBitmap = _zoomCaptureProvider(_cursorLogical, _state.ZoomFactor, scaleX);
            else
                _zoomCaptureBitmap = null;

            double now = _clock.Elapsed.TotalSeconds;
            float toastAlpha = 0f;
            if (!string.IsNullOrEmpty(_toastMessage) && now < _toastExpiresAt)
            {
                double rem = _toastExpiresAt - now;
                toastAlpha = (float)Math.Clamp(rem / 0.4, 0.0, 1.0);
            }

            bool hideChrome = _suppressChromeForCapture || _state.IsDrawingsHidden || !_state.IsDrawMode;
            bool eyedropperActive = !hideChrome && _state.IsDrawMode && _state.ActiveTool == ToolType.Eyedropper;
            bool areaEraserActive = !hideChrome && _state.IsDrawMode && _state.ActiveTool == ToolType.AreaEraser;
            bool isActivelyRotating = !hideChrome &&
                                      _isPointerDown &&
                                      _state.ActiveTool == ToolType.Select &&
                                      (_activeHandle is SelectionHandle.Rotate or SelectionHandle.GizmoRotateRing ||
                                       (_activeHandle == SelectionHandle.Body && _transformMode == TransformMode.Rotate));

            canvas.Save();
            canvas.Scale(scaleX, scaleY);

            IReadOnlyList<LayerData> visibleLayers;
            if (_state.IsDrawingsHidden)
            {
                visibleLayers = Array.Empty<LayerData>();
            }
            else if (_temporarilyHiddenForCapture is not null)
            {
                var filteredLayers = new List<LayerData>(_layerManager.Layers.Count);
                foreach (var srcLayer in _layerManager.Layers)
                {
                    if (!srcLayer.IsVisible) continue;
                    var cloneLayer = new LayerData(srcLayer.Name, srcLayer.Undo) { IsVisible = true };
                    foreach (var it in srcLayer.Items)
                    {
                        if (!ReferenceEquals(it, _temporarilyHiddenForCapture))
                            cloneLayer.Items.Add(it);
                    }
                    filteredLayers.Add(cloneLayer);
                }
                visibleLayers = filteredLayers;
            }
            else
            {
                visibleLayers = _layerManager.Layers;
            }

            _renderer.RenderScene(
                canvas,
                (float)SkiaCanvas.ActualWidth,
                (float)SkiaCanvas.ActualHeight,
                _state.BackdropMode,
                visibleLayers,
                hideChrome ? null : _activePreviewItem,
                hideChrome ? null : _selectedItem,
                hideChrome ? null : _hoveredEraseItem,
                areaEraserActive,
                _state.AreaEraserProfile.Size,
                _suppressChromeForCapture ? Array.Empty<LaserSample>() : _laserSamples,
                now,
                !_suppressChromeForCapture && _state.IsSpotlightActive,
                _cursorLogical,
                _state.SpotlightRadius,
                !_suppressChromeForCapture && _state.IsZoomActive,
                _zoomCaptureBitmap,
                _state.ZoomFactor,
                eyedropperActive,
                _eyedropperBitmap,
                _eyedropperColor,
                _suppressChromeForCapture ? null : _screenshotSelectionRect,
                _suppressChromeForCapture ? null : _toastMessage,
                _suppressChromeForCapture ? 0f : toastAlpha,
                hideChrome ? 0f : _holdSnapProgress,
                _transformMode,
                isActivelyRotating,
                _cursorLogical);

            if (!_state.IsDrawingsHidden && _lobbySync is { IsConnected: true })
            {
                _renderer.DrawRemoteLobbyLayer(
                    canvas,
                    _lobbySync.ResolveTargetBounds(this),
                    _lobbySync.RemoteStrokes,
                    _lobbySync.RemoteCursors,
                    _onlineAuth?.CurrentSession?.Uid);
            }

            canvas.Restore();
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OverlayWindow.OnPaintSurface", ex);
        }
    }
}
