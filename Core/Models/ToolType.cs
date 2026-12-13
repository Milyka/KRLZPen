namespace KRLZPen.Core.Models;

public enum BrushKind
{
    // Top Section: 3 Distinct Pencils (separate options from Paint Brushes)
    StandardPencil,
    SketchPencil,
    RibbonPencil,

    // Lower Section: 7 Artistic Paint Brushes
    CalligraphyBrush,
    CalligraphyPen,
    Airbrush,
    OilBrush,
    Crayon,
    Marker,
    WatercolorBrush
}

public enum PencilLeadHardness
{
    H2 = 0, // 2H: light/fine
    HB = 1, // HB: balanced
    B2 = 2, // 2B: soft/dark
    B6 = 3  // 6B: bold/grainy
}

public enum ToolType
{
    Select,

    // Pencils & Paint Brushes (active kind selected via AppState.ActiveBrush)
    Brush,

    // Two-Mode Eraser
    ObjectEraser,
    AreaEraser,

    // --- SHAPES: Lines & Connectors (10) ---
    Line,
    DashedLine,
    CurvedLine,
    ElbowConnector,
    Arrow,
    DoubleArrow,
    CurvedArrow,
    ElbowArrow,
    DimensionLine,
    BraceBracketLine,

    // --- SHAPES: Basic & Polygons (14) ---
    Rectangle,
    RoundedRectangle,
    SnippedCornerRect,
    Ellipse,
    Triangle,
    RightTriangle,
    InvertedTriangle,
    Diamond,
    Parallelogram,
    Trapezoid,
    Pentagon,
    Hexagon,
    Heptagon,
    Octagon,

    // --- SHAPES: Block & UI Arrows (10) ---
    BlockArrowRight,
    BlockArrowLeft,
    BlockArrowUp,
    BlockArrowDown,
    BlockArrowLeftRight,
    BlockArrowUpDown,
    QuadArrow,
    UTurnArrow,
    BentRightArrow,
    ChevronArrow,

    // --- SHAPES: Flowchart & Technical Diagrams (12) ---
    FlowProcess,
    FlowDecision,
    FlowTerminator,
    FlowDocument,
    FlowMultiDocument,
    FlowDatabase,
    FlowInputOutput,
    FlowPredefinedProcess,
    FlowPreparation,
    FlowManualInput,
    FlowDelay,
    FlowLoopNode,

    // --- SHAPES: Stars, Badges & Banners (10) ---
    Star4,
    Star5,
    Star6,
    Star8,
    Burst12,
    ShieldCrest,
    RibbonBanner,
    BookmarkTag,
    PlusCross,
    RingDonut,

    // --- SHAPES: Callouts & Symbols (12) ---
    SpeechBubbleRect,
    SpeechBubbleRounded,
    SpeechBubbleOval,
    ThoughtBubbleCloud,
    PointerTagCallout,
    Heart,
    LightningBolt,
    Sun,
    MoonCrescent,
    CheckBadge,
    WarningTriangle,
    InfoPinMarker,

    // Marks & Stamps
    Stamp,
    CustomStamp,
    Checkmark,
    Cross,
    Question,
    Exclamation,
    StarPin,
    BlurRedact,

    // Text
    Text,

    // Presentation / Utility
    Laser,
    RegionScreenshot,
    Eyedropper
}

public enum ShapeCategory
{
    All,
    Lines,
    Basic,
    Arrows,
    Flowchart,
    Stars,
    Callouts
}

public enum ShapeOutlineStyle
{
    Solid,
    Dashed,
    Dotted,
    NoOutline
}

public enum ShapeFillStyle
{
    NoFill,
    SolidFill,
    SemiTransparentFill
}

public enum ArrowheadStyle
{
    OpenChevron,
    FilledTriangle,
    SharpBarb
}

public enum MarksPopoverTab
{
    Stamps,
    Marks,
    Redact
}

public enum StampCategoryMode
{
    Counter,
    TextStamp
}

public enum CounterFormat
{
    Numbers,
    Letters,
    Roman
}

public enum CounterContainerShape
{
    Circle,
    RoundedSquare,
    Diamond,
    Hexagon,
    RingOutline,
    Plain
}

public enum StampVisualStyle
{
    SolidBadge,
    OutlineRubber,
    TintedFrosted,
    Minimal
}

/// <summary>
/// 24 crisp monochrome vector marks (8 Review & Status, 8 Focus & Callouts, 8 Dev/Gaming/Teaching).
/// </summary>
public enum VectorMarkKind
{
    // Review & Status (8)
    Checkmark,
    Cross,
    Plus,
    Minus,
    Question,
    Exclamation,
    Info,
    WarningTriangle,

    // Focus & Callouts (8)
    Target,
    MapPin,
    Flag,
    Bookmark,
    Star,
    Heart,
    Lightning,
    Eye,

