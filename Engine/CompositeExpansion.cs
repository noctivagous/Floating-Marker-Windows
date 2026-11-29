namespace FloatingMarkerWindows.Engine;

// A Bézier segment with relative handles (NG's BezierSegment in
// geometryResolution.ts).
public readonly record struct BezierSegment(Vec2 Point, Vec2 HandleIn, Vec2 HandleOut);

// Centreline commands: the output of composite expansion. Ported from
// compositeExpansion.ts's CenterlineCommand union.
public abstract record CenterlineCommand
{
    public sealed record Line(Vec2 From, Vec2 To) : CenterlineCommand;
    public sealed record SplineControls(IReadOnlyList<Vec2> Points, bool Closed) : CenterlineCommand;
    public sealed record Cubic(Vec2 From, Vec2 Control1, Vec2 Control2, Vec2 To) : CenterlineCommand;
    public sealed record BowedControls(IReadOnlyList<Vec2> Points) : CenterlineCommand;
    public sealed record Arc(Vec2 From, Vec2 Through, Vec2 To) : CenterlineCommand;
}

// Circle through three points, ported from simpleGeometry.ts
// (arcThroughPoints / arcSegments).
public sealed record ArcInfo(Vec2 Center, double Radius, double StartAngle, double EndAngle, double Sweep);

