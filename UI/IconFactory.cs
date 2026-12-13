using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using KRLZPen.Core.Models;
using KRLZPen.Rendering;

namespace KRLZPen.UI;

/// <summary>
/// Crisp uniform monochrome geometric vector icons (zero emojis, zero Unicode glyph hacks).
/// All SVG geometries are parsed once and cached frozen for zero per-frame parse overhead.
/// </summary>
public static class IconFactory
{
    private static readonly ConcurrentDictionary<string, Geometry> FrozenGeometryCache = new(StringComparer.Ordinal);

    private static Geometry ParseFrozenGeometry(string data) =>
        FrozenGeometryCache.GetOrAdd(data, static key =>
        {
            var g = Geometry.Parse(key);
            if (g.CanFreeze)
                g.Freeze();
            return g;
        });
    public static UIElement CreateToolIcon(ToolType tool, Brush brush, double size = 15)
    {
        if (tool == ToolType.CustomStamp)
            return MakeStrokePath("M3,3 L8,3 L8,8 L3,8 Z M10,3 L15,3 L15,8 L10,8 Z M3,10 L8,10 L8,15 L3,15 Z M12.5,10 L12.5,15 M10,12.5 L15,12.5", brush, size, 1.45);

        if (tool.IsShapeTool())
            return CreateShapeGeometryIcon(tool, brush, size);

        return tool switch
        {
            ToolType.Select => MakeFillPath("M4,2 L4,14.5 L7.6,11.2 L10.2,16.5 L12.3,15.5 L9.7,10.2 L14,10.2 Z", brush, size),
            ToolType.Brush => CreatePencilIcon(brush, size),
            ToolType.ObjectEraser => MakeStrokePath("M7,14.5 L3,10.5 L10.5,3 L16,8.5 L10,14.5 Z M7.5,6 L13,11.5 M3,16.5 L16,16.5", brush, size, 1.45),
            ToolType.AreaEraser => MakeStrokePath("M9,3 A6,6 0 1 1 8.99,3 Z M6.2,6.2 L11.8,11.8 M11.8,6.2 L6.2,11.8", brush, size, 1.45),

            // Marks & Stamps (all pure vector geometry, zero text glyphs)
            ToolType.Stamp => MakeStepBadgeIcon("1", brush, size),
            ToolType.Checkmark => MakeStrokePath("M3.2,9.5 L7.2,13.4 L15,4.8", brush, size, 1.8),
            ToolType.Cross => MakeStrokePath("M4,4 L14,14 M14,4 L4,14", brush, size, 1.75),
            ToolType.Question => MakeStrokePath("M6.4,6.4 A2.8,2.8 0 1 1 11.4,8.2 C10.4,9.3 9,9.6 9,11.4 M9,14.4 L9,14.8", brush, size, 1.65),
            ToolType.Exclamation => MakeStrokePath("M9,3.2 L9,11.2 M9,14.4 L9,14.8", brush, size, 1.85),
            ToolType.StarPin => CreateShapeGeometryIcon(ToolType.Star5, brush, size),
            ToolType.BlurRedact => MakeStrokePath("M3,4 L15,4 L15,14 L3,14 Z M7,4 L7,14 M11,4 L11,14 M3,9 L15,9", brush, size, 1.35),

            // Text, Presentation & Eyedropper
            ToolType.Text => MakeStrokePath("M3.5,4 L14.5,4 M9,4 L9,15 M6.5,15 L11.5,15", brush, size, 1.65),
            ToolType.Laser => MakeStrokePath("M9,2 L9,5 M9,13 L9,16 M2,9 L5,9 M13,9 L16,9 M4.2,4.2 L6.2,6.2 M11.8,11.8 L13.8,13.8 M13.8,4.2 L11.8,6.2 M6.2,11.8 L4.2,13.8 M9,7 A2,2 0 1 1 8.99,7 Z", brush, size, 1.4),
            ToolType.RegionScreenshot => MakeStrokePath("M3,6.5 L3,3 L6.5,3 M11.5,3 L15,3 L15,6.5 M15,11.5 L15,15 L11.5,15 M6.5,15 L3,15 L3,11.5 M6.5,9 A2.5,2.5 0 1 1 11.5,9 A2.5,2.5 0 1 1 6.5,9", brush, size, 1.45),
            ToolType.Eyedropper => CreateEyedropperIcon(brush, size),
            _ => MakeStrokePath("M4,4 L14,14", brush, size, 1.45)
        };
    }

    /// <summary>
    /// Crisp faceted Pencil vector icon for the dedicated Pencil dock button.
    /// </summary>
    public static UIElement CreatePencilIcon(Brush brush, double size = 15.5) =>
        MakeStrokePath("M13.2,2.4 L15.6,4.8 L6.4,14 L2.8,15.2 L4,11.6 Z M11.2,4.4 L13.6,6.8 M4.1,11.7 L6.3,13.9", brush, size, 1.42);

