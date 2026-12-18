using System.Collections.Concurrent;
using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.Rendering;

public sealed record ShapeCatalogEntry(ToolType Tool, string Name, ShapeCategory Category);

/// <summary>
/// Mathematical SKPath generator for all 68 vector shapes (10 Lines & Connectors + 58 Geometric Shapes)
/// AND direct geometry-driven monochrome SVG path icon generator so toolbar/popover icons match canvas geometry 1:1.
/// </summary>
public static class ShapeGeometryBuilder
{
    private static readonly ConcurrentDictionary<ToolType, string> IconSvgCache = new();

    public static readonly IReadOnlyList<ShapeCatalogEntry> Catalog =
    [
        // Lines & Connectors (10)
        new(ToolType.Line, "Straight Line", ShapeCategory.Lines),
        new(ToolType.DashedLine, "Dashed Line", ShapeCategory.Lines),
        new(ToolType.CurvedLine, "Curved Bezier Line", ShapeCategory.Lines),
        new(ToolType.ElbowConnector, "Elbow Connector", ShapeCategory.Lines),
        new(ToolType.Arrow, "Single Arrow", ShapeCategory.Lines),
        new(ToolType.DoubleArrow, "Double Arrow", ShapeCategory.Lines),
        new(ToolType.CurvedArrow, "Curved Arrow", ShapeCategory.Lines),
        new(ToolType.ElbowArrow, "Elbow Arrow", ShapeCategory.Lines),
        new(ToolType.DimensionLine, "Dimension Line", ShapeCategory.Lines),
        new(ToolType.BraceBracketLine, "Brace / Bracket", ShapeCategory.Lines),

        // Basic & Polygons (14)
        new(ToolType.Rectangle, "Rectangle", ShapeCategory.Basic),
        new(ToolType.RoundedRectangle, "Rounded Rectangle", ShapeCategory.Basic),
        new(ToolType.SnippedCornerRect, "Snipped-Corner Rect", ShapeCategory.Basic),
        new(ToolType.Ellipse, "Circle / Oval", ShapeCategory.Basic),
        new(ToolType.Triangle, "Triangle", ShapeCategory.Basic),
        new(ToolType.RightTriangle, "Right Triangle", ShapeCategory.Basic),
        new(ToolType.InvertedTriangle, "Inverted Triangle", ShapeCategory.Basic),
        new(ToolType.Diamond, "Diamond / Rhombus", ShapeCategory.Basic),
        new(ToolType.Parallelogram, "Parallelogram", ShapeCategory.Basic),
        new(ToolType.Trapezoid, "Trapezoid", ShapeCategory.Basic),
        new(ToolType.Pentagon, "Pentagon", ShapeCategory.Basic),
        new(ToolType.Hexagon, "Hexagon", ShapeCategory.Basic),
        new(ToolType.Heptagon, "Heptagon", ShapeCategory.Basic),
        new(ToolType.Octagon, "Octagon", ShapeCategory.Basic),

        // Block & UI Arrows (10)
        new(ToolType.BlockArrowRight, "Right Block Arrow", ShapeCategory.Arrows),
        new(ToolType.BlockArrowLeft, "Left Block Arrow", ShapeCategory.Arrows),
        new(ToolType.BlockArrowUp, "Up Block Arrow", ShapeCategory.Arrows),
        new(ToolType.BlockArrowDown, "Down Block Arrow", ShapeCategory.Arrows),
        new(ToolType.BlockArrowLeftRight, "Left-Right Arrow", ShapeCategory.Arrows),
        new(ToolType.BlockArrowUpDown, "Up-Down Arrow", ShapeCategory.Arrows),
        new(ToolType.QuadArrow, "Quad 4-Way Arrow", ShapeCategory.Arrows),
        new(ToolType.UTurnArrow, "Curved U-Turn Arrow", ShapeCategory.Arrows),
        new(ToolType.BentRightArrow, "Bent Right Arrow", ShapeCategory.Arrows),
        new(ToolType.ChevronArrow, "Chevron / Ribbon Arrow", ShapeCategory.Arrows),

        // Flowchart & Technical Diagrams (12)
        new(ToolType.FlowProcess, "Process", ShapeCategory.Flowchart),
        new(ToolType.FlowDecision, "Decision", ShapeCategory.Flowchart),
        new(ToolType.FlowTerminator, "Terminator (Pill)", ShapeCategory.Flowchart),
        new(ToolType.FlowDocument, "Document", ShapeCategory.Flowchart),
        new(ToolType.FlowMultiDocument, "Multi-Document", ShapeCategory.Flowchart),
        new(ToolType.FlowDatabase, "Database / Cylinder", ShapeCategory.Flowchart),
        new(ToolType.FlowInputOutput, "Input / Output", ShapeCategory.Flowchart),
        new(ToolType.FlowPredefinedProcess, "Predefined Process", ShapeCategory.Flowchart),
        new(ToolType.FlowPreparation, "Preparation", ShapeCategory.Flowchart),
        new(ToolType.FlowManualInput, "Manual Input", ShapeCategory.Flowchart),
        new(ToolType.FlowDelay, "Delay", ShapeCategory.Flowchart),
        new(ToolType.FlowLoopNode, "Loop / Connector Node", ShapeCategory.Flowchart),

        // Stars, Badges & Banners (10)
        new(ToolType.Star4, "4-Point Star", ShapeCategory.Stars),
        new(ToolType.Star5, "5-Point Star", ShapeCategory.Stars),
        new(ToolType.Star6, "6-Point Star", ShapeCategory.Stars),
        new(ToolType.Star8, "8-Point Star", ShapeCategory.Stars),
        new(ToolType.Burst12, "12-Point Burst / Seal", ShapeCategory.Stars),
        new(ToolType.ShieldCrest, "Shield / Crest", ShapeCategory.Stars),
        new(ToolType.RibbonBanner, "Ribbon Banner", ShapeCategory.Stars),
        new(ToolType.BookmarkTag, "Bookmark Tag", ShapeCategory.Stars),
        new(ToolType.PlusCross, "Plus / Cross", ShapeCategory.Stars),
        new(ToolType.RingDonut, "Ring / Donut", ShapeCategory.Stars),

        // Callouts & Symbols (12)
        new(ToolType.SpeechBubbleRect, "Rect Speech Bubble", ShapeCategory.Callouts),
        new(ToolType.SpeechBubbleRounded, "Rounded Speech Bubble", ShapeCategory.Callouts),
        new(ToolType.SpeechBubbleOval, "Oval Speech Bubble", ShapeCategory.Callouts),
        new(ToolType.ThoughtBubbleCloud, "Cloud Thought Bubble", ShapeCategory.Callouts),
        new(ToolType.PointerTagCallout, "Pointer Tag Callout", ShapeCategory.Callouts),
        new(ToolType.Heart, "Heart", ShapeCategory.Callouts),
        new(ToolType.LightningBolt, "Lightning Bolt", ShapeCategory.Callouts),
        new(ToolType.Sun, "Sun", ShapeCategory.Callouts),
        new(ToolType.MoonCrescent, "Moon / Crescent", ShapeCategory.Callouts),
        new(ToolType.CheckBadge, "Check Badge", ShapeCategory.Callouts),
        new(ToolType.WarningTriangle, "Warning Triangle", ShapeCategory.Callouts),
        new(ToolType.InfoPinMarker, "Info / Pin Marker", ShapeCategory.Callouts)
    ];

