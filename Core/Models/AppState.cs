using System.ComponentModel;
using System.Runtime.CompilerServices;
using SkiaSharp;

namespace KRLZPen.Core.Models;

/// <summary>
/// Independent remembered settings profile for a tool group so Pencils, Paint Brushes,
/// Shapes, and Erasers never overwrite each other's size/opacity/custom parameters.
/// </summary>
public sealed class ToolProfile
{
    private float _size;
    private float _opacity;
    private float _smoothing;

    public float MinSize { get; }
    public float MaxSize { get; }

    public float Size
    {
        get => _size;
        set => _size = float.IsFinite(value) ? Math.Clamp(value, MinSize, MaxSize) : _size;
    }

    public float Opacity
    {
        get => _opacity;
        set => _opacity = float.IsFinite(value) ? Math.Clamp(value, 0.10f, 1.0f) : _opacity;
    }

    public float Smoothing
    {
        get => _smoothing;
        set => _smoothing = float.IsFinite(value) ? Math.Clamp(value, 0f, 1.0f) : _smoothing;
    }

    public ToolProfile(float size, float opacity = 1.0f, float smoothing = 0.45f, float minSize = 1.0f, float maxSize = 60.0f)
    {
        MinSize = minSize;
        MaxSize = maxSize;
        _size = Math.Clamp(size, minSize, maxSize);
        _opacity = Math.Clamp(opacity, 0.10f, 1.0f);
        _smoothing = Math.Clamp(smoothing, 0f, 1.0f);
    }
}

public sealed class AppState : INotifyPropertyChanged
{
    public static readonly IReadOnlyList<string> QuickPickFonts =
    [
        "Segoe UI",
        "Calibri",
        "Bahnschrift",
        "Cascadia Code",
        "Consolas",
        "Georgia",
        "Times New Roman",
        "Impact",
        "Comic Sans MS",
        "Segoe Script",
        "Gabriola"
    ];

    public static readonly IReadOnlyList<float> FontSizePresets = [10f, 12f, 16f, 20f, 24f, 32f, 44f, 64f, 96f, 128f];

    // Independent profiles for the 3 Pencils + Paint Brushes + Shapes + Area Eraser
    public ToolProfile StandardPencilProfile { get; } = new(size: 2.0f, opacity: 1.0f, smoothing: 0.35f);
    public ToolProfile SketchPencilProfile { get; } = new(size: 2.5f, opacity: 0.92f, smoothing: 0.30f);
    public ToolProfile RibbonPencilProfile { get; } = new(size: 4.0f, opacity: 1.0f, smoothing: 0.55f);
    public ToolProfile PaintBrushProfile { get; } = new(size: 12.0f, opacity: 0.90f, smoothing: 0.55f);
    public ToolProfile ShapeProfile { get; } = new(size: 3.0f, opacity: 1.0f, smoothing: 0.0f);
    public ToolProfile AreaEraserProfile { get; } = new(size: 28.0f, opacity: 1.0f, smoothing: 0.0f, minSize: 6.0f, maxSize: 120.0f);
    public ToolProfile UtilityProfile { get; } = new(size: 3.0f, opacity: 1.0f, smoothing: 0.0f);

    // Pencil-specific dedicated parameters
    private bool _standardPencilPixelSnap = true;
    private PencilLeadHardness _sketchLeadHardness = PencilLeadHardness.HB;
    private float _sketchGrainIntensity = 0.55f;
    private float _ribbonTaperStrength = 0.65f;
    private float _ribbonVelocitySensitivity = 0.55f;

    // Paint-brush-specific dedicated parameters
    private float _paintBrushFlow = 0.80f;
    private float _brushNibAngleDegrees = 45f;
    private float _brushSoftness = 0.65f;
    private float _brushTexture = 0.65f;

    // Hold-to-Snap Smart Recognition settings
    private bool _holdToSnapEnabled = true;
    private float _holdToSnapSeconds = 1.5f;

    // Active tool & navigation state
    private bool _isDrawMode = true;
    private ToolType _activeTool = ToolType.Brush;
    private ToolType _previousToolBeforeUtility = ToolType.Brush;
    private BrushKind _activeBrush = BrushKind.StandardPencil;
    private BrushKind _lastPencilKind = BrushKind.StandardPencil;
    private BrushKind _lastPaintBrushKind = BrushKind.CalligraphyBrush;

    private ToolType _lastEraserTool = ToolType.ObjectEraser;
    private ToolType _lastShapeTool = ToolType.Arrow;
    private ToolType _lastMarkTool = ToolType.Stamp;
    private ToolType _lastPresentationTool = ToolType.Laser;
    private ShapeCategory _activeShapeCategory = ShapeCategory.All;

    // Expanded Marks, Stamps & Redact settings
    private MarksPopoverTab _activeMarksTab = MarksPopoverTab.Stamps;
    private StampCategoryMode _stampMode = StampCategoryMode.Counter;
    private CounterFormat _counterFormat = CounterFormat.Numbers;
    private bool _counterAutoIncrement = true;
    private CounterContainerShape _counterContainerShape = CounterContainerShape.Circle;
    private StampVisualStyle _stampVisualStyle = StampVisualStyle.SolidBadge;
    private string _activeStampText = "OK";
    private string _customStampText = "NOTE";
    private float _stampDefaultTiltDegrees;
    private float _stampScale = 1.0f;

