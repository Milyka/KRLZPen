using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.Rendering;

public enum SelectionHandle
{
    None,
    Body,
    TopLeft,
    TopCenter,
    TopRight,
    MiddleLeft,
    MiddleRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
    Rotate,
    LineStart,
    LineEnd,
    LineControl,
    GizmoMoveX,
    GizmoMoveY,
    GizmoScaleX,
    GizmoScaleY,
    GizmoRotateRing
}

public static class HitTestService
{
    public const float RotateHandleOffset = 26f;
    private const float HandleHitRadius = 11f;
    private const float GizmoHitTolerance = 10f;
    private const float StrokeHitTolerance = 8f;

    public static float GetGizmoAxisLength(CanvasItem item)
    {
        var box = GetSelectionBox(item);
        return Math.Clamp(Math.Min(box.Width, box.Height) * 0.42f, 36f, 56f);
    }

    public static SelectionHandle HitTestHandles(CanvasItem selectedItem, SKPoint worldPt, TransformMode mode = TransformMode.Move)
    {
        var pt = selectedItem.WorldToLocal(worldPt, includeFlip: false);
        var c = selectedItem.GetCenter();
        var box = GetSelectionBox(selectedItem);
        float axisLen = GetGizmoAxisLength(selectedItem);

        // 1. Line endpoints, control point & rotation handle (prioritized ahead of interior gizmo stems!)
        if (selectedItem is LineShapeItem line)
        {
            var localPt = line.WorldToLocal(worldPt, includeFlip: true);
            if (Distance(localPt, line.Start) <= HandleHitRadius)
                return SelectionHandle.LineStart;
            if (Distance(localPt, line.End) <= HandleHitRadius)
                return SelectionHandle.LineEnd;
            if (line.UsesControlPoint &&
                Distance(localPt, line.GetEffectiveControlPoint()) <= HandleHitRadius)
                return SelectionHandle.LineControl;

            if (Distance(pt, new SKPoint(box.MidX, box.Top - RotateHandleOffset)) <= HandleHitRadius + 2f)
                return SelectionHandle.Rotate;

            var lineGizmoHit = HitTestCenterAxisGizmo(pt, c, axisLen, mode);
            if (lineGizmoHit != SelectionHandle.None)
                return lineGizmoHit;

            if (mode == TransformMode.Rotate &&
                (SKRect.Inflate(box, 26f, 26f).Contains(pt) || Distance(pt, c) <= axisLen + 22f))
                return SelectionHandle.GizmoRotateRing;

            if (mode == TransformMode.Scale && (box.Contains(pt) || HitTestItem(line, worldPt)))
                return SelectionHandle.Body;

            return HitTestItem(line, worldPt) ? SelectionHandle.Body : SelectionHandle.None;
        }

        // 2. Top rotation handle & 8 standard perimeter bounding-box handles
        // Checked BEFORE interior gizmo stems so compact items (<88px) never lose TopCenter / MiddleRight / Rotate!
        if (Distance(pt, new SKPoint(box.MidX, box.Top - RotateHandleOffset)) <= HandleHitRadius + 2f)
            return SelectionHandle.Rotate;

        if (Distance(pt, new SKPoint(box.Left, box.Top)) <= HandleHitRadius) return SelectionHandle.TopLeft;
        if (Distance(pt, new SKPoint(box.Right, box.Top)) <= HandleHitRadius) return SelectionHandle.TopRight;
        if (Distance(pt, new SKPoint(box.Left, box.Bottom)) <= HandleHitRadius) return SelectionHandle.BottomLeft;
        if (Distance(pt, new SKPoint(box.Right, box.Bottom)) <= HandleHitRadius) return SelectionHandle.BottomRight;

        if (Distance(pt, new SKPoint(box.MidX, box.Top)) <= HandleHitRadius) return SelectionHandle.TopCenter;
        if (Distance(pt, new SKPoint(box.MidX, box.Bottom)) <= HandleHitRadius) return SelectionHandle.BottomCenter;
        if (Distance(pt, new SKPoint(box.Left, box.MidY)) <= HandleHitRadius) return SelectionHandle.MiddleLeft;
        if (Distance(pt, new SKPoint(box.Right, box.MidY)) <= HandleHitRadius) return SelectionHandle.MiddleRight;

        // 3. Godot 2D Center Axis Gizmos (Move X/Y or Scale X/Y)
        var gizmoHit = HitTestCenterAxisGizmo(pt, c, axisLen, mode);
        if (gizmoHit != SelectionHandle.None)
            return gizmoHit;

        // 4. Rotate Mode orbit zone (anywhere on or around the selected item rotates smoothly)
        if (mode == TransformMode.Rotate &&
            (SKRect.Inflate(box, 28f, 28f).Contains(pt) || Distance(pt, c) <= axisLen + 24f))
            return SelectionHandle.GizmoRotateRing;

        if (box.Contains(pt) || HitTestItem(selectedItem, worldPt))
            return SelectionHandle.Body;

        return SelectionHandle.None;
    }