    public static bool SupportsDirectionalFlipH(GeometricShapeKind kind) => kind is
        GeometricShapeKind.RightTriangle or
        GeometricShapeKind.Parallelogram or
        GeometricShapeKind.BlockArrowRight or
        GeometricShapeKind.BlockArrowLeft or
        GeometricShapeKind.UTurnArrow or
        GeometricShapeKind.BentRightArrow or
        GeometricShapeKind.ChevronArrow or
        GeometricShapeKind.FlowDocument or
        GeometricShapeKind.FlowMultiDocument or
        GeometricShapeKind.FlowInputOutput or
        GeometricShapeKind.FlowManualInput or
        GeometricShapeKind.FlowDelay or
        GeometricShapeKind.SpeechBubbleRect or
        GeometricShapeKind.SpeechBubbleRounded or
        GeometricShapeKind.SpeechBubbleOval or
        GeometricShapeKind.ThoughtBubbleCloud or
        GeometricShapeKind.PointerTagCallout or
        GeometricShapeKind.LightningBolt or
        GeometricShapeKind.MoonCrescent or
        GeometricShapeKind.CheckBadge;

    public static bool SupportsDirectionalFlipV(GeometricShapeKind kind) => kind is
        GeometricShapeKind.Triangle or
        GeometricShapeKind.RightTriangle or
        GeometricShapeKind.InvertedTriangle or
        GeometricShapeKind.Trapezoid or
        GeometricShapeKind.Pentagon or
        GeometricShapeKind.Heptagon or
        GeometricShapeKind.BlockArrowUp or
        GeometricShapeKind.BlockArrowDown or
        GeometricShapeKind.UTurnArrow or
        GeometricShapeKind.BentRightArrow or
        GeometricShapeKind.FlowDocument or
        GeometricShapeKind.FlowMultiDocument or
        GeometricShapeKind.FlowDatabase or
        GeometricShapeKind.FlowManualInput or
        GeometricShapeKind.Star5 or
        GeometricShapeKind.ShieldCrest or
        GeometricShapeKind.RibbonBanner or
        GeometricShapeKind.BookmarkTag or
        GeometricShapeKind.SpeechBubbleRect or
        GeometricShapeKind.SpeechBubbleRounded or
        GeometricShapeKind.SpeechBubbleOval or
        GeometricShapeKind.ThoughtBubbleCloud or
        GeometricShapeKind.PointerTagCallout or
        GeometricShapeKind.Heart or
        GeometricShapeKind.LightningBolt or
        GeometricShapeKind.WarningTriangle or
        GeometricShapeKind.InfoPinMarker;

    public static LineShapeKind MapLineKind(ToolType tool) => tool switch
    {
        ToolType.Line => LineShapeKind.Line,
        ToolType.DashedLine => LineShapeKind.DashedLine,
        ToolType.CurvedLine => LineShapeKind.CurvedLine,
        ToolType.ElbowConnector => LineShapeKind.ElbowConnector,
        ToolType.Arrow => LineShapeKind.Arrow,
        ToolType.DoubleArrow => LineShapeKind.DoubleArrow,
        ToolType.CurvedArrow => LineShapeKind.CurvedArrow,
        ToolType.ElbowArrow => LineShapeKind.ElbowArrow,
        ToolType.DimensionLine => LineShapeKind.DimensionLine,
        ToolType.BraceBracketLine => LineShapeKind.BraceBracketLine,
        _ => LineShapeKind.Arrow
    };

    public static GeometricShapeKind MapGeometricKind(ToolType tool) => tool switch
    {
        ToolType.Rectangle => GeometricShapeKind.Rectangle,
        ToolType.RoundedRectangle => GeometricShapeKind.RoundedRectangle,
        ToolType.SnippedCornerRect => GeometricShapeKind.SnippedCornerRect,
        ToolType.Ellipse => GeometricShapeKind.Ellipse,
        ToolType.Triangle => GeometricShapeKind.Triangle,
        ToolType.RightTriangle => GeometricShapeKind.RightTriangle,
        ToolType.InvertedTriangle => GeometricShapeKind.InvertedTriangle,
        ToolType.Diamond => GeometricShapeKind.Diamond,
        ToolType.Parallelogram => GeometricShapeKind.Parallelogram,
        ToolType.Trapezoid => GeometricShapeKind.Trapezoid,
        ToolType.Pentagon => GeometricShapeKind.Pentagon,
        ToolType.Hexagon => GeometricShapeKind.Hexagon,
        ToolType.Heptagon => GeometricShapeKind.Heptagon,
        ToolType.Octagon => GeometricShapeKind.Octagon,
        ToolType.BlockArrowRight => GeometricShapeKind.BlockArrowRight,
        ToolType.BlockArrowLeft => GeometricShapeKind.BlockArrowLeft,
        ToolType.BlockArrowUp => GeometricShapeKind.BlockArrowUp,
        ToolType.BlockArrowDown => GeometricShapeKind.BlockArrowDown,
        ToolType.BlockArrowLeftRight => GeometricShapeKind.BlockArrowLeftRight,
        ToolType.BlockArrowUpDown => GeometricShapeKind.BlockArrowUpDown,
        ToolType.QuadArrow => GeometricShapeKind.QuadArrow,
        ToolType.UTurnArrow => GeometricShapeKind.UTurnArrow,
        ToolType.BentRightArrow => GeometricShapeKind.BentRightArrow,
        ToolType.ChevronArrow => GeometricShapeKind.ChevronArrow,
        ToolType.FlowProcess => GeometricShapeKind.FlowProcess,
        ToolType.FlowDecision => GeometricShapeKind.FlowDecision,
        ToolType.FlowTerminator => GeometricShapeKind.FlowTerminator,
        ToolType.FlowDocument => GeometricShapeKind.FlowDocument,
        ToolType.FlowMultiDocument => GeometricShapeKind.FlowMultiDocument,
        ToolType.FlowDatabase => GeometricShapeKind.FlowDatabase,
        ToolType.FlowInputOutput => GeometricShapeKind.FlowInputOutput,
        ToolType.FlowPredefinedProcess => GeometricShapeKind.FlowPredefinedProcess,
        ToolType.FlowPreparation => GeometricShapeKind.FlowPreparation,
        ToolType.FlowManualInput => GeometricShapeKind.FlowManualInput,
        ToolType.FlowDelay => GeometricShapeKind.FlowDelay,
        ToolType.FlowLoopNode => GeometricShapeKind.FlowLoopNode,
        ToolType.Star4 => GeometricShapeKind.Star4,
        ToolType.Star5 => GeometricShapeKind.Star5,
        ToolType.Star6 => GeometricShapeKind.Star6,
        ToolType.Star8 => GeometricShapeKind.Star8,
        ToolType.Burst12 => GeometricShapeKind.Burst12,
        ToolType.ShieldCrest => GeometricShapeKind.ShieldCrest,
        ToolType.RibbonBanner => GeometricShapeKind.RibbonBanner,
        ToolType.BookmarkTag => GeometricShapeKind.BookmarkTag,
        ToolType.PlusCross => GeometricShapeKind.PlusCross,
        ToolType.RingDonut => GeometricShapeKind.RingDonut,
        ToolType.SpeechBubbleRect => GeometricShapeKind.SpeechBubbleRect,
        ToolType.SpeechBubbleRounded => GeometricShapeKind.SpeechBubbleRounded,
        ToolType.SpeechBubbleOval => GeometricShapeKind.SpeechBubbleOval,
        ToolType.ThoughtBubbleCloud => GeometricShapeKind.ThoughtBubbleCloud,
        ToolType.PointerTagCallout => GeometricShapeKind.PointerTagCallout,
        ToolType.Heart => GeometricShapeKind.Heart,
        ToolType.LightningBolt => GeometricShapeKind.LightningBolt,
        ToolType.Sun => GeometricShapeKind.Sun,
        ToolType.MoonCrescent => GeometricShapeKind.MoonCrescent,
        ToolType.CheckBadge => GeometricShapeKind.CheckBadge,
        ToolType.WarningTriangle => GeometricShapeKind.WarningTriangle,
        ToolType.InfoPinMarker => GeometricShapeKind.InfoPinMarker,
        _ => GeometricShapeKind.Rectangle
    };