    /// <summary>
    /// Distinct curved artist Paint Brush vector icon for the dedicated Paint Brush dock button.
    /// </summary>
    public static UIElement CreatePaintBrushIcon(Brush brush, double size = 15.5) =>
        MakeStrokePath("M14.8,2.6 C15.6,3.4 15.4,4.6 14.4,5.6 L9.5,10.5 L7.5,8.5 L12.4,3.6 C13.4,2.6 14.2,2.0 14.8,2.6 Z M7.5,8.5 C5.4,9.0 4.2,10.6 4.0,12.4 C3.8,13.6 3.1,14.5 2.4,15.0 C4.5,15.4 7.4,15.0 8.8,13.5 C9.8,12.4 10.0,11.2 9.5,10.5", brush, size, 1.42);

    /// <summary>
    /// Renders one of the 24 crisp monochrome vector marks directly from VectorMarksRenderer SVG geometry.
    /// </summary>
    public static UIElement CreateVectorMarkIcon(VectorMarkKind kind, Brush brush, double size = 16)
    {
        string svg = VectorMarksRenderer.GetVectorMarkSvg(kind);
        Geometry geo;
        try
        {
            geo = ParseFrozenGeometry(svg);
        }
        catch
        {
            geo = ParseFrozenGeometry("M3,9.5 L7.2,13.5 L15,4.8");
        }

        return new Path
        {
            Data = geo,
            Stroke = brush,
            StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform
        };
    }

    /// <summary>
    /// Renders a uniform monochrome vector icon directly from ShapeGeometryBuilder in an 18x18 frame.
    /// </summary>
    public static UIElement CreateShapeGeometryIcon(ToolType shapeTool, Brush brush, double size = 16)
    {
        string svg = ShapeGeometryBuilder.GetIconSvgPathData(shapeTool);
        Geometry geo;
        try
        {
            geo = ParseFrozenGeometry(svg);
        }
        catch
        {
            geo = ParseFrozenGeometry("M3,3 L15,3 L15,15 L3,15 Z");
        }

        return new Path
        {
            Data = geo,
            Stroke = brush,
            StrokeThickness = 1.45,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform
        };
    }

    public static UIElement CreateAlignIcon(TextAlignMode align, Brush brush, double size = 13) => align switch
    {
        TextAlignMode.Center => MakeStrokePath("M3,4.5 L15,4.5 M5,9 L13,9 M3.5,13.5 L14.5,13.5", brush, size, 1.5),
        TextAlignMode.Right => MakeStrokePath("M3,4.5 L15,4.5 M6.5,9 L15,9 M4.5,13.5 L15,13.5", brush, size, 1.5),
        _ => MakeStrokePath("M3,4.5 L15,4.5 M3,9 L11.5,9 M3,13.5 L13.5,13.5", brush, size, 1.5)
    };

    public static UIElement CreateEyedropperIcon(Brush brush, double size = 14) =>
        MakeStrokePath("M13.8,2.6 L15.4,4.2 L13.2,6.4 L14.2,7.4 L13,8.6 L11.8,7.4 L6.5,12.7 L4.2,13.6 L3,14.8 L3.2,14.8 L4.4,13.6 L5.3,11.3 L10.6,6 L9.4,4.8 L10.6,3.6 L11.6,4.6 Z", brush, size, 1.35);

    public static UIElement CreateSpotlightIcon(Brush brush, double size = 15) =>
        MakeStrokePath("M9,3 A6,6 0 1 1 8.99,3 Z M9,6.2 A2.8,2.8 0 1 1 8.99,6.2 Z", brush, size, 1.45);

    public static UIElement CreateZoomIcon(Brush brush, double size = 15) =>
        MakeStrokePath("M8,3 A5,5 0 1 1 7.99,3 Z M11.8,11.8 L15.5,15.5 M6,8 L10,8 M8,6 L8,10", brush, size, 1.5);

    public static UIElement CreateBoardIcon(Brush brush, bool filled, double size = 15) =>
        filled
            ? MakeFillPath("M2.5,4.5 A1.5,1.5 0 0 1 4,3 L14,3 A1.5,1.5 0 0 1 15.5,4.5 L15.5,12.5 A1.5,1.5 0 0 1 14,14 L4,14 A1.5,1.5 0 0 1 2.5,12.5 Z", brush, size)
            : MakeStrokePath("M2.5,4.5 A1.5,1.5 0 0 1 4,3 L14,3 A1.5,1.5 0 0 1 15.5,4.5 L15.5,12.5 A1.5,1.5 0 0 1 14,14 L4,14 A1.5,1.5 0 0 1 2.5,12.5 Z M6,14 L4.5,16.5 M12,14 L13.5,16.5", brush, size, 1.4);