    private VectorMarkKind _activeVectorMark = VectorMarkKind.Checkmark;
    private MarkFrameStyle _markFrameStyle = MarkFrameStyle.SolidCircle;
    private float _markScale = 1.0f;

    private RedactMode _redactMode = RedactMode.Pixelate;
    private RedactShapeKind _redactShape = RedactShapeKind.RoundedRectangle;
    private float _redactStrength = 14f;
    private float _redactCornerRadius = 8f;
    private bool _redactShowBorder = true;
    private RedactSolidOverlay _redactSolidOverlay = RedactSolidOverlay.None;
    private bool _redactLiveCapture;
    private RedactFreehandEffect _redactFreehandEffect = RedactFreehandEffect.Pixelate;

    // Dual Color 1 (Stroke/Ink) & Color 2 (Fill/Backdrop)
    private SKColor _primaryColor = ColorPaletteData.DefaultColor.Color;
    private SKColor _secondaryColor = new(0x00, 0xD8, 0xFF);
    private ColorSlot _activeColorSlot = ColorSlot.Primary;
    private bool _isNoFill = true;
    private ShapeFillStyle _lastNonEmptyShapeFillStyle = ShapeFillStyle.SolidFill;
    private float _lastNonZeroTextBgOpacity = 0.88f;

    // Transient in-session popover UI state preserved across in-place refreshes
    public bool IsMoreColorsExpanded { get; set; }
    public string TextFontSearchQuery { get; set; } = string.Empty;
    public double TextFontScrollOffset { get; set; }
    public double FormsScrollOffset { get; set; }

    private readonly List<SKColor> _recentColors =
    [
        new SKColor(0xFF, 0x3B, 0x5C),
        new SKColor(0x00, 0xD8, 0xFF),
        new SKColor(0xFF, 0xC4, 0x00),
        new SKColor(0x10, 0xE5, 0x8B),
        new SKColor(0xFF, 0xFF, 0xFF),
        new SKColor(0x8B, 0x5C, 0xF6)
    ];

    // Shape settings
    private ShapeOutlineStyle _shapeOutlineStyle = ShapeOutlineStyle.Solid;
    private ShapeFillStyle _shapeFillStyle = ShapeFillStyle.NoFill;
    private ArrowheadStyle _arrowheadStyle = ArrowheadStyle.OpenChevron;

    // Expanded Typography Studio settings
    private TextStylePreset _textPreset = TextStylePreset.DarkGlassPill;
    private string _textFontFamily = "Segoe UI";
    private float _textFontSize = 22f;
    private bool _textBold = true;
    private bool _textItalic;
    private bool _textUnderline;
    private bool _textStrikethrough;
    private TextCaseMode _textCase = TextCaseMode.Normal;
    private TextAlignMode _textAlign = TextAlignMode.Left;
    private bool _textOutlineEnabled;
    private float _textOutlineWidth = 2.5f;
    private bool _textDropShadow = true;
    private float _textLetterSpacing;
    private float _textLineHeight = 1.32f;
    private float _textBackgroundOpacity = 0.88f;
    private float _textCornerRadius = 9f;

    // Presentation & Overlays
    private bool _isSpotlightActive;
    private float _spotlightRadius = 170f;
    private bool _isZoomActive;
    private float _zoomFactor = 2.5f;
    private CanvasBackdropMode _backdropMode = CanvasBackdropMode.Transparent;

    // Window-Pinning, OBS Stealth, Theme & Layout
    private bool _isWindowPinEnabled;
    private bool _isObsStealthEnabled;
    private bool _isLightTheme;
    private bool _useSystemAccentColor;
    private string _pinnedWindowLabel = "Global";
    private IntPtr _pinnedWindowHandle = IntPtr.Zero;
    private int _nextStepNumber = 1;
    private bool _canUndo;
    private bool _canRedo;
    private bool _hasSelection;
    private bool _isSelectedItemText;
    private bool _isToolbarVertical = true;
    private bool _isGamingSafeModeEnabled;
    private bool _isCompactDockEnabled;
    private bool _isDrawingsHidden;
    private string? _selectedCustomStampId;

    public KeyBindingConfig KeyBindings { get; } = KeyBindingConfig.CreateDefault();

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? StateVisualChanged;
    public event Action? RecentColorsChanged;

    public IReadOnlyList<SKColor> RecentColors => _recentColors;

    public ToolProfile ActiveProfile => GetProfileFor(_activeTool, _activeBrush);

    public ToolProfile GetProfileFor(ToolType tool, BrushKind brush)
    {
        if (tool == ToolType.AreaEraser)
            return AreaEraserProfile;
        if (tool.IsShapeTool())
            return ShapeProfile;
        if (tool == ToolType.Brush)
        {
            return brush switch
            {
                BrushKind.StandardPencil => StandardPencilProfile,
                BrushKind.SketchPencil => SketchPencilProfile,
                BrushKind.RibbonPencil => RibbonPencilProfile,
                _ => PaintBrushProfile
            };
        }
        return UtilityProfile;
    }

