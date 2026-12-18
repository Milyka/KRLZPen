using SkiaSharp;

namespace KRLZPen.Core.Smoothing;

/// <summary>
/// Canonical Casiez et al. (2012) One-Euro Filter for low-latency, jitter-free pointer smoothing.
/// Includes finite-value and cutoff-parameter guards so NaN/zero-cutoff inputs can never poison state.
/// </summary>
public sealed class OneEuroFilter1D
{
    private readonly double _minCutoff;
    private readonly double _beta;
    private readonly double _dCutoff;

    private bool _initialized;
    private double _lastTime;
    private double _xPrev;
    private double _dxPrev;

    public OneEuroFilter1D(double minCutoff = 1.4, double beta = 0.008, double dCutoff = 1.0)
    {
        _minCutoff = double.IsFinite(minCutoff) ? Math.Max(1e-3, minCutoff) : 1.4;
        _beta = double.IsFinite(beta) ? Math.Max(0.0, beta) : 0.008;
        _dCutoff = double.IsFinite(dCutoff) ? Math.Max(1e-3, dCutoff) : 1.0;
    }

    public void Reset()
    {
        _initialized = false;
        _lastTime = 0;
        _xPrev = 0;
        _dxPrev = 0;
    }

    public double Filter(double value, double timestampSeconds)
    {
        if (!double.IsFinite(value))
            return _initialized ? _xPrev : 0.0;
        if (!double.IsFinite(timestampSeconds))
            timestampSeconds = _lastTime + (1.0 / 120.0);

        if (!_initialized)
        {
            _initialized = true;
            _lastTime = timestampSeconds;
            _xPrev = value;
            _dxPrev = 0;
            return value;
        }

        double dt = Math.Max(timestampSeconds - _lastTime, 1e-4);
        _lastTime = timestampSeconds;

        double dx = (value - _xPrev) / dt;
        double aD = ComputeAlpha(_dCutoff, dt);
        double dxHat = LowPass(dx, _dxPrev, aD);
        _dxPrev = double.IsFinite(dxHat) ? dxHat : 0.0;

        double cutoff = Math.Max(1e-3, _minCutoff + _beta * Math.Abs(_dxPrev));
        double aX = ComputeAlpha(cutoff, dt);
        double xHat = LowPass(value, _xPrev, aX);
        if (double.IsFinite(xHat))
            _xPrev = xHat;

        return _xPrev;
    }

    private static double ComputeAlpha(double cutoff, double dt)
    {
        double tau = 1.0 / (2.0 * Math.PI * Math.Max(1e-4, cutoff));
        return 1.0 / (1.0 + tau / dt);
    }

    private static double LowPass(double x, double xPrev, double alpha) =>
        alpha * x + (1.0 - alpha) * xPrev;
}

public sealed class OneEuroFilter2D
{
    private readonly OneEuroFilter1D _filterX;
    private readonly OneEuroFilter1D _filterY;

    public OneEuroFilter2D(double minCutoff = 1.5, double beta = 0.012, double dCutoff = 1.0)
    {
        _filterX = new OneEuroFilter1D(minCutoff, beta, dCutoff);
        _filterY = new OneEuroFilter1D(minCutoff, beta, dCutoff);
    }

    public void Reset()
    {
        _filterX.Reset();
        _filterY.Reset();
    }

    public SKPoint Filter(SKPoint raw, double timestampSeconds)
    {
        float x = (float)_filterX.Filter(raw.X, timestampSeconds);
        float y = (float)_filterY.Filter(raw.Y, timestampSeconds);
        return new SKPoint(x, y);
    }
}

public static class CatmullRomResampler
{
    /// <summary>
    /// Evaluates true centripetal (alpha = 0.5, Barry-Goldman formulation) Catmull-Rom point
    /// strictly between p1 (t = 0) and p2 (t = 1), preventing cusps and self-loops on uneven pointer spacing.
    /// </summary>
    public static SKPoint Evaluate(SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, float t)
    {
        t = float.IsFinite(t) ? Math.Clamp(t, 0f, 1f) : 1f;
        if (t <= 1e-5f) return p1;
        if (t >= 1f - 1e-5f) return p2;

        const float t0 = 0f;
        float t1 = t0 + KnotStep(p0, p1);
        float t2 = t1 + KnotStep(p1, p2);
        float t3 = t2 + KnotStep(p2, p3);

        float u = t1 + (t2 - t1) * t;

        var a1 = LerpPoint(p0, p1, (u - t0) / (t1 - t0));
        var a2 = LerpPoint(p1, p2, (u - t1) / (t2 - t1));
        var a3 = LerpPoint(p2, p3, (u - t2) / (t3 - t2));

        var b1 = LerpPoint(a1, a2, (u - t0) / (t2 - t0));
        var b2 = LerpPoint(a2, a3, (u - t1) / (t3 - t1));

        return LerpPoint(b1, b2, (u - t1) / (t2 - t1));
    }

    /// <summary>
    /// Interpolates the active live segment from <paramref name="prevCommitted"/> (t = 0) to
    /// <paramref name="latestFiltered"/> (t = 1) using <paramref name="beforePrev"/> as lead-in tangent control
    /// and a velocity-extrapolated lookahead point, eliminating backward jumps and zeroing cursor lag.
    /// </summary>
    public static SKPoint EvaluateLiveSegment(SKPoint beforePrev, SKPoint prevCommitted, SKPoint latestFiltered, float t)
    {
        var extrapolatedNext = new SKPoint(
            2f * latestFiltered.X - prevCommitted.X,
            2f * latestFiltered.Y - prevCommitted.Y);
        return Evaluate(beforePrev, prevCommitted, latestFiltered, extrapolatedNext, t);
    }

    private static float KnotStep(SKPoint a, SKPoint b)
    {
        float dx = b.X - a.X;
        float dy = b.Y - a.Y;
        float distSq = dx * dx + dy * dy;
        // Centripetal parameterization: dt = dist^0.5 = (distSq)^0.25, floored to avoid division by zero
        return MathF.Max(1e-2f, MathF.Sqrt(MathF.Sqrt(distSq)));
    }

    private static SKPoint LerpPoint(SKPoint a, SKPoint b, float f) =>
        new(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
}
