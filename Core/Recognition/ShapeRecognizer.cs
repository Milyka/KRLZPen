using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.Core.Recognition;

public sealed record RecognitionResult(CanvasItem Item, string Label);

/// <summary>
/// Geometry analysis engine for Hold-to-Snap:
/// Uniform arc-length resampling -> adaptive Ramer-Douglas-Peucker -> corner-sharpness profiling ->
/// Open (Line, Circular Arc, Smooth Bezier, Sharp Polyline/Angle) &
/// Closed (Circle, PCA-Rotated Ellipse, Triangle, Square/Rect/RoundedRect/Diamond/Parallelogram/Trapezoid/Quad, Pentagon/Hexagon/Star/Polygon).
/// </summary>
public static class ShapeRecognizer
{
    public static RecognitionResult? Recognize(FreehandStrokeItem rawStroke)
    {
        if (rawStroke.Samples.Count < 4)
            return null;

        var rawPts = new List<SKPoint>(rawStroke.Samples.Count);
        foreach (var s in rawStroke.Samples)
            rawPts.Add(new SKPoint(s.X, s.Y));

        float totalLen = ComputePathLength(rawPts);
        var rawBounds = ComputeBounds(rawPts);
        float diag = Hypot(rawBounds.Width, rawBounds.Height);
        if (totalLen < 20f || diag < 10f)
            return null;

        // 1. Uniform arc-length resampling
        int sampleCount = Math.Clamp((int)(totalLen / 4.0f), 32, 96);
        var pts = ResampleUniform(rawPts, sampleCount);

        // 2. Classify Open vs Closed (detect endpoint proximity & trim small closure overshoot)
        bool isClosed = DetectAndTrimClosure(pts, diag, totalLen);
        if (pts.Count < 6)
            return null;

        // Smooth the tiny start/end closure seam (first/last 6% of arc length) so closing a circle
        // never introduces a phantom sharp corner at the junction.
        if (isClosed)
            SmoothClosedLoopSeam(pts);

        // Recompute bounds/length after any closure trim & seam smoothing
        var bounds = ComputeBounds(pts);
        diag = Hypot(bounds.Width, bounds.Height);
        totalLen = ComputePathLength(pts);

        // 3. Adaptive RDP + Corner Sharpness Profiling
        float rdpEps = Math.Clamp(diag * 0.042f, 4.0f, 18.0f);
        var vertices = ExtractVerticesWithSharpness(pts, isClosed, rdpEps, diag, out float avgSharpness, out int sharpCount, out int discretePeakCorners);

        if (!isClosed)
            return ClassifyOpenStroke(rawStroke, pts, vertices, sharpCount, totalLen, diag);

        return ClassifyClosedStroke(rawStroke, pts, vertices, sharpCount, discretePeakCorners, avgSharpness, bounds, diag);
    }

    // ==================== OPEN STROKE CLASSIFICATION ====================

    private static RecognitionResult ClassifyOpenStroke(
        FreehandStrokeItem raw,
        List<SKPoint> pts,
        List<SKPoint> vertices,
        int sharpCount,
        float totalLen,
        float diag)
    {
        var start = pts[0];
        var end = pts[^1];
        float chordLen = Dist(start, end);

        // 1. Straight Line test
        float maxPerp = 0f;
        for (int i = 1; i < pts.Count - 1; i++)
        {
            float d = DistToSegment(pts[i], start, end);
            if (d > maxPerp) maxPerp = d;
        }

        if (chordLen >= 12f && maxPerp <= Math.Max(6.5f, totalLen * 0.045f) && totalLen <= chordLen * 1.08f)
        {
            var snappedEnd = GentleAngleSnap(start, end, toleranceDeg: 4.0);
            var lineItem = new LineShapeItem
            {
                Kind = LineShapeKind.Line,
                Color = raw.Color,
                FillColor = raw.FillColor,
                Opacity = raw.Opacity,
                StrokeWidth = raw.StrokeWidth,
                OutlineStyle = ShapeOutlineStyle.Solid,
                Start = start,
                End = snappedEnd
            };
            return new RecognitionResult(lineItem, "Straight Line");
        }

        // 2. Smooth Curve or Circular Arc (zero sharp corners)
        if (sharpCount == 0 || vertices.Count <= 2)
        {
            if (TryFitCircularArc(pts, out var arcPoints))
            {
                var arcItem = CreateVectorPath(raw, arcPoints, isClosed: false, isSmooth: true);
                return new RecognitionResult(arcItem, "Smooth Arc");
            }

            // Smooth C1/C2 cubic Bezier curve through evenly spaced knots
            int knotCount = Math.Clamp((int)(totalLen / 38f), 4, 9);
            var knots = ResampleUniform(pts, knotCount);
            var curveItem = CreateVectorPath(raw, knots, isClosed: false, isSmooth: true);
            return new RecognitionResult(curveItem, "Smooth Curve");
        }

        // 3. Open Polyline / Sharp Angles (L, V, Zig-Zag)
        var poly = new List<SKPoint>(vertices);
        RegularizeOpenPolyline(poly);
        var polyItem = CreateVectorPath(raw, poly, isClosed: false, isSmooth: false);
        string label = poly.Count == 3 ? "Sharp Angle" : "Polyline";
        return new RecognitionResult(polyItem, label);
    }

    // ==================== CLOSED STROKE CLASSIFICATION ====================

