using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.Rendering;

/// <summary>
/// Builds cached SKPath geometries with TRUE pixel-accurate scaling (radius = StrokeThickness / 2f,
/// zero artificial width inflation) and procedural grain shaders for Sketch Pencil & Crayon.
/// </summary>
public static class InkRibbonBuilder
{
    private static readonly Lazy<SKBitmap> CrayonGrainBitmap = new(() => GenerateGrainBitmap(64, threshold: 0.36f, seed: 42));
    private static readonly Lazy<SKBitmap> GraphiteFineBitmap = new(() => GenerateGrainBitmap(64, threshold: 0.18f, seed: 101));
    private static readonly Lazy<SKBitmap> GraphiteMediumBitmap = new(() => GenerateGrainBitmap(64, threshold: 0.28f, seed: 137));
    private static readonly Lazy<SKBitmap> GraphiteCoarseBitmap = new(() => GenerateGrainBitmap(64, threshold: 0.42f, seed: 211));

    public static SKPath BuildRibbonPath(IReadOnlyList<StrokeSample> samples)
    {
        var path = new SKPath { FillType = SKPathFillType.Winding };
        int count = samples.Count;
        if (count == 0)
            return path;

        if (count == 1)
        {
            var s = samples[0];
            path.AddCircle(s.X, s.Y, Math.Max(0.25f, s.Radius));
            return path;
        }

        var left = new SKPoint[count];
        var right = new SKPoint[count];

        for (int i = 0; i < count; i++)
        {
            ComputeUnitTangent(samples, i, out float tx, out float ty);
            float nx = -ty;
            float ny = tx;
            float r = Math.Max(0.25f, samples[i].Radius);

            left[i] = new SKPoint(samples[i].X + nx * r, samples[i].Y + ny * r);
            right[i] = new SKPoint(samples[i].X - nx * r, samples[i].Y - ny * r);
        }

        TraceClosedRibbon(path, right, left, count);

        path.AddCircle(samples[0].X, samples[0].Y, Math.Max(0.25f, samples[0].Radius), SKPathDirection.Clockwise);
        path.AddCircle(samples[count - 1].X, samples[count - 1].Y, Math.Max(0.25f, samples[count - 1].Radius), SKPathDirection.Clockwise);

        for (int i = 1; i < count - 1; i++)
        {
            float ax = samples[i].X - samples[i - 1].X;
            float ay = samples[i].Y - samples[i - 1].Y;
            float bx = samples[i + 1].X - samples[i].X;
            float by = samples[i + 1].Y - samples[i].Y;
            float al = MathF.Sqrt(ax * ax + ay * ay);
            float bl = MathF.Sqrt(bx * bx + by * by);
            if (al > 0.5f && bl > 0.5f)
            {
                float dot = (ax * bx + ay * by) / (al * bl);
                if (dot < 0.72f)
                    path.AddCircle(samples[i].X, samples[i].Y, Math.Max(0.25f, samples[i].Radius), SKPathDirection.Clockwise);
            }
        }

        return path;
    }