public static class SimpleGeometry
{
    public static ArcInfo? ArcThroughPoints(Vec2 a, Vec2 b, Vec2 c)
    {
        var d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
        if (Math.Abs(d) < 1e-9) return null;
        var a2 = a.X * a.X + a.Y * a.Y;
        var b2 = b.X * b.X + b.Y * b.Y;
        var c2 = c.X * c.X + c.Y * c.Y;
        var center = new Vec2(
            (a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d,
            (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d);
        var radius = Vec2.Distance(a, center);
        if (!(radius > 0)) return null;
        var startAngle = Math.Atan2(a.Y - center.Y, a.X - center.X);
        var midAngle = Math.Atan2(b.Y - center.Y, b.X - center.X);
        var endAngle = Math.Atan2(c.Y - center.Y, c.X - center.X);
        // Sweep from start to end in the direction that passes mid.
        const double twoPi = Math.PI * 2;
        static double Norm(double v) => ((v % twoPi) + twoPi) % twoPi;
        var cw = Norm(endAngle - startAngle); // increasing-angle sweep
        var midCw = Norm(midAngle - startAngle);
        var sweep = midCw <= cw ? cw : cw - twoPi;
        if (Math.Abs(sweep) < 1e-9) return null;
        return new ArcInfo(center, radius, startAngle, endAngle, sweep);
    }

    // Cubic approximation of an arc, split into <=90° spans (kappa).
    public static List<BezierSegment> ArcSegments(ArcInfo info)
    {
        var spans = Math.Max(1, (int)Math.Ceiling(Math.Abs(info.Sweep) / (Math.PI / 2)));
        var step = info.Sweep / spans;
        // Unsigned kappa with the travel-flipped tangent below: a signed
        // kappa would cancel the flip and bulge the arc the wrong way.
        var kappa = 4.0 / 3 * Math.Tan(Math.Abs(step) / 4);
        Vec2 PointAt(double angle) => new(
            info.Center.X + info.Radius * Math.Cos(angle),
            info.Center.Y + info.Radius * Math.Sin(angle));
        Vec2 TangentAt(double angle)
        {
            // Derivative direction for increasing angle; flip for negative sweep.
            var dir = info.Sweep >= 0 ? 1 : -1;
            return new Vec2(-Math.Sin(angle) * dir, Math.Cos(angle) * dir);
        }
        var segments = new List<BezierSegment>();
        for (var i = 0; i <= spans; i++)
        {
            var angle = info.StartAngle + step * i;
            var point = PointAt(angle);
            var tangent = TangentAt(angle);
            var handle = info.Radius * kappa;
            segments.Add(new BezierSegment(
                point,
                i == 0 ? new Vec2(0, 0) : tangent * -handle,
                i == spans ? new Vec2(0, 0) : tangent * handle));
        }
        return segments;
    }
}

// Pure semantic expansion, ported from compositeExpansion.ts. Straight
// edges bypass smoothing, hard corners repeat three controls, and
// rounded corners split incoming/outgoing runs. Radius trims are capped
// at half each adjacent leg, so neighbouring corners cannot overlap.
// Bowed lines bow their segment through peak(s) set by the full
// BowedParams record, and three-point arcs resolve through their
// through point.
//
// One deliberate divergence from NG: paths containing clothoid-family
// points (g4/g2/clothoidCorner/constraints) sample their spline runs
// with the B-spline sampler here; NG dispatches those runs to a
// clothoid sampler (clothoidFit.ts, not ported). FM has no clothoid
// vocabulary — NG's own comment notes bowed runs sample as B-splines
// even inside clothoid paths for that reason.
public static class CompositeExpansion
{
    private sealed record Vertex(
        Vec2 Entry, Vec2 Exit, int Repeats, IReadOnlyList<CenterlineCommand> Corner);

    private static Vertex MakeVertex(PathPoint point, PathPoint? previous, PathPoint? next)
    {
        // Bowed corner multiplicity follows FM: the bowed point softens
        // like a rounded corner (2 controls); its segment curve is
        // explicit below. Clothoid corners keep hard-corner multiplicity
        // (x3) so fitted runs pull tight through them.
        var repeats = point.Kind is PointKind.HardCorner or PointKind.ClothoidCorner ? 3
            : point.Kind is PointKind.RoundedCorner or PointKind.BowedLine ? 2 : 1;
        var result = new Vertex(point.Pos, point.Pos, repeats, Array.Empty<CenterlineCommand>());
        if (point.Kind == PointKind.RoundedCorner && point.Corner?.Radius == 0)
            result = result with { Repeats = 3 };
        if (point.Kind != PointKind.RoundedCorner || previous is null || next is null ||
            point.Corner is not { Radius: > 0 } corner)
            return result;
        var incoming = Vec2.Distance(previous.Pos, point.Pos);
        var outgoing = Vec2.Distance(point.Pos, next.Pos);
        if (incoming < 1e-9 || outgoing < 1e-9) return result;
        var u = new Vec2((previous.X - point.X) / incoming, (previous.Y - point.Y) / incoming);
        var v = new Vec2((next.X - point.X) / outgoing, (next.Y - point.Y) / outgoing);
        var theta = Math.Acos(Math.Max(-1, Math.Min(1, u.X * v.X + u.Y * v.Y)));
        if (theta < 1e-6 || Math.PI - theta < 1e-6) return result;
        var trim = Math.Min(corner.Radius / Math.Tan(theta / 2),
            Math.Min(incoming / 2, outgoing / 2));
        var entry = new Vec2(point.X + u.X * trim, point.Y + u.Y * trim);
        var exit = new Vec2(point.X + v.X * trim, point.Y + v.Y * trim);
        result = result with { Entry = entry, Exit = exit };
        if (corner.Rounding == CornerRounding.Bevel)
        {
            result = result with { Corner = new CenterlineCommand[] { new CenterlineCommand.Line(entry, exit) } };
        }
        else if (corner.Rounding == CornerRounding.BSpline)
        {
            result = result with
            {
                Corner = new CenterlineCommand[]
                {
                    new CenterlineCommand.SplineControls(
                        new[] { entry, point.Pos, point.Pos, exit }, false),
                },
            };
        }
        else
        {
            var radius = trim * Math.Tan(theta / 2);
            var bisectorLength = Math.Sqrt(Math.Pow(u.X + v.X, 2) + Math.Pow(u.Y + v.Y, 2));
            var centerDistance = radius / Math.Sin(theta / 2);
            var center = new Vec2(
                point.X + (u.X + v.X) / bisectorLength * centerDistance,
                point.Y + (u.Y + v.Y) / bisectorLength * centerDistance);
            var startAngle = Math.Atan2(entry.Y - center.Y, entry.X - center.X);
            var direction = (-u.X * v.Y + u.Y * v.X) > 0 ? 1 : -1;
            var sweep = direction * (Math.PI - theta);
            var count = (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2));
            var cornerCommands = new List<CenterlineCommand>();
            for (var i = 0; i < count; i++)
            {
                var a = startAngle + sweep * i / count;
                var b = startAngle + sweep * (i + 1) / count;
                var handle = 4.0 / 3 * Math.Tan((b - a) / 4) * radius;
                var from = i == 0 ? entry : new Vec2(
                    center.X + radius * Math.Cos(a), center.Y + radius * Math.Sin(a));
                var to = i == count - 1 ? exit : new Vec2(
                    center.X + radius * Math.Cos(b), center.Y + radius * Math.Sin(b));
                cornerCommands.Add(new CenterlineCommand.Cubic(
                    from,
                    new Vec2(from.X - handle * Math.Sin(a), from.Y + handle * Math.Cos(a)),
                    new Vec2(to.X + handle * Math.Sin(b), to.Y - handle * Math.Cos(b)),
                    to));
            }
            result = result with { Corner = cornerCommands };
        }
        return result;
    }

    private static List<CenterlineCommand> SegmentsToCubics(IReadOnlyList<BezierSegment> segments)
    {
        var output = new List<CenterlineCommand>();
        for (var i = 0; i + 1 < segments.Count; i++)
        {
            var a = segments[i];
            var b = segments[i + 1];
            output.Add(new CenterlineCommand.Cubic(
                a.Point,
                new Vec2(a.Point.X + a.HandleOut.X, a.Point.Y + a.HandleOut.Y),
                new Vec2(b.Point.X + b.HandleIn.X, b.Point.Y + b.HandleIn.Y),
                b.Point));
        }
        return output;
    }

    // Unit normal to the left of travel (screen space, y down).
    private static Vec2 LeftNormal(Vec2 from, Vec2 to)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (!(len > 1e-9)) return new Vec2(0, -1);
        return new Vec2(dy / len, -dx / len);
    }