    private static RecognitionResult ClassifyClosedStroke(
        FreehandStrokeItem raw,
        List<SKPoint> pts,
        List<SKPoint> vertices,
        int sharpCount,
        int discretePeakCorners,
        float avgSharpness,
        SKRect bounds,
        float diag)
    {
        // 1. Compute centroid, mean radius, PCA major/minor axes, radial RMS errors, and isoperimetric circularity
        ComputePcaBox(pts, out var center, out double pcaAngleDeg, out float pcaW, out float pcaH, out var uAxis, out var vAxis);
        float polyArea = MathF.Abs(ComputeSignedArea(pts));
        float perimeter = ComputeClosedPerimeter(pts);
        float circularity = perimeter > 1f ? (4f * MathF.PI * polyArea) / (perimeter * perimeter) : 0f;
        float pcaBoxArea = Math.Max(1f, pcaW * pcaH);
        float fillRatio = polyArea / pcaBoxArea; // Circle/Ellipse ~ 0.785, Triangle ~ 0.50, Rect ~ 0.95-1.0, RoundedRect ~ 0.88-0.95

        float rx = Math.Max(2f, pcaW * 0.5f);
        float ry = Math.Max(2f, pcaH * 0.5f);

        // Mean radius & normalized circle RMS error from centroid
        float meanR = 0f;
        foreach (var p in pts) meanR += Dist(p, center);
        meanR = Math.Max(2f, meanR / pts.Count);

        float circErrSq = 0f;
        float ellipseErrSq = 0f;
        foreach (var p in pts)
        {
            float dCirc = (Dist(p, center) - meanR) / meanR;
            circErrSq += dCirc * dCirc;

            float dx = p.X - center.X;
            float dy = p.Y - center.Y;
            float lu = (dx * uAxis.X + dy * uAxis.Y) / rx;
            float lv = (dx * vAxis.X + dy * vAxis.Y) / ry;
            float dEll = MathF.Sqrt(lu * lu + lv * lv) - 1f;
            ellipseErrSq += dEll * dEll;
        }
        float circleRmsNorm = MathF.Sqrt(circErrSq / pts.Count);
        float ellipseRmsNorm = MathF.Sqrt(ellipseErrSq / pts.Count);
        float bestOvalRms = MathF.Min(circleRmsNorm, ellipseRmsNorm);

        float polyRmsNorm = vertices.Count >= 3
            ? ComputePolygonFitRms(pts, vertices) / meanR
            : float.MaxValue;

        // 2. Check Circle / PCA-Oriented Ellipse FIRST before 5+ sided polygons!
        // Real hand-drawn circles often produce 5-8 RDP vertices with low radial variance and smoothly distributed turning angles.
        bool isHighVertexLoop = vertices.Count >= 5;
        bool hasClearPolygonEvidence =
            vertices.Count is >= 5 and <= 8 &&
            discretePeakCorners >= Math.Max(4, vertices.Count - 1) &&
            polyRmsNorm < bestOvalRms * 0.92f &&
            polyRmsNorm < 0.055f &&
            HasStraightEdgesBetweenVertices(pts, vertices, meanR);

        bool looksLikeCircleOrEllipse =
            !hasClearPolygonEvidence &&
            fillRatio >= 0.62f && fillRatio <= 0.885f &&
            ((sharpCount <= 1 && bestOvalRms < 0.165f) ||
             (isHighVertexLoop && bestOvalRms < 0.175f && circularity >= 0.68f) ||
             (vertices.Count >= 4 && discretePeakCorners <= 1 && bestOvalRms < 0.14f && fillRatio <= 0.86f));

        if (looksLikeCircleOrEllipse)
        {
            return BuildCircleOrEllipse(raw, center, meanR, rx, ry, pcaAngleDeg);
        }

        // 3. Rounded Rectangle detected by high rectangular fill ratio with soft low-sharpness corners
        if (fillRatio >= 0.865f && (vertices.Count == 4 || sharpCount <= 2) && avgSharpness < 0.60f && ellipseRmsNorm >= 0.065f)
        {
            return BuildSnappedRectangle(raw, center, pcaW, pcaH, pcaAngleDeg, rounded: true);
        }

        // 4. Triangle (3 vertices)
        if (vertices.Count == 3)
        {
            var tri = RegularizeTriangle(vertices, out string triLabel);
            var triItem = CreateVectorPath(raw, tri, isClosed: true, isSmooth: false);
            return new RecognitionResult(triItem, triLabel);
        }

        // 5. Quadrilaterals (4 vertices: Square, Rectangle, Rounded Rect, Diamond, Parallelogram, Trapezoid, Quad)
        if (vertices.Count == 4)
        {
            return ClassifyQuadrilateral(raw, vertices, center, pcaW, pcaH, pcaAngleDeg, avgSharpness);
        }

        // 6. Star detection (8 or 10 alternating convex/concave vertices)
        if (vertices.Count is 8 or 10 && IsAlternatingStar(vertices, center))
        {
            var starKind = vertices.Count == 8 ? GeometricShapeKind.Star4 : GeometricShapeKind.Star5;
            float side = (bounds.Width + bounds.Height) * 0.5f;
            var star = new GeometricShapeItem
            {
                Kind = starKind,
                Color = raw.Color,
                FillColor = raw.FillColor,
                Opacity = raw.Opacity,
                StrokeWidth = raw.StrokeWidth,
                OutlineStyle = ShapeOutlineStyle.Solid,
                FillStyle = ShapeFillStyle.NoFill,
                Rect = new SKRect(bounds.MidX - side * 0.5f, bounds.MidY - side * 0.5f, bounds.MidX + side * 0.5f, bounds.MidY + side * 0.5f)
            };
            return new RecognitionResult(star, starKind == GeometricShapeKind.Star4 ? "4-Point Star" : "5-Point Star");
        }

        // 7. Regular Polygons (Pentagon / Hexagon / Heptagon / Octagon) or General Closed Sharp Polygon
        // Only reached when clear discrete corners + straight edges beat ellipse/circle fit!
        if (vertices.Count is >= 5 and <= 8 && hasClearPolygonEvidence)
        {
            if (IsNearlyRegularPolygon(vertices, center, out float avgR))
            {
                GeometricShapeKind? regularKind = vertices.Count switch
                {
                    5 => GeometricShapeKind.Pentagon,
                    6 => GeometricShapeKind.Hexagon,
                    7 => GeometricShapeKind.Heptagon,
                    8 => GeometricShapeKind.Octagon,
                    _ => null
                };
                if (regularKind.HasValue)
                {
                    var polyShape = new GeometricShapeItem
                    {
                        Kind = regularKind.Value,
                        Color = raw.Color,
                        FillColor = raw.FillColor,
                        Opacity = raw.Opacity,
                        StrokeWidth = raw.StrokeWidth,
                        OutlineStyle = ShapeOutlineStyle.Solid,
                        FillStyle = ShapeFillStyle.NoFill,
                        Rect = new SKRect(center.X - avgR, center.Y - avgR, center.X + avgR, center.Y + avgR)
                    };
                    return new RecognitionResult(polyShape, regularKind.Value.ToString());
                }
            }

            var closedPoly = CreateVectorPath(raw, vertices, isClosed: true, isSmooth: false);
            return new RecognitionResult(closedPoly, $"{vertices.Count}-Sided Polygon");
        }

        // Fallback: prefer Circle/Ellipse when radial fit is reasonable; otherwise clean closed curve
        if (bestOvalRms < 0.24f)
            return BuildCircleOrEllipse(raw, center, meanR, rx, ry, pcaAngleDeg);

        if (vertices.Count is >= 5 and <= 8 && discretePeakCorners >= 4)
        {
            var closedPoly = CreateVectorPath(raw, vertices, isClosed: true, isSmooth: false);
            return new RecognitionResult(closedPoly, $"{vertices.Count}-Sided Polygon");
        }

        var smoothClosed = CreateVectorPath(raw, ResampleUniform(pts, 10), isClosed: true, isSmooth: true);
        return new RecognitionResult(smoothClosed, "Closed Curve");
    }

