using System.Globalization;
using KRLZPen.Core.Interop;
using KRLZPen.Rendering;
using SkiaSharp;

namespace KRLZPen.Core.Models;

public struct StrokeSample
{
    public float X;
    public float Y;
    public float Radius;

    public StrokeSample(float x, float y, float radius)
    {
        X = x;
        Y = y;
        Radius = radius;
    }
}

public readonly record struct LaserSample(float X, float Y, double TimestampSeconds);

public enum LineShapeKind
{
    Line,
    DashedLine,
    CurvedLine,
    ElbowConnector,
    Arrow,
    DoubleArrow,
    CurvedArrow,
    ElbowArrow,
    DimensionLine,
    BraceBracketLine
}

public enum GeometricShapeKind
{
    // Basic & Polygons (14)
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

    // Block & UI Arrows (10)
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

    // Flowchart & Technical Diagrams (12)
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

    // Stars, Badges & Banners (10)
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

    // Callouts & Symbols (12)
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
    InfoPinMarker
}

public enum MarkKind
{
    StepStamp,
    Checkmark,
    Cross,
    Question,
    Exclamation,
    StarPin
}

public abstract class CanvasItem : IDisposable
{
    public Guid Id { get; } = Guid.NewGuid();
    public SKColor Color { get; set; }
    public SKColor FillColor { get; set; } = new(0x00, 0xD8, 0xFF);
    public float StrokeWidth { get; set; }
    public byte Opacity { get; set; } = 255;

    public double RotationDegrees { get; set; }
    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }

    public SKColor EffectiveColor => Color.WithAlpha(Opacity);

    public abstract SKRect GetBounds();
    public abstract void Translate(float dx, float dy);
    public abstract void ResizeToBounds(SKRect originalBounds, SKRect targetBounds);
    public abstract object CaptureSnapshot();
    public abstract void RestoreSnapshot(object snapshot);
    public virtual void InvalidateGeometry() { }
    public virtual void Dispose() { }

    public SKPoint GetCenter()
    {
        var b = GetBounds();
        return new SKPoint(b.MidX, b.MidY);
    }

    public SKPoint WorldToLocal(SKPoint worldPt, bool includeFlip = true) =>
        WorldToLocalAboutCenter(worldPt, GetCenter(), includeFlip);

    public SKPoint WorldToLocalAboutCenter(SKPoint worldPt, SKPoint center, bool includeFlip = true)
    {
        if (Math.Abs(RotationDegrees) < 1e-4 && (!includeFlip || (!FlipHorizontal && !FlipVertical)))
            return worldPt;

        float dx = worldPt.X - center.X;
        float dy = worldPt.Y - center.Y;

        if (Math.Abs(RotationDegrees) >= 1e-4)
        {
            double rad = -RotationDegrees * Math.PI / 180.0;
            float cos = (float)Math.Cos(rad);
            float sin = (float)Math.Sin(rad);
            float rx = dx * cos - dy * sin;
            float ry = dx * sin + dy * cos;
            dx = rx;
            dy = ry;
        }

        if (includeFlip)
        {
            if (FlipHorizontal) dx = -dx;
            if (FlipVertical) dy = -dy;
        }

        return new SKPoint(center.X + dx, center.Y + dy);
    }

    public SKPoint LocalToWorld(SKPoint localPt, bool includeFlip = false) =>
        LocalToWorldAboutCenter(localPt, GetCenter(), includeFlip);

    public SKPoint LocalToWorldAboutCenter(SKPoint localPt, SKPoint center, bool includeFlip = false)
    {
        if (Math.Abs(RotationDegrees) < 1e-4 && (!includeFlip || (!FlipHorizontal && !FlipVertical)))
            return localPt;

        float dx = localPt.X - center.X;
        float dy = localPt.Y - center.Y;

        if (includeFlip)
        {
            if (FlipHorizontal) dx = -dx;
            if (FlipVertical) dy = -dy;
        }

        if (Math.Abs(RotationDegrees) >= 1e-4)
        {
            double rad = RotationDegrees * Math.PI / 180.0;
            float cos = (float)Math.Cos(rad);
            float sin = (float)Math.Sin(rad);
            float rx = dx * cos - dy * sin;
            float ry = dx * sin + dy * cos;
            dx = rx;
            dy = ry;
        }

        return new SKPoint(center.X + dx, center.Y + dy);
    }
}

public sealed class FreehandStrokeItem : CanvasItem
{
    private SKPath? _cachedPath;
    private SKRect _cachedBounds = SKRect.Empty;
    private bool _boundsDirty = true;

    public BrushKind Brush { get; set; } = BrushKind.StandardPencil;
    public bool PixelSnap { get; set; }
    public PencilLeadHardness LeadHardness { get; set; } = PencilLeadHardness.HB;
    public float GrainIntensity { get; set; } = 0.55f;
    public float Flow { get; set; } = 0.85f;
    public float NibAngleDegrees { get; set; } = 45f;
    public float Softness { get; set; } = 0.65f;
    public float Texture { get; set; } = 0.65f;
    public List<StrokeSample> Samples { get; } = [];

    public SKPath? CachedRibbonPath
    {
        get => _cachedPath;
        set
        {
            if (!ReferenceEquals(_cachedPath, value))
            {
                _cachedPath?.Dispose();
                _cachedPath = value;
            }
        }
    }

    public override void InvalidateGeometry()
    {
        CachedRibbonPath = null;
        _boundsDirty = true;
    }

    public override void Dispose()
    {
        CachedRibbonPath = null;
    }

    public override SKRect GetBounds()
    {
        if (!_boundsDirty)
            return _cachedBounds;

        if (Samples.Count == 0)
        {
            _cachedBounds = SKRect.Empty;
            _boundsDirty = false;
            return _cachedBounds;
        }

        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;

        foreach (var s in Samples)
        {
            float pad = Math.Max(s.Radius, StrokeWidth * 0.5f);
            if (s.X - pad < minX) minX = s.X - pad;
            if (s.Y - pad < minY) minY = s.Y - pad;
            if (s.X + pad > maxX) maxX = s.X + pad;
            if (s.Y + pad > maxY) maxY = s.Y + pad;
        }

        _cachedBounds = new SKRect(minX, minY, maxX, maxY);
        _boundsDirty = false;
        return _cachedBounds;
    }