    public static SKPath BuildChiselNibPath(IReadOnlyList<StrokeSample> samples, float nibAngleDegrees = -42f)
    {
        var path = new SKPath { FillType = SKPathFillType.Winding };
        int count = samples.Count;
        if (count == 0)
            return path;

        float rad = nibAngleDegrees * MathF.PI / 180f;
        float ux = MathF.Cos(rad);
        float uy = MathF.Sin(rad);

        if (count == 1)
        {
            var s = samples[0];
            float r = Math.Max(0.4f, s.Radius);
            float t = Math.Max(0.3f, r * 0.28f);
            float nx = -uy * t;
            float ny = ux * t;
            path.MoveTo(s.X - ux * r - nx, s.Y - uy * r - ny);
            path.LineTo(s.X + ux * r - nx, s.Y + uy * r - ny);
            path.LineTo(s.X + ux * r + nx, s.Y + uy * r + ny);
            path.LineTo(s.X - ux * r + nx, s.Y - uy * r + ny);
            path.Close();
            return path;
        }

        for (int i = 0; i < count - 1; i++)
        {
            var a = samples[i];
            var b = samples[i + 1];
            float ra = Math.Max(0.4f, a.Radius);
            float rb = Math.Max(0.4f, b.Radius);

            float p0x = a.X - ux * ra, p0y = a.Y - uy * ra;
            float p1x = a.X + ux * ra, p1y = a.Y + uy * ra;
            float p2x = b.X + ux * rb, p2y = b.Y + uy * rb;
            float p3x = b.X - ux * rb, p3y = b.Y - uy * rb;

            // Enforce consistent clockwise winding in Y-down space so overlapping segments never cancel out
            float cross = ux * (b.Y - a.Y) - uy * (b.X - a.X);
            if (cross >= 0f)
            {
                path.MoveTo(p0x, p0y);
                path.LineTo(p1x, p1y);
                path.LineTo(p2x, p2y);
                path.LineTo(p3x, p3y);
            }
            else
            {
                path.MoveTo(p0x, p0y);
                path.LineTo(p3x, p3y);
                path.LineTo(p2x, p2y);
                path.LineTo(p1x, p1y);
            }
            path.Close();
        }

        return path;
    }

    public static SKPath BuildCenterlinePath(IReadOnlyList<StrokeSample> samples, bool pixelSnap = false)
    {
        var path = new SKPath();
        int count = samples.Count;
        if (count == 0)
            return path;

        float Snap(float v) => pixelSnap ? MathF.Floor(v) + 0.5f : v;

        path.MoveTo(Snap(samples[0].X), Snap(samples[0].Y));
        if (count == 1)
        {
            path.LineTo(Snap(samples[0].X) + 0.05f, Snap(samples[0].Y) + 0.05f);
            return path;
        }

        for (int i = 1; i < count - 1; i++)
        {
            float x1 = Snap(samples[i].X);
            float y1 = Snap(samples[i].Y);
            float x2 = Snap(samples[i + 1].X);
            float y2 = Snap(samples[i + 1].Y);
            path.QuadTo(x1, y1, (x1 + x2) * 0.5f, (y1 + y2) * 0.5f);
        }
        path.LineTo(Snap(samples[count - 1].X), Snap(samples[count - 1].Y));
        return path;
    }