    private static RecognitionResult BuildCircleOrEllipse(
        FreehandStrokeItem raw,
        SKPoint center,
        float meanR,
        float rx,
        float ry,
        double pcaAngleDeg)
    {
        float ratio = rx / Math.Max(1f, ry);
        if (ratio >= 0.82f && ratio <= 1.18f)
        {
            float r = (meanR + (rx + ry) * 0.5f) * 0.5f;
            var circle = new GeometricShapeItem
            {
                Kind = GeometricShapeKind.Ellipse,
                Color = raw.Color,
                FillColor = raw.FillColor,
                Opacity = raw.Opacity,
                StrokeWidth = raw.StrokeWidth,
                OutlineStyle = ShapeOutlineStyle.Solid,
                FillStyle = ShapeFillStyle.NoFill,
                Rect = new SKRect(center.X - r, center.Y - r, center.X + r, center.Y + r),
                RotationDegrees = 0
            };
            return new RecognitionResult(circle, "Circle");
        }

        double snappedTilt = SnapAngleNearAxes(pcaAngleDeg, toleranceDeg: 5.0);
        // Normalize rotation into [-45..45] by swapping rx/ry when near ±90° so Selection Box sits upright cleanly
        double norm = ((snappedTilt % 180.0) + 180.0) % 180.0;
        if (norm > 45.0 && norm < 135.0)
        {
            (rx, ry) = (ry, rx);
            norm -= 90.0;
        }
        else if (norm >= 135.0)
        {
            norm -= 180.0;
        }
        if (Math.Abs(norm) <= 5.0)
            norm = 0.0;

        var ellipse = new GeometricShapeItem
        {
            Kind = GeometricShapeKind.Ellipse,
            Color = raw.Color,
            FillColor = raw.FillColor,
            Opacity = raw.Opacity,
            StrokeWidth = raw.StrokeWidth,
            OutlineStyle = ShapeOutlineStyle.Solid,
            FillStyle = ShapeFillStyle.NoFill,
            Rect = new SKRect(center.X - rx, center.Y - ry, center.X + rx, center.Y + ry),
            RotationDegrees = norm
        };
        return new RecognitionResult(ellipse, "Ellipse");
    }

    private static RecognitionResult ClassifyQuadrilateral(
        FreehandStrokeItem raw,
        List<SKPoint> v,
        SKPoint center,
        float pcaW,
        float pcaH,
        double pcaAngleDeg,
        float avgSharpness)
    {
        // Reject self-intersecting bowtie / figure-8 4-vertex polygons from convex quad snapping
        if (SegmentsProperlyIntersect(v[0], v[1], v[2], v[3]) ||
            SegmentsProperlyIntersect(v[1], v[2], v[3], v[0]))
        {
            return new RecognitionResult(CreateVectorPath(raw, v, isClosed: true, isSmooth: false), "Polygon");
        }

        float[] sides = [Dist(v[0], v[1]), Dist(v[1], v[2]), Dist(v[2], v[3]), Dist(v[3], v[0])];
        float avgSide = (sides[0] + sides[1] + sides[2] + sides[3]) * 0.25f;
        float[] angles = [InteriorAngleDeg(v[3], v[0], v[1]), InteriorAngleDeg(v[0], v[1], v[2]), InteriorAngleDeg(v[1], v[2], v[3]), InteriorAngleDeg(v[2], v[3], v[0])];

        bool allRightAngles = angles.All(a => MathF.Abs(a - 90f) <= 13f);
        if (allRightAngles)
        {
            // Compute exact oriented width/height and circularly average all 4 edge angles
            float w = (sides[0] + sides[2]) * 0.5f;
            float h = (sides[1] + sides[3]) * 0.5f;
            double a0 = Math.Atan2(v[1].Y - v[0].Y, v[1].X - v[0].X);
            double a2 = Math.Atan2(v[0].Y - v[3].Y, v[0].X - v[3].X) - Math.PI * 0.5;
            double a1 = Math.Atan2(v[2].Y - v[1].Y, v[2].X - v[1].X) - Math.PI * 0.5;
            double a3 = Math.Atan2(v[2].Y - v[3].Y, v[2].X - v[3].X);
            double sumSin = Math.Sin(a0) + Math.Sin(a3);
            double sumCos = Math.Cos(a0) + Math.Cos(a3);
            _ = a1; _ = a2;
            double edgeAngle = Math.Atan2(sumSin, sumCos) * 180.0 / Math.PI;
            var qCenter = new SKPoint((v[0].X + v[1].X + v[2].X + v[3].X) * 0.25f, (v[0].Y + v[1].Y + v[2].Y + v[3].Y) * 0.25f);
            bool rounded = avgSharpness < 0.56f;
            return BuildSnappedRectangle(raw, qCenter, w, h, edgeAngle, rounded);
        }

        // Diamond / Rhombus: all 4 sides approximately equal
        bool equalSides = avgSide > 4f && sides.All(s => MathF.Abs(s - avgSide) / avgSide <= 0.16f);
        if (equalSides)
        {
            // Construct exact symmetric rhombus along the two diagonal axes
            var c = new SKPoint((v[0].X + v[1].X + v[2].X + v[3].X) * 0.25f, (v[0].Y + v[1].Y + v[2].Y + v[3].Y) * 0.25f);
            float d02x = v[2].X - v[0].X, d02y = v[2].Y - v[0].Y;
            float len02 = Hypot(d02x, d02y);
            float d13x = v[3].X - v[1].X, d13y = v[3].Y - v[1].Y;
            float len13 = Hypot(d13x, d13y);
            if (len02 > 4f && len13 > 4f)
            {
                float ux = d02x / len02, uy = d02y / len02;
                float nx = -uy, ny = ux;
                // Preserve handedness of v1 relative to diagonal 0-2
                float sign = ((v[1].X - c.X) * nx + (v[1].Y - c.Y) * ny) >= 0 ? 1f : -1f;
                float halfA = len02 * 0.5f, halfB = len13 * 0.5f;
                List<SKPoint> diamond =
                [
                    new(c.X - ux * halfA, c.Y - uy * halfA),
                    new(c.X + nx * halfB * sign, c.Y + ny * halfB * sign),
                    new(c.X + ux * halfA, c.Y + uy * halfA),
                    new(c.X - nx * halfB * sign, c.Y - ny * halfB * sign)
                ];
                return new RecognitionResult(CreateVectorPath(raw, diamond, isClosed: true, isSmooth: false), "Diamond");
            }
        }

        // Check opposite edge parallelism
        bool par02 = AreParallel(v[0], v[1], v[3], v[2], toleranceDeg: 13f);
        bool par13 = AreParallel(v[1], v[2], v[0], v[3], toleranceDeg: 13f);

        if (par02 && par13)
        {
            var p3 = new SKPoint(v[0].X + (v[2].X - v[1].X), v[0].Y + (v[2].Y - v[1].Y));
            List<SKPoint> para = [v[0], v[1], v[2], p3];
            return new RecognitionResult(CreateVectorPath(raw, para, isClosed: true, isSmooth: false), "Parallelogram");
        }

        if (par02 || par13)
        {
            List<SKPoint> trap = [.. v];
            if (par02)
                AlignEdgeParallel(trap, 0, 1, 3, 2);
            else
                AlignEdgeParallel(trap, 1, 2, 0, 3);
            return new RecognitionResult(CreateVectorPath(raw, trap, isClosed: true, isSmooth: false), "Trapezoid");
        }

        // General Quadrilateral preserving user's exact 4 sharp corners
        var quad = CreateVectorPath(raw, v, isClosed: true, isSmooth: false);
        _ = center; _ = pcaW; _ = pcaH; _ = pcaAngleDeg;
        return new RecognitionResult(quad, "Quadrilateral");
    }