    private static float SafeClamp(float value, float min, float max, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    public bool IsDrawMode
    {
        get => _isDrawMode;
        set
        {
            if (SetField(ref _isDrawMode, value))
            {
                OnPropertyChanged(nameof(IsOverlayInteractive));
                StateVisualChanged?.Invoke();
            }
        }
    }

    public bool IsOverlayInteractive =>
        _isDrawMode || _isSpotlightActive || _isZoomActive || _backdropMode != CanvasBackdropMode.Transparent;

    public ToolType ActiveTool
    {
        get => _activeTool;
        set
        {
            if (value is ToolType.Eyedropper or ToolType.RegionScreenshot &&
                _activeTool != ToolType.Eyedropper && _activeTool != ToolType.RegionScreenshot)
            {
                _previousToolBeforeUtility = _activeTool;
            }

            if (SetField(ref _activeTool, value))
            {
                if (value.IsEraserTool()) LastEraserTool = value;
                else if (value.IsShapeTool()) LastShapeTool = value;
                else if (value.IsMarkTool()) LastMarkTool = value;
                else if (value.IsPresentationTool()) LastPresentationTool = value;

                NotifyActiveProfileChanged();
                StateVisualChanged?.Invoke();
            }
        }
    }

    public ToolType PreviousToolBeforeUtility => _previousToolBeforeUtility;

    public BrushKind ActiveBrush
    {
        get => _activeBrush;
        set
        {
            if (value.IsPencil())
                LastPencilKind = value;
            else
                LastPaintBrushKind = value;

            if (SetField(ref _activeBrush, value))
            {
                NotifyActiveProfileChanged();
                StateVisualChanged?.Invoke();
            }
        }
    }

    public BrushKind LastPencilKind
    {
        get => _lastPencilKind;
        set => SetField(ref _lastPencilKind, Enum.IsDefined(value) && value.IsPencil() ? value : BrushKind.StandardPencil);
    }

    public BrushKind LastPaintBrushKind
    {
        get => _lastPaintBrushKind;
        set => SetField(ref _lastPaintBrushKind, Enum.IsDefined(value) && !value.IsPencil() ? value : BrushKind.CalligraphyBrush);
    }

    public ToolType LastEraserTool
    {
        get => _lastEraserTool;
        set => SetField(ref _lastEraserTool, Enum.IsDefined(value) && value.IsEraserTool() ? value : ToolType.ObjectEraser);
    }

    public ToolType LastShapeTool
    {
        get => _lastShapeTool;
        set => SetField(ref _lastShapeTool, Enum.IsDefined(value) && value.IsShapeTool() ? value : ToolType.Arrow);
    }

    public ToolType LastMarkTool
    {
        get => _lastMarkTool;
        set => SetField(ref _lastMarkTool, Enum.IsDefined(value) && value.IsMarkTool() ? value : ToolType.Stamp);
    }

    public ToolType LastPresentationTool
    {
        get => _lastPresentationTool;
        set => SetField(ref _lastPresentationTool, Enum.IsDefined(value) && value.IsPresentationTool() ? value : ToolType.Laser);
    }

    public ShapeCategory ActiveShapeCategory
    {
        get => _activeShapeCategory;
        set => SetField(ref _activeShapeCategory, value);
    }

    // Active tool's own Size / Opacity / Smoothing (backed by ActiveProfile)
    public float StrokeWidth
    {
        get => ActiveProfile.Size;
        set
        {
            var prof = ActiveProfile;
            float clamped = SafeClamp(value, prof.MinSize, prof.MaxSize, prof.Size);
            if (Math.Abs(prof.Size - clamped) > 0.01f)
            {
                prof.Size = clamped;
                OnPropertyChanged();
                StateVisualChanged?.Invoke();
            }
        }
    }

    public float StrokeOpacity
    {
        get => ActiveProfile.Opacity;
        set
        {
            var prof = ActiveProfile;
            float clamped = SafeClamp(value, 0.10f, 1.0f, prof.Opacity);
            if (Math.Abs(prof.Opacity - clamped) > 0.002f)
            {
                prof.Opacity = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(EffectiveAlpha));
                StateVisualChanged?.Invoke();
            }
        }
    }

    public byte EffectiveAlpha => (byte)Math.Clamp(MathF.Round(StrokeOpacity * 255f), 25, 255);

    public float StabilizerSmoothing
    {
        get => ActiveProfile.Smoothing;
        set
        {
            var prof = ActiveProfile;
            float clamped = SafeClamp(value, 0f, 1f, prof.Smoothing);
            if (Math.Abs(prof.Smoothing - clamped) > 0.002f)
            {
                prof.Smoothing = clamped;
                OnPropertyChanged();
            }
        }
    }

    private void NotifyActiveProfileChanged()
    {
        OnPropertyChanged(nameof(StrokeWidth));
        OnPropertyChanged(nameof(StrokeOpacity));
        OnPropertyChanged(nameof(EffectiveAlpha));
        OnPropertyChanged(nameof(StabilizerSmoothing));
    }

    // Dedicated Pencil & Paint Brush parameters
    public bool StandardPencilPixelSnap
    {
        get => _standardPencilPixelSnap;
        set => SetField(ref _standardPencilPixelSnap, value);
    }

    public PencilLeadHardness SketchLeadHardness
    {
        get => _sketchLeadHardness;
        set => SetField(ref _sketchLeadHardness, value);
    }

