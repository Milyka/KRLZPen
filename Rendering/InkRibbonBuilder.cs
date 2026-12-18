using KRLZPen.Core.Models;
using SkiaSharp;

namespace KRLZPen.Rendering;

/// <summary>
/// Builds cached SKPath geometries with TRUE pixel-accurate scaling (radius = StrokeThickness / 2f),
/// hole-free clockwise segment winding for ribbons and chisel nibs, and cached procedural grain shaders.
/// </summary>
public static class InkRibbonBuilder
{
    private static readonly Lazy<SKBitmap> CrayonGrainBitmap = new(() => GenerateGrainBitmap(64, threshold: 0.36f, seed: 42));
    private static readonly Lazy<SKBitmap> GraphiteFineBitmap = new(() => GenerateGrainBitmap(64, threshold: 0.18f, seed: 101));
    private static readonly Lazy<SKBitmap> GraphiteMediumBitmap = new(() => GenerateGrainBitmap(64, threshold: 0.28f, seed: 137));
    private static readonly Lazy<SKBitmap> GraphiteCoarseBitmap = new(() => GenerateGrainBitmap(64, threshold: 0.42f, seed: 211));

    // Static cached tile mask shaders avoid re-allocating native SKShader bitmap wrappers every frame
    private static readonly Lazy<SKShader> CrayonMaskShader = new(() =>
        SKShader.CreateBitmap(CrayonGrainBitmap.Value, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat));
    private static readonly Lazy<SKShader> GraphiteFineMaskShader = new(() =>
        SKShader.CreateBitmap(GraphiteFineBitmap.Value, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat));
    private static readonly Lazy<SKShader> GraphiteMediumMaskShader = new(() =>
        SKShader.CreateBitmap(GraphiteMediumBitmap.Value, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat));
    private static readonly Lazy<SKShader> GraphiteCoarseMaskShader = new(() =>
        SKShader.CreateBitmap(GraphiteCoarseBitmap.Value, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat));