    private static RecognitionResult BuildSnappedRectangle(
        FreehandStrokeItem raw,
        SKPoint center,
        float w,
        float h,
        double angleDeg,
        bool rounded)
    {
        double snappedAngle = SnapAngleNearAxes(angleDeg, toleranceDeg: 6.0);
        // Normalize rotation into [-45..45] by swapping w/h when near ±90° so Selection Box sits upright cleanly
        double norm = ((snappedAngle % 180.0) + 180.0) % 180.0;
        if (norm > 45.0 && norm < 135.0)
        {
            (w, h) = (h, w);
            norm -= 90.0;
        }
        else if (norm >= 135.0)
        {
            norm -= 180.0;
        }
        if (Math.Abs(norm) <= 6.0)
            norm = 0.0;

        bool isSquare = w / Math.Max(1f, h) is >= 0.88f and <= 1.12f;
        if (isSquare)
        {
            float s = (w + h) * 0.5f;
            w = s;
            h = s;
        }

        var rectShape = new GeometricShapeItem
        {
            Kind = rounded ? GeometricShapeKind.RoundedRectangle : GeometricShapeKind.Rectangle,
            Color = raw.Color,
            FillColor = raw.FillColor,
            Opacity = raw.Opacity,
            StrokeWidth = raw.StrokeWidth,
            OutlineStyle = ShapeOutlineStyle.Solid,
            FillStyle = ShapeFillStyle.NoFill,
            Rect = new SKRect(center.X - w * 0.5f, center.Y - h * 0.5f, center.X + w * 0.5f, center.Y + h * 0.5f),
            RotationDegrees = norm
        };

        string label = rounded ? "Rounded Rectangle" : (isSquare ? "Square" : "Rectangle");
        return new RecognitionResult(rectShape, label);
    }

    // ==================== GEOMETRY HELPERS ====================

    private static VectorPathItem CreateVectorPath(FreehandStrokeItem raw, List<SKPoint> pts, bool isClosed, bool isSmooth)
    {
        var vp = new VectorPathItem
        {
            Color = raw.Color,
            FillColor = raw.FillColor,
            Opacity = raw.Opacity,
            StrokeWidth = raw.StrokeWidth,
            OutlineStyle = ShapeOutlineStyle.Solid,
            FillStyle = ShapeFillStyle.NoFill,
            IsClosed = isClosed,
            IsSmoothCurve = isSmooth,
            SourceBrush = raw.Brush,
            LeadHardness = raw.LeadHardness,
            GrainIntensity = raw.GrainIntensity,
            Flow = raw.Flow,
            Softness = raw.Softness,
            Texture = raw.Texture
        };
        vp.Points.AddRange(pts);
        return vp;
    }

    private static bool DetectAndTrimClosure(List<SKPoint> pts, float diag, float totalLen)
    {
        int n = pts.Count;
        float gap = Dist(pts[0], pts[^1]);
        float closeThreshold = Math.Max(22f, diag * 0.24f);

        if (gap <= closeThreshold && totalLen >= diag * 1.9f)
            return true;

        // Check for slight overshoot closure in first/last 18% of stroke
        int edge = Math.Max(3, n / 6);
        float bestDist = float.MaxValue;
        int bestI = -1, bestJ = -1;
        for (int i = 0; i < edge; i++)
        {
            for (int j = n - edge; j < n; j++)
            {
                float d = Dist(pts[i], pts[j]);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestI = i;
                    bestJ = j;
                }
            }
        }

