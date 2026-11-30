using System.Globalization;
using SkiaSharp;

namespace FloatingMarkerWindows.Engine;

// The brush-tip shapes (FMStroke's FMBrushTip), engine side.
public enum TipShape
{
    Ellipse,
    Rectangle,
    Uniform,
    UniformPath,
}

// One spine sample with the brush properties in force there.
public readonly record struct StrokeSample(
    Vec2 Location, double Width, double Height, double AzimuthRad, TipShape Tip);

// FMStroke's brush-tip sweep, implemented by behaviour from
// FMStroke.swift (makeFMStrokeLive2 and the union-based variants):
// the spine is resampled at a fixed distance stride (PencilKit's
// interpolatedPoints(by: .distance) in the original), each sample
// stamps the brush tip — a rect/ellipse of size (width, height)
// rotated by the sample's azimuth — and consecutive stamps are joined
// by the convex hull of the two tips' perimeter points; the segment
// hulls are unioned into the stroke's single filled outline. FM used
// its vendored VectorBoolean (fb_union) for the union; here SKPath.Op
// fills that role, per the port study.
public static class TipSweep
{
    // Arc-length resampling of a polyline: the equivalent of
    // PKStrokePath.interpolatedPoints(by: .distance(step)) over the
    // already-sampled spine. Endpoints are always included.
    public static List<Vec2> ResampleByDistance(IReadOnlyList<Vec2> spine, double step)
    {
        var result = new List<Vec2>();
        if (spine.Count == 0) return result;
        result.Add(spine[0]);
        if (spine.Count == 1 || !(step > 0)) return result;
        var carry = 0.0; // distance from the last emitted sample along the current segment
        for (var i = 0; i + 1 < spine.Count; i++)
        {
            var a = spine[i];
            var b = spine[i + 1];
            var segLen = Vec2.Distance(a, b);
            if (segLen < 1e-12) continue;
            var d = step - carry;
            while (d < segLen)
            {
                var t = d / segLen;
                result.Add(new Vec2(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
                d += step;
            }
            carry = segLen - (d - step);
        }
        if (Vec2.Distance(result[^1], spine[^1]) > 1e-9)
            result.Add(spine[^1]);
        return result;
    }

    // Perimeter points of one stamp of the tip, in document space.
    // Azimuth rotates the tip, matching the document window's cursor
    // rendering (0 = unrotated, width along X, height along Y).
    public static List<Vec2> TipPoints(StrokeSample sample)
    {
        var w = Math.Max(0.1, sample.Width);
        var h = Math.Max(0.1, sample.Height);
        var cos = Math.Cos(sample.AzimuthRad);
        var sin = Math.Sin(sample.AzimuthRad);
        Vec2 Place(double lx, double ly) => new(
            sample.Location.X + lx * cos - ly * sin,
            sample.Location.Y + lx * sin + ly * cos);
        var points = new List<Vec2>();
        switch (sample.Tip)
        {
            case TipShape.Rectangle:
                points.Add(Place(-w / 2, -h / 2));
                points.Add(Place(w / 2, -h / 2));
                points.Add(Place(w / 2, h / 2));
                points.Add(Place(-w / 2, h / 2));
                break;
            default: // Ellipse, Uniform, UniformPath: round tip
                var rx = w / 2;
                var ry = sample.Tip == TipShape.Ellipse ? h / 2 : w / 2;
                const int sides = 20;
                for (var i = 0; i < sides; i++)
                {
                    var a = 2 * Math.PI * i / sides;
                    points.Add(Place(rx * Math.Cos(a), ry * Math.Sin(a)));
                }
                break;
        }
        return points;
    }

    // Andrew's monotone chain convex hull (extreme points only,
    // collinear edge points dropped).
    public static List<Vec2> ConvexHull(IReadOnlyList<Vec2> points)
    {
        var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (sorted.Count <= 1) return sorted;
        static double Cross(Vec2 o, Vec2 a, Vec2 b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var lower = new List<Vec2>();
        foreach (var p in sorted)
        {
            while (lower.Count >= 2 && Cross(lower[^2], lower[^1], p) <= 0)
                lower.RemoveAt(lower.Count - 1);
            lower.Add(p);
        }
        var upper = new List<Vec2>();
        for (var i = sorted.Count - 1; i >= 0; i--)
        {
            var p = sorted[i];
            while (upper.Count >= 2 && Cross(upper[^2], upper[^1], p) <= 0)
                upper.RemoveAt(upper.Count - 1);
            upper.Add(p);
        }
        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower;
    }

    private static SKPath PolygonPath(IReadOnlyList<Vec2> points)
    {
        var path = new SKPath { FillType = SKPathFillType.Winding };
        if (points.Count == 0) return path;
        path.MoveTo((float)points[0].X, (float)points[0].Y);
        for (var i = 1; i < points.Count; i++)
            path.LineTo((float)points[i].X, (float)points[i].Y);
        path.Close();
        return path;
    }

    // The stroke's filled outline: union of the convex hulls joining
    // consecutive tip stamps (plus the end stamps themselves, which
    // the pair hulls already contain). A single sample is a dab: the
    // tip's own outline.
    //
    // Closed strokes (pass 13 seam fix): the resolved spine is an
    // open polyline — ResolveCompositePath strips the sample that
    // duplicates the first point — so without a wrap join the closing
    // segment carries no stamps and no hull, and the rendered outline
    // gaps along it (the whole closing edge of a shape-tool
    // rectangle; one sampling step at a smooth spline's seam). FM's
    // sweep never had the gap: its spine came from PencilKit's
    // stroke path, whose point sequence includes the closing
    // segment. When `closed` is set, the last-to-first pair is
    // hulled like every other consecutive pair: exact for a straight
    // closing segment (the hull of the two end tips IS the swept
    // strip of a convex tip along a straight run), and the final
    // step of a curved seam, whose samples the spine already
    // carries densely.
    public static SKPath BuildOutline(IReadOnlyList<StrokeSample> samples, bool closed = false)
    {
        // EvenOdd, not Winding: the union's contours come back in
        // the SAME rotational direction (measured on a closed
        // rectangle's outline: outer signed area -24234, inner
        // -22574), so under Winding the inner contour of a closed
        // ring adds winding instead of cancelling it and the
        // rasteriser fills the ring's hole solid. EvenOdd reads
        // the nested contours as the region the union actually
        // represents. (Open bands are single-contour, so the fill
        // type only started to matter when the seam fix produced
        // the first truly holed outline.)
        var outline = new SKPath { FillType = SKPathFillType.EvenOdd };
        if (samples.Count == 0) return outline;
        var segments = new List<SKPath>();
        if (samples.Count == 1)
        {
            segments.Add(PolygonPath(TipPoints(samples[0])));
        }
        else
        {
            var pairCount = closed ? samples.Count : samples.Count - 1;
            for (var i = 0; i < pairCount; i++)
            {
                var both = TipPoints(samples[i])
                    .Concat(TipPoints(samples[(i + 1) % samples.Count])).ToList();
                var hull = ConvexHull(both);
                if (hull.Count >= 3)
                    segments.Add(PolygonPath(hull));
            }
        }
        foreach (var segment in segments)
        {
            if (outline.IsEmpty)
            {
                outline.AddPath(segment);
                continue;
            }
            var unioned = new SKPath();
            if (outline.Op(segment, SKPathOp.Union, unioned) && !unioned.IsEmpty)
                outline = unioned;
            else
                outline.AddPath(segment); // fallback: overlap is still drawn filled
        }
        outline.FillType = SKPathFillType.EvenOdd;
        return outline;
    }

    // SVG path data for an SKPath (used for the .fmkr `d` attribute,
    // FM's visible path). Invariant-culture numbers.
    public static string ToSvgPathData(SKPath path)
    {
        var sb = new System.Text.StringBuilder();
        using var iterator = path.CreateRawIterator();
        var points = new SKPoint[4];
        SKPathVerb verb;
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        while ((verb = iterator.Next(points)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    sb.Append($"M{F(points[0].X)} {F(points[0].Y)}");
                    break;
                case SKPathVerb.Line:
                    sb.Append($"L{F(points[1].X)} {F(points[1].Y)}");
                    break;
                case SKPathVerb.Quad:
                    sb.Append($"Q{F(points[1].X)} {F(points[1].Y)} {F(points[2].X)} {F(points[2].Y)}");
                    break;
                case SKPathVerb.Conic:
                    // Approximate a conic with its control point as a quadratic.
                    sb.Append($"Q{F(points[1].X)} {F(points[1].Y)} {F(points[2].X)} {F(points[2].Y)}");
                    break;
                case SKPathVerb.Cubic:
                    sb.Append($"C{F(points[1].X)} {F(points[1].Y)} {F(points[2].X)} {F(points[2].Y)} {F(points[3].X)} {F(points[3].Y)}");
                    break;
                case SKPathVerb.Close:
                    sb.Append('Z');
                    break;
            }
        }
        return sb.ToString();
    }

    public static string PolylinePathData(IReadOnlyList<Vec2> points, bool closed)
    {
        var sb = new System.Text.StringBuilder();
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        for (var i = 0; i < points.Count; i++)
            sb.Append(i == 0 ? $"M{F(points[i].X)} {F(points[i].Y)}" : $"L{F(points[i].X)} {F(points[i].Y)}");
        if (closed && points.Count > 1) sb.Append('Z');
        return sb.ToString();
    }
}