    public static SKShader CreateGrainColorShader(SKColor color, bool isCrayon)
    {
        var grain = isCrayon ? CrayonGrainBitmap.Value : GraphiteMediumBitmap.Value;
        using var colorShader = SKShader.CreateColor(color);
        using var maskShader = SKShader.CreateBitmap(grain, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
        return SKShader.CreateCompose(colorShader, maskShader, SKBlendMode.DstIn);
    }

    public static SKShader CreateGraphiteShader(SKColor color, PencilLeadHardness hardness, float grainIntensity)
    {
        float g = Math.Clamp(grainIntensity, 0.1f, 1.0f);
        float hardnessBias = hardness switch
        {
            PencilLeadHardness.H2 => -0.22f,
            PencilLeadHardness.HB => 0.0f,
            PencilLeadHardness.B2 => 0.12f,
            PencilLeadHardness.B6 => 0.25f,
            _ => 0.0f
        };
        float effectiveGrain = Math.Clamp(g + hardnessBias, 0f, 1f);
        SKBitmap grain = effectiveGrain < 0.36f
            ? GraphiteFineBitmap.Value
            : effectiveGrain > 0.72f
                ? GraphiteCoarseBitmap.Value
                : GraphiteMediumBitmap.Value;

        float hardnessAlpha = hardness switch
        {
            PencilLeadHardness.H2 => 0.58f,
            PencilLeadHardness.HB => 0.78f,
            PencilLeadHardness.B2 => 0.90f,
            PencilLeadHardness.B6 => 1.00f,
            _ => 0.80f
        };
        // Smoothly modulate alpha with grainIntensity so the Paper Grain slider is responsive across all grades
        hardnessAlpha = Math.Clamp(hardnessAlpha * (1.08f - g * 0.24f), 0.35f, 1.0f);

        var tinted = color.WithAlpha((byte)Math.Clamp((int)(color.Alpha * hardnessAlpha), 18, 255));
        using var colorShader = SKShader.CreateColor(tinted);
        using var maskShader = SKShader.CreateBitmap(grain, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
        return SKShader.CreateCompose(colorShader, maskShader, SKBlendMode.DstIn);
    }

    private static SKBitmap GenerateGrainBitmap(int size, float threshold, int seed)
    {
        var bmp = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var rng = new Random(seed);
        unsafe
        {
            byte* p = (byte*)bmp.GetPixels().ToPointer();
            int total = size * size;
            for (int i = 0; i < total; i++)
            {
                float v = (float)rng.NextDouble();
                byte alpha = v < threshold
                    ? (byte)(v / threshold * 85f)
                    : (byte)(140f + (v - threshold) / (1f - threshold) * 115f);
                int idx = i * 4;
                p[idx + 0] = alpha;
                p[idx + 1] = alpha;
                p[idx + 2] = alpha;
                p[idx + 3] = alpha;
            }
        }
        bmp.NotifyPixelsChanged();
        return bmp;
    }

    private static void ComputeUnitTangent(IReadOnlyList<StrokeSample> samples, int i, out float tx, out float ty)
    {
        int count = samples.Count;
        if (i == 0)
        {
            tx = samples[1].X - samples[0].X;
            ty = samples[1].Y - samples[0].Y;
        }
        else if (i == count - 1)
        {
            tx = samples[i].X - samples[i - 1].X;
            ty = samples[i].Y - samples[i - 1].Y;
        }
        else
        {
            float dx1 = samples[i].X - samples[i - 1].X;
            float dy1 = samples[i].Y - samples[i - 1].Y;
            float len1 = MathF.Sqrt(dx1 * dx1 + dy1 * dy1);
            if (len1 > 1e-4f) { dx1 /= len1; dy1 /= len1; }

            float dx2 = samples[i + 1].X - samples[i].X;
            float dy2 = samples[i + 1].Y - samples[i].Y;
            float len2 = MathF.Sqrt(dx2 * dx2 + dy2 * dy2);
            if (len2 > 1e-4f) { dx2 /= len2; dy2 /= len2; }

            tx = dx1 + dx2;
            ty = dy1 + dy2;
            if (tx * tx + ty * ty < 1e-5f)
            {
                tx = dx2;
                ty = dy2;
            }
        }

        float len = MathF.Sqrt(tx * tx + ty * ty);
        if (len < 1e-4f)
        {
            tx = 1f;
            ty = 0f;
        }
        else
        {
            tx /= len;
            ty /= len;
        }
    }

    private static void TraceClosedRibbon(SKPath path, SKPoint[] left, SKPoint[] right, int count)
    {
        path.MoveTo(left[0]);
        for (int i = 1; i < count; i++)
        {
            if (i < count - 1)
            {
                float midX = (left[i].X + left[i + 1].X) * 0.5f;
                float midY = (left[i].Y + left[i + 1].Y) * 0.5f;
                path.QuadTo(left[i].X, left[i].Y, midX, midY);
            }
            else
            {
                path.LineTo(left[i]);
            }
        }

        path.LineTo(right[count - 1]);

        for (int i = count - 2; i >= 0; i--)
        {
            if (i > 0)
            {
                float midX = (right[i].X + right[i - 1].X) * 0.5f;
                float midY = (right[i].Y + right[i - 1].Y) * 0.5f;
                path.QuadTo(right[i].X, right[i].Y, midX, midY);
            }
            else
            {
                path.LineTo(right[i]);
            }
        }

        path.Close();
    }
}