    public static SKPath BuildRibbonPath(IReadOnlyList<StrokeSample> samples)
    {
        var path = new SKPath { FillType = SKPathFillType.Winding };
        int count = samples.Count;
        if (count == 0)
            return path;

        if (count == 1)
        {
            var s = samples[0];
            path.AddCircle(s.X, s.Y, Math.Max(0.25f, s.Radius), SKPathDirection.Clockwise);
            return path;
        }

        // Emit per-segment clockwise capsule quads + round join circles so tight corners and 180° reversals
        // maintain strictly positive winding (+1 + +1 = +2) and never punch bowtie self-intersection holes!
        for (int i = 0; i < count; i++)
        {
            var s = samples[i];
            path.AddCircle(s.X, s.Y, Math.Max(0.25f, s.Radius), SKPathDirection.Clockwise);
        }

        for (int i = 0; i < count - 1; i++)
        {
            var a = samples[i];
            var b = samples[i + 1];
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            float len = MathF.Sqrt(dx * dx + dy * dy);
            if (len < 1e-3f)
                continue;

            float nx = -dy / len;
            float ny = dx / len;
            float ra = Math.Max(0.25f, a.Radius);
            float rb = Math.Max(0.25f, b.Radius);

            AddClockwiseQuad(
                path,
                new SKPoint(a.X + nx * ra, a.Y + ny * ra),
                new SKPoint(b.X + nx * rb, b.Y + ny * rb),
                new SKPoint(b.X - nx * rb, b.Y - ny * rb),
                new SKPoint(a.X - nx * ra, a.Y - ny * ra));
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
        float vx = -uy;
        float vy = ux;

        static void AddNibStamp(SKPath target, StrokeSample s, float ux, float uy, float vx, float vy)
        {
            float r = Math.Max(0.4f, s.Radius);
            float t = Math.Max(0.35f, r * 0.22f);
            AddClockwiseQuad(
                target,
                new SKPoint(s.X - ux * r - vx * t, s.Y - uy * r - vy * t),
                new SKPoint(s.X + ux * r - vx * t, s.Y + uy * r - vy * t),
                new SKPoint(s.X + ux * r + vx * t, s.Y + uy * r + vy * t),
                new SKPoint(s.X - ux * r + vx * t, s.Y - uy * r + vy * t));
        }

        AddNibStamp(path, samples[0], ux, uy, vx, vy);
        if (count == 1)
            return path;

        for (int i = 0; i < count - 1; i++)
        {
            var a = samples[i];
            var b = samples[i + 1];
            AddNibStamp(path, b, ux, uy, vx, vy);

            float ra = Math.Max(0.4f, a.Radius);
            float rb = Math.Max(0.4f, b.Radius);
            float ta = Math.Max(0.35f, ra * 0.22f);
            float tb = Math.Max(0.35f, rb * 0.22f);

            // Sweep along major chisel edge (broad strokes perpendicular to nib)
            AddClockwiseQuad(
                path,
                new SKPoint(a.X - ux * ra, a.Y - uy * ra),
                new SKPoint(a.X + ux * ra, a.Y + uy * ra),
                new SKPoint(b.X + ux * rb, b.Y + uy * rb),
                new SKPoint(b.X - ux * rb, b.Y - uy * rb));

            // Sweep along minor nib thickness edge so strokes parallel to nib angle stay crisp hairlines instead of vanishing to 0px!
            AddClockwiseQuad(
                path,
                new SKPoint(a.X - vx * ta, a.Y - vy * ta),
                new SKPoint(a.X + vx * ta, a.Y + vy * ta),
                new SKPoint(b.X + vx * tb, b.Y + vy * tb),
                new SKPoint(b.X - vx * tb, b.Y - vy * tb));
        }

        return path;
    }

    private static void AddClockwiseQuad(SKPath path, SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3)
    {
        // Compute signed area in Y-down screen space; positive signed area = Clockwise
        float area2 =
            (p0.X * p1.Y - p1.X * p0.Y) +
            (p1.X * p2.Y - p2.X * p1.Y) +
            (p2.X * p3.Y - p3.X * p2.Y) +
            (p3.X * p0.Y - p0.X * p3.Y);

        if (MathF.Abs(area2) < 1e-4f)
            return;

        if (area2 > 0f)
        {
            path.MoveTo(p0);
            path.LineTo(p1);
            path.LineTo(p2);
            path.LineTo(p3);
        }
        else
        {
            path.MoveTo(p0);
            path.LineTo(p3);
            path.LineTo(p2);
            path.LineTo(p1);
        }
        path.Close();
    }

    public static SKPath BuildCenterlinePath(IReadOnlyList<StrokeSample> samples, bool pixelSnap = false)
    {
        var path = new SKPath();
        int count = samples.Count;
        if (count == 0)
            return path;

        float Snap(float v) => pixelSnap ? MathF.Floor(v) + 0.5f : v;

        float x0 = Snap(samples[0].X);
        float y0 = Snap(samples[0].Y);
        path.MoveTo(x0, y0);
        if (count == 1)
        {
            // Horizontal epsilon keeps SKStrokeCap.Square (Marker) axis-aligned instead of rotated 45°
            path.LineTo(x0 + 0.05f, y0);
            return path;
        }

        bool anyDistinct = false;
        for (int i = 1; i < count; i++)
        {
            if (MathF.Abs(Snap(samples[i].X) - x0) > 0.01f || MathF.Abs(Snap(samples[i].Y) - y0) > 0.01f)
            {
                anyDistinct = true;
                break;
            }
        }
        if (!anyDistinct)
        {
            path.LineTo(x0 + 0.05f, y0);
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
        var maskShader = isCrayon ? CrayonMaskShader.Value : GraphiteMediumMaskShader.Value;
        using var colorShader = SKShader.CreateColor(color);
        return SKShader.CreateCompose(colorShader, maskShader, SKBlendMode.DstIn);
    }

    public static SKShader CreateGraphiteShader(SKColor color, PencilLeadHardness hardness, float grainIntensity)
    {
        float g = float.IsFinite(grainIntensity) ? Math.Clamp(grainIntensity, 0.1f, 1.0f) : 0.55f;
        float hardnessBias = hardness switch
        {
            PencilLeadHardness.H2 => -0.22f,
            PencilLeadHardness.HB => 0.0f,
            PencilLeadHardness.B2 => 0.12f,
            PencilLeadHardness.B6 => 0.25f,
            _ => 0.0f
        };
        float effectiveGrain = Math.Clamp(g + hardnessBias, 0f, 1f);
        SKShader maskShader = effectiveGrain < 0.36f
            ? GraphiteFineMaskShader.Value
            : effectiveGrain > 0.72f
                ? GraphiteCoarseMaskShader.Value
                : GraphiteMediumMaskShader.Value;

        float hardnessAlpha = hardness switch
        {
            PencilLeadHardness.H2 => 0.58f,
            PencilLeadHardness.HB => 0.78f,
            PencilLeadHardness.B2 => 0.90f,
            PencilLeadHardness.B6 => 1.00f,
            _ => 0.80f
        };
        hardnessAlpha = Math.Clamp(hardnessAlpha * (1.08f - g * 0.24f), 0.35f, 1.0f);

        var tinted = color.WithAlpha((byte)Math.Clamp((int)(color.Alpha * hardnessAlpha), 18, 255));
        using var colorShader = SKShader.CreateColor(tinted);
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
        bmp.SetImmutable();
        return bmp;
    }
}