        if (bestDist <= Math.Max(16f, diag * 0.14f) && bestJ - bestI >= n / 2 && totalLen >= diag * 1.85f)
        {
            var trimmed = pts.GetRange(bestI, bestJ - bestI + 1);
            pts.Clear();
            pts.AddRange(trimmed);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Smooths the tiny start/end closure seam (within ~3-6% of arc length) on closed loops
    /// when the macro-curvature across the seam is smooth (like a hand-drawn circle/ellipse),
    /// while preserving deliberate sharp polygon corners placed at the stroke's start/end.
    /// </summary>
    private static void SmoothClosedLoopSeam(List<SKPoint> pts)
    {
        if (pts.Count < 12)
            return;

        // Drop duplicate closing endpoint if it sits right on top of pts[0]
        if (Dist(pts[0], pts[^1]) < 3.5f)
            pts.RemoveAt(pts.Count - 1);

        int n = pts.Count;
        int wMacro = Math.Clamp(n / 12, 4, 7);
        float macroSeamTurn = LocalTurnAt(pts, 0, wMacro, isClosed: true);

        // If the wide-window turn across the seam is >= 52 deg, the user deliberately started/ended at a polygon corner.
        if (macroSeamTurn >= 52f)
            return;

        int seamBand = Math.Clamp((int)MathF.Ceiling(n * 0.03f), 2, 3);
        for (int pass = 0; pass < 2; pass++)
        {
            var copy = new List<SKPoint>(pts);
            for (int offset = -seamBand; offset <= seamBand; offset++)
            {
                int i = (offset + n) % n;
                var prev = copy[(i - 1 + n) % n];
                var curr = copy[i];
                var next = copy[(i + 1) % n];
                pts[i] = new SKPoint(
                    prev.X * 0.25f + curr.X * 0.50f + next.X * 0.25f,
                    prev.Y * 0.25f + curr.Y * 0.50f + next.Y * 0.25f);
            }
        }
    }

    private static float ComputePolygonFitRms(List<SKPoint> pts, List<SKPoint> vertices)
    {
        int vn = vertices.Count;
        if (vn < 3 || pts.Count == 0)
            return float.MaxValue;

        double sumSq = 0;
        foreach (var p in pts)
        {
            float best = float.MaxValue;
            for (int i = 0; i < vn; i++)
            {
                float d = DistToSegment(p, vertices[i], vertices[(i + 1) % vn]);
                if (d < best) best = d;
            }
            sumSq += best * best;
        }
        return (float)Math.Sqrt(sumSq / pts.Count);
    }

    private static bool HasStraightEdgesBetweenVertices(List<SKPoint> pts, List<SKPoint> vertices, float meanR)
    {
        int vn = vertices.Count;
        if (vn < 3) return false;

        // Check that the average edge chord isn't bowed outward like a circular arc
        int straightEdges = 0;
        for (int i = 0; i < vn; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vn];
            float chord = Dist(a, b);
            if (chord < 6f) continue;

            // Measure max sagitta for points nearest to this edge
            float maxSag = 0f;
            float midX = (a.X + b.X) * 0.5f, midY = (a.Y + b.Y) * 0.5f;
            float searchRad = chord * 0.42f;
            foreach (var p in pts)
            {
                if (Dist(p, new SKPoint(midX, midY)) <= searchRad)
                {
                    float d = DistToSegment(p, a, b);
                    if (d > maxSag) maxSag = d;
                }
            }

            // A regular pentagon arc has sagitta ~0.165*chord; straight drawn edge has sagitta < 0.10*chord
            if (maxSag <= Math.Max(4.5f, Math.Min(chord * 0.115f, meanR * 0.10f)))
                straightEdges++;
        }

        return straightEdges >= vn - 1;
    }

    private static float ComputeClosedPerimeter(List<SKPoint> pts)
    {
        float p = 0f;
        int n = pts.Count;
        for (int i = 0; i < n; i++)
            p += Dist(pts[i], pts[(i + 1) % n]);
        return p;
    }

    private static List<SKPoint> ExtractVerticesWithSharpness(
        List<SKPoint> pts,
        bool isClosed,
        float epsilon,
        float diag,
        out float avgSharpness,
        out int sharpCount,
        out int discretePeakCorners)
    {
        float minVertexDist = Math.Max(10f, diag * 0.085f);
        List<int> idxList;
        if (isClosed)
        {
            // Find farthest point from pts[0] to split closed loop into two RDP halves cleanly
            int split = 1;
            float maxD = 0f;
            for (int i = 1; i < pts.Count; i++)
            {
                float d = Dist(pts[0], pts[i]);
                if (d > maxD) { maxD = d; split = i; }
            }

            var firstHalf = RdpIndices(pts, 0, split, epsilon);
            var secondHalf = RdpIndices(pts, split, pts.Count - 1, epsilon);
            idxList = [.. firstHalf];
            // Retain secondHalf[^1] (pts.Count - 1) if the closing gap is wide enough to represent a genuine distinct corner!
            bool keepLastEndpoint = Dist(pts[0], pts[^1]) >= minVertexDist;
            int endExclusive = keepLastEndpoint ? secondHalf.Count : secondHalf.Count - 1;
            for (int i = 1; i < endExclusive; i++)
                idxList.Add(secondHalf[i]);
        }
        else
        {
            idxList = RdpIndices(pts, 0, pts.Count - 1, epsilon);
        }

        // Merge vertices that are too close together or nearly collinear (< 18 deg turn)
        var cleanedIdx = new List<int>(idxList);
        for (int pass = 0; pass < 3; pass++)
        {
            if (cleanedIdx.Count <= (isClosed ? 3 : 2))
                break;

            bool removedAny = false;
            for (int i = cleanedIdx.Count - 1; i >= 0; i--)
            {
                if (!isClosed && (i == 0 || i == cleanedIdx.Count - 1))
                    continue;

                int prev = cleanedIdx[(i - 1 + cleanedIdx.Count) % cleanedIdx.Count];
                int curr = cleanedIdx[i];
                int next = cleanedIdx[(i + 1) % cleanedIdx.Count];

                float dPrev = Dist(pts[prev], pts[curr]);
                float turn = TurningAngleDeg(pts[prev], pts[curr], pts[next]);

                if (dPrev < minVertexDist || turn < 20f)
                {
                    cleanedIdx.RemoveAt(i);
                    removedAny = true;
                    if (cleanedIdx.Count <= (isClosed ? 3 : 2))
                        break;
                }
            }
            if (!removedAny) break;
        }

        // Profile corner sharpness & discrete turning-angle peaks at each retained vertex
        sharpCount = 0;
        discretePeakCorners = 0;
        float sharpnessSum = 0f;
        int measured = 0;
        int n = pts.Count;

        for (int i = 0; i < cleanedIdx.Count; i++)
        {
            if (!isClosed && (i == 0 || i == cleanedIdx.Count - 1))
                continue;

            int k = cleanedIdx[i];
            int wSmall = 2;
            int wWide = Math.Clamp(n / 10, 4, 7);

            float tightTurn = LocalTurnAt(pts, k, wSmall, isClosed);
            float wideTurn = Math.Max(1f, LocalTurnAt(pts, k, wWide, isClosed));
            float ratio = Math.Clamp(tightTurn / wideTurn, 0f, 1.2f);

            // Measure ambient turning angle midway along the two adjacent edges to verify this is a discrete peak
            int prevV = cleanedIdx[(i - 1 + cleanedIdx.Count) % cleanedIdx.Count];
            int nextV = cleanedIdx[(i + 1) % cleanedIdx.Count];
            int midBefore = isClosed ? (prevV + ((k - prevV + n) % n) / 2) % n : (prevV + k) / 2;
            int midAfter = isClosed ? (k + ((nextV - k + n) % n) / 2) % n : (k + nextV) / 2;
            float ambientTurn = 0.5f * (LocalTurnAt(pts, midBefore, wSmall, isClosed) + LocalTurnAt(pts, midAfter, wSmall, isClosed));

            sharpnessSum += ratio;
            measured++;
            if (wideTurn >= 28f && ratio >= 0.56f)
                sharpCount++;

            // A genuine discrete polygon corner has a crisp local turning-angle spike well above the straight edges flanking it
            if (wideTurn >= 34f && ratio >= 0.58f && tightTurn >= ambientTurn * 1.9f + 10f)
                discretePeakCorners++;
        }

        avgSharpness = measured > 0 ? sharpnessSum / measured : 0f;
        return cleanedIdx.Select(i => pts[i]).ToList();
    }

