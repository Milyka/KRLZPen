using KRLZPen.Core.Localization;
using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.Rendering;

/// <summary>
/// Pure mathematical vector renderer for:
/// - 24 crisp monochrome vector marks (8 Review & Status, 8 Focus & Callouts, 8 Dev/Gaming/Teaching)
/// - Smart Counters (1,2,3 / A,B,C / I,II,III) in 6 container shapes
/// - Quick Review & Custom Text Rubber Stamps in 4 visual styles
/// Zero emojis anywhere — 100% geometric SKPath and SVG path data.
/// </summary>
public static class VectorMarksRenderer
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<VectorMarkKind, SKPath> ParsedMarkTemplateCache = new();
    private static readonly SKMaskFilter CachedDropShadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4f);

    public static readonly IReadOnlyList<string> QuickReviewStamps =
        ["OK", "FIX", "BUG", "NEW", "TODO", "IMPORTANT", "WAIT", "APPROVED"];

    public static readonly IReadOnlyList<VectorMarkKind> ReviewMarks =
    [
        VectorMarkKind.Checkmark, VectorMarkKind.Cross, VectorMarkKind.Plus, VectorMarkKind.Minus,
        VectorMarkKind.Question, VectorMarkKind.Exclamation, VectorMarkKind.Info, VectorMarkKind.WarningTriangle
    ];

    public static readonly IReadOnlyList<VectorMarkKind> FocusMarks =
    [
        VectorMarkKind.Target, VectorMarkKind.MapPin, VectorMarkKind.Flag, VectorMarkKind.Bookmark,
        VectorMarkKind.Star, VectorMarkKind.Heart, VectorMarkKind.Lightning, VectorMarkKind.Eye
    ];

    public static readonly IReadOnlyList<VectorMarkKind> DevTeachingMarks =
    [
        VectorMarkKind.Bug, VectorMarkKind.Lock, VectorMarkKind.Unlock, VectorMarkKind.Key,
        VectorMarkKind.Crown, VectorMarkKind.ThumbsUp, VectorMarkKind.ThumbsDown, VectorMarkKind.Clock
    ];

    /// <summary>
    /// Crisp 18x18 monochrome SVG path data for every one of the 24 vector marks (used in WPF UI buttons).
    /// </summary>
    public static string GetVectorMarkSvg(VectorMarkKind kind) => kind switch
    {
        // Review & Status (8)
        VectorMarkKind.Checkmark => "M3.2,9.5 L7.2,13.5 L14.8,4.8",
        VectorMarkKind.Cross => "M4.2,4.2 L13.8,13.8 M13.8,4.2 L4.2,13.8",
        VectorMarkKind.Plus => "M9,3.5 L9,14.5 M3.5,9 L14.5,9",
        VectorMarkKind.Minus => "M3.5,9 L14.5,9",
        VectorMarkKind.Question => "M6.2,6.4 A2.8,2.8 0 1 1 11.4,8.2 C10.4,9.3 9,9.6 9,11.3 M9,14.4 L9,14.8",
        VectorMarkKind.Exclamation => "M9,3.2 L9,11.0 M9,14.3 L9,14.8",
        VectorMarkKind.Info => "M9,3.8 L9,4.2 M9,7.4 L9,14.4 M7.2,14.4 L10.8,14.4",
        VectorMarkKind.WarningTriangle => "M9,2.8 L15.5,14.8 L2.5,14.8 Z M9,7.2 L9,10.6 M9,12.8 L9,13.1",

        // Focus & Callouts (8)
        VectorMarkKind.Target => "M9,3.2 A5.8,5.8 0 1 1 8.99,3.2 Z M9,6.5 A2.5,2.5 0 1 1 8.99,6.5 Z M9,1.8 L9,4.2 M9,13.8 L9,16.2 M1.8,9 L4.2,9 M13.8,9 L16.2,9",
        VectorMarkKind.MapPin => "M9,2.6 A4.5,4.5 0 0 1 13.5,7.1 C13.5,10.4 9,15.5 9,15.5 C9,15.5 4.5,10.4 4.5,7.1 A4.5,4.5 0 0 1 9,2.6 Z M9,5.4 A1.7,1.7 0 1 1 8.99,5.4 Z",
        VectorMarkKind.Flag => "M4.5,15.5 L4.5,3 L14,3.8 L11.5,7.2 L14,10.5 L4.5,10.5",
        VectorMarkKind.Bookmark => "M5,2.8 L13,2.8 L13,15.2 L9,12.2 L5,15.2 Z",
        VectorMarkKind.Star => "M9,2.4 L11.0,6.6 L15.6,7.2 L12.2,10.4 L13.1,15.0 L9,12.8 L4.9,15.0 L5.8,10.4 L2.4,7.2 L7.0,6.6 Z",
        VectorMarkKind.Heart => "M9,15 C9,15 3,11.2 3,6.6 A3.2,3.2 0 0 1 9,5.0 A3.2,3.2 0 0 1 15,6.6 C15,11.2 9,15 9,15 Z",
        VectorMarkKind.Lightning => "M10.4,2.2 L4.2,9.8 L8.8,9.8 L7.6,15.8 L13.8,8.2 L9.2,8.2 Z",
        VectorMarkKind.Eye => "M2.2,9 C4.2,5.6 6.6,4.4 9,4.4 C11.4,4.4 13.8,5.6 15.8,9 C13.8,12.4 11.4,13.6 9,13.6 C6.6,13.6 4.2,12.4 2.2,9 Z M9,6.8 A2.2,2.2 0 1 1 8.99,6.8 Z",

        // Dev, Gaming & Teaching (8)
        VectorMarkKind.Bug => "M6.2,7.2 A2.8,2.8 0 0 1 11.8,7.2 L11.8,11.2 A2.8,2.8 0 0 1 6.2,11.2 Z M7.2,5.4 L5.8,3.4 M10.8,5.4 L12.2,3.4 M6.2,8.4 L3.4,7.6 M6.2,10.6 L3.4,11.6 M11.8,8.4 L14.6,7.6 M11.8,10.6 L14.6,11.6 M9,7.2 L9,14",
        VectorMarkKind.Lock => "M4.5,8.2 L13.5,8.2 L13.5,14.8 L4.5,14.8 Z M6.4,8.2 L6.4,5.8 A2.6,2.6 0 0 1 11.6,5.8 L11.6,8.2 M9,10.8 L9,12.4",
        VectorMarkKind.Unlock => "M4.5,8.2 L13.5,8.2 L13.5,14.8 L4.5,14.8 Z M6.4,8.2 L6.4,5.8 A2.6,2.6 0 0 1 11.4,4.6 M9,10.8 L9,12.4",
        VectorMarkKind.Key => "M6.5,5.2 A3.2,3.2 0 1 1 6.49,5.2 Z M9.2,9.8 L14.8,15.4 M12.2,12.8 L14.2,10.8 M13.8,14.4 L15.4,12.8",
        VectorMarkKind.Crown => "M2.8,13.8 L15.2,13.8 L14.2,6.2 L11.2,9.2 L9,4.4 L6.8,9.2 L3.8,6.2 Z",
        VectorMarkKind.ThumbsUp => "M3.2,8.8 L5.8,8.8 L5.8,15 L3.2,15 Z M5.8,9.4 L8.6,4.2 C9.2,3.2 10.6,3.6 10.4,5.0 L9.8,8.0 L13.6,8.0 C14.8,8.0 15.2,9.2 14.8,10.2 L13.8,13.6 C13.5,14.5 12.8,15 11.8,15 L5.8,15",
        VectorMarkKind.ThumbsDown => "M3.2,3 L5.8,3 L5.8,9.2 L3.2,9.2 Z M5.8,8.6 L8.6,13.8 C9.2,14.8 10.6,14.4 10.4,13.0 L9.8,10.0 L13.6,10.0 C14.8,10.0 15.2,8.8 14.8,7.8 L13.8,4.4 C13.5,3.5 12.8,3 11.8,3 L5.8,3",
        VectorMarkKind.Clock => "M9,2.8 A6.2,6.2 0 1 1 8.99,2.8 Z M9,5.4 L9,9.2 L11.8,10.8",
        _ => "M3.2,9.5 L7.2,13.5 L14.8,4.8"
    };

    public static void DrawMarkOrStamp(SKCanvas canvas, MarkStampItem item)
    {
        if (item.IsTextStamp)
        {
            DrawTextRubberStamp(canvas, item);
            return;
        }

        if (item.IsVectorMark)
        {
            DrawVectorMarkItem(canvas, item, item.VectorMark, item.MarkFrame);
            return;
        }

        // Legacy MarkKind compatibility (read-only — never mutates model properties during render)
        if (item.Kind == MarkKind.StepStamp)
        {
            DrawCounterStamp(canvas, item);
            return;
        }

        var mapped = item.Kind switch
        {
            MarkKind.Checkmark => VectorMarkKind.Checkmark,
            MarkKind.Cross => VectorMarkKind.Cross,
            MarkKind.Question => VectorMarkKind.Question,
            MarkKind.Exclamation => VectorMarkKind.Exclamation,
            MarkKind.StarPin => VectorMarkKind.Star,
            _ => VectorMarkKind.Checkmark
        };
        DrawVectorMarkItem(canvas, item, mapped, MarkFrameStyle.SolidCircle);
    }

    private static void DrawCounterStamp(SKCanvas canvas, MarkStampItem item)
    {
        float r = Math.Max(9f, item.Radius);
        var bounds = new SKRect(item.Center.X - r, item.Center.Y - r, item.Center.X + r, item.Center.Y + r);
        using var containerPath = BuildContainerPath(item.ContainerShape, bounds);

        bool drawContainer = item.ContainerShape != CounterContainerShape.Plain && item.VisualStyle != StampVisualStyle.Minimal;
        bool isOutlineOnly = item.ContainerShape == CounterContainerShape.RingOutline || item.VisualStyle == StampVisualStyle.OutlineRubber;

        SKColor fgColor = item.EffectiveColor;

        if (drawContainer)
        {
            if (isOutlineOnly)
            {
                if (item.VisualStyle == StampVisualStyle.OutlineRubber)
                {
                    using var softFill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = item.Color.WithAlpha((byte)(item.Opacity * 0.12f)) };
                    canvas.DrawPath(containerPath, softFill);
                }
                using var ringPaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = Math.Max(2.0f, r * 0.13f),
                    StrokeJoin = SKStrokeJoin.Round,
                    Color = item.EffectiveColor
                };
                canvas.DrawPath(containerPath, ringPaint);
                if (item.VisualStyle == StampVisualStyle.OutlineRubber)
                {
                    var innerBounds = SKRect.Inflate(bounds, -Math.Max(3f, r * 0.16f), -Math.Max(3f, r * 0.16f));
                    using var innerPath = BuildContainerPath(item.ContainerShape, innerBounds);
                    using var innerRing = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = Math.Max(1.0f, r * 0.055f),
                        StrokeJoin = SKStrokeJoin.Round,
                        Color = item.Color.WithAlpha((byte)(item.Opacity * 0.72f))
                    };
                    canvas.DrawPath(innerPath, innerRing);
                }
                fgColor = item.EffectiveColor;
            }
            else if (item.VisualStyle == StampVisualStyle.TintedFrosted)
            {
                DrawDropShadow(canvas, containerPath, item.Opacity);
                using var bg = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(0x16, 0x18, 0x1E, (byte)(item.Opacity * 0.86f)) };
                canvas.DrawPath(containerPath, bg);
                using var tint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = item.Color.WithAlpha((byte)(item.Opacity * 0.22f)) };
                canvas.DrawPath(containerPath, tint);
                using var rim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.5f, r * 0.09f), StrokeJoin = SKStrokeJoin.Round, Color = item.EffectiveColor };
                canvas.DrawPath(containerPath, rim);
                fgColor = new SKColor(0xF5, 0xF7, 0xFA, item.Opacity);
            }
            else
            {
                DrawDropShadow(canvas, containerPath, item.Opacity);
                using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = item.EffectiveColor };
                canvas.DrawPath(containerPath, fill);
                using var rim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, StrokeJoin = SKStrokeJoin.Round, Color = new SKColor(0x11, 0x12, 0x15, (byte)(item.Opacity * 0.75f)) };
                canvas.DrawPath(containerPath, rim);
                fgColor = ContrastTextFor(item.Color, item.Opacity);
            }
        }

        string label = item.GetCounterLabel();
        float fontScale = label.Length switch
        {
            <= 1 => 1.08f,
            2 => 0.88f,
            3 => 0.70f,
            _ => 0.56f
        };
        float fontSize = Math.Max(9f, r * fontScale);
        using var font = FontCache.CreateFont("Segoe UI", fontSize, bold: true, italic: false);
        using var textPaint = new SKPaint { IsAntialias = true, Color = fgColor };
        float tw = font.MeasureText(label);
        var m = font.Metrics;
        float ty = item.Center.Y - (m.Ascent + m.Descent) * 0.5f;
        canvas.DrawText(label, item.Center.X - tw * 0.5f, ty, font, textPaint);
    }

    private static void DrawTextRubberStamp(SKCanvas canvas, MarkStampItem item)
    {
        string text = string.IsNullOrWhiteSpace(item.StampText) ? "OK" : item.StampText.Trim();
        var bounds = item.GetBounds();
        float corner = Math.Clamp(bounds.Height * 0.24f, 4f, 12f);
        float fontSize = Math.Clamp(item.Radius * 0.78f, 11f, 52f);

        SKColor textColor = item.EffectiveColor;

        switch (item.VisualStyle)
        {
            case StampVisualStyle.SolidBadge:
                {
                    using var p = new SKPath();
                    p.AddRoundRect(bounds, corner, corner);
                    DrawDropShadow(canvas, p, item.Opacity);
                    using var bg = new SKPaint { IsAntialias = true, Color = item.EffectiveColor };
                    canvas.DrawRoundRect(bounds, corner, corner, bg);
                    using var rim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.3f, Color = new SKColor(0x11, 0x12, 0x15, (byte)(item.Opacity * 0.65f)) };
                    canvas.DrawRoundRect(bounds, corner, corner, rim);
                    textColor = ContrastTextFor(item.Color, item.Opacity);
                    break;
                }

            case StampVisualStyle.OutlineRubber:
                {
                    using var wash = new SKPaint { IsAntialias = true, Color = item.Color.WithAlpha((byte)(item.Opacity * 0.11f)) };
                    canvas.DrawRoundRect(bounds, corner, corner, wash);
                    float outerW = Math.Clamp(item.Radius * 0.13f, 2.0f, 4.2f);
                    using var outer = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = outerW, Color = item.EffectiveColor };
                    canvas.DrawRoundRect(bounds, corner, corner, outer);

                    var innerRect = SKRect.Inflate(bounds, -(outerW + 2.2f), -(outerW + 2.2f));
                    if (innerRect.Width > 8f && innerRect.Height > 8f)
                    {
                        using var inner = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.0f, outerW * 0.45f), Color = item.Color.WithAlpha((byte)(item.Opacity * 0.78f)) };
                        canvas.DrawRoundRect(innerRect, Math.Max(2f, corner - 3f), Math.Max(2f, corner - 3f), inner);
                    }
                    textColor = item.EffectiveColor;
                    break;
                }

            case StampVisualStyle.TintedFrosted:
                {
                    using var p = new SKPath();
                    p.AddRoundRect(bounds, corner, corner);
                    DrawDropShadow(canvas, p, item.Opacity);
                    using var dark = new SKPaint { IsAntialias = true, Color = new SKColor(0x18, 0x19, 0x20, (byte)(item.Opacity * 0.86f)) };
                    canvas.DrawRoundRect(bounds, corner, corner, dark);
                    using var tint = new SKPaint { IsAntialias = true, Color = item.Color.WithAlpha((byte)(item.Opacity * 0.22f)) };
                    canvas.DrawRoundRect(bounds, corner, corner, tint);
                    using var rim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = item.EffectiveColor };
                    canvas.DrawRoundRect(bounds, corner, corner, rim);
                    textColor = new SKColor(0xF5, 0xF7, 0xFA, item.Opacity);
                    break;
                }

            case StampVisualStyle.Minimal:
                {
                    using var shadow = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, (byte)(item.Opacity * 0.50f)) };
                    using var fontShadow = FontCache.CreateFont("Segoe UI", fontSize, bold: true, italic: false);
                    float twS = fontShadow.MeasureText(text);
                    var mS = fontShadow.Metrics;
                    float tyS = item.Center.Y - (mS.Ascent + mS.Descent) * 0.5f;
                    canvas.DrawText(text, item.Center.X - twS * 0.5f + 1.2f, tyS + 1.6f, fontShadow, shadow);
                    textColor = item.EffectiveColor;
                    break;
                }
        }

        using var font = FontCache.CreateFont("Segoe UI", fontSize, bold: true, italic: false);
        using var tp = new SKPaint { IsAntialias = true, Color = textColor };
        float tw = font.MeasureText(text);
        var m = font.Metrics;
        float ty = item.Center.Y - (m.Ascent + m.Descent) * 0.5f;
        canvas.DrawText(text, item.Center.X - tw * 0.5f, ty, font, tp);
    }

    private static void DrawVectorMarkItem(SKCanvas canvas, MarkStampItem item, VectorMarkKind vectorMark, MarkFrameStyle markFrame)
    {
        float r = Math.Max(9f, item.Radius);
        var bounds = new SKRect(item.Center.X - r, item.Center.Y - r, item.Center.X + r, item.Center.Y + r);
        SKColor iconColor = item.EffectiveColor;
        float iconRadius = r * 0.62f;

        bool hasExplicitSecondaryFill = item.FillColor.Alpha > 0 && item.FillColor != item.Color;

        switch (markFrame)
        {
            case MarkFrameStyle.SolidCircle:
                {
                    using var p = new SKPath();
                    p.AddOval(bounds);
                    DrawDropShadow(canvas, p, item.Opacity);
                    SKColor bgCol = hasExplicitSecondaryFill
                        ? item.FillColor.WithAlpha(item.Opacity)
                        : item.EffectiveColor;
                    using var fill = new SKPaint { IsAntialias = true, Color = bgCol };
                    canvas.DrawCircle(item.Center, r, fill);
                    using var rim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, Color = new SKColor(0x11, 0x12, 0x15, (byte)(item.Opacity * 0.72f)) };
                    canvas.DrawCircle(item.Center, r, rim);
                    iconColor = HasSufficientContrast(item.Color, bgCol)
                        ? item.EffectiveColor
                        : ContrastTextFor(bgCol, item.Opacity);
                    iconRadius = r * 0.58f;
                    break;
                }

            case MarkFrameStyle.OutlineCircle:
                {
                    if (hasExplicitSecondaryFill)
                    {
                        using var fill = new SKPaint { IsAntialias = true, Color = item.FillColor.WithAlpha((byte)(item.Opacity * 0.18f)) };
                        canvas.DrawCircle(item.Center, r, fill);
                    }
                    using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(2.0f, r * 0.12f), Color = item.EffectiveColor };
                    canvas.DrawCircle(item.Center, r, ring);
                    iconColor = item.EffectiveColor;
                    iconRadius = r * 0.58f;
                    break;
                }

            case MarkFrameStyle.RoundedBadge:
                {
                    float cr = r * 0.42f;
                    using var p = new SKPath();
                    p.AddRoundRect(bounds, cr, cr);
                    DrawDropShadow(canvas, p, item.Opacity);
                    using var bg = new SKPaint { IsAntialias = true, Color = new SKColor(0x17, 0x19, 0x20, (byte)(item.Opacity * 0.90f)) };
                    canvas.DrawRoundRect(bounds, cr, cr, bg);
                    if (hasExplicitSecondaryFill)
                    {
                        using var tint = new SKPaint { IsAntialias = true, Color = item.FillColor.WithAlpha((byte)(item.Opacity * 0.22f)) };
                        canvas.DrawRoundRect(bounds, cr, cr, tint);
                    }
                    using var rim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.6f, r * 0.09f), Color = item.EffectiveColor };
                    canvas.DrawRoundRect(bounds, cr, cr, rim);
                    iconColor = HasSufficientContrast(item.Color, new SKColor(0x17, 0x19, 0x20))
                        ? item.EffectiveColor
                        : new SKColor(0xF5, 0xF7, 0xFA, item.Opacity);
                    iconRadius = r * 0.58f;
                    break;
                }

            case MarkFrameStyle.IconOnly:
                iconRadius = r * 0.85f;
                iconColor = item.EffectiveColor;
                break;
        }

        DrawVectorMarkGlyph(canvas, vectorMark, item.Center, iconRadius, iconColor, Math.Max(1.8f, iconRadius * 0.18f), drawShadow: markFrame == MarkFrameStyle.IconOnly, item.Opacity);
    }

    public static void DrawVectorMarkGlyph(
        SKCanvas canvas,
        VectorMarkKind kind,
        SKPoint center,
        float radius,
        SKColor color,
        float strokeWidth,
        bool drawShadow = false,
        byte opacity = 255)
    {
        var templatePath = ParsedMarkTemplateCache.GetOrAdd(kind, static k =>
            SKPath.ParseSvgPathData(GetVectorMarkSvg(k)) ?? new SKPath());
        if (templatePath.IsEmpty)
            return;

        using var rawPath = new SKPath(templatePath);

        // Map 18x18 SVG box centered at (9,9) to target (center, radius)
        float scale = (radius * 2f) / 14.5f;
        var matrix = SKMatrix.CreateTranslation(-9f, -9f);
        matrix = matrix.PostConcat(SKMatrix.CreateScale(scale, scale));
        matrix = matrix.PostConcat(SKMatrix.CreateTranslation(center.X, center.Y));
        rawPath.Transform(matrix);

        if (drawShadow)
        {
            using var sh = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = strokeWidth + 2.2f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = new SKColor(0, 0, 0, (byte)(opacity * 0.35f))
            };
            canvas.DrawPath(rawPath, sh);
        }

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidth,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = color
        };
        canvas.DrawPath(rawPath, paint);
    }

    private static SKPath BuildContainerPath(CounterContainerShape shape, SKRect r)
    {
        var path = new SKPath();
        switch (shape)
        {
            case CounterContainerShape.RoundedSquare:
                float cr = Math.Min(r.Width, r.Height) * 0.24f;
                path.AddRoundRect(r, cr, cr);
                break;
            case CounterContainerShape.Diamond:
                path.MoveTo(r.MidX, r.Top);
                path.LineTo(r.Right, r.MidY);
                path.LineTo(r.MidX, r.Bottom);
                path.LineTo(r.Left, r.MidY);
                path.Close();
                break;
            case CounterContainerShape.Hexagon:
                float cx = r.MidX, cy = r.MidY, rad = Math.Min(r.Width, r.Height) * 0.5f;
                for (int i = 0; i < 6; i++)
                {
                    float ang = -MathF.PI * 0.5f + i * MathF.PI / 3f;
                    var pt = new SKPoint(cx + MathF.Cos(ang) * rad, cy + MathF.Sin(ang) * rad);
                    if (i == 0) path.MoveTo(pt);
                    else path.LineTo(pt);
                }
                path.Close();
                break;
            default:
                path.AddOval(r);
                break;
        }
        return path;
    }

    private static void DrawDropShadow(SKCanvas canvas, SKPath path, byte opacity)
    {
        using var shadowPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = new SKColor(0, 0, 0, (byte)(opacity * 0.42f)),
            MaskFilter = CachedDropShadowBlur
        };
        canvas.Save();
        canvas.Translate(0f, 2f);
        canvas.DrawPath(path, shadowPaint);
        canvas.Restore();
    }

    private static float GetLuminance(SKColor c) =>
        (0.299f * c.Red + 0.587f * c.Green + 0.114f * c.Blue) / 255f;

    private static bool HasSufficientContrast(SKColor fg, SKColor bg) =>
        MathF.Abs(GetLuminance(fg) - GetLuminance(bg)) >= 0.30f;

    private static SKColor ContrastTextFor(SKColor bg, byte opacity)
    {
        return GetLuminance(bg) > 0.60f
            ? new SKColor(0x11, 0x12, 0x15, opacity)
            : new SKColor(0xFF, 0xFF, 0xFF, opacity);
    }

    public static string GetRedactedOverlayLabel() => L.IsRussian ? "[СКРЫТО]" : "[REDACTED]";
}