    // Quadratic through `through` (at its parametric midpoint), as an
    // exact cubic.
    private static CenterlineCommand QuadThroughCubic(Vec2 from, Vec2 to, Vec2 through)
    {
        var q = new Vec2(
            2 * through.X - (from.X + to.X) / 2,
            2 * through.Y - (from.Y + to.Y) / 2);
        return new CenterlineCommand.Cubic(
            from,
            new Vec2(from.X + 2.0 / 3 * (q.X - from.X), from.Y + 2.0 / 3 * (q.Y - from.Y)),
            new Vec2(to.X + 2.0 / 3 * (q.X - to.X), to.Y + 2.0 / 3 * (q.Y - to.Y)),
            to);
    }

    private static double Clamp01(double v) => Math.Min(1, Math.Max(0, v));

    // A bowed segment, resolved from the full BowedParams record (an
    // absent record uses SessionDefaults' legacy counterpart,
    // LegacyDefaults — NG's BOWED_DEFAULTS vs DEFAULT_BOWED_PARAMS
    // distinction: expansion falls back to BowedParams.LegacyDefaults
    // in NG's bowedCommands via `outgoing?.bow ?? BOWED_DEFAULTS`;
    // NG's BOWED_DEFAULTS is the 25% session base. This port follows
    // the code: the fallback is NG's BOWED_DEFAULTS (25%). See the
    // test-suite note in EngineTests for the fixture that pins this.)
    private static List<CenterlineCommand> BowedCommands(
        Vec2 from, Vec2 to, SegmentParams? outgoing)
    {
        var bow = outgoing?.Bow ?? BowedParams.SessionDefaults;
        var len = Vec2.Distance(from, to);
        if (!(len > 1e-9))
            return new List<CenterlineCommand> { new CenterlineCommand.Line(from, to) };
        var amount = bow.AmplitudeIsPercent ? bow.Amplitude / 100 * len : bow.Amplitude;
        var side = bow.Facing == 'A' ? 1 : -1;
        var normal = LeftNormal(from, to);
        Vec2 PeakAt(double t) => new(
            from.X + (to.X - from.X) * t + normal.X * amount * side,
            from.Y + (to.Y - from.Y) * t + normal.Y * amount * side);
        var t = Clamp01(bow.PeakLocation * bow.PeakLocationMultiplier);
        if (bow.IsArc)
        {
            var arc = SimpleGeometry.ArcThroughPoints(from, PeakAt(t), to);
            if (arc is null)
            {
                var peak = PeakAt(t);
                return new List<CenterlineCommand>
                {
                    new CenterlineCommand.Line(from, peak),
                    new CenterlineCommand.Line(peak, to),
                };
            }
            return SegmentsToCubics(SimpleGeometry.ArcSegments(arc));
        }
        var dual = bow.DualDistance > 0;
        var t1 = dual ? Clamp01(t - bow.DualDistance / 2) : t;
        var t2 = dual ? Clamp01(t + bow.DualDistance / 2) : t;
        var apexRepeats = bow.CorneredApex == CorneredApex.Rounded ? 2
            : bow.CorneredApex == CorneredApex.Hard ? 3 : 1;
        if (apexRepeats > 1)
        {
            // Peak(s) as repeated spline controls: the quadratic control
            // of each peak, repeated, pulls the spline's apex toward it.
            static Vec2 ControlOf(Vec2 peak, Vec2 a, Vec2 b) => new(
                2 * peak.X - (a.X + b.X) / 2, 2 * peak.Y - (a.Y + b.Y) / 2);
            var controls = new List<Vec2> { from };
            var peaks = dual && t2 - t1 > 1e-6
                ? new[] { PeakAt(t1), PeakAt(t2) }
                : new[] { PeakAt(t) };
            foreach (var peak in peaks)
            {
                var q = ControlOf(peak, from, to);
                for (var i = 0; i < apexRepeats; i++) controls.Add(q);
            }
            controls.Add(to);
            return new List<CenterlineCommand>
            {
                new CenterlineCommand.SplineControls(controls, false),
            };
        }
        if (dual && t2 - t1 > 1e-6)
        {
            var p1 = PeakAt(t1);
            var p2 = PeakAt(t2);
            var saddle = new Vec2((p1.X + p2.X) / 2, (p1.Y + p2.Y) / 2);
            return new List<CenterlineCommand>
            {
                QuadThroughCubic(from, saddle, p1),
                QuadThroughCubic(saddle, to, p2),
            };
        }
        return new List<CenterlineCommand> { QuadThroughCubic(from, to, PeakAt(t)) };
    }