    public float SketchGrainIntensity
    {
        get => _sketchGrainIntensity;
        set => SetField(ref _sketchGrainIntensity, SafeClamp(value, 0.1f, 1.0f, _sketchGrainIntensity));
    }

    public float RibbonTaperStrength
    {
        get => _ribbonTaperStrength;
        set => SetField(ref _ribbonTaperStrength, SafeClamp(value, 0f, 1f, _ribbonTaperStrength));
    }

    public float RibbonVelocitySensitivity
    {
        get => _ribbonVelocitySensitivity;
        set => SetField(ref _ribbonVelocitySensitivity, SafeClamp(value, 0.1f, 1f, _ribbonVelocitySensitivity));
    }

    public float PaintBrushFlow
    {
        get => _paintBrushFlow;
        set => SetField(ref _paintBrushFlow, SafeClamp(value, 0.15f, 1f, _paintBrushFlow));
    }

    public float BrushNibAngleDegrees
    {
        get => _brushNibAngleDegrees;
        set => SetField(ref _brushNibAngleDegrees, SafeClamp(value, 0f, 90f, _brushNibAngleDegrees));
    }

    public float BrushSoftness
    {
        get => _brushSoftness;
        set => SetField(ref _brushSoftness, SafeClamp(value, 0.10f, 1.0f, _brushSoftness));
    }

    public float BrushTexture
    {
        get => _brushTexture;
        set => SetField(ref _brushTexture, SafeClamp(value, 0.10f, 1.0f, _brushTexture));
    }

    // Expanded Marks, Stamps & Redact properties
    public MarksPopoverTab ActiveMarksTab
    {
        get => _activeMarksTab;
        set => SetField(ref _activeMarksTab, value);
    }

    public StampCategoryMode StampMode
    {
        get => _stampMode;
        set => SetField(ref _stampMode, value);
    }

    public CounterFormat CounterFormat
    {
        get => _counterFormat;
        set => SetField(ref _counterFormat, value);
    }

    public bool CounterAutoIncrement
    {
        get => _counterAutoIncrement;
        set => SetField(ref _counterAutoIncrement, value);
    }

    public CounterContainerShape CounterContainerShape
    {
        get => _counterContainerShape;
        set => SetField(ref _counterContainerShape, value);
    }

    public StampVisualStyle StampVisualStyle
    {
        get => _stampVisualStyle;
        set => SetField(ref _stampVisualStyle, value);
    }

    public string ActiveStampText
    {
        get => _activeStampText;
        set => SetField(ref _activeStampText, string.IsNullOrWhiteSpace(value) ? "OK" : value.Trim());
    }

    public string CustomStampText
    {
        get => _customStampText;
        set => SetField(ref _customStampText, value ?? string.Empty);
    }

    public float StampDefaultTiltDegrees
    {
        get => _stampDefaultTiltDegrees;
        set => SetField(ref _stampDefaultTiltDegrees, SafeClamp(value, -45f, 45f, _stampDefaultTiltDegrees));
    }

    public float StampScale
    {
        get => _stampScale;
        set => SetField(ref _stampScale, SafeClamp(value, 0.6f, 2.2f, _stampScale));
    }

    public VectorMarkKind ActiveVectorMark
    {
        get => _activeVectorMark;
        set => SetField(ref _activeVectorMark, value);
    }

    public MarkFrameStyle MarkFrameStyle
    {
        get => _markFrameStyle;
        set => SetField(ref _markFrameStyle, value);
    }

    public float MarkScale
    {
        get => _markScale;
        set => SetField(ref _markScale, SafeClamp(value, 0.6f, 2.2f, _markScale));
    }

    public RedactMode RedactMode
    {
        get => _redactMode;
        set
        {
            if (SetField(ref _redactMode, value))
            {
                if (value == RedactMode.FreehandBrush)
                    RedactShape = RedactShapeKind.Freehand;
                else if (RedactShape == RedactShapeKind.Freehand)
                    RedactShape = RedactShapeKind.RoundedRectangle;
            }
        }
    }

    public RedactShapeKind RedactShape
    {
        get => _redactShape;
        set
        {
            if (SetField(ref _redactShape, value))
            {
                if (value == RedactShapeKind.Freehand && _redactMode != RedactMode.FreehandBrush)
                    SetField(ref _redactMode, RedactMode.FreehandBrush, nameof(RedactMode));
                else if (value != RedactShapeKind.Freehand && _redactMode == RedactMode.FreehandBrush)
                    SetField(ref _redactMode, RedactMode.Pixelate, nameof(RedactMode));
            }
        }
    }

    public float RedactStrength
    {
        get => _redactStrength;
        set => SetField(ref _redactStrength, SafeClamp(value, 4f, 40f, _redactStrength));
    }

    public float RedactCornerRadius
    {
        get => _redactCornerRadius;
        set => SetField(ref _redactCornerRadius, SafeClamp(value, 0f, 32f, _redactCornerRadius));
    }

    public bool RedactShowBorder
    {
        get => _redactShowBorder;
        set => SetField(ref _redactShowBorder, value);
    }

    public RedactSolidOverlay RedactSolidOverlay
    {
        get => _redactSolidOverlay;
        set => SetField(ref _redactSolidOverlay, value);
    }

    public bool RedactLiveCapture
    {
        get => _redactLiveCapture;
        set { if (SetField(ref _redactLiveCapture, value)) StateVisualChanged?.Invoke(); }
    }