    private static SelectionHandle HitTestCenterAxisGizmo(SKPoint pt, SKPoint c, float axisLen, TransformMode mode)
    {
        if (mode == TransformMode.Move)
        {
            var xStart = new SKPoint(c.X + 8f, c.Y);
            var xTip = new SKPoint(c.X + axisLen, c.Y);
            var yStart = new SKPoint(c.X, c.Y - 8f);
            var yTip = new SKPoint(c.X, c.Y - axisLen);

            if (Distance(pt, xTip) <= GizmoHitTolerance + 3f || DistanceToSegment(pt, xStart, xTip) <= GizmoHitTolerance)
                return SelectionHandle.GizmoMoveX;
            if (Distance(pt, yTip) <= GizmoHitTolerance + 3f || DistanceToSegment(pt, yStart, yTip) <= GizmoHitTolerance)
                return SelectionHandle.GizmoMoveY;
        }
        else if (mode == TransformMode.Scale)
        {
            var xStart = new SKPoint(c.X + 8f, c.Y);
            var xTip = new SKPoint(c.X + axisLen, c.Y);
            var yStart = new SKPoint(c.X, c.Y - 8f);
            var yTip = new SKPoint(c.X, c.Y - axisLen);

            if (Distance(pt, xTip) <= GizmoHitTolerance + 4f || DistanceToSegment(pt, xStart, xTip) <= GizmoHitTolerance)
                return SelectionHandle.GizmoScaleX;
            if (Distance(pt, yTip) <= GizmoHitTolerance + 4f || DistanceToSegment(pt, yStart, yTip) <= GizmoHitTolerance)
                return SelectionHandle.GizmoScaleY;
        }
        return SelectionHandle.None;
    }

    public static SKRect GetSelectionBox(CanvasItem item)
    {
        var b = item.GetBounds();
        const float pad = 6f;
        return new SKRect(b.Left - pad, b.Top - pad, b.Right + pad, b.Bottom + pad);
    }