    // An 'arc' outgoing segment with no through point: the semicircle
    // on the chord, bulging left of travel (radius = half the chord is
    // the stored geometry's own truth).
    private static List<CenterlineCommand> ArcChordCubics(Vec2 from, Vec2 to)
    {
        var len = Vec2.Distance(from, to);
        if (!(len > 1e-9))
            return new List<CenterlineCommand> { new CenterlineCommand.Line(from, to) };
        var normal = LeftNormal(from, to);
        var through = new Vec2(
            (from.X + to.X) / 2 + normal.X * (len / 2),
            (from.Y + to.Y) / 2 + normal.Y * (len / 2));
        var arc = SimpleGeometry.ArcThroughPoints(from, through, to);
        if (arc is null)
            return new List<CenterlineCommand> { new CenterlineCommand.Line(from, to) };
        return SegmentsToCubics(SimpleGeometry.ArcSegments(arc));
    }

    // Bow peak positions for a bowed segment, following FM's BowedInfo
    // math: peak base = corner + f x (next - corner) with f =
    // peakLocation x multiplier; dual peaks sit at f +/- dualDistance/2
    // along the chord; each peak offsets along the chord normal (facing
    // A = -90 deg). Cornered apexes repeat the peak: 2 copies total
    // when rounded, 3 when hard, including the original. A degenerate
    // chord emits just the peak. Kept as the exported peak-math helper
    // (unit-tested); the expansion walk resolves peaks through
    // BowedCommands instead.
    public static List<Vec2> BowPeakPoints(Vec2 from, Vec2 to, BowedParams bow)
    {
        if (!from.IsFinite || !to.IsFinite)
            throw new ArgumentException("Invalid bowed chord");
        var chord = Vec2.Distance(from, to);
        Vec2 At(double f) => new(from.X + f * (to.X - from.X), from.Y + f * (to.Y - from.Y));
        static void Push(List<Vec2> output, Vec2 peak, BowedParams b)
        {
            output.Add(peak);
            if (b.CorneredApex == CorneredApex.Rounded) output.Add(peak);
            else if (b.CorneredApex == CorneredApex.Hard) { output.Add(peak); output.Add(peak); }
        }
        if (chord <= 1e-9) return new List<Vec2> { from };
        var angle = Math.Atan2(to.Y - from.Y, to.X - from.X) +
                    (bow.Facing == 'A' ? -Math.PI / 2 : Math.PI / 2);
        var travel = bow.AmplitudeIsPercent ? bow.Amplitude / 100 * chord : bow.Amplitude;
        Vec2 Offset(Vec2 basePoint) => new(
            basePoint.X + travel * Math.Cos(angle),
            basePoint.Y + travel * Math.Sin(angle));
        var f = bow.PeakLocation * bow.PeakLocationMultiplier;
        var output = new List<Vec2>();
        if (bow.DualDistance == 0)
        {
            Push(output, Offset(At(f)), bow);
            return output;
        }
        Push(output, Offset(At(f - bow.DualDistance / 2)), bow);
        Push(output, Offset(At(f + bow.DualDistance / 2)), bow);
        return output;
    }