    public RedactFreehandEffect RedactFreehandEffect
    {
        get => _redactFreehandEffect;
        set => SetField(ref _redactFreehandEffect, value);
    }

    public bool HoldToSnapEnabled
    {
        get => _holdToSnapEnabled;
        set => SetField(ref _holdToSnapEnabled, value);
    }

    public float HoldToSnapSeconds
    {
        get => _holdToSnapSeconds;
        set => SetField(ref _holdToSnapSeconds, SafeClamp(value, 0.5f, 4.0f, _holdToSnapSeconds));
    }

    // Dual Color 1 & Color 2
    public SKColor PrimaryColor
    {
        get => _primaryColor;
        set
        {
            if (SetField(ref _primaryColor, value))
            {
                OnPropertyChanged(nameof(ActiveColor));
                OnPropertyChanged(nameof(ActiveColorHex));
                PushRecentColor(value);
                StateVisualChanged?.Invoke();
            }
        }
    }

    public SKColor SecondaryColor
    {
        get => _secondaryColor;
        set
        {
            if (_isNoFill)
                IsNoFill = false;

            if (SetField(ref _secondaryColor, value))
            {
                OnPropertyChanged(nameof(ActiveColor));
                OnPropertyChanged(nameof(ActiveColorHex));
                PushRecentColor(value);
                StateVisualChanged?.Invoke();
            }
        }
    }

    public ColorSlot ActiveColorSlot
    {
        get => _activeColorSlot;
        set
        {
            if (SetField(ref _activeColorSlot, value))
            {
                OnPropertyChanged(nameof(ActiveColor));
                OnPropertyChanged(nameof(ActiveColorHex));
                StateVisualChanged?.Invoke();
            }
        }
    }

    public SKColor ActiveColor
    {
        get => _activeColorSlot == ColorSlot.Primary ? _primaryColor : _secondaryColor;
        set
        {
            if (_activeColorSlot == ColorSlot.Primary) PrimaryColor = value;
            else SecondaryColor = value;
        }
    }

    public string ActiveColorHex => ColorPaletteData.ToHex(ActiveColor);

    public void SwapColors()
    {
        (_primaryColor, _secondaryColor) = (_secondaryColor, _primaryColor);
        OnPropertyChanged(nameof(PrimaryColor));
        OnPropertyChanged(nameof(SecondaryColor));
        OnPropertyChanged(nameof(ActiveColor));
        OnPropertyChanged(nameof(ActiveColorHex));
        StateVisualChanged?.Invoke();
    }

    /// <summary>
    /// Updates ActiveColor live during continuous HSV dragging without flooding RecentColors.
    /// Call PushRecentColor(col) once on mouse-up to commit to the Recent Colors strip.
    /// </summary>
    public void SetActiveColorLive(SKColor color)
    {
        if (_activeColorSlot == ColorSlot.Primary)
        {
            if (SetField(ref _primaryColor, color, nameof(PrimaryColor)))
            {
                OnPropertyChanged(nameof(ActiveColor));
                OnPropertyChanged(nameof(ActiveColorHex));
                StateVisualChanged?.Invoke();
            }
        }
        else
        {
            if (_isNoFill)
                IsNoFill = false;

            if (SetField(ref _secondaryColor, color, nameof(SecondaryColor)))
            {
                OnPropertyChanged(nameof(ActiveColor));
                OnPropertyChanged(nameof(ActiveColorHex));
                StateVisualChanged?.Invoke();
            }
        }
    }

    public bool IsNoFill
    {
        get => _isNoFill;
        set
        {
            bool wasNoFill = _isNoFill;
            if (SetField(ref _isNoFill, value))
            {
                if (value)
                {
                    if (_shapeFillStyle != ShapeFillStyle.NoFill)
                        _lastNonEmptyShapeFillStyle = _shapeFillStyle;
                    if (_textBackgroundOpacity > 0.01f)
                        _lastNonZeroTextBgOpacity = _textBackgroundOpacity;

                    _shapeFillStyle = ShapeFillStyle.NoFill;
                    OnPropertyChanged(nameof(ShapeFillStyle));
                    _textBackgroundOpacity = 0f;
                    OnPropertyChanged(nameof(TextBackgroundOpacity));
                }
                else if (wasNoFill)
                {
                    if (_shapeFillStyle == ShapeFillStyle.NoFill)
                    {
                        _shapeFillStyle = _lastNonEmptyShapeFillStyle == ShapeFillStyle.NoFill
                            ? ShapeFillStyle.SolidFill
                            : _lastNonEmptyShapeFillStyle;
                        OnPropertyChanged(nameof(ShapeFillStyle));
                    }
                    if (_textBackgroundOpacity <= 0.01f)
                    {
                        _textBackgroundOpacity = _lastNonZeroTextBgOpacity > 0.05f ? _lastNonZeroTextBgOpacity : 0.88f;
                        OnPropertyChanged(nameof(TextBackgroundOpacity));
                    }
                }
                StateVisualChanged?.Invoke();
            }
        }
    }