    // Dev, Gaming & Teaching (8)
    Bug,
    Lock,
    Unlock,
    Key,
    Crown,
    ThumbsUp,
    ThumbsDown,
    Clock
}

public enum MarkFrameStyle
{
    IconOnly,
    SolidCircle,
    OutlineCircle,
    RoundedBadge
}

public enum RedactMode
{
    Pixelate,
    FrostedBlur,
    SolidBar,
    FreehandBrush
}

public enum RedactShapeKind
{
    Rectangle,
    RoundedRectangle,
    Ellipse,
    Freehand
}

public enum RedactSolidOverlay
{
    None,
    Striped,
    RedactedLabel
}

public enum RedactFreehandEffect
{
    Pixelate,
    FrostedBlur
}

public enum ColorSlot
{
    Primary = 1,
    Secondary = 2
}

public enum TransformMode
{
    Move,
    Rotate,
    Scale
}

public enum TextStylePreset
{
    Plain,
    DarkGlassPill,
    VividBadge,
    StickyNote,
    Keycap,
    BoldVideoTitle,
    NeonGlow,
    CodeSnippet,
    MarkerHighlight,
    SpeechPointer,
    BannerHeader,
    WatermarkStamp
}

public enum TextCaseMode
{
    Normal,
    AllCaps,
    TitleCase
}

public enum TextAlignMode
{
    Left,
    Center,
    Right
}

public enum CanvasBackdropMode
{
    Transparent,
    Whiteboard,
    Blackboard
}

public static class ToolTypeExtensions
{
    public static bool IsPencil(this BrushKind kind) => kind is
        BrushKind.StandardPencil or BrushKind.SketchPencil or BrushKind.RibbonPencil;

    public static bool IsInkTool(this ToolType tool) => tool == ToolType.Brush;

    public static bool IsEraserTool(this ToolType tool) => tool is
        ToolType.ObjectEraser or ToolType.AreaEraser;

    public static bool IsLineBasedShape(this ToolType tool) => tool is
        ToolType.Line or ToolType.DashedLine or ToolType.CurvedLine or ToolType.ElbowConnector or
        ToolType.Arrow or ToolType.DoubleArrow or ToolType.CurvedArrow or ToolType.ElbowArrow or
        ToolType.DimensionLine or ToolType.BraceBracketLine;

    public static bool IsGeometricShape(this ToolType tool) =>
        tool >= ToolType.Rectangle && tool <= ToolType.InfoPinMarker;

    public static bool IsShapeTool(this ToolType tool) =>
        tool.IsLineBasedShape() || tool.IsGeometricShape() || tool == ToolType.CustomStamp;

    public static bool IsMarkTool(this ToolType tool) => tool is
        ToolType.Stamp or ToolType.Checkmark or ToolType.Cross or
        ToolType.Question or ToolType.Exclamation or ToolType.StarPin or
        ToolType.BlurRedact;

    public static bool IsPresentationTool(this ToolType tool) => tool is
        ToolType.Laser or ToolType.RegionScreenshot;

    public static string GetBrushDisplayName(this BrushKind kind) => kind switch
    {
        BrushKind.StandardPencil => "Standard Pencil",
        BrushKind.SketchPencil => "Sketch / Graphite",
        BrushKind.RibbonPencil => "Ribbon / Tapered",
        BrushKind.CalligraphyBrush => "Calligraphy Brush",
        BrushKind.CalligraphyPen => "Calligraphy Pen",
        BrushKind.Airbrush => "Airbrush",
        BrushKind.OilBrush => "Oil Brush",
        BrushKind.Crayon => "Crayon",
        BrushKind.Marker => "Marker",
        BrushKind.WatercolorBrush => "Watercolor Brush",
        _ => "Pencil"
    };

    public static string GetLeadLabel(this PencilLeadHardness h) => h switch
    {
        PencilLeadHardness.H2 => "2H",
        PencilLeadHardness.HB => "HB",
        PencilLeadHardness.B2 => "2B",
        PencilLeadHardness.B6 => "6B",
        _ => "HB"
    };

    public static string GetPresetName(this TextStylePreset preset) => preset switch
    {
        TextStylePreset.Plain => "Clean Plain",
        TextStylePreset.DarkGlassPill => "Dark Glass Pill",
        TextStylePreset.VividBadge => "Vivid Badge",
        TextStylePreset.StickyNote => "Sticky Note",
        TextStylePreset.Keycap => "Keycap",
        TextStylePreset.BoldVideoTitle => "Video Title",
        TextStylePreset.NeonGlow => "Neon Glow",
        TextStylePreset.CodeSnippet => "Code Snippet",
        TextStylePreset.MarkerHighlight => "Marker Bar",
        TextStylePreset.SpeechPointer => "Speech Pointer",
        TextStylePreset.BannerHeader => "Banner Bar",
        TextStylePreset.WatermarkStamp => "Watermark",
        _ => "Dark Glass Pill"
    };
}
