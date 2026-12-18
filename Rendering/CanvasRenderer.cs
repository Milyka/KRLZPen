using KRLZPen.Core.Layers;
using KRLZPen.Core.Models;
using KRLZPen.Core.Online;
using KRLZPen.UI;
using SkiaSharp;

namespace KRLZPen.Rendering;

public sealed class CanvasRenderer
{
    public const double LaserLifetimeSeconds = 1.5;

    private static SKColor SelectionAccent => FluentThemeManager.CurrentAccentSkColor;
    private static readonly SKColor HandleFill = new(0xFF, 0xFF, 0xFF);
    private static readonly SKColor HandleHalo = new(0x00, 0x00, 0x00, 115);
    private static readonly SKColor EraserDanger = new(0xFF, 0x5F, 0x6D);

    // Static cached Skia blur filters & dash effects eliminate per-frame native handle churn at 60+ FPS
    private static readonly SKMaskFilter CachedHandleHaloBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.2f);
    private static readonly SKMaskFilter CachedTextDropBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.5f);
    private static readonly SKMaskFilter CachedHoldSnapBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3.0f);
    private static readonly SKMaskFilter CachedCardShadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5.0f);
    private static readonly SKMaskFilter CachedEraserGlowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 7.0f);
    private static readonly SKMaskFilter CachedLaserOuterBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 7.0f);
    private static readonly SKMaskFilter CachedLaserHeadBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 9.0f);
    private static readonly SKMaskFilter CachedLoupeBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10.0f);
    private static readonly SKMaskFilter CachedMagnifierBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 14.0f);

    private static readonly SKPathEffect CachedDash4_4 = SKPathEffect.CreateDash([4f, 4f], 0f);
    private static readonly SKPathEffect CachedDash5_4 = SKPathEffect.CreateDash([5f, 4f], 0f);
    private static readonly SKPathEffect CachedDash6_4 = SKPathEffect.CreateDash([6f, 4f], 0f);

    public void RenderScene(
        SKCanvas canvas,
        float logicalWidth,
        float logicalHeight,
        CanvasBackdropMode backdropMode,
        IReadOnlyList<LayerData> layers,
        CanvasItem? previewItem,
        CanvasItem? selectedItem,
        CanvasItem? hoveredEraseItem,
        bool isAreaEraserActive,
        float areaEraserDiameter,
        IReadOnlyList<LaserSample> laserSamples,
        double nowSeconds,
        bool isSpotlightActive,
        SKPoint cursorLogical,
        float spotlightRadius,
        bool isZoomActive,
        SKBitmap? zoomCaptureBitmap,
        float zoomFactor,
        bool isEyedropperActive,
        SKBitmap? eyedropperBitmap,
        SKColor eyedropperColor,
        SKRect? screenshotSelectionRect,
        string? toastMessage,
        float toastAlpha,
        float holdSnapProgress = 0f,
        TransformMode transformMode = TransformMode.Move,
        bool isActivelyRotating = false,
        SKPoint rotateGuideCursor = default)
    {
        if (backdropMode == CanvasBackdropMode.Whiteboard)
        {
            using var boardPaint = new SKPaint { Color = new SKColor(0xF8, 0xF9, 0xFA) };
            canvas.DrawRect(new SKRect(0, 0, logicalWidth, logicalHeight), boardPaint);
        }
        else if (backdropMode == CanvasBackdropMode.Blackboard)
        {
            using var boardPaint = new SKPaint { Color = new SKColor(0x12, 0x13, 0x18) };
            canvas.DrawRect(new SKRect(0, 0, logicalWidth, logicalHeight), boardPaint);
        }

        for (int li = 0; li < layers.Count; li++)
        {
            var layer = layers[li];
            if (!layer.IsVisible)
                continue;

            var items = layer.Items;
            for (int i = 0; i < items.Count; i++)
                DrawItem(canvas, items[i]);
        }

        if (previewItem is not null)
            DrawItem(canvas, previewItem);

        if (hoveredEraseItem is not null)
            DrawEraserHoverHighlight(canvas, hoveredEraseItem);

        if (selectedItem is not null)
            DrawSelectionOverlay(canvas, selectedItem, transformMode, isActivelyRotating, rotateGuideCursor);

        if (isAreaEraserActive)
            DrawAreaEraserCursor(canvas, cursorLogical, areaEraserDiameter);

        if (holdSnapProgress > 0.005f)
            DrawHoldSnapProgressRing(canvas, cursorLogical, holdSnapProgress);

        if (laserSamples.Count > 0)
            DrawLaserTrail(canvas, laserSamples, nowSeconds);

        if (isSpotlightActive)
            DrawSpotlight(canvas, logicalWidth, logicalHeight, cursorLogical, spotlightRadius);

        if (isZoomActive && zoomCaptureBitmap is not null &&
            zoomCaptureBitmap.Handle != IntPtr.Zero && !zoomCaptureBitmap.IsNull &&
            zoomCaptureBitmap.Width > 0 && zoomCaptureBitmap.Height > 0)
        {
            DrawMagnifierLens(canvas, logicalWidth, logicalHeight, layers, previewItem, cursorLogical, zoomCaptureBitmap, zoomFactor, backdropMode);
        }

        if (isEyedropperActive)
            DrawEyedropperLoupe(canvas, logicalWidth, logicalHeight, cursorLogical, eyedropperBitmap, eyedropperColor);

        if (screenshotSelectionRect.HasValue)
            DrawScreenshotSelection(canvas, logicalWidth, logicalHeight, screenshotSelectionRect.Value);

        if (!string.IsNullOrEmpty(toastMessage) && toastAlpha > 0.02f)
            DrawToast(canvas, logicalWidth, toastMessage, toastAlpha);
    }

    public void DrawItem(SKCanvas canvas, CanvasItem item)
    {
        bool hasTransform = Math.Abs(item.RotationDegrees) >= 1e-4 || item.FlipHorizontal || item.FlipVertical;
        if (hasTransform)
        {
            var c = item.GetCenter();
            canvas.Save();
            canvas.Translate(c.X, c.Y);
            if (Math.Abs(item.RotationDegrees) >= 1e-4)
                canvas.RotateDegrees((float)item.RotationDegrees);
            if (item.FlipHorizontal || item.FlipVertical)
                canvas.Scale(item.FlipHorizontal ? -1f : 1f, item.FlipVertical ? -1f : 1f);
            canvas.Translate(-c.X, -c.Y);
        }

        switch (item)
        {
            case FreehandStrokeItem stroke:
                DrawFreehand(canvas, stroke);
                break;
            case LineShapeItem line:
                DrawLineShape(canvas, line);
                break;
            case GeometricShapeItem shape:
                DrawGeometricShape(canvas, shape);
                break;
            case VectorPathItem vectorPath:
                DrawVectorPath(canvas, vectorPath);
                break;
            case TextCalloutItem text:
                DrawTextCallout(canvas, text);
                break;
            case MarkStampItem mark:
                DrawMarkStamp(canvas, mark);
                break;
            case BlurRedactItem redact:
                DrawBlurRedact(canvas, redact);
                break;
            case CustomStampItem customStamp:
                DrawCustomStamp(canvas, customStamp);
                break;
        }

        if (hasTransform)
            canvas.Restore();
    }

    public static SKBitmap RenderBrushPreviewBitmap(BrushKind brush, SKColor color, int width = 92, int height = 22)
    {
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);

        float strokeW = brush switch
        {
            BrushKind.StandardPencil => 2.0f,
            BrushKind.SketchPencil => 2.5f,
            BrushKind.RibbonPencil => 4.8f,
            BrushKind.Marker => 7.5f,
            BrushKind.Airbrush => 7.0f,
            BrushKind.WatercolorBrush => 7.5f,
            BrushKind.OilBrush => 6.8f,
            BrushKind.Crayon => 5.5f,
            _ => 5.2f
        };

        var stroke = new FreehandStrokeItem
        {
            Brush = brush,
            Color = color,
            Opacity = 255,
            StrokeWidth = strokeW,
            LeadHardness = PencilLeadHardness.HB,
            GrainIntensity = 0.6f,
            Flow = 0.85f
        };

        const int pts = 26;
        for (int i = 0; i < pts; i++)
        {
            float t = (float)i / (pts - 1);
            float x = 8f + t * (width - 16f);
            float y = height * 0.5f + MathF.Sin(t * MathF.PI * 2.15f) * (height * 0.27f);
            float r = strokeW * 0.5f;

            if (brush == BrushKind.RibbonPencil)
                r *= 0.45f + 0.55f * MathF.Sin(t * MathF.PI);
            else if (brush == BrushKind.CalligraphyBrush)
                r *= 0.36f + 0.64f * MathF.Abs(MathF.Cos(t * MathF.PI * 2.15f));

            stroke.Samples.Add(new StrokeSample(x, y, r));
        }

        DrawFreehand(canvas, stroke);
        stroke.CachedRibbonPath = null;
        return bmp;
    }

    /// <summary>
    /// Renders a live, real-time wavy stroke preview for the top strip of PencilPopoverView and BrushPopoverView
    /// using the user's actual Color 1, true-pixel size, opacity, and live tool parameters.
    /// </summary>
    public static SKBitmap RenderLiveStrokePreviewBitmap(AppState state, BrushKind brush, int width = 248, int height = 50)
    {
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);

        var profile = state.GetProfileFor(ToolType.Brush, brush);
        float drawW = Math.Clamp(profile.Size, 1.0f, height * 0.56f);
        byte alpha = (byte)Math.Clamp(MathF.Round(profile.Opacity * 255f), 25, 255);

        SKColor col = state.PrimaryColor;
        float lum = (0.299f * col.Red + 0.587f * col.Green + 0.114f * col.Blue) / 255f;
        if (!state.IsLightTheme && lum < 0.14f)
            col = new SKColor(0xE8, 0xEC, 0xF5);
        else if (state.IsLightTheme && lum > 0.88f)
            col = new SKColor(0x28, 0x2C, 0x34);

        var stroke = new FreehandStrokeItem
        {
            Brush = brush,
            Color = col,
            Opacity = alpha,
            StrokeWidth = drawW,
            PixelSnap = brush == BrushKind.StandardPencil && state.StandardPencilPixelSnap,
            LeadHardness = state.SketchLeadHardness,
            GrainIntensity = state.SketchGrainIntensity,
            Flow = state.PaintBrushFlow,
            NibAngleDegrees = state.BrushNibAngleDegrees,
            Softness = state.BrushSoftness,
            Texture = state.BrushTexture
        };

        const int pts = 42;
        float padX = Math.Max(14f, drawW * 0.6f + 8f);
        float amp = Math.Max(4f, (height - drawW) * 0.28f);
        float nibRad = -state.BrushNibAngleDegrees * MathF.PI / 180f;

        for (int i = 0; i < pts; i++)
        {
            float t = (float)i / (pts - 1);
            float x = padX + t * (width - padX * 2f);
            float y = height * 0.5f + MathF.Sin(t * MathF.PI * 2.1f) * amp;
            float r = drawW * 0.5f;

            if (brush == BrushKind.RibbonPencil)
            {
                float minMult = 1.0f - 0.55f * state.RibbonTaperStrength;
                float speedWave = 0.5f + 0.5f * MathF.Cos(t * MathF.PI * 2.1f);
                float mult = 1.0f + (minMult - 1.0f) * (speedWave * (0.4f + 0.6f * state.RibbonVelocitySensitivity));
                // Taper ends slightly
                float endFactor = MathF.Sin(Math.Clamp(t, 0.04f, 0.96f) * MathF.PI);
                r = Math.Max(0.25f, r * Math.Clamp(mult * (0.72f + 0.28f * endFactor), 0.35f, 1.0f));
            }
            else if (brush == BrushKind.CalligraphyBrush)
            {
                float dx = 1f;
                float dy = MathF.Cos(t * MathF.PI * 2.1f) * (amp * 2.1f * MathF.PI / Math.Max(1f, width - padX * 2f));
                float segAng = MathF.Atan2(dy, dx);
                float mult = 0.34f + 0.66f * MathF.Abs(MathF.Sin(segAng - nibRad));
                r = Math.Max(0.25f, r * mult);
            }

            stroke.Samples.Add(new StrokeSample(x, y, r));
        }

        DrawFreehand(canvas, stroke);
        stroke.CachedRibbonPath = null;
        return bmp;
    }

    public static void DrawFreehand(SKCanvas canvas, FreehandStrokeItem stroke)
    {
        if (stroke.Samples.Count == 0)
            return;

        // Exact pixel-accurate stroke width (no artificial 3px/6px floor!)
        float w = Math.Max(0.5f, stroke.StrokeWidth);
        float flow = Math.Clamp(stroke.Flow, 0.15f, 1.0f);

        switch (stroke.Brush)
        {
            case BrushKind.StandardPencil:
                {
                    stroke.CachedRibbonPath ??= InkRibbonBuilder.BuildCenterlinePath(stroke.Samples, stroke.PixelSnap);
                    using var paint = new SKPaint
                    {
                        IsAntialias = !stroke.PixelSnap || w > 1.25f,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w,
                        StrokeCap = SKStrokeCap.Round,
                        StrokeJoin = SKStrokeJoin.Round,
                        Color = stroke.EffectiveColor
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, paint);
                    break;
                }

            case BrushKind.SketchPencil:
                {
                    stroke.CachedRibbonPath ??= InkRibbonBuilder.BuildCenterlinePath(stroke.Samples);
                    using var shader = InkRibbonBuilder.CreateGraphiteShader(stroke.EffectiveColor, stroke.LeadHardness, stroke.GrainIntensity);
                    using var paint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w,
                        StrokeCap = SKStrokeCap.Round,
                        StrokeJoin = SKStrokeJoin.Round,
                        Shader = shader
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, paint);
                    break;
                }

            case BrushKind.RibbonPencil:
            case BrushKind.CalligraphyBrush:
                {
                    stroke.CachedRibbonPath ??= InkRibbonBuilder.BuildRibbonPath(stroke.Samples);
                    using var paint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Fill,
                        Color = stroke.EffectiveColor
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, paint);
                    break;
                }

            case BrushKind.CalligraphyPen:
                {
                    stroke.CachedRibbonPath ??= InkRibbonBuilder.BuildChiselNibPath(stroke.Samples, -stroke.NibAngleDegrees);
                    using var paint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Fill,
                        Color = stroke.EffectiveColor
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, paint);
                    break;
                }

            case BrushKind.Airbrush:
                {
                    stroke.CachedRibbonPath ??= InkRibbonBuilder.BuildCenterlinePath(stroke.Samples);
                    float soft = Math.Clamp(stroke.Softness, 0.15f, 1.0f);
                    float outerSigma = Math.Max(0.6f, w * (0.18f + 0.42f * soft));
                    using var outerBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, outerSigma);
                    using var outerPaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w * (0.85f + 0.35f * soft),
                        StrokeCap = SKStrokeCap.Round,
                        StrokeJoin = SKStrokeJoin.Round,
                        Color = stroke.Color.WithAlpha((byte)(stroke.Opacity * 0.42f * flow)),
                        MaskFilter = outerBlur
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, outerPaint);

                    float coreSigma = Math.Max(0.35f, w * (0.08f + 0.18f * soft));
                    using var coreBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, coreSigma);
                    using var corePaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w * 0.55f,
                        StrokeCap = SKStrokeCap.Round,
                        StrokeJoin = SKStrokeJoin.Round,
                        Color = stroke.Color.WithAlpha((byte)(stroke.Opacity * 0.78f * flow)),
                        MaskFilter = coreBlur
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, corePaint);
                    break;
                }

            case BrushKind.OilBrush:
                {
                    stroke.CachedRibbonPath ??= InkRibbonBuilder.BuildCenterlinePath(stroke.Samples);
                    float tex = Math.Clamp(stroke.Texture, 0.1f, 1.0f);
                    using var basePaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w,
                        StrokeCap = SKStrokeCap.Round,
                        StrokeJoin = SKStrokeJoin.Round,
                        Color = stroke.Color.WithAlpha((byte)(stroke.Opacity * 0.78f * flow))
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, basePaint);

                    if (w >= 2.2f)
                    {
                        float[] offsets = [-0.28f, -0.10f, 0.10f, 0.26f];
                        SKColor lighter = ColorPaletteData.Blend(stroke.Color, SKColors.White, 0.22f * tex);
                        SKColor deeper = ColorPaletteData.Blend(stroke.Color, SKColors.Black, 0.24f * tex);

                        for (int b = 0; b < offsets.Length; b++)
                        {
                            float off = offsets[b] * w * (0.65f + 0.45f * tex);
                            canvas.Save();
                            canvas.Translate(off * 0.65f, off);
                            using var bristlePaint = new SKPaint
                            {
                                IsAntialias = true,
                                Style = SKPaintStyle.Stroke,
                                StrokeWidth = Math.Max(0.6f, w * 0.22f),
                                StrokeCap = SKStrokeCap.Round,
                                StrokeJoin = SKStrokeJoin.Round,
                                Color = (b % 2 == 0 ? lighter : deeper).WithAlpha((byte)(stroke.Opacity * (0.25f + 0.45f * tex) * flow))
                            };
                            canvas.DrawPath(stroke.CachedRibbonPath, bristlePaint);
                            canvas.Restore();
                        }
                    }
                    break;
                }

            case BrushKind.Crayon:
                {
                    stroke.CachedRibbonPath ??= InkRibbonBuilder.BuildCenterlinePath(stroke.Samples);
                    float tex = Math.Clamp(stroke.Texture, 0.1f, 1.0f);
                    using var shader = InkRibbonBuilder.CreateGrainColorShader(stroke.EffectiveColor, isCrayon: tex >= 0.42f);
                    using var paint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w,
                        StrokeCap = SKStrokeCap.Round,
                        StrokeJoin = SKStrokeJoin.Round,
                        Shader = shader
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, paint);
                    break;
                }

            case BrushKind.Marker:
                {
                    stroke.CachedRibbonPath ??= InkRibbonBuilder.BuildCenterlinePath(stroke.Samples);
                    byte alpha = (byte)Math.Clamp((int)(stroke.Opacity * 0.44f * flow), 20, 185);
                    using var paint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w,
                        StrokeCap = SKStrokeCap.Square,
                        StrokeJoin = SKStrokeJoin.Round,
                        Color = stroke.Color.WithAlpha(alpha),
                        BlendMode = SKBlendMode.SrcOver
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, paint);
                    break;
                }

            case BrushKind.WatercolorBrush:
                {
                    stroke.CachedRibbonPath ??= InkRibbonBuilder.BuildCenterlinePath(stroke.Samples);
                    float soft = Math.Clamp(stroke.Softness, 0.15f, 1.0f);
                    SKColor edgeColor = ColorPaletteData.Blend(stroke.Color, SKColors.Black, 0.18f);

                    using var washBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(0.5f, w * (0.08f + 0.18f * soft)));
                    using var washPaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w * (0.92f + 0.18f * soft),
                        StrokeCap = SKStrokeCap.Round,
                        StrokeJoin = SKStrokeJoin.Round,
                        Color = stroke.Color.WithAlpha((byte)(stroke.Opacity * 0.30f * flow)),
                        MaskFilter = washBlur
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, washPaint);

                    using var poolPaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w * 1.04f,
                        StrokeCap = SKStrokeCap.Round,
                        StrokeJoin = SKStrokeJoin.Round,
                        Color = edgeColor.WithAlpha((byte)(stroke.Opacity * 0.14f * flow))
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, poolPaint);

                    using var innerPaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = w * 0.62f,
                        StrokeCap = SKStrokeCap.Round,
                        StrokeJoin = SKStrokeJoin.Round,
                        Color = stroke.Color.WithAlpha((byte)(stroke.Opacity * 0.24f * flow))
                    };
                    canvas.DrawPath(stroke.CachedRibbonPath, innerPaint);
                    break;
                }
        }
    }

    private static SKPathEffect? CreateDashEffect(ShapeOutlineStyle style, float strokeWidth)
    {
        float w = Math.Max(1.0f, strokeWidth);
        return style switch
        {
            ShapeOutlineStyle.Dashed => SKPathEffect.CreateDash([w * 3.2f, w * 2.1f], 0f),
            ShapeOutlineStyle.Dotted => SKPathEffect.CreateDash([w * 0.18f, w * 2.1f], 0f),
            _ => null
        };
    }

    private static void DrawLineShape(SKCanvas canvas, LineShapeItem line)
    {
        if (line.OutlineStyle == ShapeOutlineStyle.NoOutline)
            return;

        float dx = line.End.X - line.Start.X;
        float dy = line.End.Y - line.Start.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1.0f)
            return;

        float w = Math.Max(0.75f, line.StrokeWidth);
        // Generous wing sizing proportional to stroke width and shaft length so arrows look clean at 2px and 20px alike
        float maxWing = Math.Max(4f, len * 0.45f);
        float minWing = Math.Min(14f, maxWing);
        float wingLength = Math.Clamp(Math.Max(w * 3.8f, 16f), minWing, maxWing);

        float maxHead = Math.Max(4f, Math.Min(48f, len * 0.42f));
        float minHead = Math.Min(12f, maxHead);
        float headLength = Math.Clamp(Math.Max(w * 3.5f, 15f), minHead, maxHead);
        float headWidth = headLength * 0.72f;

        var effectiveStyle = line.Kind == LineShapeKind.DashedLine ? ShapeOutlineStyle.Dashed : line.OutlineStyle;
        using var dashEffect = CreateDashEffect(effectiveStyle, w);

        void StrokePathWithOptionalShadow(SKPath path, bool allowDash = true)
        {
            var pe = allowDash ? dashEffect : null;
            if (w >= 2.0f)
            {
                using var shadowPaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = w + Math.Min(2.0f, w * 0.35f),
                    StrokeCap = SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Round,
                    Color = new SKColor(0, 0, 0, (byte)(line.Opacity * 0.24f)),
                    PathEffect = pe
                };
                canvas.DrawPath(path, shadowPaint);
            }

            using var strokePaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = line.EffectiveColor,
                PathEffect = pe
            };
            canvas.DrawPath(path, strokePaint);
        }

        void RenderArrowheadAt(SKPoint tip, float dirX, float dirY, float scale = 1.0f)
        {
            if (line.ArrowheadStyle == ArrowheadStyle.OpenChevron)
            {
                DrawOpenChevronArrowhead(canvas, tip, dirX, dirY, wingLength * scale, w, line.EffectiveColor, line.Opacity);
                return;
            }
            DrawFilledArrowhead(canvas, tip, dirX, dirY, headLength * scale, headWidth * scale, line.ArrowheadStyle, line.EffectiveColor);
        }

        if (line.UsesControlPoint)
        {
            var cp = line.GetEffectiveControlPoint();
            using var curvePath = new SKPath();
            curvePath.MoveTo(line.Start);
            curvePath.QuadTo(cp, line.End);
            StrokePathWithOptionalShadow(curvePath);

            if (line.Kind == LineShapeKind.CurvedArrow)
            {
                float tdx = line.End.X - cp.X;
                float tdy = line.End.Y - cp.Y;
                float tlen = MathF.Sqrt(tdx * tdx + tdy * tdy);
                if (tlen < 0.5f) { tdx = dx; tdy = dy; tlen = len; }
                RenderArrowheadAt(line.End, tdx / tlen, tdy / tlen);
            }
            return;
        }

        if (line.Kind is LineShapeKind.ElbowConnector or LineShapeKind.ElbowArrow)
        {
            float midX = (line.Start.X + line.End.X) * 0.5f;
            using var elbow = new SKPath();
            elbow.MoveTo(line.Start);
            elbow.LineTo(midX, line.Start.Y);
            elbow.LineTo(midX, line.End.Y);
            elbow.LineTo(line.End);
            StrokePathWithOptionalShadow(elbow);

            if (line.Kind == LineShapeKind.ElbowArrow)
            {
                float dir = line.End.X >= midX ? 1f : -1f;
                RenderArrowheadAt(line.End, dir, 0f);
            }
            return;
        }

        float ux = dx / len;
        float uy = dy / len;
        float nx = -uy;
        float ny = ux;

        if (line.Kind == LineShapeKind.DimensionLine)
        {
            float tick = Math.Max(8f, headLength * 0.72f);
            float inset = line.ArrowheadStyle == ArrowheadStyle.OpenChevron ? 0f : headLength * 0.65f;
            using var dimPath = new SKPath();
            dimPath.MoveTo(line.Start.X + nx * tick, line.Start.Y + ny * tick);
            dimPath.LineTo(line.Start.X - nx * tick, line.Start.Y - ny * tick);
            dimPath.MoveTo(line.End.X + nx * tick, line.End.Y + ny * tick);
            dimPath.LineTo(line.End.X - nx * tick, line.End.Y - ny * tick);
            dimPath.MoveTo(line.Start.X + ux * inset, line.Start.Y + uy * inset);
            dimPath.LineTo(line.End.X - ux * inset, line.End.Y - uy * inset);
            StrokePathWithOptionalShadow(dimPath);

            RenderArrowheadAt(line.End, ux, uy, scale: 0.85f);
            RenderArrowheadAt(line.Start, -ux, -uy, scale: 0.85f);
            return;
        }

        if (line.Kind == LineShapeKind.BraceBracketLine)
        {
            float depth = Math.Clamp(len * 0.14f, 10f, 34f);
            SKPoint P(float along, float perp) =>
                new(line.Start.X + ux * (len * along) + nx * (depth * perp),
                    line.Start.Y + uy * (len * along) + ny * (depth * perp));

            using var brace = new SKPath();
            brace.MoveTo(P(0f, 0f));
            brace.CubicTo(P(0f, 0.65f), P(0.18f, 0.5f), P(0.36f, 0.5f));
            brace.CubicTo(P(0.46f, 0.5f), P(0.49f, 0.75f), P(0.50f, 1.0f));
            brace.CubicTo(P(0.51f, 0.75f), P(0.54f, 0.5f), P(0.64f, 0.5f));
            brace.CubicTo(P(0.82f, 0.5f), P(1.0f, 0.65f), P(1.0f, 0f));
            StrokePathWithOptionalShadow(brace);
            return;
        }

        bool hasEndHead = line.Kind is LineShapeKind.Arrow or LineShapeKind.DoubleArrow;
        bool hasStartHead = line.Kind == LineShapeKind.DoubleArrow;

        // OpenChevron shaft terminates directly at the tip vertex (Round join, zero needle protrusion);
        // filled styles recess the shaft inside the filled triangle/barb base.
        float headInset = line.ArrowheadStyle == ArrowheadStyle.OpenChevron ? 0f : headLength * 0.72f;
        var shaftStart = hasStartHead
            ? new SKPoint(line.Start.X + ux * headInset, line.Start.Y + uy * headInset)
            : line.Start;
        var shaftEnd = hasEndHead
            ? new SKPoint(line.End.X - ux * headInset, line.End.Y - uy * headInset)
            : line.End;

        using var straight = new SKPath();
        straight.MoveTo(shaftStart);
        straight.LineTo(shaftEnd);
        StrokePathWithOptionalShadow(straight);

        if (hasEndHead)
            RenderArrowheadAt(line.End, ux, uy);
        if (hasStartHead)
            RenderArrowheadAt(line.Start, -ux, -uy);
    }

    /// <summary>
    /// Crisp Round-Cap Open Chevron arrowhead drawn with identical stroke width, SKStrokeCap.Round,
    /// SKStrokeJoin.Round, and a balanced 42-degree half-angle from the shaft.
    /// </summary>
    private static void DrawOpenChevronArrowhead(
        SKCanvas canvas,
        SKPoint tip,
        float ux,
        float uy,
        float wingLength,
        float strokeWidth,
        SKColor color,
        byte opacity)
    {
        const float cosHalf = 0.7431448f; // cos(42 deg)
        const float sinHalf = 0.6691306f; // sin(42 deg)
        float nx = -uy;
        float ny = ux;

        float back = wingLength * cosHalf;
        float spread = wingLength * sinHalf;

        var wingL = new SKPoint(tip.X - ux * back + nx * spread, tip.Y - uy * back + ny * spread);
        var wingR = new SKPoint(tip.X - ux * back - nx * spread, tip.Y - uy * back - ny * spread);

        using var chevron = new SKPath();
        chevron.MoveTo(wingL);
        chevron.LineTo(tip);
        chevron.LineTo(wingR);

        if (strokeWidth >= 2.0f)
        {
            using var shadowPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = strokeWidth + Math.Min(2.0f, strokeWidth * 0.35f),
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = new SKColor(0, 0, 0, (byte)(opacity * 0.24f))
            };
            canvas.DrawPath(chevron, shadowPaint);
        }

        using var wingPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidth,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = color
        };
        canvas.DrawPath(chevron, wingPaint);
    }

    private static void DrawFilledArrowhead(
        SKCanvas canvas,
        SKPoint tip,
        float ux,
        float uy,
        float headLength,
        float headWidth,
        ArrowheadStyle style,
        SKColor color)
    {
        float nx = -uy;
        float ny = ux;
        var baseCenter = new SKPoint(tip.X - ux * headLength, tip.Y - uy * headLength);
        var wingL = new SKPoint(baseCenter.X + nx * (headWidth * 0.5f), baseCenter.Y + ny * (headWidth * 0.5f));
        var wingR = new SKPoint(baseCenter.X - nx * (headWidth * 0.5f), baseCenter.Y - ny * (headWidth * 0.5f));

        using var headPath = new SKPath();
        headPath.MoveTo(tip);
        headPath.LineTo(wingL);
        if (style == ArrowheadStyle.SharpBarb)
        {
            var notch = new SKPoint(tip.X - ux * (headLength * 0.74f), tip.Y - uy * (headLength * 0.74f));
            headPath.LineTo(notch);
        }
        headPath.LineTo(wingR);
        headPath.Close();

        using var headPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = color
        };
        canvas.DrawPath(headPath, headPaint);
    }

    private static void DrawGeometricShape(SKCanvas canvas, GeometricShapeItem shape)
    {
        var r = shape.Rect.Standardized;
        if (r.Width < 1f || r.Height < 1f)
            return;

        if (shape.FillStyle != ShapeFillStyle.NoFill)
        {
            var fillPath = shape.GetCachedFillPath();
            byte fillAlpha = shape.FillStyle == ShapeFillStyle.SolidFill
                ? shape.Opacity
                : (byte)Math.Clamp((int)(shape.Opacity * 0.34f), 24, 185);
            using var fillPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = shape.FillColor.WithAlpha(fillAlpha)
            };
            canvas.DrawPath(fillPath, fillPaint);

            // When filled with NoOutline, preserve interior symbols (CheckBadge checkmark, FlowDatabase rim, WarningTriangle '!', etc.)
            if (shape.OutlineStyle == ShapeOutlineStyle.NoOutline)
            {
                using var detailPath = ShapeGeometryBuilder.BuildInteriorDetailPath(shape.Kind, r);
                if (detailPath is not null)
                {
                    using var detailPaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = Math.Max(1.6f, shape.StrokeWidth),
                        StrokeJoin = SKStrokeJoin.Round,
                        StrokeCap = SKStrokeCap.Round,
                        Color = ContrastTextFor(shape.FillColor, fillAlpha)
                    };
                    canvas.DrawPath(detailPath, detailPaint);
                }
            }
        }

        if (shape.OutlineStyle != ShapeOutlineStyle.NoOutline)
        {
            var path = shape.GetCachedPath();
            float w = Math.Max(0.75f, shape.StrokeWidth);
            using var dashEffect = CreateDashEffect(shape.OutlineStyle, w);

            if (w >= 2.0f)
            {
                using var shadowPaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = w + Math.Min(1.8f, w * 0.35f),
                    StrokeJoin = SKStrokeJoin.Round,
                    StrokeCap = SKStrokeCap.Round,
                    Color = new SKColor(0, 0, 0, (byte)(shape.Opacity * 0.22f)),
                    PathEffect = dashEffect
                };
                canvas.DrawPath(path, shadowPaint);
            }

            using var strokePaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w,
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round,
                Color = shape.EffectiveColor,
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, strokePaint);
        }
    }

    private static void DrawVectorPath(SKCanvas canvas, VectorPathItem vp)
    {
        if (vp.Points.Count == 0)
            return;

        var path = vp.GetCachedPath();

        if (vp.IsClosed && vp.FillStyle != ShapeFillStyle.NoFill)
        {
            byte fillAlpha = vp.FillStyle == ShapeFillStyle.SolidFill
                ? vp.Opacity
                : (byte)Math.Clamp((int)(vp.Opacity * 0.34f), 24, 185);
            using var fillPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = vp.FillColor.WithAlpha(fillAlpha)
            };
            canvas.DrawPath(path, fillPaint);
        }

        if (vp.OutlineStyle == ShapeOutlineStyle.NoOutline)
            return;

        float w = Math.Max(0.5f, vp.StrokeWidth);
        float flow = Math.Clamp(vp.Flow, 0.15f, 1.0f);
        using var dashEffect = CreateDashEffect(vp.OutlineStyle, w);

        if (vp.SourceBrush == BrushKind.Marker)
        {
            byte alpha = (byte)Math.Clamp((int)(vp.Opacity * 0.44f * flow), 20, 185);
            using var markerPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w,
                StrokeCap = SKStrokeCap.Square,
                StrokeJoin = SKStrokeJoin.Round,
                Color = vp.Color.WithAlpha(alpha),
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, markerPaint);
            return;
        }

        if (vp.SourceBrush == BrushKind.SketchPencil)
        {
            using var shader = InkRibbonBuilder.CreateGraphiteShader(vp.EffectiveColor, vp.LeadHardness, vp.GrainIntensity);
            using var sketchPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Shader = shader,
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, sketchPaint);
            return;
        }

        if (vp.SourceBrush == BrushKind.Crayon)
        {
            using var shader = InkRibbonBuilder.CreateGrainColorShader(vp.EffectiveColor, isCrayon: vp.Texture >= 0.42f);
            using var crayonPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Shader = shader,
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, crayonPaint);
            return;
        }

        if (vp.SourceBrush == BrushKind.Airbrush)
        {
            float soft = Math.Clamp(vp.Softness, 0.15f, 1.0f);
            using var outerBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(0.6f, w * (0.18f + 0.42f * soft)));
            using var outerPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w * (0.85f + 0.35f * soft),
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = vp.Color.WithAlpha((byte)(vp.Opacity * 0.42f * flow)),
                MaskFilter = outerBlur,
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, outerPaint);

            using var coreBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(0.35f, w * (0.08f + 0.18f * soft)));
            using var corePaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w * 0.55f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = vp.Color.WithAlpha((byte)(vp.Opacity * 0.78f * flow)),
                MaskFilter = coreBlur,
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, corePaint);
            return;
        }

        if (vp.SourceBrush == BrushKind.WatercolorBrush)
        {
            float soft = Math.Clamp(vp.Softness, 0.15f, 1.0f);
            SKColor edgeColor = ColorPaletteData.Blend(vp.Color, SKColors.Black, 0.18f);
            using var washBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(0.5f, w * (0.08f + 0.18f * soft)));
            using var washPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w * (0.92f + 0.18f * soft),
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = vp.Color.WithAlpha((byte)(vp.Opacity * 0.30f * flow)),
                MaskFilter = washBlur,
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, washPaint);

            using var poolPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w * 1.04f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = edgeColor.WithAlpha((byte)(vp.Opacity * 0.14f * flow)),
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, poolPaint);

            using var innerPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w * 0.62f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = vp.Color.WithAlpha((byte)(vp.Opacity * 0.24f * flow)),
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, innerPaint);
            return;
        }

        if (w >= 2.0f)
        {
            using var shadowPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = w + Math.Min(1.8f, w * 0.35f),
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round,
                Color = new SKColor(0, 0, 0, (byte)(vp.Opacity * 0.22f)),
                PathEffect = dashEffect
            };
            canvas.DrawPath(path, shadowPaint);
        }

        using var strokePaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = w,
            StrokeJoin = SKStrokeJoin.Round,
            StrokeCap = SKStrokeCap.Round,
            Color = vp.EffectiveColor,
            PathEffect = dashEffect
        };
        canvas.DrawPath(path, strokePaint);
    }

    private static void DrawTextCallout(SKCanvas canvas, TextCalloutItem item)
    {
        string formatted = item.GetFormattedText();
        if (string.IsNullOrEmpty(formatted))
            return;

        var bounds = item.GetBounds();
        var (padX, padY, tailExtra) = item.GetPadding();
        var bodyBounds = tailExtra > 0f
            ? new SKRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom - tailExtra)
            : bounds;

        float radius = Math.Clamp(item.CornerRadius, 0f, Math.Min(bodyBounds.Width, bodyBounds.Height) * 0.5f);
        byte bgAlpha = (byte)Math.Clamp((int)(item.BackgroundOpacity * item.Opacity), 0, 255);
        SKColor textColor = item.EffectiveColor;

        // 1. Render Container Backdrop by Preset
        switch (item.Preset)
        {
            case TextStylePreset.DarkGlassPill:
                if (item.DropShadow) DrawCardShadow(canvas, bodyBounds, radius, item.Opacity);
                if (bgAlpha > 0)
                {
                    using var bg = new SKPaint { IsAntialias = true, Color = new SKColor(0x11, 0x12, 0x15, bgAlpha) };
                    canvas.DrawRoundRect(bodyBounds, radius, radius, bg);
                }
                using (var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f, Color = item.Color.WithAlpha((byte)(item.Opacity * 0.80f)) })
                    canvas.DrawRoundRect(bodyBounds, radius, radius, border);
                break;

            case TextStylePreset.VividBadge:
                if (item.DropShadow) DrawCardShadow(canvas, bodyBounds, radius, item.Opacity);
                using (var bg = new SKPaint { IsAntialias = true, Color = item.FillColor.WithAlpha(bgAlpha > 0 ? bgAlpha : item.Opacity) })
                    canvas.DrawRoundRect(bodyBounds, radius, radius, bg);
                textColor = ContrastTextFor(item.FillColor, item.Opacity);
                break;

            case TextStylePreset.StickyNote:
                if (item.DropShadow) DrawCardShadow(canvas, bodyBounds, radius, item.Opacity);
                {
                    var noteYellow = new SKColor(0xFE, 0xF0, 0x8A, bgAlpha > 0 ? bgAlpha : item.Opacity);
                    var foldColor = new SKColor(0xEA, 0xC9, 0x4B, bgAlpha > 0 ? bgAlpha : item.Opacity);
                    float fold = Math.Min(16f, Math.Min(bodyBounds.Width, bodyBounds.Height) * 0.25f);
                    using var notePath = new SKPath();
                    notePath.MoveTo(bodyBounds.Left, bodyBounds.Top);
                    notePath.LineTo(bodyBounds.Right, bodyBounds.Top);
                    notePath.LineTo(bodyBounds.Right, bodyBounds.Bottom - fold);
                    notePath.LineTo(bodyBounds.Right - fold, bodyBounds.Bottom);
                    notePath.LineTo(bodyBounds.Left, bodyBounds.Bottom);
                    notePath.Close();
                    using var bg = new SKPaint { IsAntialias = true, Color = noteYellow };
                    canvas.DrawPath(notePath, bg);

                    using var foldPath = new SKPath();
                    foldPath.MoveTo(bodyBounds.Right - fold, bodyBounds.Bottom);
                    foldPath.LineTo(bodyBounds.Right - fold, bodyBounds.Bottom - fold);
                    foldPath.LineTo(bodyBounds.Right, bodyBounds.Bottom - fold);
                    foldPath.Close();
                    using var fp = new SKPaint { IsAntialias = true, Color = foldColor };
                    canvas.DrawPath(foldPath, fp);
                    textColor = new SKColor(0x18, 0x1A, 0x20, item.Opacity);
                }
                break;

            case TextStylePreset.Keycap:
                if (item.DropShadow) DrawCardShadow(canvas, bodyBounds, radius, item.Opacity);
                {
                    var keyBase = new SKRect(bodyBounds.Left, bodyBounds.Top + 3f, bodyBounds.Right, bodyBounds.Bottom + 3f);
                    using var basePaint = new SKPaint { IsAntialias = true, Color = new SKColor(0x0A, 0x0B, 0x0E, item.Opacity) };
                    canvas.DrawRoundRect(keyBase, radius, radius, basePaint);
                    using var topPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0x23, 0x26, 0x31, bgAlpha > 0 ? bgAlpha : item.Opacity) };
                    canvas.DrawRoundRect(bodyBounds, radius, radius, topPaint);
                    using var rimPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f, Color = new SKColor(0x4A, 0x50, 0x64, item.Opacity) };
                    canvas.DrawRoundRect(bodyBounds, radius, radius, rimPaint);
                }
                break;

            case TextStylePreset.CodeSnippet:
                if (item.DropShadow) DrawCardShadow(canvas, bodyBounds, radius, item.Opacity);
                using (var bg = new SKPaint { IsAntialias = true, Color = new SKColor(0x0D, 0x0F, 0x14, bgAlpha > 0 ? bgAlpha : item.Opacity) })
                    canvas.DrawRoundRect(bodyBounds, radius, radius, bg);
                using (var accentBar = new SKPaint { IsAntialias = true, Color = item.Color.WithAlpha(item.Opacity) })
                    canvas.DrawRoundRect(new SKRect(bodyBounds.Left + 3f, bodyBounds.Top + 5f, bodyBounds.Left + 7f, bodyBounds.Bottom - 5f), 2f, 2f, accentBar);
                using (var rim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, Color = new SKColor(0x2B, 0x2F, 0x3C, item.Opacity) })
                    canvas.DrawRoundRect(bodyBounds, radius, radius, rim);
                break;

            case TextStylePreset.SpeechPointer:
                if (item.DropShadow) DrawCardShadow(canvas, bodyBounds, radius, item.Opacity);
                {
                    using var sp = new SKPath();
                    sp.AddRoundRect(bodyBounds, radius, radius);
                    using var tail = new SKPath();
                    float tx = bodyBounds.Left + Math.Min(26f, bodyBounds.Width * 0.28f);
                    tail.MoveTo(tx, bodyBounds.Bottom - 1f);
                    tail.LineTo(tx - 8f, bounds.Bottom);
                    tail.LineTo(tx + 12f, bodyBounds.Bottom - 1f);
                    tail.Close();
                    using var merged = sp.Op(tail, SKPathOp.Union);
                    var targetPath = merged ?? sp;
                    using var bg = new SKPaint { IsAntialias = true, Color = new SKColor(0x14, 0x16, 0x1C, bgAlpha > 0 ? bgAlpha : item.Opacity) };
                    canvas.DrawPath(targetPath, bg);
                    using var rim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = item.EffectiveColor };
                    canvas.DrawPath(targetPath, rim);
                }
                break;

            case TextStylePreset.BannerHeader:
                if (item.DropShadow) DrawCardShadow(canvas, bodyBounds, radius, item.Opacity);
                {
                    using var banner = ShapeGeometryBuilder.BuildPath(GeometricShapeKind.RibbonBanner, new SKRect(bodyBounds.Left - 8f, bodyBounds.Top - 2f, bodyBounds.Right + 8f, bodyBounds.Bottom + 2f));
                    using var bg = new SKPaint { IsAntialias = true, Color = item.FillColor.WithAlpha(bgAlpha > 0 ? bgAlpha : item.Opacity) };
                    canvas.DrawPath(banner, bg);
                    textColor = ContrastTextFor(item.FillColor, item.Opacity);
                }
                break;

            case TextStylePreset.WatermarkStamp:
                textColor = item.Color.WithAlpha((byte)Math.Clamp((int)(item.Opacity * 0.34f), 20, 120));
                break;

            default:
                // Plain, BoldVideoTitle, NeonGlow, MarkerHighlight (per-line below)
                if (item.Preset == TextStylePreset.Plain && bgAlpha > 0)
                {
                    using var bg = new SKPaint { IsAntialias = true, Color = new SKColor(0x11, 0x12, 0x15, bgAlpha) };
                    canvas.DrawRoundRect(bodyBounds, radius, radius, bg);
                }
                break;
        }

        // 2. Render Text Lines with Font, Tracking, Outline, Glow, Drop Shadow, Marker Bar, Underline & Strikethrough
        using var font = FontCache.CreateFont(item.FontFamilyName, item.FontSize, item.IsBold, item.IsItalic);
        var metrics = font.Metrics;
        float lineHeight = item.FontSize * Math.Clamp(item.LineHeightMultiplier, 1.0f, 2.2f);
        var lines = item.GetCachedLines();
        float baselineY = bodyBounds.Top + padY - metrics.Ascent;
        float contentW = bodyBounds.Width - padX * 2f;

        using var textPaint = new SKPaint { IsAntialias = true, Color = textColor };
        using var decoPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1.3f, item.FontSize * 0.065f),
            Color = textColor
        };

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            float lineW = TextCalloutItem.MeasureTrackedLine(font, line, item.LetterSpacing);
            float drawX = item.TextAlign switch
            {
                TextAlignMode.Center => bodyBounds.Left + padX + (contentW - lineW) * 0.5f,
                TextAlignMode.Right => bodyBounds.Right - padX - lineW,
                _ => bodyBounds.Left + padX
            };
            float y = baselineY + i * lineHeight;

            // Per-line translucent marker highlight bar
            if (item.Preset == TextStylePreset.MarkerHighlight && lineW > 0.5f)
            {
                byte hlAlpha = (byte)Math.Clamp((int)(Math.Max(0.28f, item.BackgroundOpacity) * item.Opacity), 35, 190);
                var hlRect = new SKRect(drawX - 5f, y + metrics.Ascent - 2f, drawX + lineW + 5f, y + metrics.Descent + 3f);
                using var hlPaint = new SKPaint { IsAntialias = true, Color = item.FillColor.WithAlpha(hlAlpha) };
                canvas.DrawRoundRect(hlRect, radius, radius, hlPaint);
            }

            // Neon Glow passes
            if (item.Preset == TextStylePreset.NeonGlow)
            {
                using var glow1Blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(6f, item.FontSize * 0.28f));
                using var glow1 = new SKPaint { IsAntialias = true, Color = item.Color.WithAlpha((byte)(item.Opacity * 0.85f)), MaskFilter = glow1Blur };
                DrawTrackedString(canvas, line, drawX, y, font, glow1, item.LetterSpacing);

                using var glow2Blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(2.5f, item.FontSize * 0.11f));
                using var glow2 = new SKPaint { IsAntialias = true, Color = item.Color.WithAlpha(item.Opacity), MaskFilter = glow2Blur };
                DrawTrackedString(canvas, line, drawX, y, font, glow2, item.LetterSpacing);
                textPaint.Color = ColorPaletteData.Blend(item.Color, SKColors.White, 0.72f).WithAlpha(item.Opacity);
            }

            // Drop shadow on text (for unboxed/title presets or when enabled)
            if (item.DropShadow && item.Preset is TextStylePreset.Plain or TextStylePreset.BoldVideoTitle or TextStylePreset.MarkerHighlight)
            {
                using var dsPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, (byte)(item.Opacity * 0.65f)), MaskFilter = CachedTextDropBlur };
                DrawTrackedString(canvas, line, drawX + 1.5f, y + 2f, font, dsPaint, item.LetterSpacing);
            }

            // Text Outline / Stroke
            if (item.OutlineEnabled)
            {
                var outlineCol = item.Preset == TextStylePreset.BoldVideoTitle
                    ? new SKColor(0x0B, 0x0C, 0x0F, item.Opacity)
                    : item.FillColor.WithAlpha(item.Opacity);
                using var outPaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = Math.Max(1f, item.OutlineWidth * 2f),
                    StrokeJoin = SKStrokeJoin.Round,
                    Color = outlineCol
                };
                DrawTrackedString(canvas, line, drawX, y, font, outPaint, item.LetterSpacing);
            }

            DrawTrackedString(canvas, line, drawX, y, font, textPaint, item.LetterSpacing);

            if (item.IsUnderline && lineW > 0.5f)
            {
                float uy = y + Math.Max(2f, item.FontSize * 0.12f);
                canvas.DrawLine(drawX, uy, drawX + lineW, uy, decoPaint);
            }

            if (item.IsStrikethrough && lineW > 0.5f)
            {
                float sy = y + metrics.Ascent * 0.34f;
                canvas.DrawLine(drawX, sy, drawX + lineW, sy, decoPaint);
            }
        }
    }

    private static void DrawTrackedString(SKCanvas canvas, string line, float x, float y, SKFont font, SKPaint paint, float letterSpacing)
    {
        if (string.IsNullOrEmpty(line))
            return;

        if (letterSpacing <= 0.05f)
        {
            canvas.DrawText(line, x, y, font, paint);
            return;
        }

        // Zero-Substring glyph positioning via SKTextBlobBuilder (draws tracked line in a single Skia call)
        float cx = x;
        for (int i = 0; i < line.Length; )
        {
            int len = (char.IsHighSurrogate(line[i]) && i + 1 < line.Length && char.IsLowSurrogate(line[i + 1])) ? 2 : 1;
            ReadOnlySpan<char> slice = line.AsSpan(i, len);
            using var blob = SKTextBlob.Create(slice, font);
            if (blob is not null)
                canvas.DrawText(blob, cx, y, paint);
            cx += font.MeasureText(slice) + letterSpacing;
            i += len;
        }
    }

    private static void DrawCardShadow(SKCanvas canvas, SKRect rect, float radius, byte opacity)
    {
        using var shadowPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = new SKColor(0, 0, 0, (byte)(opacity * 0.42f)),
            MaskFilter = CachedCardShadowBlur
        };
        canvas.DrawRoundRect(new SKRect(rect.Left, rect.Top + 2f, rect.Right, rect.Bottom + 2f), radius, radius, shadowPaint);
    }

    private static SKColor ContrastTextFor(SKColor bg, byte opacity)
    {
        float lum = (0.299f * bg.Red + 0.587f * bg.Green + 0.114f * bg.Blue) / 255f;
        return lum > 0.60f
            ? new SKColor(0x11, 0x12, 0x15, opacity)
            : new SKColor(0xFF, 0xFF, 0xFF, opacity);
    }

    private static void DrawMarkStamp(SKCanvas canvas, MarkStampItem mark) =>
        VectorMarksRenderer.DrawMarkOrStamp(canvas, mark);

    private static void DrawCustomStamp(SKCanvas canvas, CustomStampItem item)
    {
        var r = item.Rect.Standardized;
        if (r.Width < 2f || r.Height < 2f)
            return;

        var img = Core.Persistence.CustomStampStore.LoadImage(item.StampId);
        if (img is null || img.Handle == IntPtr.Zero)
            return;

        var sampling = item.IsPixelArt
            ? new SKSamplingOptions(SKFilterMode.Nearest)
            : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);

        using var paint = new SKPaint
        {
            IsAntialias = !item.IsPixelArt,
            Color = new SKColor(255, 255, 255, item.Opacity)
        };

        using var colorFilter = item.TintWithBrushColor
            ? SKColorFilter.CreateBlendMode(item.Color.WithAlpha(255), SKBlendMode.SrcIn)
            : null;
        if (colorFilter is not null)
            paint.ColorFilter = colorFilter;

        canvas.DrawImage(img, r, sampling, paint);
    }

    private static void DrawBlurRedact(SKCanvas canvas, BlurRedactItem redact)
    {
        var r = redact.GetBounds();
        if (r.Width < 2f || r.Height < 2f)
            return;

        using var clipPath = BuildRedactClipPath(redact, r);
        if (clipPath.IsEmpty)
            return;

        canvas.Save();
        canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);

        if (redact.Mode == RedactMode.SolidBar)
        {
            using var solidBg = new SKPaint { IsAntialias = true, Color = redact.Color.WithAlpha(redact.Opacity) };
            canvas.DrawRect(r, solidBg);

            if (redact.SolidOverlay == RedactSolidOverlay.Striped)
            {
                var stripeCol = ContrastTextFor(redact.Color, (byte)(redact.Opacity * 0.22f));
                using var stripePaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 6f,
                    Color = stripeCol
                };
                float span = r.Width + r.Height;
                for (float d = -r.Height; d < span; d += 18f)
                    canvas.DrawLine(r.Left + d, r.Top, r.Left + d - r.Height, r.Bottom, stripePaint);
            }
            else if (redact.SolidOverlay == RedactSolidOverlay.RedactedLabel && r.Width >= 44f && r.Height >= 16f)
            {
                string label = VectorMarksRenderer.GetRedactedOverlayLabel();
                float fs = Math.Clamp(r.Height * 0.42f, 9.5f, 20f);
                using var font = FontCache.CreateFont("Consolas", fs, bold: true, italic: false);
                float tw = font.MeasureText(label);
                if (tw <= r.Width - 8f)
                {
                    var fg = ContrastTextFor(redact.Color, (byte)(redact.Opacity * 0.72f));
                    using var tp = new SKPaint { IsAntialias = true, Color = fg };
                    var m = font.Metrics;
                    canvas.DrawText(label, r.MidX - tw * 0.5f, r.MidY - (m.Ascent + m.Descent) * 0.5f, font, tp);
                }
            }
        }
        else if (redact.GetCachedRedactedImage() is { } cachedImg && cachedImg.Handle != IntPtr.Zero)
        {
            bool isBlur = redact.Mode == RedactMode.FrostedBlur ||
                          (redact.Mode == RedactMode.FreehandBrush && redact.FreehandEffect == RedactFreehandEffect.FrostedBlur);
            var sampling = isBlur
                ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None)
                : new SKSamplingOptions(SKFilterMode.Nearest);
            canvas.DrawImage(cachedImg, r, sampling);
        }
        else
        {
            // Live drag preview before mouse-up capture
            using var bg = new SKPaint { Color = new SKColor(0x16, 0x18, 0x20, 215) };
            canvas.DrawRect(r, bg);

            float cell = Math.Clamp(redact.Strength, 6f, 24f);
            using var tileA = new SKPaint { Color = new SKColor(0x2A, 0x2E, 0x3A, 165) };
            for (float y = r.Top; y < r.Bottom; y += cell)
            {
                int row = (int)((y - r.Top) / cell);
                for (float x = r.Left; x < r.Right; x += cell)
                {
                    int col = (int)((x - r.Left) / cell);
                    if ((row + col) % 2 == 0)
                        canvas.DrawRect(new SKRect(x, y, x + cell, y + cell), tileA);
                }
            }
        }

        canvas.Restore();

        if (redact.ShowBorder)
        {
            using var border = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.2f,
                Color = redact.IsLiveCapture
                    ? SelectionAccent.WithAlpha(155)
                    : new SKColor(255, 255, 255, 78)
            };
            canvas.DrawPath(clipPath, border);
        }
    }

    private static SKPath BuildRedactClipPath(BlurRedactItem redact, SKRect bounds)
    {
        var path = new SKPath();
        if (redact.IsFreehandPath && redact.BrushPoints.Count > 0)
        {
            float radius = Math.Max(4f, redact.BrushDiameter * 0.5f);
            if (redact.BrushPoints.Count == 1)
            {
                path.AddCircle(redact.BrushPoints[0].X, redact.BrushPoints[0].Y, radius);
                return path;
            }

            using var centerline = new SKPath();
            centerline.MoveTo(redact.BrushPoints[0]);
            for (int i = 1; i < redact.BrushPoints.Count; i++)
                centerline.LineTo(redact.BrushPoints[i]);

            using var strokePaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = radius * 2f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round
            };
            strokePaint.GetFillPath(centerline, path);
            return path;
        }

        switch (redact.Shape)
        {
            case RedactShapeKind.Ellipse:
                path.AddOval(bounds);
                break;
            case RedactShapeKind.Rectangle:
                path.AddRect(bounds);
                break;
            default:
                float cr = Math.Clamp(redact.CornerRadius, 0f, Math.Min(bounds.Width, bounds.Height) * 0.5f);
                if (cr > 0.5f) path.AddRoundRect(bounds, cr, cr);
                else path.AddRect(bounds);
                break;
        }
        return path;
    }

    private static void DrawAreaEraserCursor(SKCanvas canvas, SKPoint cursor, float diameter)
    {
        float r = Math.Max(3f, diameter * 0.5f);
        using var outer = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.2f, Color = new SKColor(0, 0, 0, 175) };
        using var inner = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, Color = new SKColor(255, 255, 255, 230) };
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(255, 59, 92, 26) };
        canvas.DrawCircle(cursor, r, fill);
        canvas.DrawCircle(cursor, r, outer);
        canvas.DrawCircle(cursor, r, inner);
    }

    private static void DrawHoldSnapProgressRing(SKCanvas canvas, SKPoint cursor, float progress)
    {
        float p = Math.Clamp(progress, 0f, 1f);
        const float radius = 17f;
        var arcRect = new SKRect(cursor.X - radius, cursor.Y - radius, cursor.X + radius, cursor.Y + radius);

        // Subtle dark circular track behind progress arc
        using var trackOuter = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 4.2f,
            Color = new SKColor(0x0B, 0x0C, 0x0F, 145)
        };
        canvas.DrawCircle(cursor, radius, trackOuter);

        using var trackInner = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.0f,
            Color = new SKColor(0xFF, 0xFF, 0xFF, 48)
        };
        canvas.DrawCircle(cursor, radius, trackInner);

        float sweep = Math.Max(4f, p * 360f);
        using var arcPath = new SKPath();
        arcPath.AddArc(arcRect, -90f, sweep);

        SKColor accent = SelectionAccent;

        using var glowPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3.8f,
            StrokeCap = SKStrokeCap.Round,
            Color = accent.WithAlpha(165),
            MaskFilter = CachedHoldSnapBlur
        };
        canvas.DrawPath(arcPath, glowPaint);

        using var arcPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.5f,
            StrokeCap = SKStrokeCap.Round,
            Color = accent
        };
        canvas.DrawPath(arcPath, arcPaint);
    }

    private static void DrawEraserHoverHighlight(SKCanvas canvas, CanvasItem item)
    {
        var box = HitTestService.GetSelectionBox(item);
        var c = item.GetCenter();

        canvas.Save();
        if (Math.Abs(item.RotationDegrees) >= 1e-4)
        {
            canvas.Translate(c.X, c.Y);
            canvas.RotateDegrees((float)item.RotationDegrees);
            canvas.Translate(-c.X, -c.Y);
        }

        using var glowPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 5.5f,
            Color = EraserDanger.WithAlpha(185),
            MaskFilter = CachedEraserGlowBlur
        };
        canvas.DrawRoundRect(box, 6f, 6f, glowPaint);

        using var fillTint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = EraserDanger.WithAlpha(24)
        };
        canvas.DrawRoundRect(box, 6f, 6f, fillTint);

        using var borderPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.8f,
            Color = EraserDanger,
            PathEffect = CachedDash6_4
        };
        canvas.DrawRoundRect(box, 6f, 6f, borderPaint);
        canvas.Restore();
    }

    private static readonly SKColor GizmoAxisX = new(0xFF, 0x5A, 0x6E);
    private static readonly SKColor GizmoAxisY = new(0x4A, 0xDE, 0x80);

    private static void DrawSelectionOverlay(
        SKCanvas canvas,
        CanvasItem selected,
        TransformMode transformMode,
        bool isActivelyRotating,
        SKPoint rotateGuideCursor)
    {
        var c = selected.GetCenter();
        var box = HitTestService.GetSelectionBox(selected);
        float axisLen = HitTestService.GetGizmoAxisLength(selected);

        canvas.Save();
        if (Math.Abs(selected.RotationDegrees) >= 1e-4)
        {
            canvas.Translate(c.X, c.Y);
            canvas.RotateDegrees((float)selected.RotationDegrees);
            canvas.Translate(-c.X, -c.Y);
        }

        if (selected is LineShapeItem line)
        {
            DrawRotationHandle(canvas, box.MidX, box.Top);

            canvas.Save();
            if (line.FlipHorizontal || line.FlipVertical)
            {
                canvas.Translate(c.X, c.Y);
                canvas.Scale(line.FlipHorizontal ? -1f : 1f, line.FlipVertical ? -1f : 1f);
                canvas.Translate(-c.X, -c.Y);
            }

            using var guideShadow = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.6f,
                Color = HandleHalo,
                PathEffect = CachedDash5_4
            };
            using var guidePaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.4f,
                Color = SelectionAccent,
                PathEffect = CachedDash5_4
            };
            if (line.UsesControlPoint)
            {
                var cp = line.GetEffectiveControlPoint();
                canvas.DrawLine(line.Start, cp, guideShadow);
                canvas.DrawLine(cp, line.End, guideShadow);
                canvas.DrawLine(line.Start, cp, guidePaint);
                canvas.DrawLine(cp, line.End, guidePaint);
                DrawFluentHandle(canvas, cp, 5.5f, SelectionAccent, HandleFill);
            }
            else
            {
                canvas.DrawLine(line.Start, line.End, guideShadow);
                canvas.DrawLine(line.Start, line.End, guidePaint);
            }

            DrawFluentHandle(canvas, line.Start, 5.5f, HandleFill, SelectionAccent);
            DrawFluentHandle(canvas, line.End, 5.5f, HandleFill, SelectionAccent);
            canvas.Restore();

            DrawGodotTransformGizmo(canvas, c, axisLen, transformMode);
            canvas.Restore();

            if (isActivelyRotating)
                DrawRotationGuideAndDegreePill(canvas, c, rotateGuideCursor, selected.RotationDegrees);
            return;
        }

        using var boxHalo = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.6f,
            Color = HandleHalo,
            PathEffect = CachedDash5_4
        };
        using var boxPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.4f,
            Color = SelectionAccent,
            PathEffect = CachedDash5_4
        };
        canvas.DrawRoundRect(box, 5f, 5f, boxHalo);
        canvas.DrawRoundRect(box, 5f, 5f, boxPaint);

        DrawRotationHandle(canvas, box.MidX, box.Top);

        DrawFluentHandle(canvas, new SKPoint(box.Left, box.Top), 5.0f, HandleFill, SelectionAccent);
        DrawFluentHandle(canvas, new SKPoint(box.Right, box.Top), 5.0f, HandleFill, SelectionAccent);
        DrawFluentHandle(canvas, new SKPoint(box.Left, box.Bottom), 5.0f, HandleFill, SelectionAccent);
        DrawFluentHandle(canvas, new SKPoint(box.Right, box.Bottom), 5.0f, HandleFill, SelectionAccent);
        DrawFluentHandle(canvas, new SKPoint(box.MidX, box.Top), 5.0f, HandleFill, SelectionAccent);
        DrawFluentHandle(canvas, new SKPoint(box.MidX, box.Bottom), 5.0f, HandleFill, SelectionAccent);
        DrawFluentHandle(canvas, new SKPoint(box.Left, box.MidY), 5.0f, HandleFill, SelectionAccent);
        DrawFluentHandle(canvas, new SKPoint(box.Right, box.MidY), 5.0f, HandleFill, SelectionAccent);

        DrawGodotTransformGizmo(canvas, c, axisLen, transformMode);
        canvas.Restore();

        if (isActivelyRotating)
            DrawRotationGuideAndDegreePill(canvas, c, rotateGuideCursor, selected.RotationDegrees);
    }

    private static void DrawGodotTransformGizmo(SKCanvas canvas, SKPoint center, float axisLen, TransformMode mode)
    {
        if (mode == TransformMode.Rotate)
        {
            using var ringHalo = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 3.2f,
                Color = HandleHalo
            };
            using var ringPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.6f,
                Color = SelectionAccent.WithAlpha(220),
                PathEffect = CachedDash6_4
            };
            canvas.DrawCircle(center, axisLen, ringHalo);
            canvas.DrawCircle(center, axisLen, ringPaint);
            DrawFluentHandle(canvas, center, 4.2f, HandleFill, SelectionAccent);
            return;
        }

        var xTip = new SKPoint(center.X + axisLen, center.Y);
        var yTip = new SKPoint(center.X, center.Y - axisLen);

        using var stemHalo = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 4.2f,
            StrokeCap = SKStrokeCap.Round,
            Color = new SKColor(0, 0, 0, 145)
        };
        using var xPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.2f,
            StrokeCap = SKStrokeCap.Round,
            Color = GizmoAxisX
        };
        using var yPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.2f,
            StrokeCap = SKStrokeCap.Round,
            Color = GizmoAxisY
        };

        canvas.DrawLine(center, xTip, stemHalo);
        canvas.DrawLine(center, yTip, stemHalo);
        canvas.DrawLine(center, xTip, xPaint);
        canvas.DrawLine(center, yTip, yPaint);

        if (mode == TransformMode.Move)
        {
            // Red X arrowhead (pointing right)
            using var xHead = new SKPath();
            xHead.MoveTo(xTip.X + 5f, xTip.Y);
            xHead.LineTo(xTip.X - 5f, xTip.Y - 4.5f);
            xHead.LineTo(xTip.X - 5f, xTip.Y + 4.5f);
            xHead.Close();

            // Green Y arrowhead (pointing up)
            using var yHead = new SKPath();
            yHead.MoveTo(yTip.X, yTip.Y - 5f);
            yHead.LineTo(yTip.X - 4.5f, yTip.Y + 5f);
            yHead.LineTo(yTip.X + 4.5f, yTip.Y + 5f);
            yHead.Close();

            using var headOutline = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.6f,
                Color = new SKColor(0, 0, 0, 165)
            };
            using var xFill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = GizmoAxisX };
            using var yFill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = GizmoAxisY };

            canvas.DrawPath(xHead, headOutline);
            canvas.DrawPath(xHead, xFill);
            canvas.DrawPath(yHead, headOutline);
            canvas.DrawPath(yHead, yFill);
        }
        else if (mode == TransformMode.Scale)
        {
            // Crisp Godot square scale caps on X & Y axes
            const float half = 4.2f;
            var xBox = new SKRect(xTip.X - half, xTip.Y - half, xTip.X + half, xTip.Y + half);
            var yBox = new SKRect(yTip.X - half, yTip.Y - half, yTip.X + half, yTip.Y + half);

            using var boxOutline = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.6f,
                Color = new SKColor(0, 0, 0, 170)
            };
            using var xFill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = GizmoAxisX };
            using var yFill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = GizmoAxisY };

            canvas.DrawRoundRect(xBox, 1.5f, 1.5f, boxOutline);
            canvas.DrawRoundRect(xBox, 1.5f, 1.5f, xFill);
            canvas.DrawRoundRect(yBox, 1.5f, 1.5f, boxOutline);
            canvas.DrawRoundRect(yBox, 1.5f, 1.5f, yFill);
        }

        DrawFluentHandle(canvas, center, 4.0f, HandleFill, SelectionAccent);
    }

    private static void DrawRotationGuideAndDegreePill(SKCanvas canvas, SKPoint pivot, SKPoint cursor, double rotationDegrees)
    {
        using var lineHalo = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.8f,
            Color = new SKColor(0, 0, 0, 130),
            PathEffect = CachedDash4_4
        };
        using var linePaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.4f,
            Color = SelectionAccent,
            PathEffect = CachedDash4_4
        };
        canvas.DrawLine(pivot, cursor, lineHalo);
        canvas.DrawLine(pivot, cursor, linePaint);

        double norm = ((rotationDegrees % 360.0) + 360.0) % 360.0;
        if (norm > 180.0) norm -= 360.0;
        string label = $"{(int)Math.Round(norm)}°";

        using var font = FontCache.CreateFont("Segoe UI", 11.5f, bold: true, italic: false);
        float tw = font.MeasureText(label);
        float pillW = tw + 16f;
        float pillH = 22f;
        float px = cursor.X + 14f;
        float py = cursor.Y - pillH - 8f;
        var pillRect = new SKRect(px, py, px + pillW, py + pillH);

        using var bgPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = new SKColor(0x18, 0x1A, 0x20, 232)
        };
        using var borderPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.2f,
            Color = SelectionAccent
        };
        using var textPaint = new SKPaint
        {
            IsAntialias = true,
            Color = SKColors.White
        };

        canvas.DrawRoundRect(pillRect, 6f, 6f, bgPaint);
        canvas.DrawRoundRect(pillRect, 6f, 6f, borderPaint);
        canvas.DrawText(label, pillRect.MidX, pillRect.MidY + 4f, SKTextAlign.Center, font, textPaint);
    }

    private static void DrawRotationHandle(SKCanvas canvas, float midX, float topY)
    {
        float handleY = topY - HitTestService.RotateHandleOffset;
        using var stemHalo = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.6f,
            Color = HandleHalo
        };
        using var stemPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.4f,
            Color = SelectionAccent
        };
        canvas.DrawLine(midX, topY, midX, handleY + 6f, stemHalo);
        canvas.DrawLine(midX, topY, midX, handleY + 6f, stemPaint);
        DrawFluentHandle(canvas, new SKPoint(midX, handleY), 6.0f, HandleFill, SelectionAccent);
    }

    /// <summary>
    /// Crisp white circular Fluent handle with #60CDFF stroke and subtle dark outer halo
    /// so handles stay clearly visible over both bright white and pitch-black backgrounds.
    /// </summary>
    private static void DrawFluentHandle(SKCanvas canvas, SKPoint center, float radius, SKColor fillColor, SKColor strokeColor)
    {
        using var halo = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = new SKColor(0, 0, 0, 125),
            MaskFilter = CachedHandleHaloBlur
        };
        canvas.DrawCircle(center.X, center.Y + 0.8f, radius + 1.5f, halo);

        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = fillColor };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.9f, Color = strokeColor };
        canvas.DrawCircle(center, radius, fill);
        canvas.DrawCircle(center, radius, stroke);
    }

    private static void DrawEyedropperLoupe(
        SKCanvas canvas,
        float logicalWidth,
        float logicalHeight,
        SKPoint cursor,
        SKBitmap? bmp,
        SKColor sampledColor)
    {
        const float radius = 50f;
        float offsetX = cursor.X + 82f + radius > logicalWidth ? -74f : 74f;
        float offsetY = cursor.Y - 74f - radius < 8f ? 74f : -74f;
        var center = new SKPoint(cursor.X + offsetX, cursor.Y + offsetY);
        var lensRect = new SKRect(center.X - radius, center.Y - radius, center.X + radius, center.Y + radius);

        using var shadow = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 155), MaskFilter = CachedLoupeBlur };
        canvas.DrawCircle(center.X, center.Y + 3f, radius, shadow);

        canvas.Save();
        using var clip = new SKPath();
        clip.AddCircle(center.X, center.Y, radius);
        canvas.ClipPath(clip, SKClipOperation.Intersect, true);

        using var bg = new SKPaint { Color = new SKColor(0x11, 0x12, 0x15) };
        canvas.DrawRect(lensRect, bg);

        if (bmp is not null && bmp.Handle != IntPtr.Zero && !bmp.IsNull && bmp.Width > 0 && bmp.Height > 0)
        {
            using var pix = bmp.PeekPixels();
            using var img = pix is not null ? SKImage.FromPixels(pix) : SKImage.FromBitmap(bmp);
            canvas.DrawImage(img, lensRect, new SKSamplingOptions(SKFilterMode.Nearest));
        }

        const float pxBox = 8f;
        var reticle = new SKRect(center.X - pxBox * 0.5f, center.Y - pxBox * 0.5f, center.X + pxBox * 0.5f, center.Y + pxBox * 0.5f);
        using var retOuter = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 2f, Color = SKColors.Black };
        using var retInner = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, Color = SKColors.White };
        canvas.DrawRect(reticle, retOuter);
        canvas.DrawRect(reticle, retInner);
        canvas.Restore();

        using var colRing = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4.5f, Color = sampledColor };
        canvas.DrawCircle(center, radius, colRing);
        using var crispRim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, Color = SKColors.White };
        canvas.DrawCircle(center, radius + 2.2f, crispRim);

        string hex = ColorPaletteData.ToHex(sampledColor);
        using var font = FontCache.CreateFont("Consolas", 11.5f, bold: true, italic: false);
        float tw = font.MeasureText(hex);
        float pillW = tw + 26f;
        var pill = new SKRect(center.X - pillW * 0.5f, lensRect.Bottom + 7f, center.X + pillW * 0.5f, lensRect.Bottom + 29f);
        using var pillBg = new SKPaint { IsAntialias = true, Color = new SKColor(0x14, 0x16, 0x1A, 238) };
        using var pillBorder = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, Color = new SKColor(0x32, 0x36, 0x44) };
        canvas.DrawRoundRect(pill, 7f, 7f, pillBg);
        canvas.DrawRoundRect(pill, 7f, 7f, pillBorder);

        using var swatchDot = new SKPaint { IsAntialias = true, Color = sampledColor };
        canvas.DrawCircle(pill.Left + 11f, pill.MidY, 5f, swatchDot);

        using var textPaint = new SKPaint { IsAntialias = true, Color = SKColors.White };
        canvas.DrawText(hex, pill.Left + 21f, pill.Bottom - 6f, font, textPaint);
    }

    private static void DrawLaserTrail(SKCanvas canvas, IReadOnlyList<LaserSample> samples, double nowSeconds)
    {
        if (samples.Count == 0)
            return;

        using var outerPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, MaskFilter = CachedLaserOuterBlur };
        using var midPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var corePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };

        for (int i = 1; i < samples.Count; i++)
        {
            var prev = samples[i - 1];
            var curr = samples[i];
            double age = nowSeconds - curr.TimestampSeconds;
            if (age >= LaserLifetimeSeconds || age < 0 || curr.TimestampSeconds - prev.TimestampSeconds > 0.14)
                continue;

            float life = 1f - (float)(age / LaserLifetimeSeconds);
            float eased = life * life;

            outerPaint.StrokeWidth = 14f * (0.35f + 0.65f * life);
            outerPaint.Color = new SKColor(0xFF, 0x26, 0x4E, (byte)(eased * 175f));
            canvas.DrawLine(prev.X, prev.Y, curr.X, curr.Y, outerPaint);

            midPaint.StrokeWidth = 6.5f * (0.3f + 0.7f * life);
            midPaint.Color = new SKColor(0xFF, 0x45, 0x67, (byte)(eased * 235f));
            canvas.DrawLine(prev.X, prev.Y, curr.X, curr.Y, midPaint);

            corePaint.StrokeWidth = 2.6f * (0.25f + 0.75f * life);
            corePaint.Color = new SKColor(0xFF, 0xF5, 0xF7, (byte)(eased * 255f));
            canvas.DrawLine(prev.X, prev.Y, curr.X, curr.Y, corePaint);
        }

        var head = samples[^1];
        double headAge = nowSeconds - head.TimestampSeconds;
        if (headAge >= 0 && headAge < LaserLifetimeSeconds)
        {
            float life = 1f - (float)(headAge / LaserLifetimeSeconds);
            float eased = life * life;
            using var headGlow = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(0xFF, 0x2A, 0x54, (byte)(eased * 210f)), MaskFilter = CachedLaserHeadBlur };
            canvas.DrawCircle(head.X, head.Y, 9f * life + 3f, headGlow);

            using var headCore = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(0xFF, 0xFF, 0xFF, (byte)(eased * 255f)) };
            canvas.DrawCircle(head.X, head.Y, 3.8f * life + 1.2f, headCore);
        }
    }

    private static void DrawSpotlight(SKCanvas canvas, float logicalWidth, float logicalHeight, SKPoint center, float radius)
    {
        using var maskPath = new SKPath { FillType = SKPathFillType.EvenOdd };
        maskPath.AddRect(new SKRect(0, 0, logicalWidth, logicalHeight));
        maskPath.AddCircle(center.X, center.Y, radius);

        using var dimPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(0, 0, 0, 166) };
        canvas.DrawPath(maskPath, dimPaint);

        using var rimPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = new SKColor(255, 255, 255, 110) };
        canvas.DrawCircle(center.X, center.Y, radius, rimPaint);
    }

    private void DrawMagnifierLens(
        SKCanvas canvas,
        float logicalWidth,
        float logicalHeight,
        IReadOnlyList<LayerData> layers,
        CanvasItem? previewItem,
        SKPoint cursorLogical,
        SKBitmap capturedBitmap,
        float zoomFactor,
        CanvasBackdropMode backdropMode)
    {
        const float lensRadius = 118f;
        float safeZoom = Math.Clamp(zoomFactor, 1.5f, 6f);
        float captureHalf = lensRadius / safeZoom;

        // 1. Crisp target reticle around the exact captured cursor region (strictly outside capture square -> zero recursion)
        float retHalf = captureHalf + 5f;
        var targetRect = new SKRect(
            cursorLogical.X - retHalf,
            cursorLogical.Y - retHalf,
            cursorLogical.X + retHalf,
            cursorLogical.Y + retHalf);
        using var targetShadow = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.6f,
            Color = new SKColor(0, 0, 0, 155)
        };
        using var targetRim = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.4f,
            Color = SelectionAccent
        };
        canvas.DrawRoundRect(targetRect, 6f, 6f, targetShadow);
        canvas.DrawRoundRect(targetRect, 6f, 6f, targetRim);

        // 2. Place callout magnifier loupe beside cursor so loupe & shadow never overlap the capture patch
        //    (keeps OverlayWindow at WDA_NONE so OBS/Zoom/Discord see both redactions and the live magnifier!)
        float minGap = captureHalf + lensRadius + 24f;
        bool fitsRight = cursorLogical.X + minGap + lensRadius + 10f <= logicalWidth;
        bool fitsLeft = cursorLogical.X - minGap - lensRadius - 10f >= 0f;
        bool placeLeft = !fitsRight && (fitsLeft || cursorLogical.X > logicalWidth * 0.5f);

        float loupeX = placeLeft ? cursorLogical.X - minGap : cursorLogical.X + minGap;
        loupeX = Math.Clamp(loupeX, lensRadius + 10f, Math.Max(lensRadius + 10f, logicalWidth - lensRadius - 10f));
        float loupeY = Math.Clamp(cursorLogical.Y, lensRadius + 10f, Math.Max(lensRadius + 10f, logicalHeight - lensRadius - 10f));

        // Fallback vertical separation on ultra-narrow viewports where horizontal clamping pulls loupe closer
        if (MathF.Abs(loupeX - cursorLogical.X) < captureHalf + lensRadius + 14f)
        {
            bool placeAbove = cursorLogical.Y > logicalHeight * 0.5f;
            loupeY = placeAbove ? cursorLogical.Y - minGap : cursorLogical.Y + minGap;
            loupeY = Math.Clamp(loupeY, lensRadius + 10f, Math.Max(lensRadius + 10f, logicalHeight - lensRadius - 10f));
        }

        var loupeCenter = new SKPoint(loupeX, loupeY);
        var lensRect = new SKRect(loupeCenter.X - lensRadius, loupeCenter.Y - lensRadius, loupeCenter.X + lensRadius, loupeCenter.Y + lensRadius);

        // Subtle connecting leader stem from target reticle edge to loupe rim
        float dirX = loupeCenter.X - cursorLogical.X;
        float dirY = loupeCenter.Y - cursorLogical.Y;
        float dirLen = MathF.Sqrt(dirX * dirX + dirY * dirY);
        if (dirLen > captureHalf + lensRadius + 8f)
        {
            float ux = dirX / dirLen;
            float uy = dirY / dirLen;
            float boxExit = (retHalf + 2f) / MathF.Max(0.7071f, MathF.Max(MathF.Abs(ux), MathF.Abs(uy)));
            var stemStart = new SKPoint(cursorLogical.X + ux * boxExit, cursorLogical.Y + uy * boxExit);
            var stemEnd = new SKPoint(loupeCenter.X - ux * (lensRadius + 2f), loupeCenter.Y - uy * (lensRadius + 2f));
            using var stemHalo = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.4f, Color = new SKColor(0, 0, 0, 120), PathEffect = CachedDash4_4 };
            using var stemLine = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.25f, Color = new SKColor(0x60, 0xCD, 0xFF, 200), PathEffect = CachedDash4_4 };
            canvas.DrawLine(stemStart, stemEnd, stemHalo);
            canvas.DrawLine(stemStart, stemEnd, stemLine);
        }

        using var shadowPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(0, 0, 0, 150), MaskFilter = CachedMagnifierBlur };
        canvas.DrawCircle(loupeCenter.X, loupeCenter.Y + 4f, lensRadius, shadowPaint);

        canvas.Save();
        using var clipPath = new SKPath();
        clipPath.AddCircle(loupeCenter.X, loupeCenter.Y, lensRadius);
        canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);

        if (backdropMode != CanvasBackdropMode.Transparent)
        {
            var boardCol = backdropMode == CanvasBackdropMode.Whiteboard
                ? new SKColor(0xF8, 0xF9, 0xFA)
                : new SKColor(0x14, 0x15, 0x18);
            using var boardPaint = new SKPaint { Color = boardCol };
            canvas.DrawRect(lensRect, boardPaint);

            canvas.Save();
            canvas.Translate(loupeCenter.X, loupeCenter.Y);
            canvas.Scale(safeZoom, safeZoom);
            canvas.Translate(-cursorLogical.X, -cursorLogical.Y);

            float worldHalf = captureHalf + 16f;
            var worldLensRect = new SKRect(
                cursorLogical.X - worldHalf,
                cursorLogical.Y - worldHalf,
                cursorLogical.X + worldHalf,
                cursorLogical.Y + worldHalf);

            for (int li = 0; li < layers.Count; li++)
            {
                if (!layers[li].IsVisible) continue;
                var items = layers[li].Items;
                for (int i = 0; i < items.Count; i++)
                {
                    if (ItemIntersectsMagnifierRect(items[i], worldLensRect))
                        DrawItem(canvas, items[i]);
                }
            }
            if (previewItem is not null && ItemIntersectsMagnifierRect(previewItem, worldLensRect))
                DrawItem(canvas, previewItem);
            canvas.Restore();
        }
        else
        {
            using var bgPaint = new SKPaint { Color = new SKColor(0x0B, 0x0C, 0x0F) };
            canvas.DrawRect(lensRect, bgPaint);

            var sampling = safeZoom >= 3.2f
                ? new SKSamplingOptions(SKFilterMode.Nearest)
                : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);

            using var pix = capturedBitmap.PeekPixels();
            using var img = pix is not null ? SKImage.FromPixels(pix) : SKImage.FromBitmap(capturedBitmap);
            canvas.DrawImage(img, lensRect, sampling);
        }

        using var crossPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, Color = new SKColor(255, 255, 255, 165) };
        const float gap = 4f, arm = 12f;
        canvas.DrawLine(loupeCenter.X - arm, loupeCenter.Y, loupeCenter.X - gap, loupeCenter.Y, crossPaint);
        canvas.DrawLine(loupeCenter.X + gap, loupeCenter.Y, loupeCenter.X + arm, loupeCenter.Y, crossPaint);
        canvas.DrawLine(loupeCenter.X, loupeCenter.Y - arm, loupeCenter.X, loupeCenter.Y - gap, crossPaint);
        canvas.DrawLine(loupeCenter.X, loupeCenter.Y + gap, loupeCenter.X, loupeCenter.Y + arm, crossPaint);

        string zoomText = $"{safeZoom:0.0}x";
        var badgeRect = new SKRect(loupeCenter.X - 24f, lensRect.Bottom - 26f, loupeCenter.X + 24f, lensRect.Bottom - 8f);
        using var badgeBg = new SKPaint { IsAntialias = true, Color = new SKColor(0x11, 0x12, 0x15, 215) };
        canvas.DrawRoundRect(badgeRect, 6f, 6f, badgeBg);

        using var font = FontCache.CreateFont("Segoe UI", 10.5f, bold: true, italic: false);
        using var textPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0xE4, 0xE6, 0xEB) };
        float tw = font.MeasureText(zoomText);
        canvas.DrawText(zoomText, loupeCenter.X - tw * 0.5f, badgeRect.Bottom - 5f, font, textPaint);

        canvas.Restore();

        using var outerRing = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.2f, Color = new SKColor(0x11, 0x12, 0x15, 235) };
        canvas.DrawCircle(loupeCenter.X, loupeCenter.Y, lensRadius, outerRing);
        using var innerRing = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.25f, Color = new SKColor(255, 255, 255, 210) };
        canvas.DrawCircle(loupeCenter.X, loupeCenter.Y, lensRadius - 1.2f, innerRing);
    }

    private static bool ItemIntersectsMagnifierRect(CanvasItem item, SKRect worldLensRect)
    {
        var b = item.GetBounds();
        if (b.IsEmpty)
            return false;

        if (Math.Abs(item.RotationDegrees) < 1e-4)
            return b.IntersectsWith(worldLensRect);

        // Conservative bounding circle for rotated items (cheap and never culls visible rotated corners)
        float halfDiag = MathF.Sqrt(b.Width * b.Width + b.Height * b.Height) * 0.5f + 4f;
        var rotatedAabb = new SKRect(b.MidX - halfDiag, b.MidY - halfDiag, b.MidX + halfDiag, b.MidY + halfDiag);
        return rotatedAabb.IntersectsWith(worldLensRect);
    }

    private static void DrawScreenshotSelection(SKCanvas canvas, float w, float h, SKRect rect)
    {
        var r = rect.Standardized;
        using var mask = new SKPath { FillType = SKPathFillType.EvenOdd };
        mask.AddRect(new SKRect(0, 0, w, h));
        mask.AddRect(r);

        using var dim = new SKPaint { Color = new SKColor(0, 0, 0, 115) };
        canvas.DrawPath(mask, dim);

        using var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, Color = new SKColor(0x00, 0xD8, 0xFF), PathEffect = CachedDash6_4 };
        canvas.DrawRect(r, border);

        if (r.Width > 8 && r.Height > 8)
        {
            string dimText = $"{(int)MathF.Round(r.Width)} x {(int)MathF.Round(r.Height)}";
            using var font = FontCache.CreateFont("Segoe UI", 11.5f, bold: true, italic: false);
            float tw = font.MeasureText(dimText);
            var pill = new SKRect(r.Left, Math.Max(6f, r.Top - 26f), r.Left + tw + 14f, Math.Max(28f, r.Top - 4f));
            using var pillBg = new SKPaint { IsAntialias = true, Color = new SKColor(0x11, 0x12, 0x15, 225) };
            canvas.DrawRoundRect(pill, 6f, 6f, pillBg);
            using var tp = new SKPaint { IsAntialias = true, Color = SKColors.White };
            canvas.DrawText(dimText, pill.Left + 7f, pill.Bottom - 6f, font, tp);
        }
    }

    private static void DrawToast(SKCanvas canvas, float logicalWidth, string message, float alpha)
    {
        byte a = (byte)Math.Clamp(MathF.Round(alpha * 255f), 0, 255);
        using var font = FontCache.CreateFont("Segoe UI", 12.5f, bold: true, italic: false);
        float tw = font.MeasureText(message);
        float pillW = tw + 28f;
        float pillH = 32f;
        float x = (logicalWidth - pillW) * 0.5f;
        float y = 26f;

        var rect = new SKRect(x, y, x + pillW, y + pillH);
        using var bg = new SKPaint { IsAntialias = true, Color = new SKColor(0x1C, 0x1D, 0x21, (byte)(a * 0.90f)) };
        using var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, Color = SelectionAccent.WithAlpha((byte)(a * 0.85f)) };
        using var text = new SKPaint { IsAntialias = true, Color = new SKColor(0xF3, 0xF3, 0xF3, a) };

        canvas.DrawRoundRect(rect, 9f, 9f, bg);
        canvas.DrawRoundRect(rect, 9f, 9f, border);
        canvas.DrawText(message, rect.Left + 14f, rect.Bottom - 10f, font, text);
    }

    /// <summary>
    /// Renders friends' live collaborative lobby strokes and colored name cursors mapped from
    /// normalized 0..1 coordinates directly onto the chosen target monitor bounds on the desktop.
    /// </summary>
    public void DrawRemoteLobbyLayer(
        SKCanvas canvas,
        SKRect targetBounds,
        IReadOnlyList<OnlineStroke> strokes,
        IReadOnlyList<OnlineRemoteCursor> cursors,
        string? localUid)
    {
        if (targetBounds.Width <= 4f || targetBounds.Height <= 4f)
            return;

        float bx = targetBounds.Left;
        float by = targetBounds.Top;
        float bw = targetBounds.Width;
        float bh = targetBounds.Height;

        canvas.Save();
        canvas.ClipRect(targetBounds);

        using var strokePaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };

        for (int i = 0; i < strokes.Count; i++)
        {
            var s = strokes[i];
            if (s.Points.Count < 2)
                continue;
            // Avoid double-drawing strokes created locally on this desktop layer
            if (!string.IsNullOrEmpty(localUid) && s.AuthorUid == localUid && s.Id.StartsWith("d_", StringComparison.Ordinal))
                continue;

            byte alpha = s.Tool == "highlighter"
                ? (byte)Math.Clamp(MathF.Round(MathF.Min(s.Opacity, 0.55f) * 255f), 20, 160)
                : (byte)Math.Clamp(MathF.Round(s.Opacity * 255f), 15, 255);
            strokePaint.Color = s.Color.WithAlpha(alpha);
            strokePaint.StrokeWidth = s.Width;

            var p0 = s.Points[0];
            var pLast = s.Points[^1];
            float x1 = bx + p0.X * bw;
            float y1 = by + p0.Y * bh;
            float x2 = bx + pLast.X * bw;
            float y2 = by + pLast.Y * bh;

            switch (s.Tool)
            {
                case "rect":
                {
                    var r = new SKRect(MathF.Min(x1, x2), MathF.Min(y1, y2), MathF.Max(x1, x2), MathF.Max(y1, y2));
                    canvas.DrawRect(r, strokePaint);
                    break;
                }
                case "ellipse":
                {
                    var r = new SKRect(MathF.Min(x1, x2), MathF.Min(y1, y2), MathF.Max(x1, x2), MathF.Max(y1, y2));
                    canvas.DrawOval(r, strokePaint);
                    break;
                }
                case "arrow":
                {
                    canvas.DrawLine(x1, y1, x2, y2, strokePaint);
                    float dx = x2 - x1, dy = y2 - y1;
                    if (dx * dx + dy * dy >= 4f)
                    {
                        float angle = MathF.Atan2(y2 - y1, x2 - x1);
                        float headLen = MathF.Max(12f, s.Width * 3.5f);
                        float a1 = angle - MathF.PI / 6f;
                        float a2 = angle + MathF.PI / 6f;
                        canvas.DrawLine(x2, y2, x2 - headLen * MathF.Cos(a1), y2 - headLen * MathF.Sin(a1), strokePaint);
                        canvas.DrawLine(x2, y2, x2 - headLen * MathF.Cos(a2), y2 - headLen * MathF.Sin(a2), strokePaint);
                    }
                    break;
                }
                default:
                {
                    using var path = new SKPath();
                    path.MoveTo(x1, y1);
                    for (int pi = 1; pi < s.Points.Count; pi++)
                    {
                        var pt = s.Points[pi];
                        path.LineTo(bx + pt.X * bw, by + pt.Y * bh);
                    }
                    canvas.DrawPath(path, strokePaint);
                    break;
                }
            }
        }

        // Live friend cursors with rounded name badges
        if (cursors.Count > 0)
        {
            using var cursorFont = FontCache.CreateFont("Segoe UI", 11f, bold: true, italic: false);
            using var dotFill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            using var dotRim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f, Color = SKColors.White };
            using var badgeBg = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            using var badgeInk = new SKPaint { IsAntialias = true, Color = new SKColor(0x07, 0x13, 0x1D) };

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (int ci = 0; ci < cursors.Count; ci++)
            {
                var c = cursors[ci];
                if (c.UpdatedAt > 0 && nowMs - c.UpdatedAt > 12_000)
                    continue;
                float cx = bx + c.X * bw;
                float cy = by + c.Y * bh;

                dotFill.Color = c.Color;
                canvas.DrawCircle(cx, cy, 5f, dotFill);
                canvas.DrawCircle(cx, cy, 5f, dotRim);

                if (!string.IsNullOrWhiteSpace(c.Name))
                {
                    float tw = cursorFont.MeasureText(c.Name);
                    var pill = new SKRect(cx + 8f, cy + 4f, cx + 20f + tw, cy + 23f);
                    badgeBg.Color = c.Color;
                    canvas.DrawRoundRect(pill, 5f, 5f, badgeBg);
                    canvas.DrawText(c.Name, pill.Left + 6f, pill.Bottom - 5f, cursorFont, badgeInk);
                }
            }
        }

        canvas.Restore();
    }
}