    public void PushRecentColor(SKColor color)
    {
        var opaque = color.WithAlpha(255);
        _recentColors.RemoveAll(c => c.Red == opaque.Red && c.Green == opaque.Green && c.Blue == opaque.Blue);
        _recentColors.Insert(0, opaque);
        if (_recentColors.Count > 10)
            _recentColors.RemoveRange(10, _recentColors.Count - 10);
        RecentColorsChanged?.Invoke();
    }

    public void ResetColorToDefault()
    {
        StrokeOpacity = 1.0f;
        PrimaryColor = ColorPaletteData.DefaultColor.Color;
        _secondaryColor = new SKColor(0x00, 0xD8, 0xFF);
        OnPropertyChanged(nameof(SecondaryColor));
        IsNoFill = true;
        ActiveColorSlot = ColorSlot.Primary;
    }

    public void SetColorsWithoutRecentPush(SKColor primary, SKColor secondary, bool isNoFill)
    {
        _primaryColor = primary;
        _secondaryColor = secondary;
        OnPropertyChanged(nameof(PrimaryColor));
        OnPropertyChanged(nameof(SecondaryColor));
        OnPropertyChanged(nameof(ActiveColor));
        OnPropertyChanged(nameof(ActiveColorHex));
        IsNoFill = isNoFill;
    }

    // Shape settings
    public ShapeOutlineStyle ShapeOutlineStyle
    {
        get => _shapeOutlineStyle;
        set
        {
            if (SetField(ref _shapeOutlineStyle, value))
                StateVisualChanged?.Invoke();
        }
    }

    public ShapeFillStyle ShapeFillStyle
    {
        get => _shapeFillStyle;
        set
        {
            if (value != ShapeFillStyle.NoFill)
                _lastNonEmptyShapeFillStyle = value;

            if (SetField(ref _shapeFillStyle, value))
            {
                _isNoFill = value == ShapeFillStyle.NoFill;
                OnPropertyChanged(nameof(IsNoFill));
                if (!_isNoFill && _textBackgroundOpacity <= 0.01f)
                {
                    _textBackgroundOpacity = _lastNonZeroTextBgOpacity > 0.05f ? _lastNonZeroTextBgOpacity : 0.88f;
                    OnPropertyChanged(nameof(TextBackgroundOpacity));
                }
                StateVisualChanged?.Invoke();
            }
        }
    }

    // Typography Studio properties
    public TextStylePreset TextPreset
    {
        get => _textPreset;
        set
        {
            if (SetField(ref _textPreset, value))
                StateVisualChanged?.Invoke();
        }
    }

    public void ApplyTextPreset(TextStylePreset preset)
    {
        bool hadPresetOverrideFont = _textFontFamily is "Impact" or "Cascadia Code";
        if (hadPresetOverrideFont && preset is not (TextStylePreset.Keycap or TextStylePreset.CodeSnippet or TextStylePreset.BoldVideoTitle))
            _textFontFamily = "Segoe UI";

        if (_textPreset == TextStylePreset.BoldVideoTitle && preset != TextStylePreset.BoldVideoTitle && Math.Abs(_textFontSize - 42f) < 0.01f)
            _textFontSize = 22f;

        _textPreset = preset;
        switch (preset)
        {
            case TextStylePreset.Plain:
                _textBold = true;
                _textOutlineEnabled = false;
                _textDropShadow = false;
                _textBackgroundOpacity = 0f;
                _textCornerRadius = 0f;
                _textLetterSpacing = 0f;
                _textCase = TextCaseMode.Normal;
                break;
            case TextStylePreset.DarkGlassPill:
                _textBold = true;
                _textOutlineEnabled = false;
                _textDropShadow = true;
                _textBackgroundOpacity = 0.88f;
                _textCornerRadius = 9f;
                _textLetterSpacing = 0f;
                _textCase = TextCaseMode.Normal;
                break;
            case TextStylePreset.VividBadge:
                _textBold = true;
                _textOutlineEnabled = false;
                _textDropShadow = true;
                _textBackgroundOpacity = 1.0f;
                _textCornerRadius = 10f;
                _textLetterSpacing = 0.3f;
                _textCase = TextCaseMode.Normal;
                break;
            case TextStylePreset.StickyNote:
                _textBold = false;
                _textOutlineEnabled = false;
                _textDropShadow = true;
                _textBackgroundOpacity = 0.96f;
                _textCornerRadius = 4f;
                _textLetterSpacing = 0f;
                _textCase = TextCaseMode.Normal;
                break;
            case TextStylePreset.Keycap:
                _textFontFamily = "Cascadia Code";
                _textBold = true;
                _textOutlineEnabled = false;
                _textDropShadow = true;
                _textBackgroundOpacity = 0.96f;
                _textCornerRadius = 7f;
                _textLetterSpacing = 0.5f;
                _textCase = TextCaseMode.Normal;
                break;
            case TextStylePreset.BoldVideoTitle:
                _textFontFamily = "Impact";
                _textFontSize = Math.Max(_textFontSize, 42f);
                _textBold = true;
                _textOutlineEnabled = true;
                _textOutlineWidth = 4.5f;
                _textDropShadow = true;
                _textBackgroundOpacity = 0f;
                _textCornerRadius = 0f;
                _textLetterSpacing = 1.2f;
                _textCase = TextCaseMode.AllCaps;
                break;
            case TextStylePreset.NeonGlow:
                _textBold = true;
                _textOutlineEnabled = false;
                _textDropShadow = true;
                _textBackgroundOpacity = 0f;
                _textCornerRadius = 0f;
                _textLetterSpacing = 1.5f;
                _textCase = TextCaseMode.AllCaps;
                break;
            case TextStylePreset.CodeSnippet:
                _textFontFamily = "Cascadia Code";
                _textBold = false;
                _textOutlineEnabled = false;
                _textDropShadow = true;
                _textBackgroundOpacity = 0.94f;
                _textCornerRadius = 8f;
                _textLetterSpacing = 0f;
                _textCase = TextCaseMode.Normal;
                break;
            case TextStylePreset.MarkerHighlight:
                _textBold = true;
                _textOutlineEnabled = false;
                _textDropShadow = false;
                _textBackgroundOpacity = 0.42f;
                _textCornerRadius = 4f;
                _textLetterSpacing = 0f;
                _textCase = TextCaseMode.Normal;
                break;
            case TextStylePreset.SpeechPointer:
                _textBold = true;
                _textOutlineEnabled = false;
                _textDropShadow = true;
                _textBackgroundOpacity = 0.92f;
                _textCornerRadius = 11f;
                _textLetterSpacing = 0f;
                _textCase = TextCaseMode.Normal;
                break;
            case TextStylePreset.BannerHeader:
                _textBold = true;
                _textOutlineEnabled = false;
                _textDropShadow = true;
                _textBackgroundOpacity = 0.95f;
                _textCornerRadius = 4f;
                _textLetterSpacing = 1.6f;
                _textCase = TextCaseMode.AllCaps;
                break;
            case TextStylePreset.WatermarkStamp:
                _textBold = true;
                _textOutlineEnabled = false;
                _textDropShadow = false;
                _textBackgroundOpacity = 0f;
                _textCornerRadius = 0f;
                _textLetterSpacing = 4.5f;
                _textCase = TextCaseMode.AllCaps;
                break;
        }

        if (_textBackgroundOpacity > 0.01f)
            _lastNonZeroTextBgOpacity = _textBackgroundOpacity;

        OnPropertyChanged(nameof(TextPreset));
        OnPropertyChanged(nameof(TextFontFamily));
        OnPropertyChanged(nameof(TextFontSize));
        OnPropertyChanged(nameof(TextBold));
        OnPropertyChanged(nameof(TextOutlineEnabled));
        OnPropertyChanged(nameof(TextOutlineWidth));
        OnPropertyChanged(nameof(TextDropShadow));
        OnPropertyChanged(nameof(TextBackgroundOpacity));
        OnPropertyChanged(nameof(TextCornerRadius));
        OnPropertyChanged(nameof(TextLetterSpacing));
        OnPropertyChanged(nameof(TextCase));
        StateVisualChanged?.Invoke();
    }