    public override void Translate(float dx, float dy)
    {
        for (int i = 0; i < Samples.Count; i++)
        {
            var s = Samples[i];
            Samples[i] = new StrokeSample(s.X + dx, s.Y + dy, s.Radius);
        }
        if (_cachedPath is not null)
            _cachedPath.Offset(dx, dy);
        if (!_boundsDirty)
            _cachedBounds.Offset(dx, dy);
    }

    public override void ResizeToBounds(SKRect originalBounds, SKRect targetBounds)
    {
        float origW = Math.Max(originalBounds.Width, 1f);
        float origH = Math.Max(originalBounds.Height, 1f);
        float scaleX = targetBounds.Width / origW;
        float scaleY = targetBounds.Height / origH;
        float radiusScale = Math.Clamp((Math.Abs(scaleX) + Math.Abs(scaleY)) * 0.5f, 0.2f, 5f);
        StrokeWidth = Math.Clamp(StrokeWidth * radiusScale, 1f, 60f);

        for (int i = 0; i < Samples.Count; i++)
        {
            var s = Samples[i];
            float nx = targetBounds.Left + (s.X - originalBounds.Left) * scaleX;
            float ny = targetBounds.Top + (s.Y - originalBounds.Top) * scaleY;
            Samples[i] = new StrokeSample(nx, ny, Math.Max(0.25f, s.Radius * radiusScale));
        }
        InvalidateGeometry();
    }

    public void RescaleThickness(float newBaseStrokeWidth)
    {
        float ratio = StrokeWidth > 0.1f ? newBaseStrokeWidth / StrokeWidth : 1f;
        StrokeWidth = Math.Clamp(newBaseStrokeWidth, 1f, 60f);
        for (int i = 0; i < Samples.Count; i++)
        {
            var s = Samples[i];
            Samples[i] = new StrokeSample(s.X, s.Y, Math.Max(0.25f, s.Radius * ratio));
        }
        InvalidateGeometry();
    }

    public override object CaptureSnapshot() =>
        new FreehandSnapshot(Color, FillColor, StrokeWidth, Opacity, RotationDegrees, FlipHorizontal, FlipVertical, Brush, PixelSnap, LeadHardness, GrainIntensity, Flow, NibAngleDegrees, Softness, Texture, [.. Samples]);

    public override void RestoreSnapshot(object snapshot)
    {
        var snap = (FreehandSnapshot)snapshot;
        Color = snap.Color;
        FillColor = snap.FillColor;
        StrokeWidth = snap.StrokeWidth;
        Opacity = snap.Opacity;
        RotationDegrees = snap.RotationDegrees;
        FlipHorizontal = snap.FlipHorizontal;
        FlipVertical = snap.FlipVertical;
        Brush = snap.Brush;
        PixelSnap = snap.PixelSnap;
        LeadHardness = snap.LeadHardness;
        GrainIntensity = snap.GrainIntensity;
        Flow = snap.Flow;
        NibAngleDegrees = snap.NibAngleDegrees;
        Softness = snap.Softness;
        Texture = snap.Texture;
        Samples.Clear();
        Samples.AddRange(snap.Samples);
        InvalidateGeometry();
    }

    private sealed record FreehandSnapshot(
        SKColor Color,
        SKColor FillColor,
        float StrokeWidth,
        byte Opacity,
        double RotationDegrees,
        bool FlipHorizontal,
        bool FlipVertical,
        BrushKind Brush,
        bool PixelSnap,
        PencilLeadHardness LeadHardness,
        float GrainIntensity,
        float Flow,
        float NibAngleDegrees,
        float Softness,
        float Texture,
        List<StrokeSample> Samples);
}

public sealed class LineShapeItem : CanvasItem
{
    public LineShapeKind Kind { get; set; } = LineShapeKind.Arrow;
    public ShapeOutlineStyle OutlineStyle { get; set; } = ShapeOutlineStyle.Solid;
    public ArrowheadStyle ArrowheadStyle { get; set; } = ArrowheadStyle.OpenChevron;
    public SKPoint Start { get; set; }
    public SKPoint End { get; set; }
    public SKPoint? ControlPoint { get; set; }

    public bool UsesControlPoint => Kind is LineShapeKind.CurvedLine or LineShapeKind.CurvedArrow;

    public SKPoint GetEffectiveControlPoint()
    {
        if (ControlPoint.HasValue)
            return ControlPoint.Value;

        float mx = (Start.X + End.X) * 0.5f;
        float my = (Start.Y + End.Y) * 0.5f;
        float dx = End.X - Start.X;
        float dy = End.Y - Start.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 2f)
            return new SKPoint(mx, my);

        float bow = Math.Clamp(len * 0.24f, 16f, 110f);
        return new SKPoint(mx - (dy / len) * bow, my + (dx / len) * bow);
    }

    public override SKRect GetBounds()
    {
        float pad = Kind is LineShapeKind.BraceBracketLine or LineShapeKind.DimensionLine
            ? Math.Max(36f, StrokeWidth * 2.5f)
            : Math.Max(10f, StrokeWidth * 2.2f);
        float minX = Math.Min(Start.X, End.X);
        float minY = Math.Min(Start.Y, End.Y);
        float maxX = Math.Max(Start.X, End.X);
        float maxY = Math.Max(Start.Y, End.Y);

        if (UsesControlPoint)
        {
            var cp = GetEffectiveControlPoint();
            minX = Math.Min(minX, cp.X);
            minY = Math.Min(minY, cp.Y);
            maxX = Math.Max(maxX, cp.X);
            maxY = Math.Max(maxY, cp.Y);
        }

        return new SKRect(minX - pad, minY - pad, maxX + pad, maxY + pad);
    }

    public override void Translate(float dx, float dy)
    {
        Start = new SKPoint(Start.X + dx, Start.Y + dy);
        End = new SKPoint(End.X + dx, End.Y + dy);
        if (ControlPoint.HasValue)
            ControlPoint = new SKPoint(ControlPoint.Value.X + dx, ControlPoint.Value.Y + dy);
    }

    public override void ResizeToBounds(SKRect originalBounds, SKRect targetBounds)
    {
        float origW = Math.Max(originalBounds.Width, 1f);
        float origH = Math.Max(originalBounds.Height, 1f);
        float sx = targetBounds.Width / origW;
        float sy = targetBounds.Height / origH;

        Start = MapPoint(Start, originalBounds, targetBounds, sx, sy);
        End = MapPoint(End, originalBounds, targetBounds, sx, sy);
        if (ControlPoint.HasValue)
            ControlPoint = MapPoint(ControlPoint.Value, originalBounds, targetBounds, sx, sy);
    }

    private static SKPoint MapPoint(SKPoint p, SKRect orig, SKRect target, float sx, float sy) =>
        new(target.Left + (p.X - orig.Left) * sx, target.Top + (p.Y - orig.Top) * sy);

    public override object CaptureSnapshot() =>
        new LineSnapshot(Color, FillColor, StrokeWidth, Opacity, RotationDegrees, FlipHorizontal, FlipVertical, Kind, OutlineStyle, ArrowheadStyle, Start, End, ControlPoint);

    public override void RestoreSnapshot(object snapshot)
    {
        var snap = (LineSnapshot)snapshot;
        Color = snap.Color;
        FillColor = snap.FillColor;
        StrokeWidth = snap.StrokeWidth;
        Opacity = snap.Opacity;
        RotationDegrees = snap.RotationDegrees;
        FlipHorizontal = snap.FlipHorizontal;
        FlipVertical = snap.FlipVertical;
        Kind = snap.Kind;
        OutlineStyle = snap.OutlineStyle;
        ArrowheadStyle = snap.ArrowheadStyle;
        Start = snap.Start;
        End = snap.End;
        ControlPoint = snap.ControlPoint;
    }

    private sealed record LineSnapshot(
        SKColor Color,
        SKColor FillColor,
        float StrokeWidth,
        byte Opacity,
        double RotationDegrees,
        bool FlipHorizontal,
        bool FlipVertical,
        LineShapeKind Kind,
        ShapeOutlineStyle OutlineStyle,
        ArrowheadStyle ArrowheadStyle,
        SKPoint Start,
        SKPoint End,
        SKPoint? ControlPoint);
}