    public static List<CenterlineCommand> ExpandCompositePoints(CompositePath path)
    {
        PathValidation.Validate(path);
        var points = path.Points;
        var n = points.Count;
        if (n < 2)
            return n == 1
                ? new List<CenterlineCommand>
                {
                    new CenterlineCommand.SplineControls(new[] { points[0].Pos }, false),
                }
                : new List<CenterlineCommand>();
        var vertices = points.Select((p, i) => MakeVertex(p,
            i > 0 ? points[i - 1] : path.Closed ? points[n - 1] : null,
            i + 1 < n ? points[i + 1] : path.Closed ? points[0] : null)).ToList();
        bool IsLine(int i)
        {
            var outgoing = points[i].Outgoing;
            if (outgoing is not null && outgoing.Kind != SegmentKind.Inherit)
                return outgoing.Kind == SegmentKind.Line;
            return points[i].Kind == PointKind.Line;
        }
        bool IsBowed(int i) => points[i].Outgoing?.Kind == SegmentKind.BowedLine ||
                               points[i].Kind == PointKind.BowedLine;
        bool IsArcChord(int i) => points[i].Outgoing?.Kind == SegmentKind.Arc;
        var hasSpecial = points.Where((_, i) => IsBowed(i) || IsArcChord(i) ||
            points[i].Kind is PointKind.ArcByThreeStart or PointKind.ArcByThreeEnd).Any();
        // Entire periodic spline: no artificial start/end clamp at the seam.
        if (path.Closed && !hasSpecial &&
            vertices.Select((v, i) => v.Corner.Count == 0 && !IsLine(i)).All(x => x))
        {
            return new List<CenterlineCommand>
            {
                new CenterlineCommand.SplineControls(
                    vertices.SelectMany(v => Enumerable.Range(0, v.Repeats)
                        .Select(_ => v.Exit)).ToList(), true),
            };
        }
        // Put a closed mixed path's seam at a true boundary so an
        // otherwise smooth run crossing vertex zero is not accidentally
        // split into clamped runs. The seam must also never land on a
        // three-point arc's through or end point (see NG source).
        bool SeamSafe(int i) => points[i].Kind is not (PointKind.ArcByThreeStart or PointKind.ArcByThreeEnd);
        var start = -1;
        if (path.Closed)
        {
            for (var i = 0; i < n && start < 0; i++)
                if ((vertices[i].Corner.Count > 0 || IsLine((i - 1 + n) % n)) && SeamSafe(i))
                    start = i;
            for (var i = 0; i < n && start < 0; i++)
                if (SeamSafe(i))
                    start = i;
        }
        else
        {
            start = 0;
        }
        var first = start < 0 ? 0 : start;
        var commands = new List<CenterlineCommand>();
        var controls = new List<Vec2>();
        void Append(Vertex v, Vec2 point)
        {
            for (var i = 0; i < v.Repeats; i++) controls.Add(point);
        }
        void Flush()
        {
            if (controls.Count > 1)
                commands.Add(new CenterlineCommand.SplineControls(
                    new List<Vec2>(controls), false));
            controls = new List<Vec2>();
        }
        Append(vertices[first], vertices[first].Exit);
        var totalSteps = path.Closed ? n : n - 1;
        var step = 0;
        while (step < totalSteps)
        {
            var i = (first + step) % n;
            var j = (i + 1) % n;
            var a = vertices[i];
            var b = vertices[j];
            // Three-point arc: points[j] is the through point
            // (arcByThreeStart), points[k] the end (arcByThreeEnd); the
            // arc replaces both segments a->j and j->k.
            var k = (j + 1) % n;
            if (points[j].Kind == PointKind.ArcByThreeStart &&
                points[k].Kind == PointKind.ArcByThreeEnd && step + 2 <= totalSteps)
            {
                Flush();
                var through = points[j].Pos;
                var endVertex = vertices[k];
                var arc = SimpleGeometry.ArcThroughPoints(a.Exit, through, endVertex.Entry);
                if (arc is not null)
                    commands.AddRange(SegmentsToCubics(SimpleGeometry.ArcSegments(arc)));
                else
                {
                    commands.Add(new CenterlineCommand.Line(a.Exit, through));
                    commands.Add(new CenterlineCommand.Line(through, endVertex.Entry));
                }
                Append(endVertex, endVertex.Entry);
                if (endVertex.Corner.Count > 0)
                {
                    Flush();
                    commands.AddRange(endVertex.Corner);
                    Append(endVertex, endVertex.Exit);
                }
                step += 2;
                continue;
            }
            if (IsBowed(i))
            {
                Flush();
                commands.AddRange(BowedCommands(a.Exit, b.Entry, points[i].Outgoing));
                Append(b, b.Entry);
            }
            else if (IsArcChord(i))
            {
                Flush();
                commands.AddRange(ArcChordCubics(a.Exit, b.Entry));
                Append(b, b.Entry);
            }
            else if (IsLine(i))
            {
                Flush();
                commands.Add(new CenterlineCommand.Line(a.Exit, b.Entry));
                Append(b, b.Entry);
            }
            else
            {
                Append(b, b.Entry);
            }
            if (b.Corner.Count > 0)
            {
                Flush();
                commands.AddRange(b.Corner);
                Append(b, b.Exit);
            }
            step += 1;
        }
        Flush();
        return commands;
    }