    private static float LocalTurnAt(List<SKPoint> pts, int idx, int step, bool isClosed)
    {
        int n = pts.Count;
        int iPrev = isClosed ? (idx - step + n) % n : Math.Max(0, idx - step);
        int iNext = isClosed ? (idx + step) % n : Math.Min(n - 1, idx + step);
        return TurningAngleDeg(pts[iPrev], pts[idx], pts[iNext]);
    }

    private static List<int> RdpIndices(List<SKPoint> pts, int start, int end, float epsilon)
    {
        if (end <= start + 1)
            return [start, end];

        float maxDist = 0f;
        int maxIdx = start;
        for (int i = start + 1; i < end; i++)
        {
            float d = DistToSegment(pts[i], pts[start], pts[end]);
            if (d > maxDist)
            {
                maxDist = d;
                maxIdx = i;
            }
        }

        if (maxDist > epsilon)
        {
            var left = RdpIndices(pts, start, maxIdx, epsilon);
            var right = RdpIndices(pts, maxIdx, end, epsilon);
            left.RemoveAt(left.Count - 1);
            left.AddRange(right);
            return left;
        }

        return [start, end];
    }

    private static bool TryFitCircularArc(List<SKPoint> pts, out List<SKPoint> arcPoints)
    {
        arcPoints = [];
        int n = pts.Count;
        if (n < 8)
            return false;

        // Kasa algebraic circle fit: x^2 + y^2 + Dx + Ey + F = 0
        double sx = 0, sy = 0, sx2 = 0, sy2 = 0, sxy = 0, sx3 = 0, sy3 = 0, sxy2 = 0, sx2y = 0;
        foreach (var p in pts)
        {
            double x = p.X, y = p.Y;
            double x2 = x * x, y2 = y * y;
            sx += x; sy += y;
            sx2 += x2; sy2 += y2; sxy += x * y;
            sx3 += x2 * x; sy3 += y2 * y;
            sxy2 += x * y2; sx2y += x2 * y;
        }

        double c1 = n * sx2 - sx * sx;
        double c2 = n * sxy - sx * sy;
        double c3 = n * sy2 - sy * sy;
        double det = c1 * c3 - c2 * c2;
        if (Math.Abs(det) < 1e-3)
            return false;

        double b1 = 0.5 * (n * (sx3 + sxy2) - (sx2 + sy2) * sx);
        double b2 = 0.5 * (n * (sx2y + sy3) - (sx2 + sy2) * sy);
        double cx = (b1 * c3 - b2 * c2) / det;
        double cy = (c1 * b2 - c2 * b1) / det;

        double rSum = 0;
        foreach (var p in pts)
            rSum += Hypot(p.X - cx, p.Y - cy);
        double radius = rSum / n;
        if (radius < 12.0 || radius > 4000.0)
            return false;

        double errSq = 0;
        foreach (var p in pts)
        {
            double d = Hypot(p.X - cx, p.Y - cy) - radius;
            errSq += d * d;
        }
        double rms = Math.Sqrt(errSq / n);
        if (rms / radius > 0.068)
            return false;

        // Unwrap angles along the stroke to get exact sweep
        double a0 = Math.Atan2(pts[0].Y - cy, pts[0].X - cx);
        double totalSweep = 0;
        double prevA = a0;
        for (int i = 1; i < n; i++)
        {
            double a = Math.Atan2(pts[i].Y - cy, pts[i].X - cx);
            double da = a - prevA;
            while (da > Math.PI) da -= 2 * Math.PI;
            while (da < -Math.PI) da += 2 * Math.PI;
            totalSweep += da;
            prevA = a;
        }

        double absDeg = Math.Abs(totalSweep) * 180.0 / Math.PI;
        if (absDeg < 18.0 || absDeg > 330.0)
            return false;

        const int outSteps = 20;
        for (int i = 0; i <= outSteps; i++)
        {
            double ang = a0 + totalSweep * ((double)i / outSteps);
            arcPoints.Add(new SKPoint((float)(cx + Math.Cos(ang) * radius), (float)(cy + Math.Sin(ang) * radius)));
        }
        return true;
    }

    private static void RegularizeOpenPolyline(List<SKPoint> poly)
    {
        if (poly.Count < 2) return;
        // Gently align first leg if within 4 deg of axis
        poly[1] = GentleAngleSnap(poly[0], poly[1], toleranceDeg: 4.0);

        for (int i = 1; i < poly.Count - 1; i++)
        {
            var a = poly[i - 1];
            var b = poly[i];
            var c = poly[i + 1];
            float interior = InteriorAngleDeg(a, b, c);
            if (MathF.Abs(interior - 90f) <= 6.5f)
            {
                float abx = a.X - b.X, aby = a.Y - b.Y;
                float abLen = Hypot(abx, aby);
                float bcLen = Dist(b, c);
                if (abLen > 1f && bcLen > 1f)
                {
                    float nx = -aby / abLen, ny = abx / abLen;
                    float dot = (c.X - b.X) * nx + (c.Y - b.Y) * ny;
                    float sign = dot >= 0 ? 1f : -1f;
                    poly[i + 1] = new SKPoint(b.X + nx * bcLen * sign, b.Y + ny * bcLen * sign);
                }
            }
        }
    }