    public static UIElement CreateEyeIcon(Brush brush, bool visible, double size = 13) =>
        visible
            ? MakeStrokePath("M2,9 C4,5.5 6.5,4.5 9,4.5 C11.5,4.5 14,5.5 16,9 C14,12.5 11.5,13.5 9,13.5 C6.5,13.5 4,12.5 2,9 Z M9,7 A2,2 0 1 1 8.99,7 Z", brush, size, 1.4)
            : MakeStrokePath("M2,9 C4,5.5 6.5,4.5 9,4.5 C11.5,4.5 14,5.5 16,9 C14,12.5 11.5,13.5 9,13.5 C6.5,13.5 4,12.5 2,9 Z M3,15 L15,3", brush, size, 1.4);

    public static UIElement CreateLockIcon(Brush brush, bool locked, double size = 12) =>
        locked
            ? MakeStrokePath("M4.5,8.5 L13.5,8.5 L13.5,15 L4.5,15 Z M6.5,8.5 L6.5,6 A2.5,2.5 0 0 1 11.5,6 L11.5,8.5", brush, size, 1.45)
            : MakeStrokePath("M4.5,8.5 L13.5,8.5 L13.5,15 L4.5,15 Z M6.5,8.5 L6.5,6 A2.5,2.5 0 0 1 11.2,4.8", brush, size, 1.45);

    public static UIElement CreateFlipHIcon(Brush brush, double size = 13) =>
        MakeStrokePath("M9,2.5 L9,15.5 M3,13 L7,5 L7,13 Z M15,13 L11,5 L11,13 Z", brush, size, 1.35);

    public static UIElement CreateFlipVIcon(Brush brush, double size = 13) =>
        MakeStrokePath("M2.5,9 L15.5,9 M5,7 L13,7 L5,3 Z M5,11 L13,11 L5,15 Z", brush, size, 1.35);

    /// <summary>
    /// Godot-style Move Mode icon: 4-way directional chevrons around a center dot.
    /// </summary>
    public static UIElement CreateMoveModeIcon(Brush brush, double size = 14) =>
        MakeStrokePath(
            "M9,2.1 L6.6,4.6 M9,2.1 L11.4,4.6 " +
            "M9,15.9 L6.6,13.4 M9,15.9 L11.4,13.4 " +
            "M2.1,9 L4.6,6.6 M2.1,9 L4.6,11.4 " +
            "M15.9,9 L13.4,6.6 M15.9,9 L13.4,11.4 " +
            "M9,7.6 A1.4,1.4 0 1 1 8.99,7.6 Z",
            brush, size, 1.5);

    /// <summary>
    /// Godot-style Rotate Mode icon: curved circular arrow around a center dot.
    /// </summary>
    public static UIElement CreateRotateModeIcon(Brush brush, double size = 14) =>
        MakeStrokePath(
            "M13.5,6.1 A5.4,5.4 0 1 0 14.2,10.4 " +
            "M13.8,2.9 L13.8,6.4 L10.3,6.4 " +
            "M9,7.7 A1.3,1.3 0 1 1 8.99,7.7 Z",
            brush, size, 1.5);

    /// <summary>
    /// Godot-style Scale Mode icon: opposing diagonal corner arrows around a center dot.
    /// </summary>
    public static UIElement CreateScaleModeIcon(Brush brush, double size = 14) =>
        MakeStrokePath(
            "M3.0,7.0 L3.0,3.0 L7.0,3.0 M3.0,3.0 L6.6,6.6 " +
            "M15.0,11.0 L15.0,15.0 L11.0,15.0 M15.0,15.0 L11.4,11.4 " +
            "M9,7.7 A1.3,1.3 0 1 1 8.99,7.7 Z",
            brush, size, 1.5);

    public static UIElement MakeStrokePath(string data, Brush brush, double size, double thickness) =>
        new Path
        {
            Data = ParseFrozenGeometry(data),
            Stroke = brush,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform
        };

    public static UIElement MakeFillPath(string data, Brush brush, double size) =>
        new Path
        {
            Data = ParseFrozenGeometry(data),
            Fill = brush,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform
        };

    public static UIElement MakeStepBadgeIcon(string number, Brush brush, double size)
    {
        var grid = new Grid { Width = size + 2, Height = size + 2 };
        grid.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = brush,
            StrokeThickness = 1.45
        });
        grid.Children.Add(new TextBlock
        {
            Text = number,
            FontSize = Math.Max(8.5, size * 0.58),
            FontWeight = FontWeights.Bold,
            Foreground = brush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        return grid;
    }
}
