namespace FloatingMarkerWindows.Engine;

// Pure cubic B-spline evaluation and adaptive sampling, ported line for
// line from NibGlider's splineInterpolation.ts. Clamped open runs
// interpolate their endpoints; periodic runs close without a duplicated
// seam. Repeated INPUT controls intentionally encode corners. OUTPUT is
// deduplicated.
public sealed record SamplingOptions(double Tolerance = 0.25, int MaxDepth = 12);

public static class SplineInterpolation
{
    public static double Distance(Vec2 a, Vec2 b) => Vec2.Distance(a, b);

    public static void AppendDistinct(List<Vec2> points, Vec2 point)
    {
        if (points.Count == 0 || Distance(points[^1], point) > 1e-9)
            points.Add(point);
    }

    private static double ChordDistance(Vec2 p, Vec2 a, Vec2 b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var length2 = dx * dx + dy * dy;
        var t = length2 > 0
            ? Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length2))
            : 0;
        return Math.Sqrt(Math.Pow(p.X - a.X - t * dx, 2) + Math.Pow(p.Y - a.Y - t * dy, 2));
    }

    public static List<Vec2> SampleCurve(
        Func<double, Vec2> evaluate, IReadOnlyList<double> breaks, SamplingOptions? options = null)
    {
        options ??= new SamplingOptions();
        var tolerance = options.Tolerance;
        var maxDepth = options.MaxDepth;
        if (!double.IsFinite(tolerance) || tolerance <= 0)
            throw new ArgumentException("Sampling tolerance must be positive");
        if (maxDepth < 0 || maxDepth > 20)
            throw new ArgumentException("Invalid sampling depth");
        var result = new List<Vec2>();

        void Span(double a, double b, Vec2 p, Vec2 q, int depth)
        {
            var middle = (a + b) / 2;
            var m = evaluate(middle);
            var deviation = Math.Max(ChordDistance(m, p, q),
                Math.Max(ChordDistance(evaluate((3 * a + b) / 4), p, q),
                    ChordDistance(evaluate((a + 3 * b) / 4), p, q)));
            if (deviation > tolerance && depth < maxDepth)
            {
                Span(a, middle, p, m, depth + 1);
                Span(middle, b, m, q, depth + 1);
            }
            else
            {
                AppendDistinct(result, q);
            }
        }

        if (breaks.Count == 0) return result;
        AppendDistinct(result, evaluate(breaks[0]));
        for (var i = 1; i < breaks.Count; i++)
            Span(breaks[i - 1], breaks[i], evaluate(breaks[i - 1]), evaluate(breaks[i]), 0);
        return result;
    }

    public static List<Vec2> SampleBSpline(
        IReadOnlyList<Vec2> controls, bool closed = false, SamplingOptions? options = null)
    {
        if (controls.Any(p => !p.IsFinite))
            throw new ArgumentException("Invalid spline control");
        if (controls.Count == 0) return new List<Vec2>();
        if (controls.Count == 1) return new List<Vec2> { controls[0] };
        if (closed && controls.Count >= 3)
        {
            var n = controls.Count;
            Vec2 Get(int i) => controls[((i % n) + n) % n];
            Vec2 Evaluate(double value)
            {
                var i = (int)Math.Floor(value);
                var t = value - i;
                var weights = new[]
                {
                    Math.Pow(1 - t, 3) / 6,
                    (3 * Math.Pow(t, 3) - 6 * t * t + 4) / 6,
                    (-3 * Math.Pow(t, 3) + 3 * t * t + 3 * t + 1) / 6,
                    Math.Pow(t, 3) / 6,
                };
                var p = new Vec2(0, 0);
                for (var j = 0; j < 4; j++)
                    p += Get(i + j - 1) * weights[j];
                return p;
            }
            var breaks = Enumerable.Range(0, n + 1).Select(i => (double)i).ToList();
            var samples = SampleCurve(Evaluate, breaks, options);
            if (samples.Count > 1 && Distance(samples[0], samples[^1]) <= 1e-9)
                samples.RemoveAt(samples.Count - 1);
            return samples;
        }

        var count = controls.Count;
        var degree = Math.Min(3, count - 1);
        var end = count - degree;
        var knots = Enumerable.Range(0, count + degree + 1)
            .Select(i => i <= degree ? 0.0 : i >= count ? end : i - degree)
            .ToList();
        Vec2 EvaluateOpen(double t)
        {
            var k = t >= end ? count - 1 : degree + (int)Math.Floor(t);
            var d = Enumerable.Range(0, degree + 1)
                .Select(j => controls[k - degree + j]).ToList();
            for (var r = 1; r <= degree; r++)
            {
                for (var j = degree; j >= r; j--)
                {
                    var left = knots[k - degree + j];
                    var right = knots[k + 1 + j - r];
                    var alpha = right == left ? 0 : (t - left) / (right - left);
                    d[j] = d[j - 1] * (1 - alpha) + d[j] * alpha;
                }
            }
            return d[degree];
        }
        var openBreaks = Enumerable.Range(0, end + 1).Select(i => (double)i).ToList();
        return SampleCurve(EvaluateOpen, openBreaks, options);
    }

    public static List<Vec2> SampleCubic(
        Vec2 from, Vec2 control1, Vec2 control2, Vec2 to, SamplingOptions? options = null)
    {
        return SampleCurve(t =>
        {
            var u = 1 - t;
            return new Vec2(
                Math.Pow(u, 3) * from.X + 3 * u * u * t * control1.X +
                3 * u * Math.Pow(t, 2) * control2.X + Math.Pow(t, 3) * to.X,
                Math.Pow(u, 3) * from.Y + 3 * u * u * t * control1.Y +
                3 * u * Math.Pow(t, 2) * control2.Y + Math.Pow(t, 3) * to.Y);
        }, new[] { 0.0, 1.0 }, options);
    }

    private static double Norm2Pi(double a) =>
        ((a % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI);

    // Sample the circular arc from `from` to `to` passing through
    // `through`. Center comes from perpendicular bisectors; the sweep
    // direction is whichever side contains `through`. Collinear or
    // coincident triples fall back to the straight chord — never NaN,
    // never a throw for degenerate geometry.
    public static List<Vec2> SampleCircleThrough3(
        Vec2 from, Vec2 through, Vec2 to, SamplingOptions? options = null)
    {
        foreach (var p in new[] { from, through, to })
            if (!p.IsFinite)
                throw new ArgumentException("Invalid circle point");
        if (Distance(from, to) <= 1e-9) return new List<Vec2> { from };
        var d = 2 * (from.X * (through.Y - to.Y) + through.X * (to.Y - from.Y) +
                     to.X * (from.Y - through.Y));
        var scale = Distance(from, through) + Distance(through, to) + Distance(from, to);
        if (Math.Abs(d) <= 1e-9 * scale * scale)
            return new List<Vec2> { from, to };
        var ux = ((Math.Pow(from.X, 2) + Math.Pow(from.Y, 2)) * (through.Y - to.Y) +
                  (Math.Pow(through.X, 2) + Math.Pow(through.Y, 2)) * (to.Y - from.Y) +
                  (Math.Pow(to.X, 2) + Math.Pow(to.Y, 2)) * (from.Y - through.Y)) / d;
        var uy = ((Math.Pow(from.X, 2) + Math.Pow(from.Y, 2)) * (to.X - through.X) +
                  (Math.Pow(through.X, 2) + Math.Pow(through.Y, 2)) * (from.X - to.X) +
                  (Math.Pow(to.X, 2) + Math.Pow(to.Y, 2)) * (through.X - from.X)) / d;
        var center = new Vec2(ux, uy);
        var radius = Distance(center, from);
        if (!center.IsFinite || !double.IsFinite(radius) || radius <= 0)
            return new List<Vec2> { from, to };
        var a0 = Math.Atan2(from.Y - center.Y, from.X - center.X);
        var a1 = Math.Atan2(through.Y - center.Y, through.X - center.X);
        var a2 = Math.Atan2(to.Y - center.Y, to.X - center.X);
        var ccwTotal = Norm2Pi(a2 - a0);
        var viaThrough = Norm2Pi(a1 - a0) + Norm2Pi(a2 - a1);
        var total = Math.Abs(viaThrough - ccwTotal) < 1e-9 ? ccwTotal : ccwTotal - 2 * Math.PI;
        if (Math.Abs(total) <= 1e-12) return new List<Vec2> { from, to };
        var spans = Math.Max(1, (int)Math.Ceiling(Math.Abs(total) / (Math.PI / 2)));
        var outPoints = new List<Vec2>();
        for (var k = 0; k < spans; k++)
        {
            var s0 = a0 + total * k / spans;
            var s1 = a0 + total * (k + 1) / spans;
            var p0 = new Vec2(center.X + radius * Math.Cos(s0), center.Y + radius * Math.Sin(s0));
            var p1 = new Vec2(center.X + radius * Math.Cos(s1), center.Y + radius * Math.Sin(s1));
            var dir = Math.Sign(total);
            var t0 = new Vec2(-dir * Math.Sin(s0), dir * Math.Cos(s0));
            var t1 = new Vec2(-dir * Math.Sin(s1), dir * Math.Cos(s1));
            var h = 4.0 / 3 * radius * Math.Tan(Math.Abs(s1 - s0) / 4);
            var c1 = p0 + t0 * h;
            var c2 = p1 - t1 * h;
            // Pin exact endpoints so runs join without gaps.
            var start = k == 0 ? from : p0;
            var end = k == spans - 1 ? to : p1;
            foreach (var p in SampleCubic(start, c1, c2, end, options))
                AppendDistinct(outPoints, p);
        }
        return outPoints;
    }
}