    // Resolve a composite path to its sampled centreline polyline (NG's
    // resolveCompositePath returns a ResolvedPath of zero-handle
    // segments over the same samples; the samples are the geometry, so
    // this port returns them directly).
    public static List<Vec2> ResolveCompositePath(CompositePath path, SamplingOptions? options = null)
    {
        var samples = new List<Vec2>();
        foreach (var command in ExpandCompositePoints(path))
        {
            List<Vec2> points = command switch
            {
                CenterlineCommand.Line line => new List<Vec2> { line.From, line.To },
                CenterlineCommand.Cubic cubic => SplineInterpolation.SampleCubic(
                    cubic.From, cubic.Control1, cubic.Control2, cubic.To, options),
                CenterlineCommand.BowedControls bowed => SplineInterpolation.SampleBSpline(
                    bowed.Points, false, options),
                CenterlineCommand.Arc arc => SplineInterpolation.SampleCircleThrough3(
                    arc.From, arc.Through, arc.To, options),
                CenterlineCommand.SplineControls spline => SplineInterpolation.SampleBSpline(
                    spline.Points, spline.Closed, options),
                _ => new List<Vec2>(),
            };
            foreach (var p in points)
                SplineInterpolation.AppendDistinct(samples, p);
        }
        if (path.Closed && samples.Count > 1 &&
            Vec2.Distance(samples[0], samples[^1]) <= 1e-9)
            samples.RemoveAt(samples.Count - 1);
        return samples;
    }
}
