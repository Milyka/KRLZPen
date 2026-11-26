using SkiaSharp;

namespace KRLZPen.Core.Smoothing;

/// <summary>
/// Canonical Casiez et al. (2012) One-Euro Filter for low-latency, jitter-free pointer smoothing.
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
        _minCutoff = minCutoff;
        _beta = beta;
        _dCutoff = dCutoff;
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
        _dxPrev = dxHat;

        double cutoff = _minCutoff + _beta * Math.Abs(dxHat);
        double aX = ComputeAlpha(cutoff, dt);
        double xHat = LowPass(value, _xPrev, aX);
        _xPrev = xHat;

        return xHat;
    }

    private static double ComputeAlpha(double cutoff, double dt)
    {
        double tau = 1.0 / (2.0 * Math.PI * cutoff);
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
    /// Evaluates centripetal Catmull-Rom point between p1 and p2 at t in [0, 1].
    /// </summary>
    public static SKPoint Evaluate(SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;

        float x = 0.5f * (
            (2f * p1.X) +
            (-p0.X + p2.X) * t +
            (2f * p0.X - 5f * p1.X + 4f * p2.X - p3.X) * t2 +
            (-p0.X + 3f * p1.X - 3f * p2.X + p3.X) * t3);

        float y = 0.5f * (
            (2f * p1.Y) +
            (-p0.Y + p2.Y) * t +
            (2f * p0.Y - 5f * p1.Y + 4f * p2.Y - p3.Y) * t2 +
            (-p0.Y + 3f * p1.Y - 3f * p2.Y + p3.Y) * t3);

        return new SKPoint(x, y);
    }
}