public sealed class GeometricShapeItem : CanvasItem
{
    private SKPath? _cachedPath;
    private SKPath? _cachedFillPath;
    private GeometricShapeKind _cachedPathKind;
    private SKRect _cachedPathRect;

    public GeometricShapeKind Kind { get; set; } = GeometricShapeKind.Rectangle;
    public SKRect Rect { get; set; }
    public ShapeOutlineStyle OutlineStyle { get; set; } = ShapeOutlineStyle.Solid;
    public ShapeFillStyle FillStyle { get; set; } = ShapeFillStyle.NoFill;

    /// <summary>
    /// Returns a cached SKPath for (Kind, Rect.Standardized), avoiding per-frame SKPath.Op boolean ops.
    /// </summary>
    public SKPath GetCachedPath()
    {
        var norm = Rect.Standardized;
        if (_cachedPath is not null && _cachedPathKind == Kind && _cachedPathRect == norm)
            return _cachedPath;

        _cachedPath?.Dispose();
        _cachedFillPath?.Dispose();
        _cachedFillPath = null;
        _cachedPath = ShapeGeometryBuilder.BuildPath(Kind, norm);
        _cachedPathKind = Kind;
        _cachedPathRect = norm;
        return _cachedPath;
    }

    public SKPath GetCachedFillPath()
    {
        var strokePath = GetCachedPath();
        if (!ShapeGeometryBuilder.HasSeparateFillSilhouette(Kind))
            return strokePath;

        _cachedFillPath ??= ShapeGeometryBuilder.BuildFillSilhouettePath(Kind, Rect.Standardized);
        return _cachedFillPath;
    }

    public override void InvalidateGeometry()
    {
        _cachedPath?.Dispose();
        _cachedPath = null;
        _cachedFillPath?.Dispose();
        _cachedFillPath = null;
    }

    public override void Dispose()
    {
        InvalidateGeometry();
    }

    public override SKRect GetBounds()
    {
        float pad = StrokeWidth * 0.5f + 2f;
        var norm = Rect.Standardized;
        return new SKRect(norm.Left - pad, norm.Top - pad, norm.Right + pad, norm.Bottom + pad);
    }

    public override void Translate(float dx, float dy)
    {
        Rect = new SKRect(Rect.Left + dx, Rect.Top + dy, Rect.Right + dx, Rect.Bottom + dy);
        if (_cachedPath is not null && _cachedPathKind == Kind)
        {
            _cachedPath.Offset(dx, dy);
            _cachedFillPath?.Offset(dx, dy);
            _cachedPathRect = new SKRect(_cachedPathRect.Left + dx, _cachedPathRect.Top + dy, _cachedPathRect.Right + dx, _cachedPathRect.Bottom + dy);
        }
    }

    public override void ResizeToBounds(SKRect originalBounds, SKRect targetBounds)
    {
        float pad = StrokeWidth * 0.5f + 2f;
        float padX = Math.Min(pad, Math.Max(0f, (targetBounds.Width - 6f) * 0.5f));
        float padY = Math.Min(pad, Math.Max(0f, (targetBounds.Height - 6f) * 0.5f));
        Rect = new SKRect(
            targetBounds.Left + padX,
            targetBounds.Top + padY,
            Math.Max(targetBounds.Left + padX + 6f, targetBounds.Right - padX),
            Math.Max(targetBounds.Top + padY + 6f, targetBounds.Bottom - padY));
    }

    public override object CaptureSnapshot() =>
        new ShapeSnapshot(Color, FillColor, StrokeWidth, Opacity, RotationDegrees, FlipHorizontal, FlipVertical, Kind, Rect, OutlineStyle, FillStyle);

    public override void RestoreSnapshot(object snapshot)
    {
        var snap = (ShapeSnapshot)snapshot;
        Color = snap.Color;
        FillColor = snap.FillColor;
        StrokeWidth = snap.StrokeWidth;
        Opacity = snap.Opacity;
        RotationDegrees = snap.RotationDegrees;
        FlipHorizontal = snap.FlipHorizontal;
        FlipVertical = snap.FlipVertical;
        Kind = snap.Kind;
        Rect = snap.Rect;
        OutlineStyle = snap.OutlineStyle;
        FillStyle = snap.FillStyle;
    }

    private sealed record ShapeSnapshot(
        SKColor Color,
        SKColor FillColor,
        float StrokeWidth,
        byte Opacity,
        double RotationDegrees,
        bool FlipHorizontal,
        bool FlipVertical,
        GeometricShapeKind Kind,
        SKRect Rect,
        ShapeOutlineStyle OutlineStyle,
        ShapeFillStyle FillStyle);
}

public sealed class MarkStampItem : CanvasItem
{
    public MarkKind Kind { get; set; } = MarkKind.StepStamp;
    public SKPoint Center { get; set; }
    public int Number { get; set; } = 1;
    public float Radius { get; set; } = 20f;