    private static List<SKPoint> RegularizeTriangle(List<SKPoint> v, out string label)
    {
        float s0 = Dist(v[0], v[1]);
        float s1 = Dist(v[1], v[2]);
        float s2 = Dist(v[2], v[0]);
        float avg = (s0 + s1 + s2) / 3f;

        // Near-equilateral check
        if (avg > 4f && MathF.Abs(s0 - avg) / avg < 0.14f && MathF.Abs(s1 - avg) / avg < 0.14f && MathF.Abs(s2 - avg) / avg < 0.14f)
        {
            var c = new SKPoint((v[0].X + v[1].X + v[2].X) / 3f, (v[0].Y + v[1].Y + v[2].Y) / 3f);
            float r = (Dist(c, v[0]) + Dist(c, v[1]) + Dist(c, v[2])) / 3f;
            float baseAng = MathF.Atan2(v[0].Y - c.Y, v[0].X - c.X);
            // Gently snap upright if near -90 deg
            float deg = baseAng * 180f / MathF.PI;
            if (MathF.Abs(deg + 90f) <= 7f) baseAng = -MathF.PI * 0.5f;
            float winding = ComputeSignedArea(v) >= 0 ? 1f : -1f;
            label = "Equilateral Triangle";
            return
            [
                new(c.X + MathF.Cos(baseAng) * r, c.Y + MathF.Sin(baseAng) * r),
                new(c.X + MathF.Cos(baseAng + winding * 2f * MathF.PI / 3f) * r, c.Y + MathF.Sin(baseAng + winding * 2f * MathF.PI / 3f) * r),
                new(c.X + MathF.Cos(baseAng + winding * 4f * MathF.PI / 3f) * r, c.Y + MathF.Sin(baseAng + winding * 4f * MathF.PI / 3f) * r)
            ];
        }

        // Near-right triangle check (90 deg +/- 6 deg)
        for (int i = 0; i < 3; i++)
        {
            var prev = v[(i + 2) % 3];
            var corner = v[i];
            var next = v[(i + 1) % 3];
            if (MathF.Abs(InteriorAngleDeg(prev, corner, next) - 90f) <= 6.5f)
            {
                float ax = prev.X - corner.X, ay = prev.Y - corner.Y;
                float al = Hypot(ax, ay);
                float bl = Dist(corner, next);
                if (al > 1f && bl > 1f)
                {
                    float nx = -ay / al, ny = ax / al;
                    float sign = ((next.X - corner.X) * nx + (next.Y - corner.Y) * ny) >= 0 ? 1f : -1f;
                    var res = new List<SKPoint>(v);
                    res[(i + 1) % 3] = new SKPoint(corner.X + nx * bl * sign, corner.Y + ny * bl * sign);
                    label = "Right Triangle";
                    return res;
                }
            }
        }

        label = "Triangle";
        return [.. v];
    }

    private static bool IsAlternatingStar(List<SKPoint> v, SKPoint center)
    {
        float evenR = 0f, oddR = 0f;
        int n = v.Count;
        for (int i = 0; i < n; i++)
        {
            float r = Dist(v[i], center);
            if (i % 2 == 0) evenR += r;
            else oddR += r;
        }
        evenR /= (n / 2f);
        oddR /= (n / 2f);
        float hi = MathF.Max(evenR, oddR);
        float lo = MathF.Min(evenR, oddR);
        if (hi < 4f || lo / hi > 0.70f || lo / hi < 0.22f)
            return false;

        // Verify every vertex matches its alternating ring reasonably
        for (int i = 0; i < n; i++)
        {
            float r = Dist(v[i], center);
            float expected = (i % 2 == 0) ? evenR : oddR;
            if (MathF.Abs(r - expected) / hi > 0.22f)
                return false;
        }
        return true;
    }

    private static bool IsNearlyRegularPolygon(List<SKPoint> v, SKPoint center, out float avgR)
    {
        avgR = 0f;
        foreach (var p in v) avgR += Dist(p, center);
        avgR /= v.Count;
        if (avgR < 4f) return false;

        foreach (var p in v)
        {
            if (MathF.Abs(Dist(p, center) - avgR) / avgR > 0.20f)
                return false;
        }
        return true;
    }

    private static void ComputePcaBox(
        List<SKPoint> pts,
        out SKPoint center,
        out double angleDeg,
        out float width,
        out float height,
        out SKPoint uAxis,
        out SKPoint vAxis)
    {
        double mx = 0, my = 0;
        foreach (var p in pts) { mx += p.X; my += p.Y; }
        mx /= pts.Count; my /= pts.Count;

        double sxx = 0, syy = 0, sxy = 0;
        foreach (var p in pts)
        {
            double dx = p.X - mx, dy = p.Y - my;
            sxx += dx * dx; syy += dy * dy; sxy += dx * dy;
        }

        double theta = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
        angleDeg = theta * 180.0 / Math.PI;
        uAxis = new SKPoint((float)Math.Cos(theta), (float)Math.Sin(theta));
        vAxis = new SKPoint(-uAxis.Y, uAxis.X);

        float minU = float.MaxValue, maxU = float.MinValue;
        float minV = float.MaxValue, maxV = float.MinValue;
        foreach (var p in pts)
        {
            float dx = (float)(p.X - mx), dy = (float)(p.Y - my);
            float u = dx * uAxis.X + dy * uAxis.Y;
            float v = dx * vAxis.X + dy * vAxis.Y;
            if (u < minU) minU = u; if (u > maxU) maxU = u;
            if (v < minV) minV = v; if (v > maxV) maxV = v;
        }

        width = Math.Max(4f, maxU - minU);
        height = Math.Max(4f, maxV - minV);
        float midU = (minU + maxU) * 0.5f;
        float midV = (minV + maxV) * 0.5f;
        center = new SKPoint(
            (float)mx + midU * uAxis.X + midV * vAxis.X,
            (float)my + midU * uAxis.Y + midV * vAxis.Y);
    }

    private static bool AreParallel(SKPoint a1, SKPoint a2, SKPoint b1, SKPoint b2, float toleranceDeg)
    {
        float ax = a2.X - a1.X, ay = a2.Y - a1.Y;
        float bx = b2.X - b1.X, by = b2.Y - b1.Y;
        float al = Hypot(ax, ay), bl = Hypot(bx, by);
        if (al < 1f || bl < 1f) return false;
        float dot = MathF.Abs((ax * bx + ay * by) / (al * bl));
        float ang = MathF.Acos(Math.Clamp(dot, -1f, 1f)) * 180f / MathF.PI;
        return ang <= toleranceDeg;
    }