    public static CanvasItem? HitTestTopmost(IReadOnlyList<CanvasItem> items, SKPoint worldPt)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (HitTestItem(items[i], worldPt))
                return items[i];
        }
        return null;
    }

    public static bool HitTestItem(CanvasItem item, SKPoint worldPt)
    {
        var localPt = item.WorldToLocal(worldPt, includeFlip: true);
        return item switch
        {
            FreehandStrokeItem stroke => HitTestStroke(stroke, localPt),
            LineShapeItem line => HitTestLine(line, localPt),
            GeometricShapeItem shape => HitTestShape(shape, localPt),
            VectorPathItem vectorPath => HitTestVectorPath(vectorPath, localPt),
            TextCalloutItem text => text.GetBounds().Contains(localPt),
            MarkStampItem mark => mark.IsTextStamp
                ? SKRect.Inflate(mark.GetBounds(), 5f, 5f).Contains(localPt)
                : Distance(localPt, mark.Center) <= mark.Radius + 6f,
            BlurRedactItem redact => HitTestRedact(redact, localPt),
            CustomStampItem custom => SKRect.Inflate(custom.GetBounds(), 4f, 4f).Contains(localPt),
            _ => false
        };
    }

    private static bool HitTestStroke(FreehandStrokeItem stroke, SKPoint pt)
    {
        var bounds = stroke.GetBounds();
        if (bounds.IsEmpty)
            return false;

        var inflated = SKRect.Inflate(bounds, StrokeHitTolerance, StrokeHitTolerance);
        if (!inflated.Contains(pt))
            return false;

        int count = stroke.Samples.Count;
        if (count == 0) return false;
        if (count == 1)
        {
            var s = stroke.Samples[0];
            return Distance(pt, new SKPoint(s.X, s.Y)) <= Math.Max(s.Radius, StrokeHitTolerance);
        }

        float baseTol = Math.Max(StrokeHitTolerance, stroke.StrokeWidth * 0.5f + 4f);
        for (int i = 0; i < count - 1; i++)
        {
            var a = stroke.Samples[i];
            var b = stroke.Samples[i + 1];
            float tol = Math.Max(baseTol, Math.Max(a.Radius, b.Radius) + 5f);
            if (DistanceToSegment(pt, new SKPoint(a.X, a.Y), new SKPoint(b.X, b.Y)) <= tol)
                return true;
        }
        return false;
    }

    private static bool HitTestLine(LineShapeItem line, SKPoint pt)
    {
        float tol = Math.Max(10f, line.StrokeWidth + 6f);

        if (line.UsesControlPoint)
        {
            var cp = line.GetEffectiveControlPoint();
            SKPoint prev = line.Start;
            const int steps = 16;
            for (int i = 1; i <= steps; i++)
            {
                float t = (float)i / steps;
                float u = 1f - t;
                var curr = new SKPoint(
                    u * u * line.Start.X + 2f * u * t * cp.X + t * t * line.End.X,
                    u * u * line.Start.Y + 2f * u * t * cp.Y + t * t * line.End.Y);
                if (DistanceToSegment(pt, prev, curr) <= tol)
                    return true;
                prev = curr;
            }
            return false;
        }

        if (line.Kind is LineShapeKind.ElbowConnector or LineShapeKind.ElbowArrow)
        {
            float midX = (line.Start.X + line.End.X) * 0.5f;
            var p1 = new SKPoint(midX, line.Start.Y);
            var p2 = new SKPoint(midX, line.End.Y);
            return DistanceToSegment(pt, line.Start, p1) <= tol ||
                   DistanceToSegment(pt, p1, p2) <= tol ||
                   DistanceToSegment(pt, p2, line.End) <= tol;
        }

        if (line.Kind == LineShapeKind.DimensionLine)
        {
            if (DistanceToSegment(pt, line.Start, line.End) <= tol)
                return true;

            float dx = line.End.X - line.Start.X;
            float dy = line.End.Y - line.Start.Y;
            float len = MathF.Sqrt(dx * dx + dy * dy);
            if (len > 1f)
            {
                float nx = -dy / len;
                float ny = dx / len;
                float maxHead = Math.Max(4f, Math.Min(48f, len * 0.42f));
                float headLength = Math.Clamp(Math.Max(line.StrokeWidth * 3.5f, 15f), Math.Min(12f, maxHead), maxHead);
                float tick = Math.Max(8f, headLength * 0.72f);
                if (DistanceToSegment(pt, new SKPoint(line.Start.X + nx * tick, line.Start.Y + ny * tick), new SKPoint(line.Start.X - nx * tick, line.Start.Y - ny * tick)) <= tol)
                    return true;
                if (DistanceToSegment(pt, new SKPoint(line.End.X + nx * tick, line.End.Y + ny * tick), new SKPoint(line.End.X - nx * tick, line.End.Y - ny * tick)) <= tol)
                    return true;
            }
            return false;
        }

        if (line.Kind == LineShapeKind.BraceBracketLine)
        {
            float dx = line.End.X - line.Start.X;
            float dy = line.End.Y - line.Start.Y;
            float len = MathF.Sqrt(dx * dx + dy * dy);
            if (len <= 1f)
                return Distance(pt, line.Start) <= tol;

            float ux = dx / len;
            float uy = dy / len;
            float nx = -uy;
            float ny = ux;
            float depth = Math.Clamp(len * 0.14f, 10f, 34f);

            SKPoint P(float along, float perp) =>
                new(line.Start.X + ux * (len * along) + nx * (depth * perp),
                    line.Start.Y + uy * (len * along) + ny * (depth * perp));

            // Match the exact 4-cubic brace geometry rendered in CanvasRenderer (never hit empty chord space!)
            using var brace = new SKPath();
            brace.MoveTo(P(0f, 0f));
            brace.CubicTo(P(0f, 0.65f), P(0.18f, 0.5f), P(0.36f, 0.5f));
            brace.CubicTo(P(0.46f, 0.5f), P(0.49f, 0.75f), P(0.50f, 1.0f));
            brace.CubicTo(P(0.51f, 0.75f), P(0.54f, 0.5f), P(0.64f, 0.5f));
            brace.CubicTo(P(0.82f, 0.5f), P(1.0f, 0.65f), P(1.0f, 0f));

            using var strokePaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = tol * 2f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round
            };
            using var hitPath = new SKPath();
            return strokePaint.GetFillPath(brace, hitPath) && hitPath.Contains(pt.X, pt.Y);
        }

        return DistanceToSegment(pt, line.Start, line.End) <= tol;
    }

    private static bool HitTestShape(GeometricShapeItem shape, SKPoint pt)
    {
        var r = shape.Rect.Standardized;
        float tol = Math.Max(9f, shape.StrokeWidth * 0.5f + 5f);
        var outer = SKRect.Inflate(r, tol, tol);
        if (!outer.Contains(pt))
            return false;

        if (shape.FillStyle != ShapeFillStyle.NoFill)
        {
            var path = shape.GetCachedPath();
            if (path.Contains(pt.X, pt.Y))
                return true;
            // Also allow hitting the outer stroke rim around thin/hollow filled shapes
            if (shape.OutlineStyle != ShapeOutlineStyle.NoOutline)
            {
                using var fillStroke = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = tol * 2f };
                using var rimPath = new SKPath();
                if (fillStroke.GetFillPath(path, rimPath) && rimPath.Contains(pt.X, pt.Y))
                    return true;
            }
            return false;
        }

        if (shape.Kind == GeometricShapeKind.Ellipse)
        {
            float rx = Math.Max(r.Width * 0.5f, 1f);
            float ry = Math.Max(r.Height * 0.5f, 1f);
            float dx = pt.X - r.MidX;
            float dy = pt.Y - r.MidY;
            float outerNorm = (dx * dx) / ((rx + tol) * (rx + tol)) + (dy * dy) / ((ry + tol) * (ry + tol));
            if (outerNorm > 1f) return false;
            if (rx <= tol || ry <= tol) return true;
            float innerRx = rx - tol;
            float innerRy = ry - tol;
            return (dx * dx) / (innerRx * innerRx) + (dy * dy) / (innerRy * innerRy) >= 1f;
        }

        if (shape.Kind is GeometricShapeKind.Rectangle or GeometricShapeKind.RoundedRectangle or GeometricShapeKind.FlowProcess)
        {
            if (r.Width <= tol * 2f || r.Height <= tol * 2f)
                return true;
            var inner = SKRect.Inflate(r, -tol, -tol);
            return !inner.Contains(pt);
        }

        // True hollow-outline hit test: only hit near the actual vector stroke, never empty interior space
        var shapePath = shape.GetCachedPath();
        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(shape.StrokeWidth, 1f) + tol * 2f,
            StrokeJoin = SKStrokeJoin.Round,
            StrokeCap = SKStrokeCap.Round
        };
        using var hitOutline = new SKPath();
        if (strokePaint.GetFillPath(shapePath, hitOutline))
            return hitOutline.Contains(pt.X, pt.Y);

        return false;
    }

    private static bool HitTestVectorPath(VectorPathItem item, SKPoint pt)
    {
        if (item.Points.Count == 0)
            return false;

        var bounds = item.GetBounds();
        float tol = Math.Max(9f, item.StrokeWidth * 0.5f + 5f);
        if (!SKRect.Inflate(bounds, tol, tol).Contains(pt))
            return false;

        var path = item.GetCachedPath();
        if (item.IsClosed && item.FillStyle != ShapeFillStyle.NoFill && path.Contains(pt.X, pt.Y))
            return true;

        using var measure = new SKPathMeasure(path, false);
        float totalLen = measure.Length;
        if (totalLen < 1f)
            return Distance(pt, item.Points[0]) <= tol;

        int steps = Math.Clamp((int)MathF.Ceiling(totalLen / 10f), 8, 128);
        if (!measure.GetPosition(0f, out var prev))
            return false;

        for (int i = 1; i <= steps; i++)
        {
            float d = totalLen * i / steps;
            if (!measure.GetPosition(d, out var curr))
                continue;
            if (DistanceToSegment(pt, prev, curr) <= tol)
                return true;
            prev = curr;
        }
        return false;
    }

    private static bool HitTestRedact(BlurRedactItem redact, SKPoint pt)
    {
        if (redact.IsFreehandPath && redact.BrushPoints.Count > 0)
        {
            float tol = Math.Max(10f, redact.BrushDiameter * 0.5f + 5f);
            if (!SKRect.Inflate(redact.GetBounds(), 4f, 4f).Contains(pt))
                return false;
            if (redact.BrushPoints.Count == 1)
                return Distance(pt, redact.BrushPoints[0]) <= tol;
            for (int i = 0; i < redact.BrushPoints.Count - 1; i++)
            {
                if (DistanceToSegment(pt, redact.BrushPoints[i], redact.BrushPoints[i + 1]) <= tol)
                    return true;
            }
            return false;
        }
        return redact.Rect.Standardized.Contains(pt);
    }

    public static float Distance(SKPoint a, SKPoint b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    public static float DistanceToSegment(SKPoint p, SKPoint a, SKPoint b)
    {
        float vx = b.X - a.X;
        float vy = b.Y - a.Y;
        float wx = p.X - a.X;
        float wy = p.Y - a.Y;

        float c1 = vx * wx + vy * wy;
        if (c1 <= 0f) return Distance(p, a);

        float c2 = vx * vx + vy * vy;
        if (c2 <= c1) return Distance(p, b);

        float t = c1 / c2;
        var proj = new SKPoint(a.X + t * vx, a.Y + t * vy);
        return Distance(p, proj);
    }
}