    // Rich Stamp & Mark extensions
    public bool IsTextStamp { get; set; }
    public string StampText { get; set; } = "OK";
    public CounterFormat CounterFormat { get; set; } = CounterFormat.Numbers;
    public CounterContainerShape ContainerShape { get; set; } = CounterContainerShape.Circle;
    public StampVisualStyle VisualStyle { get; set; } = StampVisualStyle.SolidBadge;
    public bool IsVectorMark { get; set; }
    public VectorMarkKind VectorMark { get; set; } = VectorMarkKind.Checkmark;
    public MarkFrameStyle MarkFrame { get; set; } = MarkFrameStyle.SolidCircle;

    public string GetCounterLabel() => FormatCounterValue(Number, CounterFormat);

    public static string FormatCounterValue(int number, CounterFormat format)
    {
        int n = Math.Max(1, number);
        return format switch
        {
            CounterFormat.Letters => ToExcelLetters(n),
            CounterFormat.Roman => ToRoman(Math.Min(n, 3999)),
            _ => n.ToString()
        };
    }

    private static string ToExcelLetters(int n)
    {
        var chars = new Stack<char>();
        while (n > 0)
        {
            n--;
            chars.Push((char)('A' + (n % 26)));
            n /= 26;
        }
        return new string(chars.ToArray());
    }