    private static void AlignEdgeParallel(List<SKPoint> pts, int a1, int a2, int b1, int b2)
    {
        float ax = pts[a2].X - pts[a1].X, ay = pts[a2].Y - pts[a1].Y;
        float al = Hypot(ax, ay);
        if (al < 1f) return;
        float ux = ax / al, uy = ay / al;
        float bl = Dist(pts[b1], pts[b2]);
        float sign = ((pts[b2].X - pts[b1].X) * ux + (pts[b2].Y - pts[b1].Y) * uy) >= 0 ? 1f : -1f;
        var mid = new SKPoint((pts[b1].X + pts[b2].X) * 0.5f, (pts[b1].Y + pts[b2].Y) * 0.5f);
        pts[b1] = new SKPoint(mid.X - ux * bl * 0.5f * sign, mid.Y - uy * bl * 0.5f * sign);
        pts[b2] = new SKPoint(mid.X + ux * bl * 0.5f * sign, mid.Y + uy * bl * 0.5f * sign);
    }

    private static SKPoint GentleAngleSnap(SKPoint origin, SKPoint end, double toleranceDeg)
    {
        float dx = end.X - origin.X, dy = end.Y - origin.Y;
        float len = Hypot(dx, dy);
        if (len < 1f) return end;
        double deg = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        double nearest45 = Math.Round(deg / 45.0) * 45.0;
        if (Math.Abs(deg - nearest45) <= toleranceDeg)
        {
            double rad = nearest45 * Math.PI / 180.0;
            return new SKPoint(origin.X + (float)(Math.Cos(rad) * len), origin.Y + (float)(Math.Sin(rad) * len));
        }
        return end;
    }

    private static double SnapAngleNearAxes(double angleDeg, double toleranceDeg)
    {
        double nearest45 = Math.Round(angleDeg / 45.0) * 45.0;
        return Math.Abs(angleDeg - nearest45) <= toleranceDeg ? nearest45 : angleDeg;
    }

    private static bool SegmentsProperlyIntersect(SKPoint a, SKPoint b, SKPoint c, SKPoint d)
    {
        static float Cross(SKPoint o, SKPoint p, SKPoint q) =>
            (p.X - o.X) * (q.Y - o.Y) - (p.Y - o.Y) * (q.X - o.X);

        float d1 = Cross(c, d, a);
        float d2 = Cross(c, d, b);
        float d3 = Cross(a, b, c);
        float d4 = Cross(a, b, d);
        return ((d1 > 1e-3f && d2 < -1e-3f) || (d1 < -1e-3f && d2 > 1e-3f)) &&
               ((d3 > 1e-3f && d4 < -1e-3f) || (d3 < -1e-3f && d4 > 1e-3f));
    }

    private static List<SKPoint> ResampleUniform(List<SKPoint> pts, int targetCount)
    {
        float total = ComputePathLength(pts);
        if (total < 1e-3f || pts.Count < 2 || targetCount < 2)
            return [.. pts];

        float step = total / (targetCount - 1);
        var result = new List<SKPoint>(targetCount) { pts[0] };
        float accum = 0f;
        SKPoint segStart = pts[0];

        for (int i = 1; i < pts.Count && result.Count < targetCount; i++)
        {
            SKPoint segEnd = pts[i];
            float d = Dist(segStart, segEnd);
            if (d <= 1e-4f)
            {
                segStart = segEnd;
                continue;
            }

            while (accum + d >= step && result.Count < targetCount)
            {
                float t = Math.Clamp((step - accum) / d, 0f, 1f);
                var q = new SKPoint(
                    segStart.X + t * (segEnd.X - segStart.X),
                    segStart.Y + t * (segEnd.Y - segStart.Y));
                result.Add(q);
                segStart = q;
                d = Dist(segStart, segEnd);
                accum = 0f;
                if (d <= 1e-4f)
                    break;
            }

            accum += d;
            segStart = segEnd;
        }

        if (result.Count < targetCount)
        {
            while (result.Count < targetCount)
                result.Add(pts[^1]);
        }
        else
        {
            result[targetCount - 1] = pts[^1];
        }

        return result;
    }

    private static float TurningAngleDeg(SKPoint a, SKPoint b, SKPoint c)
    {
        float ux = b.X - a.X, uy = b.Y - a.Y;
        float vx = c.X - b.X, vy = c.Y - b.Y;
        float ul = Hypot(ux, uy), vl = Hypot(vx, vy);
        if (ul < 1e-4f || vl < 1e-4f) return 0f;
        float dot = Math.Clamp((ux * vx + uy * vy) / (ul * vl), -1f, 1f);
        return MathF.Acos(dot) * 180f / MathF.PI;
    }

    private static float InteriorAngleDeg(SKPoint a, SKPoint b, SKPoint c) =>
        180f - TurningAngleDeg(a, b, c);

    private static float ComputeSignedArea(List<SKPoint> pts)
    {
        float area = 0f;
        int n = pts.Count;
        for (int i = 0; i < n; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % n];
            area += a.X * b.Y - b.X * a.Y;
        }
        return area * 0.5f;
    }

    private static float ComputePathLength(List<SKPoint> pts)
    {
        float len = 0f;
        for (int i = 1; i < pts.Count; i++)
            len += Dist(pts[i - 1], pts[i]);
        return len;
    }

    private static SKRect ComputeBounds(List<SKPoint> pts)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var p in pts)
        {
            if (p.X < minX) minX = p.X; if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X; if (p.Y > maxY) maxY = p.Y;
        }
        return new SKRect(minX, minY, maxX, maxY);
    }

    private static float Dist(SKPoint a, SKPoint b) => Hypot(a.X - b.X, a.Y - b.Y);

    private static float DistToSegment(SKPoint p, SKPoint a, SKPoint b)
    {
        float vx = b.X - a.X, vy = b.Y - a.Y;
        float wx = p.X - a.X, wy = p.Y - a.Y;
        float c1 = vx * wx + vy * wy;
        if (c1 <= 0f) return Dist(p, a);
        float c2 = vx * vx + vy * vy;
        if (c2 <= c1) return Dist(p, b);
        float t = c1 / c2;
        return Dist(p, new SKPoint(a.X + t * vx, a.Y + t * vy));
    }

    private static float Hypot(float x, float y) => MathF.Sqrt(x * x + y * y);
    private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
}