    public string TextFontFamily
    {
        get => _textFontFamily;
        set
        {
            if (SetField(ref _textFontFamily, string.IsNullOrWhiteSpace(value) ? "Segoe UI" : value))
                StateVisualChanged?.Invoke();
        }
    }

    public float TextFontSize
    {
        get => _textFontSize;
        set
        {
            float clamped = SafeClamp(value, 8f, 160f, _textFontSize);
            if (SetField(ref _textFontSize, clamped))
                StateVisualChanged?.Invoke();
        }
    }

    public bool TextBold
    {
        get => _textBold;
        set { if (SetField(ref _textBold, value)) StateVisualChanged?.Invoke(); }
    }

    public bool TextItalic
    {
        get => _textItalic;
        set { if (SetField(ref _textItalic, value)) StateVisualChanged?.Invoke(); }
    }

    public bool TextUnderline
    {
        get => _textUnderline;
        set { if (SetField(ref _textUnderline, value)) StateVisualChanged?.Invoke(); }
    }

    public bool TextStrikethrough
    {
        get => _textStrikethrough;
        set { if (SetField(ref _textStrikethrough, value)) StateVisualChanged?.Invoke(); }
    }

    public TextCaseMode TextCase
    {
        get => _textCase;
        set { if (SetField(ref _textCase, value)) StateVisualChanged?.Invoke(); }
    }

    public TextAlignMode TextAlign
    {
        get => _textAlign;
        set { if (SetField(ref _textAlign, value)) StateVisualChanged?.Invoke(); }
    }

    public bool TextOutlineEnabled
    {
        get => _textOutlineEnabled;
        set { if (SetField(ref _textOutlineEnabled, value)) StateVisualChanged?.Invoke(); }
    }

    public float TextOutlineWidth
    {
        get => _textOutlineWidth;
        set { if (SetField(ref _textOutlineWidth, SafeClamp(value, 0.5f, 12f, _textOutlineWidth))) StateVisualChanged?.Invoke(); }
    }

    public bool TextDropShadow
    {
        get => _textDropShadow;
        set { if (SetField(ref _textDropShadow, value)) StateVisualChanged?.Invoke(); }
    }

    public float TextLetterSpacing
    {
        get => _textLetterSpacing;
        set { if (SetField(ref _textLetterSpacing, SafeClamp(value, 0f, 14f, _textLetterSpacing))) StateVisualChanged?.Invoke(); }
    }

    public float TextLineHeight
    {
        get => _textLineHeight;
        set { if (SetField(ref _textLineHeight, SafeClamp(value, 1.0f, 2.2f, _textLineHeight))) StateVisualChanged?.Invoke(); }
    }