    private static string ToRoman(int n)
    {
        (int Val, string Sym)[] table =
        [
            (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"),
            (100, "C"), (90, "XC"), (50, "L"), (40, "XL"),
            (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")
        ];
        var sb = new System.Text.StringBuilder();
        foreach (var (v, s) in table)
        {
            while (n >= v)
            {
                sb.Append(s);
                n -= v;
            }
        }
        return sb.ToString();
    }

    public SKSize GetTextStampSize()
    {
        string text = string.IsNullOrWhiteSpace(StampText) ? "OK" : StampText.Trim();
        float fontSize = Math.Clamp(Radius * 0.78f, 11f, 52f);
        using var font = FontCache.CreateFont("Segoe UI", fontSize, bold: true, italic: false);
        float tw = font.MeasureText(text);
        float padX = Math.Max(12f, fontSize * 0.65f);
        float padY = Math.Max(6f, fontSize * 0.36f);
        return new SKSize(Math.Max(Radius * 2.1f, tw + padX * 2f), Math.Max(Radius * 1.3f, fontSize + padY * 2f));
    }

    public override SKRect GetBounds()
    {
        if (IsTextStamp)
        {
            var sz = GetTextStampSize();
            return new SKRect(Center.X - sz.Width * 0.5f, Center.Y - sz.Height * 0.5f, Center.X + sz.Width * 0.5f, Center.Y + sz.Height * 0.5f);
        }
        return new SKRect(Center.X - Radius, Center.Y - Radius, Center.X + Radius, Center.Y + Radius);
    }

    public override void Translate(float dx, float dy)
    {
        Center = new SKPoint(Center.X + dx, Center.Y + dy);
    }

    public override void ResizeToBounds(SKRect originalBounds, SKRect targetBounds)
    {
        Center = new SKPoint(targetBounds.MidX, targetBounds.MidY);
        float sx = originalBounds.Width > 1f ? targetBounds.Width / originalBounds.Width : 1f;
        float sy = originalBounds.Height > 1f ? targetBounds.Height / originalBounds.Height : 1f;
        float activeScale = MathF.Abs(sy - 1f) >= MathF.Abs(sx - 1f) ? sy : sx;
        Radius = Math.Clamp(Radius * activeScale, 10f, 84f);
    }

    public override object CaptureSnapshot() =>
        new MarkSnapshot(
            Color, FillColor, StrokeWidth, Opacity, RotationDegrees, FlipHorizontal, FlipVertical,
            Kind, Center, Number, Radius, IsTextStamp, StampText, CounterFormat, ContainerShape,
            VisualStyle, IsVectorMark, VectorMark, MarkFrame);

    public override void RestoreSnapshot(object snapshot)
    {
        var snap = (MarkSnapshot)snapshot;
        Color = snap.Color;
        FillColor = snap.FillColor;
        StrokeWidth = snap.StrokeWidth;
        Opacity = snap.Opacity;
        RotationDegrees = snap.RotationDegrees;
        FlipHorizontal = snap.FlipHorizontal;
        FlipVertical = snap.FlipVertical;
        Kind = snap.Kind;
        Center = snap.Center;
        Number = snap.Number;
        Radius = snap.Radius;
        IsTextStamp = snap.IsTextStamp;
        StampText = snap.StampText;
        CounterFormat = snap.CounterFormat;
        ContainerShape = snap.ContainerShape;
        VisualStyle = snap.VisualStyle;
        IsVectorMark = snap.IsVectorMark;
        VectorMark = snap.VectorMark;
        MarkFrame = snap.MarkFrame;
    }

    private sealed record MarkSnapshot(
        SKColor Color,
        SKColor FillColor,
        float StrokeWidth,
        byte Opacity,
        double RotationDegrees,
        bool FlipHorizontal,
        bool FlipVertical,
        MarkKind Kind,
        SKPoint Center,
        int Number,
        float Radius,
        bool IsTextStamp,
        string StampText,
        CounterFormat CounterFormat,
        CounterContainerShape ContainerShape,
        StampVisualStyle VisualStyle,
        bool IsVectorMark,
        VectorMarkKind VectorMark,
        MarkFrameStyle MarkFrame);
}

public sealed class VectorPathItem : CanvasItem
{
    private SKPath? _cachedPath;

    public List<SKPoint> Points { get; } = [];
    public bool IsClosed { get; set; }
    public bool IsSmoothCurve { get; set; }
    public float CornerRadius { get; set; }
    public ShapeOutlineStyle OutlineStyle { get; set; } = ShapeOutlineStyle.Solid;
    public ShapeFillStyle FillStyle { get; set; } = ShapeFillStyle.NoFill;
    public BrushKind SourceBrush { get; set; } = BrushKind.StandardPencil;
    public PencilLeadHardness LeadHardness { get; set; } = PencilLeadHardness.HB;
    public float GrainIntensity { get; set; } = 0.55f;
    public float Flow { get; set; } = 0.85f;
    public float Softness { get; set; } = 0.65f;
    public float Texture { get; set; } = 0.65f;

    public SKPath GetCachedPath()
    {
        _cachedPath ??= BuildPath();
        return _cachedPath;
    }

    public override void InvalidateGeometry()
    {
        _cachedPath?.Dispose();
        _cachedPath = null;
    }

    public override void Dispose()
    {
        _cachedPath?.Dispose();
        _cachedPath = null;
    }

    public override SKRect GetBounds()
    {
        if (Points.Count == 0)
            return SKRect.Empty;

        float minX = float.MaxValue, minY = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue;
        foreach (var p in Points)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        float pad = StrokeWidth * 0.5f + 2f;
        return new SKRect(minX - pad, minY - pad, maxX + pad, maxY + pad);
    }

    public override void Translate(float dx, float dy)
    {
        for (int i = 0; i < Points.Count; i++)
            Points[i] = new SKPoint(Points[i].X + dx, Points[i].Y + dy);
        _cachedPath?.Offset(dx, dy);
    }

    public override void ResizeToBounds(SKRect originalBounds, SKRect targetBounds)
    {
        float origW = Math.Max(originalBounds.Width, 1f);
        float origH = Math.Max(originalBounds.Height, 1f);
        float sx = targetBounds.Width / origW;
        float sy = targetBounds.Height / origH;

        for (int i = 0; i < Points.Count; i++)
        {
            var p = Points[i];
            Points[i] = new SKPoint(
                targetBounds.Left + (p.X - originalBounds.Left) * sx,
                targetBounds.Top + (p.Y - originalBounds.Top) * sy);
        }
        InvalidateGeometry();
    }

    public SKPath BuildPath()
    {
        var path = new SKPath();
        int n = Points.Count;
        if (n == 0)
            return path;

        if (n == 1)
        {
            path.AddCircle(Points[0].X, Points[0].Y, Math.Max(0.5f, StrokeWidth * 0.5f));
            return path;
        }

        if (IsSmoothCurve && n >= 3)
        {
            // Catmull-Rom -> C1/C2 cubic Bezier conversion for mathematically smooth curves & arcs
            path.MoveTo(Points[0]);
            int segCount = IsClosed ? n : n - 1;
            for (int i = 0; i < segCount; i++)
            {
                var p0 = i == 0 ? (IsClosed ? Points[n - 1] : Points[0]) : Points[i - 1];
                var p1 = Points[i];
                var p2 = Points[(i + 1) % n];
                var p3 = i + 2 < n ? Points[i + 2] : (IsClosed ? Points[(i + 2) % n] : Points[n - 1]);

                var c1 = new SKPoint(p1.X + (p2.X - p0.X) / 6f, p1.Y + (p2.Y - p0.Y) / 6f);
                var c2 = new SKPoint(p2.X - (p3.X - p1.X) / 6f, p2.Y - (p3.Y - p1.Y) / 6f);
                path.CubicTo(c1, c2, p2);
            }
            if (IsClosed)
                path.Close();
            return path;
        }

        if (CornerRadius > 0.5f && n >= 3)
        {
            // Softly rounded polygon corners while keeping straight edges mathematically flat
            int count = IsClosed ? n : n - 2;
            for (int i = 0; i < n; i++)
            {
                if (!IsClosed && (i == 0 || i == n - 1))
                {
                    if (i == 0) path.MoveTo(Points[0]);
                    else path.LineTo(Points[n - 1]);
                    continue;
                }

                var prev = Points[(i - 1 + n) % n];
                var curr = Points[i];
                var next = Points[(i + 1) % n];

                float dx1 = curr.X - prev.X, dy1 = curr.Y - prev.Y;
                float dx2 = next.X - curr.X, dy2 = next.Y - curr.Y;
                float d1 = MathF.Sqrt(dx1 * dx1 + dy1 * dy1);
                float d2 = MathF.Sqrt(dx2 * dx2 + dy2 * dy2);
                float rad = Math.Min(CornerRadius, Math.Min(d1, d2) * 0.42f);

                if (rad < 0.5f || d1 < 1f || d2 < 1f)
                {
                    if (i == 0) path.MoveTo(curr);
                    else path.LineTo(curr);
                    continue;
                }

                var a = new SKPoint(curr.X + (prev.X - curr.X) * (rad / d1), curr.Y + (prev.Y - curr.Y) * (rad / d1));
                var b = new SKPoint(curr.X + (next.X - curr.X) * (rad / d2), curr.Y + (next.Y - curr.Y) * (rad / d2));

                if (i == 0) path.MoveTo(a);
                else path.LineTo(a);
                path.QuadTo(curr, b);
            }
            if (IsClosed)
                path.Close();
            _ = count;
            return path;
        }

        path.MoveTo(Points[0]);
        for (int i = 1; i < n; i++)
            path.LineTo(Points[i]);
        if (IsClosed)
            path.Close();
        return path;
    }

    public override object CaptureSnapshot() =>
        new VectorPathSnapshot(Color, FillColor, StrokeWidth, Opacity, RotationDegrees, FlipHorizontal, FlipVertical, IsClosed, IsSmoothCurve, CornerRadius, OutlineStyle, FillStyle, SourceBrush, LeadHardness, GrainIntensity, Flow, Softness, Texture, [.. Points]);

    public override void RestoreSnapshot(object snapshot)
    {
        var snap = (VectorPathSnapshot)snapshot;
        Color = snap.Color;
        FillColor = snap.FillColor;
        StrokeWidth = snap.StrokeWidth;
        Opacity = snap.Opacity;
        RotationDegrees = snap.RotationDegrees;
        FlipHorizontal = snap.FlipHorizontal;
        FlipVertical = snap.FlipVertical;
        IsClosed = snap.IsClosed;
        IsSmoothCurve = snap.IsSmoothCurve;
        CornerRadius = snap.CornerRadius;
        OutlineStyle = snap.OutlineStyle;
        FillStyle = snap.FillStyle;
        SourceBrush = snap.SourceBrush;
        LeadHardness = snap.LeadHardness;
        GrainIntensity = snap.GrainIntensity;
        Flow = snap.Flow;
        Softness = snap.Softness;
        Texture = snap.Texture;
        Points.Clear();
        Points.AddRange(snap.Points);
        InvalidateGeometry();
    }

    private sealed record VectorPathSnapshot(
        SKColor Color,
        SKColor FillColor,
        float StrokeWidth,
        byte Opacity,
        double RotationDegrees,
        bool FlipHorizontal,
        bool FlipVertical,
        bool IsClosed,
        bool IsSmoothCurve,
        float CornerRadius,
        ShapeOutlineStyle OutlineStyle,
        ShapeFillStyle FillStyle,
        BrushKind SourceBrush,
        PencilLeadHardness LeadHardness,
        float GrainIntensity,
        float Flow,
        float Softness,
        float Texture,
        List<SKPoint> Points);
}

public sealed class BlurRedactItem : CanvasItem
{
    private SKBitmap? _rawCaptureBitmap;
    private SKBitmap? _redactedBitmap;
    private SKImage? _cachedRedactedImage;

    public SKRect Rect { get; set; }
    public RedactMode Mode { get; set; } = RedactMode.Pixelate;
    public RedactShapeKind Shape { get; set; } = RedactShapeKind.RoundedRectangle;
    public float Strength { get; set; } = 14f; // Mosaic block size (4..32) or Blur sigma (4..40)
    public float CornerRadius { get; set; } = 8f;
    public bool ShowBorder { get; set; } = true;
    public RedactSolidOverlay SolidOverlay { get; set; } = RedactSolidOverlay.None;
    public bool IsLiveCapture { get; set; }
    public RedactFreehandEffect FreehandEffect { get; set; } = RedactFreehandEffect.Pixelate;
    public List<SKPoint> BrushPoints { get; } = [];
    public float BrushDiameter { get; set; } = 28f;

    public SKBitmap? RawCaptureBitmap
    {
        get => _rawCaptureBitmap;
        set
        {
            if (!ReferenceEquals(_rawCaptureBitmap, value))
            {
                _rawCaptureBitmap?.Dispose();
                _rawCaptureBitmap = value;
            }
        }
    }

    public SKBitmap? RedactedBitmap
    {
        get => _redactedBitmap;
        set
        {
            if (!ReferenceEquals(_redactedBitmap, value))
            {
                _cachedRedactedImage?.Dispose();
                _cachedRedactedImage = null;
                _redactedBitmap?.Dispose();
                _redactedBitmap = value;
            }
        }
    }

    public SKImage? GetCachedRedactedImage()
    {
        if (_redactedBitmap is null)
            return null;
        if (_cachedRedactedImage is null)
        {
            _redactedBitmap.SetImmutable();
            _cachedRedactedImage = SKImage.FromBitmap(_redactedBitmap);
        }
        return _cachedRedactedImage;
    }

    public bool IsFreehandPath => Mode == RedactMode.FreehandBrush || Shape == RedactShapeKind.Freehand;
    public bool IsDisposed { get; private set; }

    public override SKRect GetBounds()
    {
        if (IsFreehandPath && BrushPoints.Count > 0)
        {
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (var p in BrushPoints)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
            float pad = Math.Max(6f, BrushDiameter * 0.5f + 2f);
            return new SKRect(minX - pad, minY - pad, maxX + pad, maxY + pad);
        }
        return Rect.Standardized;
    }

    public override void Translate(float dx, float dy)
    {
        Rect = new SKRect(Rect.Left + dx, Rect.Top + dy, Rect.Right + dx, Rect.Bottom + dy);
        for (int i = 0; i < BrushPoints.Count; i++)
            BrushPoints[i] = new SKPoint(BrushPoints[i].X + dx, BrushPoints[i].Y + dy);
    }

    public override void ResizeToBounds(SKRect originalBounds, SKRect targetBounds)
    {
        if (IsFreehandPath && BrushPoints.Count > 0)
        {
            float origW = Math.Max(originalBounds.Width, 1f);
            float origH = Math.Max(originalBounds.Height, 1f);
            float sx = targetBounds.Width / origW;
            float sy = targetBounds.Height / origH;
            for (int i = 0; i < BrushPoints.Count; i++)
            {
                var p = BrushPoints[i];
                BrushPoints[i] = new SKPoint(
                    targetBounds.Left + (p.X - originalBounds.Left) * sx,
                    targetBounds.Top + (p.Y - originalBounds.Top) * sy);
            }
            Rect = GetBounds();
            return;
        }

        Rect = new SKRect(
            targetBounds.Left,
            targetBounds.Top,
            Math.Max(targetBounds.Left + TransformMath.MinVisualExtent, targetBounds.Right),
            Math.Max(targetBounds.Top + TransformMath.MinVisualExtent, targetBounds.Bottom));
    }

    public override object CaptureSnapshot()
    {
        byte[]? rawPng = null;
        if (_rawCaptureBitmap is { Width: > 0, Height: > 0 })
        {
            using var img = SKImage.FromBitmap(_rawCaptureBitmap);
            using var encoded = img?.Encode(SKEncodedImageFormat.Png, 100);
            rawPng = encoded?.ToArray();
        }

        return new RedactSnapshot(
            Color, FillColor, StrokeWidth, Opacity, RotationDegrees, FlipHorizontal, FlipVertical,
            Rect, Mode, Shape, Strength, CornerRadius, ShowBorder, SolidOverlay, IsLiveCapture,
            FreehandEffect, BrushDiameter, [.. BrushPoints], rawPng);
    }

    public override void RestoreSnapshot(object snapshot)
    {
        var snap = (RedactSnapshot)snapshot;

        Color = snap.Color;
        FillColor = snap.FillColor;
        StrokeWidth = snap.StrokeWidth;
        Opacity = snap.Opacity;
        RotationDegrees = snap.RotationDegrees;
        FlipHorizontal = snap.FlipHorizontal;
        FlipVertical = snap.FlipVertical;
        Rect = snap.Rect;
        Mode = snap.Mode;
        Shape = snap.Shape;
        Strength = snap.Strength;
        CornerRadius = snap.CornerRadius;
        ShowBorder = snap.ShowBorder;
        SolidOverlay = snap.SolidOverlay;
        IsLiveCapture = snap.IsLiveCapture;
        FreehandEffect = snap.FreehandEffect;
        BrushDiameter = snap.BrushDiameter;
        BrushPoints.Clear();
        BrushPoints.AddRange(snap.BrushPoints);

        if (snap.RawCapturePng is { Length: > 0 })
        {
            RawCaptureBitmap = SKBitmap.Decode(snap.RawCapturePng);
        }

        if (Mode == RedactMode.SolidBar)
        {
            RedactedBitmap = null;
        }
        else if (_rawCaptureBitmap is not null)
        {
            RedactedBitmap = ScreenCaptureService.CreateProcessedRedactBitmap(
                _rawCaptureBitmap,
                Mode,
                FreehandEffect,
                Strength);
        }
    }

    public override void Dispose()
    {
        IsDisposed = true;
        _cachedRedactedImage?.Dispose();
        _cachedRedactedImage = null;
        RawCaptureBitmap = null;
        RedactedBitmap = null;
    }

    private sealed record RedactSnapshot(
        SKColor Color,
        SKColor FillColor,
        float StrokeWidth,
        byte Opacity,
        double RotationDegrees,
        bool FlipHorizontal,
        bool FlipVertical,
        SKRect Rect,
        RedactMode Mode,
        RedactShapeKind Shape,
        float Strength,
        float CornerRadius,
        bool ShowBorder,
        RedactSolidOverlay SolidOverlay,
        bool IsLiveCapture,
        RedactFreehandEffect FreehandEffect,
        float BrushDiameter,
        List<SKPoint> BrushPoints,
        byte[]? RawCapturePng);
}

public sealed class TextCalloutItem : CanvasItem
{
    public const float PaddingX = 14f;
    public const float PaddingY = 9f;

    public SKPoint Position { get; set; }
    public string Text { get; set; } = string.Empty;
    public TextStylePreset Preset { get; set; } = TextStylePreset.DarkGlassPill;
    public string FontFamilyName { get; set; } = "Segoe UI";
    public float FontSize { get; set; } = 22f;
    public bool IsBold { get; set; } = true;
    public bool IsItalic { get; set; }
    public bool IsUnderline { get; set; }
    public bool IsStrikethrough { get; set; }
    public TextCaseMode CaseMode { get; set; } = TextCaseMode.Normal;
    public TextAlignMode TextAlign { get; set; } = TextAlignMode.Left;
    public bool OutlineEnabled { get; set; }
    public float OutlineWidth { get; set; } = 2.5f;
    public bool DropShadow { get; set; } = true;
    public float LetterSpacing { get; set; }
    public float LineHeightMultiplier { get; set; } = 1.32f;
    public float BackgroundOpacity { get; set; } = 0.88f;
    public float CornerRadius { get; set; } = 9f;

    public string GetFormattedText()
    {
        string raw = Text ?? string.Empty;
        return CaseMode switch
        {
            TextCaseMode.AllCaps => raw.ToUpperInvariant(),
            TextCaseMode.TitleCase => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(raw.ToLower(CultureInfo.CurrentCulture)),
            _ => raw
        };
    }

    public static float MeasureTrackedLine(SKFont font, string line, float letterSpacing)
    {
        if (string.IsNullOrEmpty(line))
            return 0f;
        if (letterSpacing <= 0.05f)
            return font.MeasureText(line);

        float total = 0f;
        for (int i = 0; i < line.Length; )
        {
            int len = (char.IsHighSurrogate(line[i]) && i + 1 < line.Length && char.IsLowSurrogate(line[i + 1])) ? 2 : 1;
            total += font.MeasureText(line.AsSpan(i, len));
            i += len;
            if (i < line.Length)
                total += letterSpacing;
        }
        return total;
    }

    public (float PadX, float PadY, float TailExtra) GetPadding() => Preset switch
    {
        TextStylePreset.Plain or TextStylePreset.BoldVideoTitle or TextStylePreset.NeonGlow or TextStylePreset.WatermarkStamp
            => (8f, 6f, 0f),
        TextStylePreset.SpeechPointer => (PaddingX, PaddingY, 14f),
        TextStylePreset.CodeSnippet => (PaddingX + 6f, PaddingY + 2f, 0f),
        TextStylePreset.BannerHeader => (PaddingX + 12f, PaddingY + 1f, 0f),
        TextStylePreset.StickyNote => (PaddingX + 4f, PaddingY + 4f, 0f),
        _ => (PaddingX, PaddingY, 0f)
    };

    private readonly record struct TextLayoutKey(
        string Text,
        TextStylePreset Preset,
        string FontFamilyName,
        float FontSize,
        bool IsBold,
        bool IsItalic,
        TextCaseMode CaseMode,
        float LetterSpacing,
        float LineHeightMultiplier);

    private TextLayoutKey _cachedLayoutKey;
    private bool _hasLayoutCache;
    private string[] _cachedLines = [string.Empty];
    private SKSize _cachedBlockSize;

    private void EnsureLayoutCache()
    {
        var key = new TextLayoutKey(
            Text ?? string.Empty,
            Preset,
            FontFamilyName,
            FontSize,
            IsBold,
            IsItalic,
            CaseMode,
            LetterSpacing,
            LineHeightMultiplier);

        if (_hasLayoutCache && _cachedLayoutKey == key)
            return;

        string[] lines = GetFormattedText().Replace("\r\n", "\n").Split('\n');
        using var font = FontCache.CreateFont(FontFamilyName, FontSize, IsBold, IsItalic);
        float maxW = 36f;
        foreach (var line in lines)
        {
            float w = MeasureTrackedLine(font, line, LetterSpacing);
            if (w > maxW) maxW = w;
        }

        float lineHeight = FontSize * Math.Clamp(LineHeightMultiplier, 1.0f, 2.2f);
        float totalH = Math.Max(lineHeight, lines.Length * lineHeight);
        var (padX, padY, tailExtra) = GetPadding();

        _cachedLines = lines;
        _cachedBlockSize = new SKSize(maxW + padX * 2f, totalH + padY * 2f + tailExtra);
        _cachedLayoutKey = key;
        _hasLayoutCache = true;
    }

    public string[] GetCachedLines()
    {
        EnsureLayoutCache();
        return _cachedLines;
    }

    public SKSize MeasureTextBlock()
    {
        EnsureLayoutCache();
        return _cachedBlockSize;
    }

    public override SKRect GetBounds()
    {
        var sz = MeasureTextBlock();
        return new SKRect(Position.X, Position.Y, Position.X + sz.Width, Position.Y + sz.Height);
    }

    public override void Translate(float dx, float dy)
    {
        Position = new SKPoint(Position.X + dx, Position.Y + dy);
    }

    public override void ResizeToBounds(SKRect originalBounds, SKRect targetBounds)
    {
        float sx = originalBounds.Width > 1f ? targetBounds.Width / originalBounds.Width : 1f;
        float sy = originalBounds.Height > 1f ? targetBounds.Height / originalBounds.Height : 1f;
        // Pick the axis that actually changed so side handles also scale text cleanly
        float scale = MathF.Abs(sy - 1f) >= MathF.Abs(sx - 1f) ? sy : sx;
        float clampedFont = Math.Clamp(FontSize * scale, 8f, 160f);
        FontSize = clampedFont;

        var newSz = MeasureTextBlock();

        bool centeredX = MathF.Abs(targetBounds.MidX - originalBounds.MidX) < 0.5f &&
                         MathF.Abs(targetBounds.Width - originalBounds.Width) > 1.0f;
        bool centeredY = MathF.Abs(targetBounds.MidY - originalBounds.MidY) < 0.5f &&
                         MathF.Abs(targetBounds.Height - originalBounds.Height) > 1.0f;

        float newX;
        if (centeredX)
        {
            newX = originalBounds.MidX - newSz.Width * 0.5f;
        }
        else
        {
            bool pinRightToOrigRight = MathF.Abs(targetBounds.Right - originalBounds.Right) < 0.5f;
            bool pinRightToOrigLeft = MathF.Abs(targetBounds.Right - originalBounds.Left) < 0.5f;
            newX = (pinRightToOrigRight || pinRightToOrigLeft) ? targetBounds.Right - newSz.Width : targetBounds.Left;
        }

        float newY;
        if (centeredY)
        {
            newY = originalBounds.MidY - newSz.Height * 0.5f;
        }
        else
        {
            bool pinBottomToOrigBottom = MathF.Abs(targetBounds.Bottom - originalBounds.Bottom) < 0.5f;
            bool pinBottomToOrigTop = MathF.Abs(targetBounds.Bottom - originalBounds.Top) < 0.5f;
            newY = (pinBottomToOrigBottom || pinBottomToOrigTop) ? targetBounds.Bottom - newSz.Height : targetBounds.Top;
        }

        Position = new SKPoint(newX, newY);
    }

    public override object CaptureSnapshot() =>
        new TextSnapshot(
            Color, FillColor, StrokeWidth, Opacity, RotationDegrees, FlipHorizontal, FlipVertical,
            Position, Text, Preset, FontFamilyName, FontSize, IsBold, IsItalic,
            IsUnderline, IsStrikethrough, CaseMode, TextAlign, OutlineEnabled, OutlineWidth,
            DropShadow, LetterSpacing, LineHeightMultiplier, BackgroundOpacity, CornerRadius);

    public override void RestoreSnapshot(object snapshot)
    {
        var snap = (TextSnapshot)snapshot;
        Color = snap.Color;
        FillColor = snap.FillColor;
        StrokeWidth = snap.StrokeWidth;
        Opacity = snap.Opacity;
        RotationDegrees = snap.RotationDegrees;
        FlipHorizontal = snap.FlipHorizontal;
        FlipVertical = snap.FlipVertical;
        Position = snap.Position;
        Text = snap.Text;
        Preset = snap.Preset;
        FontFamilyName = snap.FontFamilyName;
        FontSize = snap.FontSize;
        IsBold = snap.IsBold;
        IsItalic = snap.IsItalic;
        IsUnderline = snap.IsUnderline;
        IsStrikethrough = snap.IsStrikethrough;
        CaseMode = snap.CaseMode;
        TextAlign = snap.TextAlign;
        OutlineEnabled = snap.OutlineEnabled;
        OutlineWidth = snap.OutlineWidth;
        DropShadow = snap.DropShadow;
        LetterSpacing = snap.LetterSpacing;
        LineHeightMultiplier = snap.LineHeightMultiplier;
        BackgroundOpacity = snap.BackgroundOpacity;
        CornerRadius = snap.CornerRadius;
    }

    private sealed record TextSnapshot(
        SKColor Color,
        SKColor FillColor,
        float StrokeWidth,
        byte Opacity,
        double RotationDegrees,
        bool FlipHorizontal,
        bool FlipVertical,
        SKPoint Position,
        string Text,
        TextStylePreset Preset,
        string FontFamilyName,
        float FontSize,
        bool IsBold,
        bool IsItalic,
        bool IsUnderline,
        bool IsStrikethrough,
        TextCaseMode CaseMode,
        TextAlignMode TextAlign,
        bool OutlineEnabled,
        float OutlineWidth,
        bool DropShadow,
        float LetterSpacing,
        float LineHeightMultiplier,
        float BackgroundOpacity,
        float CornerRadius);
}

/// <summary>
/// User-created custom shape or pixel-art / image stamp placed onto the canvas.
/// Supports crisp Nearest-Neighbor scaling for pixel-art, smooth scaling for photos/PNGs,
/// optional color-tinting to match Color 1, rotation, flip, resize, and Undo/Redo.
/// </summary>
public sealed class CustomStampItem : CanvasItem
{
    public string StampId { get; set; } = string.Empty;
    public SKRect Rect { get; set; }
    public bool IsPixelArt { get; set; }
    public bool TintWithBrushColor { get; set; }

    public override SKRect GetBounds() => Rect.Standardized;

    public override void Translate(float dx, float dy)
    {
        Rect = new SKRect(Rect.Left + dx, Rect.Top + dy, Rect.Right + dx, Rect.Bottom + dy);
    }

    public override void ResizeToBounds(SKRect originalBounds, SKRect targetBounds)
    {
        Rect = new SKRect(
            targetBounds.Left,
            targetBounds.Top,
            Math.Max(targetBounds.Left + TransformMath.MinVisualExtent, targetBounds.Right),
            Math.Max(targetBounds.Top + TransformMath.MinVisualExtent, targetBounds.Bottom));
    }

    public override object CaptureSnapshot() =>
        new CustomStampSnapshot(
            Color, FillColor, StrokeWidth, Opacity, RotationDegrees, FlipHorizontal, FlipVertical,
            StampId, Rect, IsPixelArt, TintWithBrushColor);

    public override void RestoreSnapshot(object snapshot)
    {
        var snap = (CustomStampSnapshot)snapshot;
        Color = snap.Color;
        FillColor = snap.FillColor;
        StrokeWidth = snap.StrokeWidth;
        Opacity = snap.Opacity;
        RotationDegrees = snap.RotationDegrees;
        FlipHorizontal = snap.FlipHorizontal;
        FlipVertical = snap.FlipVertical;
        StampId = snap.StampId;
        Rect = snap.Rect;
        IsPixelArt = snap.IsPixelArt;
        TintWithBrushColor = snap.TintWithBrushColor;
    }

    private sealed record CustomStampSnapshot(
        SKColor Color,
        SKColor FillColor,
        float StrokeWidth,
        byte Opacity,
        double RotationDegrees,
        bool FlipHorizontal,
        bool FlipVertical,
        string StampId,
        SKRect Rect,
        bool IsPixelArt,
        bool TintWithBrushColor);
}