    /// <summary>
    /// Generates crisp monochrome SVG path data directly from ShapeGeometryBuilder in an 18x18 icon coordinate box.
    /// </summary>
    public static string GetIconSvgPathData(ToolType tool) =>
        IconSvgCache.GetOrAdd(tool, static t =>
        {
            if (t.IsLineBasedShape())
                return BuildLineIconSvg(MapLineKind(t));

            using var path = BuildPath(MapGeometricKind(t), new SKRect(2.0f, 2.0f, 16.0f, 16.0f));
            return path.ToSvgPathData();
        });

    private static string BuildLineIconSvg(LineShapeKind kind) => kind switch
    {
        LineShapeKind.Line => "M3,15 L15,3",
        LineShapeKind.DashedLine => "M3,15 L6.2,11.8 M7.8,10.2 L10.6,7.4 M12.2,5.8 L15,3",
        LineShapeKind.CurvedLine => "M2.5,14.5 Q5,2.5 15.5,5.5",
        LineShapeKind.ElbowConnector => "M3,14 L9,14 L9,4 L15,4",
        LineShapeKind.Arrow => "M3,15 L15,3 M9.5,3 L15,3 L15,8.5",
        LineShapeKind.DoubleArrow => "M3,15 L15,3 M9.5,3 L15,3 L15,8.5 M3,9.5 L3,15 L8.5,15",
        LineShapeKind.CurvedArrow => "M2.5,14.5 Q5,3 15,5.5 M10.5,3 L15.2,5.5 L11.5,9",
        LineShapeKind.ElbowArrow => "M3,14 L9,14 L9,4 L15,4 M12,1.5 L15,4 L12,6.5",
        LineShapeKind.DimensionLine => "M2.5,4 L2.5,14 M15.5,4 L15.5,14 M2.5,9 L15.5,9 M5.5,6.5 L2.5,9 L5.5,11.5 M12.5,6.5 L15.5,9 L12.5,11.5",
        LineShapeKind.BraceBracketLine => "M12,2.5 C9,2.5 9,4.5 9,6.5 C9,8.2 7.5,9 6,9 C7.5,9 9,9.8 9,11.5 C9,13.5 9,15.5 12,15.5",
        _ => "M3,15 L15,3"
    };