    public float TextBackgroundOpacity
    {
        get => _textBackgroundOpacity;
        set
        {
            float clamped = SafeClamp(value, 0f, 1f, _textBackgroundOpacity);
            if (clamped > 0.01f)
                _lastNonZeroTextBgOpacity = clamped;
            if (SetField(ref _textBackgroundOpacity, clamped))
                StateVisualChanged?.Invoke();
        }
    }

    public float TextCornerRadius
    {
        get => _textCornerRadius;
        set { if (SetField(ref _textCornerRadius, SafeClamp(value, 0f, 24f, _textCornerRadius))) StateVisualChanged?.Invoke(); }
    }

    // Presentation & Overlays
    public bool IsSpotlightActive
    {
        get => _isSpotlightActive;
        set
        {
            if (SetField(ref _isSpotlightActive, value))
            {
                OnPropertyChanged(nameof(IsOverlayInteractive));
                StateVisualChanged?.Invoke();
            }
        }
    }

    public float SpotlightRadius
    {
        get => _spotlightRadius;
        set { if (SetField(ref _spotlightRadius, SafeClamp(value, 60f, 520f, _spotlightRadius))) StateVisualChanged?.Invoke(); }
    }

    public bool IsZoomActive
    {
        get => _isZoomActive;
        set
        {
            if (SetField(ref _isZoomActive, value))
            {
                OnPropertyChanged(nameof(IsOverlayInteractive));
                StateVisualChanged?.Invoke();
            }
        }
    }

    public float ZoomFactor
    {
        get => _zoomFactor;
        set { if (SetField(ref _zoomFactor, SafeClamp(value, 2.0f, 4.0f, _zoomFactor))) StateVisualChanged?.Invoke(); }
    }

    public CanvasBackdropMode BackdropMode
    {
        get => _backdropMode;
        set
        {
            if (SetField(ref _backdropMode, value))
            {
                OnPropertyChanged(nameof(IsOverlayInteractive));
                StateVisualChanged?.Invoke();
            }
        }
    }

    public bool IsWindowPinEnabled
    {
        get => _isWindowPinEnabled;
        set { if (SetField(ref _isWindowPinEnabled, value)) StateVisualChanged?.Invoke(); }
    }

    public bool IsObsStealthEnabled
    {
        get => _isObsStealthEnabled;
        set => SetField(ref _isObsStealthEnabled, value);
    }

    public bool IsLightTheme
    {
        get => _isLightTheme;
        set { if (SetField(ref _isLightTheme, value)) StateVisualChanged?.Invoke(); }
    }

    public bool UseSystemAccentColor
    {
        get => _useSystemAccentColor;
        set { if (SetField(ref _useSystemAccentColor, value)) StateVisualChanged?.Invoke(); }
    }

    public ArrowheadStyle ArrowheadStyle
    {
        get => _arrowheadStyle;
        set => SetField(ref _arrowheadStyle, value);
    }

    private bool _smoothAnimationsEnabled = true;
    public bool SmoothAnimationsEnabled
    {
        get => _smoothAnimationsEnabled;
        set => SetField(ref _smoothAnimationsEnabled, value);
    }

    private string _languageCode = "en";
    public string LanguageCode
    {
        get => _languageCode;
        set => SetField(ref _languageCode, string.Equals(value, "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en");
    }

    public string PinnedWindowLabel
    {
        get => _pinnedWindowLabel;
        set => SetField(ref _pinnedWindowLabel, value ?? string.Empty);
    }

    public IntPtr PinnedWindowHandle
    {
        get => _pinnedWindowHandle;
        set => SetField(ref _pinnedWindowHandle, value);
    }

    public int NextStepNumber
    {
        get => _nextStepNumber;
        set => SetField(ref _nextStepNumber, Math.Max(1, value));
    }

    public bool CanUndo
    {
        get => _canUndo;
        set => SetField(ref _canUndo, value);
    }

    public bool CanRedo
    {
        get => _canRedo;
        set => SetField(ref _canRedo, value);
    }

    public bool HasSelection
    {
        get => _hasSelection;
        set => SetField(ref _hasSelection, value);
    }

    public bool IsSelectedItemText
    {
        get => _isSelectedItemText;
        set => SetField(ref _isSelectedItemText, value);
    }

    public bool IsToolbarVertical
    {
        get => _isToolbarVertical;
        set => SetField(ref _isToolbarVertical, value);
    }

    public bool IsGamingSafeModeEnabled
    {
        get => _isGamingSafeModeEnabled;
        set { if (SetField(ref _isGamingSafeModeEnabled, value)) StateVisualChanged?.Invoke(); }
    }

    public bool IsCompactDockEnabled
    {
        get => _isCompactDockEnabled;
        set { if (SetField(ref _isCompactDockEnabled, value)) StateVisualChanged?.Invoke(); }
    }

    public bool IsDrawingsHidden
    {
        get => _isDrawingsHidden;
        set { if (SetField(ref _isDrawingsHidden, value)) StateVisualChanged?.Invoke(); }
    }

    public string? SelectedCustomStampId
    {
        get => _selectedCustomStampId;
        set => SetField(ref _selectedCustomStampId, value);
    }

    public double SettingsScrollOffset { get; set; }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