    /// <summary>
    /// Builds the mathematical SKPath for any of the 58 geometric shapes.
    /// </summary>
    public static SKPath BuildPath(GeometricShapeKind kind, SKRect rawRect)
    {
        var r = rawRect.Standardized;
        var path = new SKPath();
        if (r.Width < 0.5f || r.Height < 0.5f)
            return path;

        float l = r.Left, t = r.Top, w = r.Width, h = r.Height, ri = r.Right, b = r.Bottom;

        switch (kind)
        {
            // --- BASIC & POLYGONS (14) ---
            case GeometricShapeKind.Rectangle:
            case GeometricShapeKind.FlowProcess:
                path.AddRect(r);
                break;

            case GeometricShapeKind.RoundedRectangle:
                {
                    float cr = Math.Min(16f, Math.Min(w, h) * 0.22f);
                    path.AddRoundRect(r, cr, cr);
                    break;
                }

            case GeometricShapeKind.SnippedCornerRect:
                {
                    float s = Math.Min(w, h) * 0.22f;
                    path.MoveTo(l + s, t);
                    path.LineTo(ri - s, t);
                    path.LineTo(ri, t + s);
                    path.LineTo(ri, b - s);
                    path.LineTo(ri - s, b);
                    path.LineTo(l + s, b);
                    path.LineTo(l, b - s);
                    path.LineTo(l, t + s);
                    path.Close();
                    break;
                }

            case GeometricShapeKind.Ellipse:
                path.AddOval(r);
                break;

            case GeometricShapeKind.Triangle:
                path.MoveTo(r.MidX, t);
                path.LineTo(ri, b);
                path.LineTo(l, b);
                path.Close();
                break;

            case GeometricShapeKind.RightTriangle:
                path.MoveTo(l, t);
                path.LineTo(ri, b);
                path.LineTo(l, b);
                path.Close();
                break;

            case GeometricShapeKind.InvertedTriangle:
                path.MoveTo(l, t);
                path.LineTo(ri, t);
                path.LineTo(r.MidX, b);
                path.Close();
                break;

            case GeometricShapeKind.Diamond:
            case GeometricShapeKind.FlowDecision:
                path.MoveTo(r.MidX, t);
                path.LineTo(ri, r.MidY);
                path.LineTo(r.MidX, b);
                path.LineTo(l, r.MidY);
                path.Close();
                break;

            case GeometricShapeKind.Parallelogram:
            case GeometricShapeKind.FlowInputOutput:
                {
                    float skew = w * 0.20f;
                    path.MoveTo(l + skew, t);
                    path.LineTo(ri, t);
                    path.LineTo(ri - skew, b);
                    path.LineTo(l, b);
                    path.Close();
                    break;
                }

            case GeometricShapeKind.Trapezoid:
                {
                    float inset = w * 0.18f;
                    path.MoveTo(l + inset, t);
                    path.LineTo(ri - inset, t);
                    path.LineTo(ri, b);
                    path.LineTo(l, b);
                    path.Close();
                    break;
                }

            case GeometricShapeKind.Pentagon:
                AddRegularPolygon(path, r, 5, -MathF.PI * 0.5f);
                break;
            case GeometricShapeKind.Hexagon:
                AddRegularPolygon(path, r, 6, 0f);
                break;
            case GeometricShapeKind.Heptagon:
                AddRegularPolygon(path, r, 7, -MathF.PI * 0.5f);
                break;
            case GeometricShapeKind.Octagon:
                AddRegularPolygon(path, r, 8, MathF.PI / 8f);
                break;

            // --- BLOCK & UI ARROWS (10) ---
            case GeometricShapeKind.BlockArrowRight:
                AddBlockArrowRight(path, r);
                break;
            case GeometricShapeKind.BlockArrowLeft:
                AddBlockArrowLeft(path, r);
                break;
            case GeometricShapeKind.BlockArrowUp:
                AddBlockArrowUp(path, r);
                break;
            case GeometricShapeKind.BlockArrowDown:
                AddBlockArrowDown(path, r);
                break;
            case GeometricShapeKind.BlockArrowLeftRight:
                {
                    float st = t + h * 0.30f, sb = b - h * 0.30f, hl = l + w * 0.28f, hr = ri - w * 0.28f;
                    path.MoveTo(l, r.MidY);
                    path.LineTo(hl, t);
                    path.LineTo(hl, st);
                    path.LineTo(hr, st);
                    path.LineTo(hr, t);
                    path.LineTo(ri, r.MidY);
                    path.LineTo(hr, b);
                    path.LineTo(hr, sb);
                    path.LineTo(hl, sb);
                    path.LineTo(hl, b);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.BlockArrowUpDown:
                {
                    float sl = l + w * 0.30f, sr = ri - w * 0.30f, ht = t + h * 0.28f, hb = b - h * 0.28f;
                    path.MoveTo(r.MidX, t);
                    path.LineTo(ri, ht);
                    path.LineTo(sr, ht);
                    path.LineTo(sr, hb);
                    path.LineTo(ri, hb);
                    path.LineTo(r.MidX, b);
                    path.LineTo(l, hb);
                    path.LineTo(sl, hb);
                    path.LineTo(sl, ht);
                    path.LineTo(l, ht);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.QuadArrow:
                {
                    float aw = w * 0.14f, ah = h * 0.14f, hw = w * 0.24f, hh = h * 0.24f;
                    float cx = r.MidX, cy = r.MidY;
                    path.MoveTo(cx, t);
                    path.LineTo(cx + hw, t + hh);
                    path.LineTo(cx + aw, t + hh);
                    path.LineTo(cx + aw, cy - ah);
                    path.LineTo(ri - hw, cy - ah);
                    path.LineTo(ri - hw, cy - hh);
                    path.LineTo(ri, cy);
                    path.LineTo(ri - hw, cy + hh);
                    path.LineTo(ri - hw, cy + ah);
                    path.LineTo(cx + aw, cy + ah);
                    path.LineTo(cx + aw, b - hh);
                    path.LineTo(cx + hw, b - hh);
                    path.LineTo(cx, b);
                    path.LineTo(cx - hw, b - hh);
                    path.LineTo(cx - aw, b - hh);
                    path.LineTo(cx - aw, cy + ah);
                    path.LineTo(l + hw, cy + ah);
                    path.LineTo(l + hw, cy + hh);
                    path.LineTo(l, cy);
                    path.LineTo(l + hw, cy - hh);
                    path.LineTo(l + hw, cy - ah);
                    path.LineTo(cx - aw, cy - ah);
                    path.LineTo(cx - aw, t + hh);
                    path.LineTo(cx - hw, t + hh);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.UTurnArrow:
                {
                    float sw = Math.Min(w * 0.22f, h * 0.28f);
                    float arcH = h * 0.36f;
                    float innerTop = Math.Min(t + sw, t + arcH * 1.4f);
                    float innerBot = Math.Max(innerTop + 4f, t + arcH * 1.85f);
                    float innerLeft = l + sw;
                    float innerRight = Math.Max(innerLeft + 4f, ri - sw * 1.4f);
                    path.MoveTo(innerLeft, b);
                    path.LineTo(innerLeft, t + arcH);
                    path.ArcTo(new SKRect(innerLeft, innerTop, innerRight, innerBot), 180, 180, false);
                    path.LineTo(innerRight, b - h * 0.30f);
                    path.LineTo(ri - sw * 2.1f, b - h * 0.30f);
                    path.LineTo(ri - sw * 0.9f, b);
                    path.LineTo(ri, b - h * 0.30f);
                    path.LineTo(ri - sw * 0.45f, b - h * 0.30f);
                    path.LineTo(ri - sw * 0.45f, t + arcH);
                    path.ArcTo(new SKRect(l, t, Math.Max(l + 4f, ri - sw * 0.45f), t + arcH * 2.1f), 0, -180, false);
                    path.LineTo(l, b);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.BentRightArrow:
                {
                    float sw = w * 0.22f, sh = h * 0.24f;
                    float headX = l + w * 0.64f;
                    path.MoveTo(l, b);
                    path.LineTo(l, t + sh * 0.6f);
                    path.LineTo(headX, t + sh * 0.6f);
                    path.LineTo(headX, t);
                    path.LineTo(ri, t + sh * 1.1f);
                    path.LineTo(headX, t + sh * 2.2f);
                    path.LineTo(headX, t + sh * 1.6f);
                    path.LineTo(l + sw, t + sh * 1.6f);
                    path.LineTo(l + sw, b);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.ChevronArrow:
                {
                    float tip = w * 0.28f;
                    path.MoveTo(l, t);
                    path.LineTo(ri - tip, t);
                    path.LineTo(ri, r.MidY);
                    path.LineTo(ri - tip, b);
                    path.LineTo(l, b);
                    path.LineTo(l + tip, r.MidY);
                    path.Close();
                    break;
                }

            // --- FLOWCHART & TECHNICAL DIAGRAMS (12) ---
            case GeometricShapeKind.FlowTerminator:
                {
                    float rad = Math.Min(w, h) * 0.5f;
                    path.AddRoundRect(r, rad, rad);
                    break;
                }
            case GeometricShapeKind.FlowDocument:
                {
                    float waveH = h * 0.16f;
                    path.MoveTo(l, t);
                    path.LineTo(ri, t);
                    path.LineTo(ri, b - waveH);
                    path.CubicTo(l + w * 0.72f, b - waveH * 2.2f, l + w * 0.35f, b + waveH * 0.8f, l, b - waveH * 0.6f);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.FlowMultiDocument:
                {
                    float off = Math.Min(w, h) * 0.12f;
                    var front = new SKRect(l, t + off, ri - off, b);
                    float waveH = front.Height * 0.16f;
                    path.MoveTo(front.Left, front.Top);
                    path.LineTo(front.Right, front.Top);
                    path.LineTo(front.Right, front.Bottom - waveH);
                    path.CubicTo(front.Left + front.Width * 0.72f, front.Bottom - waveH * 2.1f, front.Left + front.Width * 0.32f, front.Bottom + waveH * 0.7f, front.Left, front.Bottom - waveH * 0.5f);
                    path.Close();
                    // Back sheet edge
                    path.MoveTo(l + off, t + off);
                    path.LineTo(l + off, t);
                    path.LineTo(ri, t);
                    path.LineTo(ri, b - off * 1.4f);
                    path.LineTo(front.Right, b - off * 1.4f);
                    break;
                }
            case GeometricShapeKind.FlowDatabase:
                {
                    float ry = Math.Max(2f, h * 0.16f);
                    var topOval = new SKRect(l, t, ri, t + ry * 2f);
                    var botOval = new SKRect(l, b - ry * 2f, ri, b);
                    path.MoveTo(l, t + ry);
                    path.ArcTo(topOval, 180, 180, false);
                    path.LineTo(ri, b - ry);
                    path.ArcTo(botOval, 0, 180, false);
                    path.Close();
                    // Front rim line of top cylinder ellipse
                    path.MoveTo(l, t + ry);
                    path.ArcTo(topOval, 180, -180, false);
                    break;
                }
            case GeometricShapeKind.FlowPredefinedProcess:
                {
                    float bar = w * 0.16f;
                    path.AddRect(r);
                    path.MoveTo(l + bar, t);
                    path.LineTo(l + bar, b);
                    path.MoveTo(ri - bar, t);
                    path.LineTo(ri - bar, b);
                    break;
                }
            case GeometricShapeKind.FlowPreparation:
                {
                    float bevel = w * 0.22f;
                    path.MoveTo(l + bevel, t);
                    path.LineTo(ri - bevel, t);
                    path.LineTo(ri, r.MidY);
                    path.LineTo(ri - bevel, b);
                    path.LineTo(l + bevel, b);
                    path.LineTo(l, r.MidY);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.FlowManualInput:
                {
                    path.MoveTo(l, t + h * 0.24f);
                    path.LineTo(ri, t);
                    path.LineTo(ri, b);
                    path.LineTo(l, b);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.FlowDelay:
                {
                    float rx = w * 0.42f;
                    path.MoveTo(l, t);
                    path.LineTo(ri - rx, t);
                    path.ArcTo(new SKRect(ri - rx * 2f, t, ri, b), -90, 180, false);
                    path.LineTo(l, b);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.FlowLoopNode:
                {
                    float side = Math.Min(w, h);
                    var sq = new SKRect(r.MidX - side * 0.5f, r.MidY - side * 0.5f, r.MidX + side * 0.5f, r.MidY + side * 0.5f);
                    path.AddOval(sq);
                    float d = side * 0.34f;
                    path.MoveTo(r.MidX - d, r.MidY - d);
                    path.LineTo(r.MidX + d, r.MidY + d);
                    path.MoveTo(r.MidX + d, r.MidY - d);
                    path.LineTo(r.MidX - d, r.MidY + d);
                    break;
                }

            // --- STARS, BADGES & BANNERS (10) ---
            case GeometricShapeKind.Star4:
                AddStar(path, r, 4, 0.36f);
                break;
            case GeometricShapeKind.Star5:
                AddStar(path, r, 5, 0.42f);
                break;
            case GeometricShapeKind.Star6:
                AddStar(path, r, 6, 0.50f);
                break;
            case GeometricShapeKind.Star8:
                AddStar(path, r, 8, 0.54f);
                break;
            case GeometricShapeKind.Burst12:
                AddStar(path, r, 12, 0.72f);
                break;
            case GeometricShapeKind.ShieldCrest:
                {
                    path.MoveTo(r.MidX, t);
                    path.LineTo(ri, t + h * 0.18f);
                    path.LineTo(ri, t + h * 0.52f);
                    path.QuadTo(ri, b - h * 0.14f, r.MidX, b);
                    path.QuadTo(l, b - h * 0.14f, l, t + h * 0.52f);
                    path.LineTo(l, t + h * 0.18f);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.RibbonBanner:
                {
                    float wing = w * 0.18f;
                    float bh = h * 0.62f;
                    float bt = t + (h - bh) * 0.5f;
                    path.MoveTo(l, bt);
                    path.LineTo(ri, bt);
                    path.LineTo(ri - wing, r.MidY);
                    path.LineTo(ri, bt + bh);
                    path.LineTo(l, bt + bh);
                    path.LineTo(l + wing, r.MidY);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.BookmarkTag:
                {
                    path.MoveTo(l + w * 0.14f, t);
                    path.LineTo(ri - w * 0.14f, t);
                    path.LineTo(ri - w * 0.14f, b);
                    path.LineTo(r.MidX, b - h * 0.26f);
                    path.LineTo(l + w * 0.14f, b);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.PlusCross:
                {
                    float a = w * 0.33f, c = h * 0.33f;
                    path.MoveTo(l + a, t);
                    path.LineTo(ri - a, t);
                    path.LineTo(ri - a, t + c);
                    path.LineTo(ri, t + c);
                    path.LineTo(ri, b - c);
                    path.LineTo(ri - a, b - c);
                    path.LineTo(ri - a, b);
                    path.LineTo(l + a, b);
                    path.LineTo(l + a, b - c);
                    path.LineTo(l, b - c);
                    path.LineTo(l, t + c);
                    path.LineTo(l + a, t + c);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.RingDonut:
                {
                    path.FillType = SKPathFillType.EvenOdd;
                    path.AddOval(r);
                    float ix = w * 0.24f, iy = h * 0.24f;
                    if (w > ix * 2f + 2f && h > iy * 2f + 2f)
                        path.AddOval(new SKRect(l + ix, t + iy, ri - ix, b - iy));
                    break;
                }

            // --- CALLOUTS & SYMBOLS (12) ---
            case GeometricShapeKind.SpeechBubbleRect:
                AddSpeechBubbleRect(path, r, cornerRatio: 0f);
                break;
            case GeometricShapeKind.SpeechBubbleRounded:
                AddSpeechBubbleRect(path, r, cornerRatio: 0.24f);
                break;
            case GeometricShapeKind.SpeechBubbleOval:
                AddSpeechBubbleOval(path, r);
                break;
            case GeometricShapeKind.ThoughtBubbleCloud:
                AddThoughtBubbleCloud(path, r);
                break;
            case GeometricShapeKind.PointerTagCallout:
                {
                    float tip = w * 0.24f;
                    path.MoveTo(l + tip, t);
                    path.LineTo(ri, t);
                    path.LineTo(ri, b);
                    path.LineTo(l + tip, b);
                    path.LineTo(l, r.MidY);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.Heart:
                AddHeart(path, r);
                break;
            case GeometricShapeKind.LightningBolt:
                AddLightningBolt(path, r);
                break;
            case GeometricShapeKind.Sun:
                {
                    float rx = w * 0.24f, ry = h * 0.24f;
                    path.AddOval(new SKRect(r.MidX - rx, r.MidY - ry, r.MidX + rx, r.MidY + ry));
                    for (int i = 0; i < 8; i++)
                    {
                        float a = i * MathF.PI / 4f;
                        path.MoveTo(r.MidX + MathF.Cos(a) * rx * 1.38f, r.MidY + MathF.Sin(a) * ry * 1.38f);
                        path.LineTo(r.MidX + MathF.Cos(a) * (w * 0.49f), r.MidY + MathF.Sin(a) * (h * 0.49f));
                    }
                    break;
                }
            case GeometricShapeKind.MoonCrescent:
                {
                    using var full = new SKPath();
                    full.AddOval(r);
                    using var cut = new SKPath();
                    cut.AddOval(new SKRect(l + w * 0.28f, t - h * 0.08f, ri + w * 0.22f, b - h * 0.08f));
                    using var diff = full.Op(cut, SKPathOp.Difference);
                    if (diff is not null) path.AddPath(diff);
                    else path.AddOval(r);
                    break;
                }
            case GeometricShapeKind.CheckBadge:
                {
                    path.AddOval(r);
                    path.MoveTo(l + w * 0.28f, r.MidY + h * 0.02f);
                    path.LineTo(l + w * 0.44f, b - h * 0.28f);
                    path.LineTo(ri - w * 0.25f, t + h * 0.30f);
                    break;
                }
            case GeometricShapeKind.WarningTriangle:
                {
                    path.MoveTo(r.MidX, t);
                    path.LineTo(ri, b);
                    path.LineTo(l, b);
                    path.Close();
                    path.MoveTo(r.MidX, t + h * 0.38f);
                    path.LineTo(r.MidX, b - h * 0.28f);
                    path.AddCircle(r.MidX, b - h * 0.14f, Math.Max(0.75f, Math.Min(w, h) * 0.04f));
                    break;
                }
            case GeometricShapeKind.InfoPinMarker:
                {
                    float cr = Math.Min(w, h) * 0.34f;
                    float cy = t + cr;
                    path.FillType = SKPathFillType.EvenOdd;
                    path.MoveTo(r.MidX, b);
                    path.CubicTo(r.MidX - cr * 0.55f, cy + cr * 1.25f, r.MidX - cr, cy + cr * 0.55f, r.MidX - cr, cy);
                    path.ArcTo(new SKRect(r.MidX - cr, cy - cr, r.MidX + cr, cy + cr), 180, 180, false);
                    path.CubicTo(r.MidX + cr, cy + cr * 0.55f, r.MidX + cr * 0.55f, cy + cr * 1.25f, r.MidX, b);
                    path.Close();
                    path.AddCircle(r.MidX, cy, cr * 0.36f, SKPathDirection.CounterClockwise);
                    break;
                }
        }

        return path;
    }

    public static bool HasSeparateFillSilhouette(GeometricShapeKind kind) => kind is
        GeometricShapeKind.FlowMultiDocument or
        GeometricShapeKind.FlowDatabase or
        GeometricShapeKind.FlowPredefinedProcess or
        GeometricShapeKind.FlowLoopNode or
        GeometricShapeKind.Sun or
        GeometricShapeKind.CheckBadge or
        GeometricShapeKind.WarningTriangle;

    /// <summary>
    /// Builds a clean, closed outer fill silhouette without open interior stroke contours
    /// so filling FlowDatabase, CheckBadge, Sun, etc. never punches counter-wound cutout holes.
    /// </summary>
    public static SKPath BuildFillSilhouettePath(GeometricShapeKind kind, SKRect rawRect)
    {
        if (!HasSeparateFillSilhouette(kind))
            return BuildPath(kind, rawRect);

        var r = rawRect.Standardized;
        var path = new SKPath();
        if (r.Width < 0.5f || r.Height < 0.5f)
            return path;

        float l = r.Left, t = r.Top, w = r.Width, h = r.Height, ri = r.Right, b = r.Bottom;
        switch (kind)
        {
            case GeometricShapeKind.FlowMultiDocument:
                {
                    float off = Math.Min(w, h) * 0.12f;
                    var front = new SKRect(l, t + off, ri - off, b);
                    float waveH = front.Height * 0.16f;
                    using var frontPath = new SKPath();
                    frontPath.MoveTo(front.Left, front.Top);
                    frontPath.LineTo(front.Right, front.Top);
                    frontPath.LineTo(front.Right, front.Bottom - waveH);
                    frontPath.CubicTo(front.Left + front.Width * 0.72f, front.Bottom - waveH * 2.1f, front.Left + front.Width * 0.32f, front.Bottom + waveH * 0.7f, front.Left, front.Bottom - waveH * 0.5f);
                    frontPath.Close();

                    using var backPath = new SKPath();
                    backPath.AddRect(new SKRect(l + off, t, ri, b - off * 1.4f));
                    using var merged = frontPath.Op(backPath, SKPathOp.Union);
                    if (merged is not null) path.AddPath(merged);
                    else path.AddPath(frontPath);
                    break;
                }
            case GeometricShapeKind.FlowDatabase:
                {
                    float ry = Math.Max(2f, h * 0.16f);
                    var topOval = new SKRect(l, t, ri, t + ry * 2f);
                    var botOval = new SKRect(l, b - ry * 2f, ri, b);
                    path.MoveTo(l, t + ry);
                    path.ArcTo(topOval, 180, 180, false);
                    path.LineTo(ri, b - ry);
                    path.ArcTo(botOval, 0, 180, false);
                    path.Close();
                    break;
                }
            case GeometricShapeKind.FlowPredefinedProcess:
                path.AddRect(r);
                break;
            case GeometricShapeKind.FlowLoopNode:
                {
                    float side = Math.Min(w, h);
                    path.AddOval(new SKRect(r.MidX - side * 0.5f, r.MidY - side * 0.5f, r.MidX + side * 0.5f, r.MidY + side * 0.5f));
                    break;
                }
            case GeometricShapeKind.Sun:
                {
                    float rx = w * 0.24f, ry = h * 0.24f;
                    path.AddOval(new SKRect(r.MidX - rx, r.MidY - ry, r.MidX + rx, r.MidY + ry));
                    break;
                }
            case GeometricShapeKind.CheckBadge:
                path.AddOval(r);
                break;
            case GeometricShapeKind.WarningTriangle:
                path.MoveTo(r.MidX, t);
                path.LineTo(ri, b);
                path.LineTo(l, b);
                path.Close();
                break;
        }
        return path;
    }

    /// <summary>
    /// Builds interior stroke-only detail marks so SolidFill + NoOutline still renders inner symbols crisply.
    /// </summary>
    public static SKPath? BuildInteriorDetailPath(GeometricShapeKind kind, SKRect rawRect)
    {
        var r = rawRect.Standardized;
        if (r.Width < 2f || r.Height < 2f)
            return null;

        float l = r.Left, t = r.Top, w = r.Width, h = r.Height, ri = r.Right, b = r.Bottom;
        switch (kind)
        {
            case GeometricShapeKind.FlowDatabase:
                {
                    var p = new SKPath();
                    float ry = Math.Max(2f, h * 0.16f);
                    p.MoveTo(l, t + ry);
                    p.ArcTo(new SKRect(l, t, ri, t + ry * 2f), 180, -180, false);
                    return p;
                }
            case GeometricShapeKind.FlowPredefinedProcess:
                {
                    var p = new SKPath();
                    float bar = w * 0.16f;
                    p.MoveTo(l + bar, t);
                    p.LineTo(l + bar, b);
                    p.MoveTo(ri - bar, t);
                    p.LineTo(ri - bar, b);
                    return p;
                }
            case GeometricShapeKind.FlowLoopNode:
                {
                    var p = new SKPath();
                    float d = Math.Min(w, h) * 0.34f;
                    p.MoveTo(r.MidX - d, r.MidY - d);
                    p.LineTo(r.MidX + d, r.MidY + d);
                    p.MoveTo(r.MidX + d, r.MidY - d);
                    p.LineTo(r.MidX - d, r.MidY + d);
                    return p;
                }
            case GeometricShapeKind.Sun:
                {
                    var p = new SKPath();
                    float rx = w * 0.24f, ry = h * 0.24f;
                    for (int i = 0; i < 8; i++)
                    {
                        float a = i * MathF.PI / 4f;
                        p.MoveTo(r.MidX + MathF.Cos(a) * rx * 1.38f, r.MidY + MathF.Sin(a) * ry * 1.38f);
                        p.LineTo(r.MidX + MathF.Cos(a) * (w * 0.49f), r.MidY + MathF.Sin(a) * (h * 0.49f));
                    }
                    return p;
                }
            case GeometricShapeKind.CheckBadge:
                {
                    var p = new SKPath();
                    p.MoveTo(l + w * 0.28f, r.MidY + h * 0.02f);
                    p.LineTo(l + w * 0.44f, b - h * 0.28f);
                    p.LineTo(ri - w * 0.25f, t + h * 0.30f);
                    return p;
                }
            case GeometricShapeKind.WarningTriangle:
                {
                    var p = new SKPath();
                    p.MoveTo(r.MidX, t + h * 0.38f);
                    p.LineTo(r.MidX, b - h * 0.28f);
                    p.AddCircle(r.MidX, b - h * 0.14f, Math.Max(0.75f, Math.Min(w, h) * 0.04f));
                    return p;
                }
            default:
                return null;
        }
    }

    private static void AddRegularPolygon(SKPath path, SKRect r, int sides, float startAngle)
    {
        float cx = r.MidX, cy = r.MidY;
        float rx = Math.Max(r.Width * 0.5f, 1f), ry = Math.Max(r.Height * 0.5f, 1f);
        for (int i = 0; i < sides; i++)
        {
            float a = startAngle + i * (2f * MathF.PI / sides);
            float x = cx + MathF.Cos(a) * rx;
            float y = cy + MathF.Sin(a) * ry;
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }
        path.Close();
    }

    private static void AddStar(SKPath path, SKRect r, int points, float innerRatio)
    {
        float cx = r.MidX, cy = r.MidY;
        float outerRx = Math.Max(r.Width * 0.5f, 1f), outerRy = Math.Max(r.Height * 0.5f, 1f);
        float innerRx = outerRx * innerRatio, innerRy = outerRy * innerRatio;
        int total = points * 2;
        for (int i = 0; i < total; i++)
        {
            float a = -MathF.PI * 0.5f + i * (MathF.PI / points);
            float rx = (i % 2 == 0) ? outerRx : innerRx;
            float ry = (i % 2 == 0) ? outerRy : innerRy;
            float x = cx + MathF.Cos(a) * rx;
            float y = cy + MathF.Sin(a) * ry;
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }
        path.Close();
    }

    private static void AddBlockArrowRight(SKPath path, SKRect r)
    {
        float st = r.Top + r.Height * 0.28f, sb = r.Bottom - r.Height * 0.28f, hx = r.Left + r.Width * 0.56f;
        path.MoveTo(r.Left, st); path.LineTo(hx, st); path.LineTo(hx, r.Top);
        path.LineTo(r.Right, r.MidY); path.LineTo(hx, r.Bottom); path.LineTo(hx, sb); path.LineTo(r.Left, sb);
        path.Close();
    }

    private static void AddBlockArrowLeft(SKPath path, SKRect r)
    {
        float st = r.Top + r.Height * 0.28f, sb = r.Bottom - r.Height * 0.28f, hx = r.Right - r.Width * 0.56f;
        path.MoveTo(r.Right, st); path.LineTo(hx, st); path.LineTo(hx, r.Top);
        path.LineTo(r.Left, r.MidY); path.LineTo(hx, r.Bottom); path.LineTo(hx, sb); path.LineTo(r.Right, sb);
        path.Close();
    }

    private static void AddBlockArrowUp(SKPath path, SKRect r)
    {
        float sl = r.Left + r.Width * 0.28f, sr = r.Right - r.Width * 0.28f, hy = r.Bottom - r.Height * 0.56f;
        path.MoveTo(sl, r.Bottom); path.LineTo(sl, hy); path.LineTo(r.Left, hy);
        path.LineTo(r.MidX, r.Top); path.LineTo(r.Right, hy); path.LineTo(sr, hy); path.LineTo(sr, r.Bottom);
        path.Close();
    }

    private static void AddBlockArrowDown(SKPath path, SKRect r)
    {
        float sl = r.Left + r.Width * 0.28f, sr = r.Right - r.Width * 0.28f, hy = r.Top + r.Height * 0.56f;
        path.MoveTo(sl, r.Top); path.LineTo(sr, r.Top); path.LineTo(sr, hy);
        path.LineTo(r.Right, hy); path.LineTo(r.MidX, r.Bottom); path.LineTo(r.Left, hy); path.LineTo(sl, hy);
        path.Close();
    }

    private static void AddHeart(SKPath path, SKRect r)
    {
        float w = r.Width, h = r.Height, cx = r.MidX, topDipY = r.Top + h * 0.28f;
        path.MoveTo(cx, r.Bottom);
        path.CubicTo(r.Left - w * 0.04f, r.Top + h * 0.64f, r.Left + w * 0.02f, r.Top + h * 0.02f, cx, topDipY);
        path.CubicTo(r.Right - w * 0.02f, r.Top + h * 0.02f, r.Right + w * 0.04f, r.Top + h * 0.64f, cx, r.Bottom);
        path.Close();
    }

    private static void AddLightningBolt(SKPath path, SKRect r)
    {
        float l = r.Left, t = r.Top, w = r.Width, h = r.Height;
        path.MoveTo(l + w * 0.58f, t);
        path.LineTo(l + w * 0.14f, t + h * 0.54f);
        path.LineTo(l + w * 0.46f, t + h * 0.54f);
        path.LineTo(l + w * 0.32f, t + h);
        path.LineTo(l + w * 0.86f, t + h * 0.42f);
        path.LineTo(l + w * 0.52f, t + h * 0.42f);
        path.Close();
    }

    private static void AddSpeechBubbleRect(SKPath path, SKRect r, float cornerRatio)
    {
        float bodyBot = r.Top + r.Height * 0.78f;
        float bodyH = Math.Max(2f, bodyBot - r.Top);
        float cr = cornerRatio > 0.01f ? Math.Min(14f, Math.Min(r.Width * 0.45f, bodyH * 0.45f) * (cornerRatio / 0.22f)) : 0f;
        float minX = r.Left + cr;
        float maxX = Math.Max(minX, r.Right - cr);
        float tailLeft = Math.Clamp(r.Left + Math.Max(cr + 1f, r.Width * 0.20f), minX, maxX);
        float tailRight = Math.Clamp(tailLeft + Math.Max(2f, r.Width * 0.20f), tailLeft, maxX);
        float tailTipX = r.Left + r.Width * 0.14f;

        path.MoveTo(r.Left + cr, r.Top);
        path.LineTo(r.Right - cr, r.Top);
        if (cr > 0f) path.QuadTo(r.Right, r.Top, r.Right, r.Top + cr);
        path.LineTo(r.Right, bodyBot - cr);
        if (cr > 0f) path.QuadTo(r.Right, bodyBot, r.Right - cr, bodyBot);
        path.LineTo(tailRight, bodyBot);
        path.LineTo(tailTipX, r.Bottom);
        path.LineTo(tailLeft, bodyBot);
        path.LineTo(r.Left + cr, bodyBot);
        if (cr > 0f) path.QuadTo(r.Left, bodyBot, r.Left, bodyBot - cr);
        path.LineTo(r.Left, r.Top + cr);
        if (cr > 0f) path.QuadTo(r.Left, r.Top, r.Left + cr, r.Top);
        path.Close();
    }

    private static void AddSpeechBubbleOval(SKPath path, SKRect r)
    {
        var ovalRect = new SKRect(r.Left, r.Top, r.Right, r.Top + r.Height * 0.78f);
        using var ovalPath = new SKPath();
        ovalPath.AddOval(ovalRect);

        using var tailPath = new SKPath();
        tailPath.MoveTo(r.Left + r.Width * 0.24f, ovalRect.Bottom - r.Height * 0.10f);
        tailPath.LineTo(r.Left + r.Width * 0.14f, r.Bottom);
        tailPath.LineTo(r.Left + r.Width * 0.42f, ovalRect.Bottom - r.Height * 0.06f);
        tailPath.Close();

        using var union = ovalPath.Op(tailPath, SKPathOp.Union);
        if (union is not null) path.AddPath(union);
        else path.AddOval(ovalRect);
    }

    private static void AddThoughtBubbleCloud(SKPath path, SKRect r)
    {
        float l = r.Left, t = r.Top, w = r.Width, h = r.Height;
        float ch = h * 0.74f;

        using var cloud = new SKPath();
        AddCloudLobe(cloud, l + w * 0.24f, t + ch * 0.56f, w * 0.22f, ch * 0.36f);
        AddCloudLobe(cloud, l + w * 0.42f, t + ch * 0.34f, w * 0.25f, ch * 0.34f);
        AddCloudLobe(cloud, l + w * 0.66f, t + ch * 0.38f, w * 0.22f, ch * 0.34f);
        AddCloudLobe(cloud, l + w * 0.78f, t + ch * 0.60f, w * 0.20f, ch * 0.34f);
        AddCloudLobe(cloud, l + w * 0.52f, t + ch * 0.66f, w * 0.28f, ch * 0.32f);

        path.AddPath(cloud);

        float d1 = Math.Max(1.1f, Math.Min(w, h) * 0.07f);
        float d2 = Math.Max(0.8f, d1 * 0.62f);
        path.AddCircle(l + w * 0.26f, t + h * 0.84f, d1);
        path.AddCircle(l + w * 0.16f, t + h * 0.94f, d2);
    }

    private static void AddCloudLobe(SKPath target, float cx, float cy, float rx, float ry)
    {
        using var lobe = new SKPath();
        lobe.AddOval(new SKRect(cx - rx, cy - ry, cx + rx, cy + ry));
        if (target.IsEmpty)
        {
            target.AddPath(lobe);
            return;
        }
        using var merged = target.Op(lobe, SKPathOp.Union);
        if (merged is not null)
        {
            target.Reset();
            target.AddPath(merged);
        }
        else
        {
            target.AddPath(lobe);
        }
    }
}
