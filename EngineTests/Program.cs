using FloatingMarkerWindows.Engine;
using SkiaSharp;

// Engine tests translated from NibGlider's tests/composite-path.test.mjs
// (the geometry-substrate blocks: splineInterpolation,
// compositeExpansion, bowPeakPoints, three-point arcs, closed seams).
// The .mjs file's remaining blocks test NibGlider's own engine,
// drawing session, keymap and Paper.js integration — not the substrate
// — and are not translated. Same inputs, same expected geometry, float
// tolerance 1e-9 unless the original used a looser bound.
//
// Three TipSweep tests are new (the sweep is FM behaviour, not NG).

var passed = 0;
var failed = 0;
var failures = new List<string>();

void Check(string name, Action body)
{
    try
    {
        body();
        passed++;
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failed++;
        failures.Add($"{name}: {ex.Message}");
        Console.WriteLine($"FAIL {name}: {ex.Message}");
    }
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Near(double actual, double expected, double tol, string what) =>
    Assert(Math.Abs(actual - expected) <= tol, $"{what}: {actual} != {expected} (tol {tol})");

static void NearPoint(Vec2 actual, Vec2 expected, double tol, string what) =>
    Assert(Vec2.Distance(actual, expected) <= tol,
        $"{what}: ({actual.X},{actual.Y}) != ({expected.X},{expected.Y}) (tol {tol})");

static PathPoint Pt(string id, double x, double y, PointKind kind = PointKind.BSpline,
    SegmentKind? outgoing = null, CornerParams? corner = null, BowedParams? bow = null) => new()
{
    Id = id, X = x, Y = y, Kind = kind,
    Corner = corner,
    Outgoing = outgoing is null && bow is null ? null
        : new SegmentParams(outgoing ?? SegmentKind.Inherit, bow),
};

static CompositePath PathOf(bool closed, params PathPoint[] points)
{
    var path = new CompositePath { Id = "fixture", Closed = closed };
    path.Points.AddRange(points);
    return path;
}

static void Distinct(IReadOnlyList<Vec2> points, bool closed)
{
    for (var i = 1; i < points.Count; i++)
        Assert(Vec2.Distance(points[i - 1], points[i]) > 1e-9, "consecutive samples distinct");
    if (closed && points.Count > 1)
        Assert(Vec2.Distance(points[0], points[^1]) > 1e-9, "no duplicated seam sample");
    Assert(points.All(p => p.IsFinite), "all samples finite");
}

// ---- splineInterpolation ----

Check("clamped splines interpolate endpoints, preserve repeated-control cusps, adapt density", () =>
{
    var controls = new[]
    {
        new Vec2(0, 0), new Vec2(100, 0), new Vec2(100, 0), new Vec2(100, 0), new Vec2(100, 100),
    };
    var samples = SplineInterpolation.SampleBSpline(controls);
    Assert(samples[0] == controls[0], "first sample is first control");
    Assert(samples[^1] == controls[^1], "last sample is last control");
    var corner = samples.FindIndex(p => Vec2.Distance(p, controls[1]) < 1e-9);
    Assert(corner > 0 && corner < samples.Count - 1, "cusp sample exists mid-run");
    Near(samples[corner - 1].Y, 0, 1e-9, "sample before cusp on the incoming leg");
    Near(samples[corner + 1].X, 100, 1e-9, "sample after cusp on the outgoing leg");
    var smooth = new[] { new Vec2(0, 0), new Vec2(0, 100), new Vec2(100, -100), new Vec2(100, 0) };
    var coarse = SplineInterpolation.SampleBSpline(smooth, false, new SamplingOptions(Tolerance: 2));
    var fine = SplineInterpolation.SampleBSpline(smooth, false, new SamplingOptions(Tolerance: 0.1));
    Assert(fine.Count > coarse.Count, "finer tolerance samples more densely");
    var threw = false;
    try { SplineInterpolation.SampleBSpline(smooth, false, new SamplingOptions(Tolerance: 0)); }
    catch (ArgumentException) { threw = true; }
    Assert(threw, "zero tolerance throws");
});

// ---- compositeExpansion ----

Check("expansion uses one spline control, three hard controls, two radius-free rounded controls", () =>
{
    var source = PathOf(false,
        Pt("a", 0, 0), Pt("b", 100, 0, PointKind.HardCorner), Pt("c", 100, 100, PointKind.RoundedCorner));
    var commands = CompositeExpansion.ExpandCompositePoints(source);
    var spline = (CenterlineCommand.SplineControls)commands[0];
    var controls = spline.Points;
    Assert(controls.Count(p => p.X == 0 && p.Y == 0) == 1, "one control at a");
    Assert(controls.Count(p => p.X == 100 && p.Y == 0) == 3, "three controls at hard corner");
    Assert(controls.Count(p => p.X == 100 && p.Y == 100) == 2, "two controls at rounded corner");
    Assert(source.Points.Count == 3 && source.Points[1].Kind == PointKind.HardCorner,
        "input not mutated");
});

Check("explicit lines stay exact; closed sharp paths have no redundant seam", () =>
{
    var source = PathOf(true,
        Pt("a", 0, 0, PointKind.HardCorner, SegmentKind.Line),
        Pt("b", 100, 0, PointKind.HardCorner, SegmentKind.Line),
        Pt("c", 100, 100, PointKind.HardCorner, SegmentKind.Line));
    var geometry = CompositeExpansion.ResolveCompositePath(source);
    Assert(geometry.Count == 3, $"exactly 3 samples (got {geometry.Count})");
    Assert(geometry[0] == new Vec2(0, 0) && geometry[1] == new Vec2(100, 0) &&
           geometry[2] == new Vec2(100, 100), "samples are the corners, in order");
    Distinct(geometry, true);
});

Check("rounded radius produces tangent arc endpoints, clamps long trims, supports bevel/B-spline", () =>
{
    foreach (var rounding in new[] { CornerRounding.Arc, CornerRounding.Bevel, CornerRounding.BSpline })
    {
        var corner = new CornerParams(rounding, 12);
        var source = PathOf(false,
            Pt("a", 0, 0, PointKind.HardCorner, SegmentKind.Line),
            Pt("b", 100, 0, PointKind.RoundedCorner, SegmentKind.Line, corner),
            Pt("c", 100, 100, PointKind.HardCorner, SegmentKind.Line));
        var points = CompositeExpansion.ResolveCompositePath(source, new SamplingOptions(Tolerance: 0.1));
        Assert(points.Any(p => Vec2.Distance(p, new Vec2(88, 0)) < 1e-8),
            $"{rounding}: entry trim point (88,0) sampled");
        Assert(points.Any(p => Vec2.Distance(p, new Vec2(100, 12)) < 1e-8),
            $"{rounding}: exit trim point (100,12) sampled");
        Assert(corner.Radius == 12, "corner record not mutated");
        Distinct(points, false);
        var clamped = PathOf(false,
            Pt("a", 0, 0, PointKind.HardCorner, SegmentKind.Line),
            Pt("b", 100, 0, PointKind.RoundedCorner, SegmentKind.Line,
                new CornerParams(rounding, 1000)),
            Pt("c", 100, 100, PointKind.HardCorner, SegmentKind.Line));
        var commands = CompositeExpansion.ExpandCompositePoints(clamped);
        Assert(commands.OfType<CenterlineCommand.Line>()
                .Any(c => Vec2.Distance(c.To, new Vec2(50, 0)) < 1e-8),
            $"{rounding}: oversized radius trims clamp to half the leg");
    }
});

Check("periodic curves close smoothly; coincident input produces finite distinct output", () =>
{
    var source = PathOf(true,
        Pt("a", 0, 0), Pt("b", 100, 0), Pt("c", 100, 100), Pt("d", 0, 100));
    var first = CompositeExpansion.ExpandCompositePoints(source)[0];
    Assert(first is CenterlineCommand.SplineControls { Closed: true },
        "whole closed path is one periodic spline command");
    var geometry = CompositeExpansion.ResolveCompositePath(source, new SamplingOptions(Tolerance: 0.05));
    Assert(geometry.Count > 8, "periodic curve sampled densely");
    Distinct(geometry, true);
    var samples = SplineInterpolation.SampleBSpline(
        Enumerable.Range(0, 6).Select(_ => new Vec2(10, 20)).ToList());
    Assert(samples.Count == 1 && samples[0] == new Vec2(10, 20),
        "coincident controls collapse to the single point");
});

// ---- bowed segments ----

static PathPoint BowedPoint(string id, double x, double y, PointKind corner, BowedParams bow) =>
    Pt(id, x, y, corner, SegmentKind.BowedLine, null, bow);

Check("bowed peaks offset to the facing side and flip with facing", () =>
{
    var peakA = CompositeExpansion.BowPeakPoints(new Vec2(0, 0), new Vec2(100, 0),
        BowedParams.LegacyDefaults with { Facing = 'A' });
    var peakB = CompositeExpansion.BowPeakPoints(new Vec2(0, 0), new Vec2(100, 0),
        BowedParams.LegacyDefaults with { Facing = 'B' });
    Assert(peakA.Count == 1, "one peak");
    Assert(peakA[0] == new Vec2(50, -10), "facing A peak at (50,-10)");
    Assert(peakB[0] == new Vec2(50, 10), "facing B peak at (50,10)");
    foreach (var facing in new[] { 'A', 'B' })
    {
        var source = PathOf(false,
            BowedPoint("p1", 0, 0, PointKind.HardCorner,
                BowedParams.LegacyDefaults with { Facing = facing }),
            Pt("p2", 100, 0));
        var geometry = CompositeExpansion.ResolveCompositePath(source);
        var extreme = facing == 'A' ? geometry.Min(p => p.Y) : geometry.Max(p => p.Y);
        Assert(Math.Abs(extreme) > 3, $"facing {facing} bows off the chord");
        Assert(Math.Abs(Math.Abs(extreme) - 10) < 1, $"facing {facing} peaks near 10pt");
        Distinct(geometry, false);
    }
});

Check("bowed amplitude honors percent versus absolute units", () =>
{
    var percent = CompositeExpansion.BowPeakPoints(new Vec2(0, 0), new Vec2(200, 0),
        BowedParams.LegacyDefaults with { Amplitude = 10 });
    var absolute = CompositeExpansion.BowPeakPoints(new Vec2(0, 0), new Vec2(200, 0),
        BowedParams.LegacyDefaults with { Amplitude = 10, AmplitudeIsPercent = false });
    Near(Math.Abs(percent[0].Y), 20, 1e-9, "10% of a 200 chord");
    Near(Math.Abs(absolute[0].Y), 10, 1e-9, "10pt absolute");
    var shifted = CompositeExpansion.BowPeakPoints(new Vec2(0, 0), new Vec2(100, 0),
        BowedParams.LegacyDefaults with { PeakLocation = 0.25, PeakLocationMultiplier = 2 });
    Assert(shifted[0] == new Vec2(50, -10), "peak base tracks peakLocation x multiplier");
});

Check("dual peaks straddle and cornered apexes repeat the peak", () =>
{
    var from = new Vec2(0, 0);
    var to = new Vec2(100, 0);
    var dual = BowedParams.LegacyDefaults with { DualDistance = 0.4 };
    Assert(CompositeExpansion.BowPeakPoints(from, to, dual).Count == 2, "dual = 2 peaks");
    Assert(CompositeExpansion.BowPeakPoints(from, to,
        dual with { CorneredApex = CorneredApex.Rounded }).Count == 4, "dual rounded = 4");
    Assert(CompositeExpansion.BowPeakPoints(from, to,
        dual with { CorneredApex = CorneredApex.Hard }).Count == 6, "dual hard = 6");
    Assert(CompositeExpansion.BowPeakPoints(from, to,
        BowedParams.LegacyDefaults with { CorneredApex = CorneredApex.Hard }).Count == 3,
        "single hard = 3");
    var peaks = CompositeExpansion.BowPeakPoints(from, to, dual);
    Assert(peaks[0].X < 50 && peaks[1].X > 50, "peaks straddle the midpoint");
    Near(peaks[0].X + peaks[1].X, 100, 1e-9, "peaks symmetric");
    Near(peaks[0].Y, peaks[1].Y, 1e-9, "peaks level");
    var source = PathOf(false,
        BowedPoint("p1", 0, 0, PointKind.HardCorner, dual), Pt("p2", 100, 0));
    var cubics = CompositeExpansion.ExpandCompositePoints(source)
        .OfType<CenterlineCommand.Cubic>().ToList();
    Assert(cubics.Count == 2, "dual bow resolves as two cubics");
    Assert(cubics[0].From == new Vec2(0, 0), "first cubic opens at the start");
    Assert(cubics[1].To == new Vec2(100, 0), "second cubic ends at the end");
    var geometry = CompositeExpansion.ResolveCompositePath(source);
    Distinct(geometry, false);
    var low = geometry.Min(p => p.Y);
    Assert(low < -9 && low > -13, $"dual saddle depth bounded (got {low})");
});

// ---- three-point arcs ----

Check("three-point arcs stay on their circle; collinear triples fall back to a line", () =>
{
    var arc = SplineInterpolation.SampleCircleThrough3(
        new Vec2(0, 0), new Vec2(1, 1), new Vec2(2, 0));
    Assert(arc.Count > 2, "arc sampled");
    foreach (var p in arc)
        Assert(Math.Abs(Math.Sqrt(Math.Pow(p.X - 1, 2) + Math.Pow(p.Y, 2)) - 1) < 0.3,
            $"on circle: {p.X},{p.Y}");
    Assert(arc[0] == new Vec2(0, 0), "arc starts exact");
    Assert(arc[^1] == new Vec2(2, 0), "arc ends exact");
    var flat = SplineInterpolation.SampleCircleThrough3(
        new Vec2(0, 0), new Vec2(50, 0), new Vec2(100, 0));
    Assert(flat.All(p => Math.Abs(p.Y) < 1e-6), "collinear triple stays on the chord");
    Assert(flat.All(p => p.IsFinite), "collinear triple finite");
    // Arc pair inside a path: circle through (0,0), (100,0), (200,100):
    // center (50,150).
    var source = PathOf(false,
        Pt("p1", 0, 0, PointKind.HardCorner),
        Pt("p2", 100, 0, PointKind.ArcByThreeStart, SegmentKind.Arc),
        Pt("p3", 200, 100, PointKind.ArcByThreeEnd, SegmentKind.Line),
        Pt("p4", 300, 100, PointKind.HardCorner, SegmentKind.Line));
    var commands = CompositeExpansion.ExpandCompositePoints(source);
    var arcCubics = commands.OfType<CenterlineCommand.Cubic>().ToList();
    Assert(arcCubics.Count > 0, "the arc resolves as cubics");
    NearPoint(arcCubics[0].From, new Vec2(0, 0), 1e-9, "the arc opens at the anchor");
    var radius = Math.Sqrt(50 * 50 + 150 * 150);
    var geometry = CompositeExpansion.ResolveCompositePath(source);
    Distinct(geometry, false);
    Assert(geometry[0] == new Vec2(0, 0), "geometry starts at the anchor");
    foreach (var p in geometry)
    {
        if (p.X <= 200)
            Assert(Math.Abs(Vec2.Distance(p, new Vec2(50, 150)) - radius) < 1,
                $"on the hand-derived circle: {p.X},{p.Y}");
    }
});

Check("arc-mode bows resolve onto their circle", () =>
{
    var source = PathOf(false,
        BowedPoint("p1", 0, 0, PointKind.HardCorner,
            BowedParams.LegacyDefaults with { IsArc = true }),
        Pt("p2", 100, 0));
    var commands = CompositeExpansion.ExpandCompositePoints(source);
    Assert(commands.OfType<CenterlineCommand.Cubic>().Any(), "arc-mode bow resolves as cubics");
    // Hand-derived circle for (0,0), (50,-10), (100,0): center (50,120), R 130.
    var geometry = CompositeExpansion.ResolveCompositePath(source);
    Distinct(geometry, false);
    foreach (var p in geometry)
        Assert(Math.Abs(Vec2.Distance(p, new Vec2(50, 120)) - 130) < 1,
            $"on circle: {p.X},{p.Y}");
});

Check("degenerate bowed chords and unfinished arcs stay finite", () =>
{
    var peaks = CompositeExpansion.BowPeakPoints(new Vec2(5, 5), new Vec2(5, 5),
        BowedParams.LegacyDefaults);
    Assert(peaks.Count == 1 && peaks[0] == new Vec2(5, 5), "degenerate chord emits its point");
    var coincident = PathOf(false,
        BowedPoint("p1", 5, 5, PointKind.HardCorner, BowedParams.LegacyDefaults),
        Pt("p2", 5, 5));
    CompositeExpansion.ResolveCompositePath(coincident); // must not throw
    var threw = false;
    try
    {
        CompositeExpansion.ResolveCompositePath(PathOf(false,
            Pt("p1", 0, 0, PointKind.HardCorner),
            Pt("p2", 60, 0, PointKind.ArcByThreeStart, SegmentKind.Arc)));
    }
    catch (ArgumentException) { threw = true; }
    Assert(threw, "an unpaired arc start never validates");
});

Check("bowed and arc segments work across closed seams and keep target trims", () =>
{
    var seam = PathOf(true,
        Pt("p1", 0, 0, PointKind.RoundedCorner, SegmentKind.BSpline,
            new CornerParams(CornerRounding.Arc, 10)),
        Pt("p2", 100, 0, PointKind.HardCorner),
        BowedPoint("p3", 100, 100, PointKind.HardCorner,
            BowedParams.LegacyDefaults with
            {
                Facing = 'B', Amplitude = 20, AmplitudeIsPercent = false,
            }));
    var seamCubics = CompositeExpansion.ExpandCompositePoints(seam)
        .OfType<CenterlineCommand.Cubic>().ToList();
    Assert(seamCubics.Count > 0, "the seam bow resolves as cubics");
    var seamTo = seamCubics[0].To;
    Assert(Vec2.Distance(seamTo, new Vec2(0, 0)) > 1e-6, "seam lands on the post-trim entry");
    Assert(Vec2.Distance(seamTo, new Vec2(0, 0)) < 150, "post-trim entry is near the corner");
    var closedBow = CompositeExpansion.ResolveCompositePath(seam);
    Distinct(closedBow, true);

    var seamArc = PathOf(true,
        Pt("p1", 0, 100, PointKind.ArcByThreeEnd, SegmentKind.Line),
        Pt("p2", 0, 0, PointKind.HardCorner),
        Pt("p3", 100, 0, PointKind.HardCorner),
        Pt("p4", 100, 100, PointKind.ArcByThreeStart, SegmentKind.Arc));
    var seamArcCubics = CompositeExpansion.ExpandCompositePoints(seamArc)
        .OfType<CenterlineCommand.Cubic>().ToList();
    Assert(seamArcCubics.Count > 0, "the seam arc resolves as cubics");
    NearPoint(seamArcCubics[^1].To, new Vec2(0, 100), 1e-9, "the seam arc closes at its end");
    var closedArc = CompositeExpansion.ResolveCompositePath(seamArc);
    Distinct(closedArc, true);

    var lineIntoArc = PathOf(true,
        Pt("p1", 0, 0, PointKind.HardCorner, SegmentKind.Line),
        Pt("p2", 100, 0, PointKind.ArcByThreeStart, SegmentKind.Arc),
        Pt("p3", 100, 100, PointKind.ArcByThreeEnd, SegmentKind.Line),
        Pt("p4", 0, 100));
    Assert(CompositeExpansion.ExpandCompositePoints(lineIntoArc)
        .OfType<CenterlineCommand.Cubic>().Any(), "an arc triple at the seam resolves");
    Distinct(CompositeExpansion.ResolveCompositePath(lineIntoArc), true);
});

// ---- TipSweep (new; FM behaviour, not NG) ----

Check("distance resampling walks arc length and keeps endpoints", () =>
{
    var spine = new List<Vec2> { new(0, 0), new(100, 0), new(100, 100) };
    var resampled = TipSweep.ResampleByDistance(spine, 30);
    Assert(resampled[0] == new Vec2(0, 0), "starts at the start");
    Assert(resampled[^1] == new Vec2(100, 100), "ends at the end");
    Assert(resampled.Contains(new Vec2(90, 0)) && resampled.Contains(new Vec2(100, 20)),
        "steps land at 30-unit arc-length intervals around the corner");
    Assert(resampled.Count == 8,
        $"0,30,60,90 along the first leg, 120,150,180 along the second, plus the end (got {resampled.Count})");
});

Check("rectangle tip sweep outlines the swept band", () =>
{
    var samples = new List<StrokeSample>();
    for (var x = 0.0; x <= 100; x += 10)
        samples.Add(new StrokeSample(new Vec2(x, 0), 20, 10, 0, TipShape.Rectangle));
    var outline = TipSweep.BuildOutline(samples);
    Assert(!outline.IsEmpty, "outline built");
    var bounds = outline.Bounds;
    Near(bounds.Left, -10, 0.6, "left edge at first tip's left");
    Near(bounds.Right, 110, 0.6, "right edge at last tip's right");
    Near(bounds.Top, -5, 0.6, "top edge at tip half-height");
    Near(bounds.Bottom, 5, 0.6, "bottom edge at tip half-height");
    Assert(TipSweep.ToSvgPathData(outline).StartsWith("M"), "outline serializes to path data");
});

Check("a single sample is a dab: the tip's own outline", () =>
{
    var outline = TipSweep.BuildOutline(new List<StrokeSample>
    {
        new(new Vec2(50, 50), 40, 20, 0, TipShape.Ellipse),
    });
    var bounds = outline.Bounds;
    Near(bounds.Width, 40, 1.5, "dab width is the tip width");
    Near(bounds.Height, 20, 1.5, "dab height is the tip height");
    Near(bounds.MidX, 50, 0.6, "dab centred on the point");
});

Check("closed rectangle sweep covers the closing edge (seam regression)", () =>
{
    // Pass 13 seam fix. The shape-tool rectangle's record: four
    // hard corners, line segments, closed. The resolved spine is
    // the four corners as an OPEN polyline (ResolveCompositePath
    // strips the sample duplicating the first point), and
    // BrushSamples resamples that polyline — so the sweep itself
    // must join last-to-first, or the closing edge carries no
    // stamps and renders with a gap. (DocStroke.BrushSamples feeds
    // BuildOutline exactly this way: resampled spine, per-sample
    // tip properties.)
    var path = PathOf(true,
        Pt("a", 40, 200, PointKind.HardCorner, SegmentKind.Line),
        Pt("b", 220, 200, PointKind.HardCorner, SegmentKind.Line),
        Pt("c", 220, 310, PointKind.HardCorner, SegmentKind.Line),
        Pt("d", 40, 310, PointKind.HardCorner, SegmentKind.Line));
    var spine = CompositeExpansion.ResolveCompositePath(path);
    var samples = TipSweep.ResampleByDistance(spine, 2.5)
        .Select(p => new StrokeSample(p, 5, 1, 0, TipShape.Rectangle)).ToList();
    static bool Covers(SKPath outline, double x, double y)
    {
        using var probe = new SKPath();
        probe.AddRect(new SKRect((float)(x - 0.75), (float)(y - 0.75),
            (float)(x + 0.75), (float)(y + 0.75)));
        using var hit = new SKPath();
        return outline.Op(probe, SKPathOp.Intersect, hit) && !hit.IsEmpty;
    }
    var closedOutline = TipSweep.BuildOutline(samples, closed: true);
    foreach (var y in new[] { 227.5, 255.0, 282.5 })
        Assert(Covers(closedOutline, 40, y), $"closing edge covered at (40,{y})");
    Assert(Covers(closedOutline, 130, 200), "top edge covered at its midpoint");
    Assert(!Covers(closedOutline, 70, 255), "interior stays empty (outline, not fill)");
    var openOutline = TipSweep.BuildOutline(samples, closed: false);
    Assert(!Covers(openOutline, 40, 255),
        "control: without the closed join the closing edge gaps");
    // Rasterised, as the canvas draws it: the Op-based probes
    // above interpret the path geometrically and masked a real
    // raster bug — the union's inner contour winds the SAME way
    // as the outer, so under a Winding fill the closed ring's
    // hole paints solid. The outline's EvenOdd fill type is what
    // the rasteriser must see: band painted, hole empty.
    static bool Painted(SKPath outline, int x, int y)
    {
        using var bmp = new SKBitmap(260, 340);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false };
        canvas.DrawPath(outline, paint);
        canvas.Flush();
        return bmp.GetPixel(x, y) == SKColors.Black;
    }
    Assert(Painted(closedOutline, 40, 255), "raster: closing edge painted");
    Assert(Painted(closedOutline, 130, 200), "raster: top edge painted");
    Assert(!Painted(closedOutline, 130, 255),
        "raster: the ring's hole stays empty (EvenOdd fill)");
    Assert(!Painted(openOutline, 40, 255), "raster control: open outline gaps at the seam");
});

Check("closed sweep joins the last sample back to the first (seam regression)", () =>
{
    // The smooth-closed case at the sweep's own level: a uniform
    // ring of samples (what a closed spline's resampled spine
    // hands BuildOutline) — every consecutive pair is one step
    // apart, and the last-to-first pair is a step like any other.
    // Without the closed join that one step is the only gap in
    // the ring. (Deterministic by construction: 10-degree steps
    // on r=60 put the seam midpoint ~5.2 from the nearest stamp
    // centres, beyond the 3pt tip radius.)
    var samples = new List<StrokeSample>();
    for (var deg = 0; deg < 360; deg += 10)
    {
        var a = deg * Math.PI / 180;
        samples.Add(new StrokeSample(
            new Vec2(200 + 60 * Math.Cos(a), 200 + 60 * Math.Sin(a)),
            6, 6, 0, TipShape.Ellipse));
    }
    var seamMid = new Vec2(
        (samples[0].Location.X + samples[^1].Location.X) / 2,
        (samples[0].Location.Y + samples[^1].Location.Y) / 2);
    static bool Covers(SKPath outline, Vec2 p)
    {
        using var probe = new SKPath();
        probe.AddRect(new SKRect((float)(p.X - 0.75), (float)(p.Y - 0.75),
            (float)(p.X + 0.75), (float)(p.Y + 0.75)));
        using var hit = new SKPath();
        return outline.Op(probe, SKPathOp.Intersect, hit) && !hit.IsEmpty;
    }
    Assert(Covers(TipSweep.BuildOutline(samples, closed: true), seamMid),
        $"seam step midpoint covered ({seamMid.X:0.#},{seamMid.Y:0.#})");
    Assert(!Covers(TipSweep.BuildOutline(samples, closed: false), seamMid),
        "control: without the closed join the seam step gaps");
});

Check("arc deposit triple resolves on its circle and re-resolves after a point move", () =>
{
    // The fifth-pass deposit gesture builds exactly this record: a
    // hard-corner start (the previous point), an arcByThreeStart
    // (through), an arcByThreeEnd. Circle through (0,0), (50,40),
    // (100,0): centre (50,-11.25), radius 51.25 (hand-derived:
    // bisector x=50 meets 50(x-25)+40(y-20)=0 at y=-11.25).
    CompositePath GestureArc(double throughY) => PathOf(false,
        Pt("p1", 0, 0, PointKind.HardCorner),
        Pt("p2", 50, throughY, PointKind.ArcByThreeStart, SegmentKind.Arc),
        Pt("p3", 100, 0, PointKind.ArcByThreeEnd, SegmentKind.Line));
    var geometry = CompositeExpansion.ResolveCompositePath(GestureArc(40));
    Distinct(geometry, false);
    Assert(geometry[0] == new Vec2(0, 0), "arc starts at the start point");
    foreach (var p in geometry)
        Assert(Math.Abs(Vec2.Distance(p, new Vec2(50, -11.25)) - 51.25) < 1,
            $"on the gesture arc's circle: {p.X},{p.Y}");
    // Point editing moves the through point; the same record
    // re-resolves onto the mirrored circle (centre (50,11.25)).
    var moved = CompositeExpansion.ResolveCompositePath(GestureArc(-40));
    foreach (var p in moved)
        Assert(Math.Abs(Vec2.Distance(p, new Vec2(50, 11.25)) - 51.25) < 1,
            $"on the moved arc's circle: {p.X},{p.Y}");
});

Check("selection transform rotates clockwise in screen space about a pivot", () =>
{
    // Sixth pass: FM's rotate keys turn the selection clockwise for
    // the ' key. In y-down document space, (100,0) rotated +90 about
    // the origin points down: (0,100).
    NearPoint(SelectionTransform.Rotate(new Vec2(100, 0), new Vec2(0, 0), 90),
        new Vec2(0, 100), 1e-9, "quarter turn clockwise");
    NearPoint(SelectionTransform.Rotate(new Vec2(100, 0), new Vec2(0, 0), -90),
        new Vec2(0, -100), 1e-9, "quarter turn counterclockwise");
    NearPoint(SelectionTransform.Rotate(new Vec2(100, 50), new Vec2(50, 50), 180),
        new Vec2(0, 50), 1e-9, "half turn about a pivot");
    NearPoint(SelectionTransform.Rotate(new Vec2(50, 50), new Vec2(50, 50), 33),
        new Vec2(50, 50), 1e-9, "the pivot itself does not move");
});

Check("selection transform accumulates: four 5-degree steps equal one 20-degree step", () =>
{
    var p = new Vec2(123, 45);
    var pivot = new Vec2(60, 80);
    var stepped = p;
    for (var i = 0; i < 4; i++)
        stepped = SelectionTransform.Rotate(stepped, pivot, 5);
    NearPoint(stepped, SelectionTransform.Rotate(p, pivot, 20), 1e-9,
        "increment rotation accumulates exactly");
    Near(SelectionTransform.RotateAzimuth(350 * Math.PI / 180, 20),
        10 * Math.PI / 180, 1e-9, "azimuth wraps past 360");
    Near(SelectionTransform.RotateAzimuth(10 * Math.PI / 180, -20),
        350 * Math.PI / 180, 1e-9, "azimuth wraps below 0");
});

Check("selection transform scales about the pivot and scales distances", () =>
{
    var pivot = new Vec2(10, 10);
    NearPoint(SelectionTransform.Scale(new Vec2(30, 40), pivot, 2),
        new Vec2(50, 70), 1e-9, "double about a pivot");
    NearPoint(SelectionTransform.Scale(new Vec2(30, 40), pivot, 0.5),
        new Vec2(20, 25), 1e-9, "half about a pivot");
    var before = Vec2.Distance(new Vec2(30, 40), pivot);
    var after = Vec2.Distance(SelectionTransform.Scale(new Vec2(30, 40), pivot, 1.1), pivot);
    Near(after, before * 1.1, 1e-9, "distance from pivot scales by the factor");
    NearPoint(SelectionTransform.Scale(pivot, pivot, 1.5), pivot, 1e-9,
        "the pivot itself does not move");
});

// ---- pass 8: end condition (regression) ----
// The resolved spine of an open stroke must END exactly at the
// last authored point (and start at the first): the engine side
// of the "ending a stroke omits the last point" report. (The
// commit-side half — materialising the trailing point at End —
// lives in DocumentPage.FinishStroke and is covered by the
// rig harness's saved-file diffs.)
Check("resolved spine ends exactly at the last authored point (open, mixed, arc)", () =>
{
    void Ends(string label, CompositePath path)
    {
        var s = CompositeExpansion.ResolveCompositePath(path);
        Assert(s.Count >= 2, $"{label}: at least two samples");
        NearPoint(s[0], path.Points[0].Pos, 1e-9, $"{label} first sample");
        NearPoint(s[^1], path.Points[^1].Pos, 1e-9, $"{label} last sample");
    }
    Ends("pure bspline x4", PathOf(false,
        Pt("a", 200, 180), Pt("b", 320, 180), Pt("c", 320, 260), Pt("d", 240, 260)));
    Ends("mixed F F G D", PathOf(false,
        Pt("a", 200, 180), Pt("b", 320, 180),
        Pt("c", 320, 260, PointKind.HardCorner),
        Pt("d", 240, 260, PointKind.RoundedCorner)));
    Ends("pure bspline x2", PathOf(false, Pt("a", 200, 180), Pt("b", 320, 260)));
    Ends("arc triple", PathOf(false,
        Pt("a", 100, 100, PointKind.HardCorner),
        Pt("b", 180, 100, PointKind.ArcByThreeStart),
        Pt("c", 260, 160, PointKind.ArcByThreeEnd)));
});

// ---------- shape constructions (batch 2) ----------
// Rectangle/Ellipse completions and the NCTQuad homography port;
// see Engine/Shapes.cs for the provenance of each rule.

Check("rectangle by two lines: fourth corner is the parallelogram completion", () =>
{
    var axis = Shapes.RectangleByTwoLines(new Vec2(0, 0), new Vec2(100, 0), new Vec2(100, 50));
    Assert(axis.Length == 4, "four corners");
    NearPoint(axis[3], new Vec2(0, 50), 1e-9, "axis-aligned fourth corner");
    var slanted = Shapes.RectangleByTwoLines(new Vec2(10, 10), new Vec2(110, 30), new Vec2(90, 90));
    NearPoint(slanted[0], new Vec2(10, 10), 1e-9, "authored p0 kept");
    NearPoint(slanted[1], new Vec2(110, 30), 1e-9, "authored p1 kept");
    NearPoint(slanted[2], new Vec2(90, 90), 1e-9, "authored p2 kept");
    NearPoint(slanted[3], new Vec2(-10, 70), 1e-9, "slanted fourth corner");
});

Check("ellipse by two axes: centre first point, radii are distances (NG rule)", () =>
{
    var pts = Shapes.EllipseByTwoAxes(new Vec2(200, 200), new Vec2(260, 200), new Vec2(200, 150));
    Assert(pts.Count == Shapes.EllipseSegments, "72 samples");
    NearPoint(pts[0], new Vec2(260, 200), 1e-9, "sample 0 at +rx");
    NearPoint(pts[18], new Vec2(200, 250), 1e-9, "sample 18 at +ry (y-down)");
    foreach (var p in pts)
    {
        var q = Math.Pow((p.X - 200) / 60, 2) + Math.Pow((p.Y - 200) / 50, 2);
        Near(q, 1, 1e-9, "sample on the ellipse");
    }
    // Radii are distances, not axis projections: a 3-4-5 point.
    var diag = Shapes.EllipseByTwoAxes(new Vec2(0, 0), new Vec2(30, 40), new Vec2(0, 25));
    NearPoint(diag[0], new Vec2(50, 0), 1e-9, "rx = |(30,40)| = 50");
    Assert(Shapes.EllipseByTwoAxes(new Vec2(5, 5), new Vec2(5, 5), new Vec2(9, 9)).Count == 0,
        "zero radius deposits nothing");
});

Check("quad homography: corners exact, centre matches the hand-solved NCTQuad values", () =>
{
    var square = new Shapes.QuadHomography(
        new Vec2(0, 0), new Vec2(100, 0), new Vec2(100, 100), new Vec2(0, 100));
    Assert(square.Valid, "square valid");
    NearPoint(square.Map(0, 0), new Vec2(0, 100), 1e-9, "U0 V0 = bottom-left");
    NearPoint(square.Map(1, 0), new Vec2(100, 100), 1e-9, "U1 V0 = bottom-right");
    NearPoint(square.Map(0, 1), new Vec2(0, 0), 1e-9, "U0 V1 = top-left");
    NearPoint(square.Map(1, 1), new Vec2(100, 0), 1e-9, "U1 V1 = top-right");
    // Trapezoid solved by hand from NCTQuad.solvePerspective:
    // T=20000, G=1, H=0.5, A=100, D=0, B=-25, E=-50.
    var trap = new Shapes.QuadHomography(
        new Vec2(0, 0), new Vec2(200, 0), new Vec2(150, 100), new Vec2(50, 100));
    Assert(trap.Valid, "trapezoid valid");
    NearPoint(trap.Map(0.5, 0.5), new Vec2(100, 200.0 / 3), 1e-9, "trapezoid centre");
    var flat = new Shapes.QuadHomography(
        new Vec2(0, 0), new Vec2(50, 0), new Vec2(100, 0), new Vec2(0, 0));
    Assert(!flat.Valid, "collinear quad rejected");
});

Check("shape in quad: inscribed ellipse maps through the homography", () =>
{
    var inSquare = Shapes.ShapeInQuadEllipse(
        new Vec2(0, 0), new Vec2(100, 0), new Vec2(100, 100), new Vec2(0, 100));
    Assert(inSquare.Count == Shapes.EllipseSegments, "72 mapped samples");
    NearPoint(inSquare[0], new Vec2(100, 50), 1e-9, "sample 0 at right-middle of square");
    NearPoint(inSquare[36], new Vec2(0, 50), 1e-9, "sample 36 at left-middle of square");
    var inTrap = Shapes.ShapeInQuadEllipse(
        new Vec2(0, 0), new Vec2(200, 0), new Vec2(150, 100), new Vec2(50, 100));
    // Source sample 0 = bounds right-middle (200,50): U=1, V=0.5
    // -> (166.666..., 66.666...) by the hand-solved coefficients.
    NearPoint(inTrap[0], new Vec2(500.0 / 3, 200.0 / 3), 1e-9, "trapezoid sample 0");
    Assert(Shapes.ShapeInQuadEllipse(
        new Vec2(0, 0), new Vec2(50, 0), new Vec2(100, 0), new Vec2(0, 0)).Count == 0,
        "degenerate quad deposits nothing");
});

// ---- ink (pass 13): FMInk serialisation + fill geometry ----

Check("fmkr FMInk record round-trips every representation x paint combination", () =>
{
    var reps = new[]
    {
        RepresentationModeNames.StrokeOnly, RepresentationModeNames.FillOnly,
        RepresentationModeNames.StrokeAndFill, RepresentationModeNames.SeparateFill,
    };
    foreach (var rep in reps)
    foreach (var mode in Enum.GetValues<PaintFillModeKind>())
    {
        var ink = new DocInk
        {
            StrokeColor = new SKColor(0x24, 0x6B, 0xFD),
            FillColor = new SKColor(0xD6, 0x45, 0x41),
            RepresentationMode = rep,
            PaintFillMode = mode,
            GradientEndColor = new SKColor(0xC9, 0x97, 0x00),
            GradientAngle = 35,
            NoiseAmount = 0.35,
            HatchingSpacing = 6.5,
            HatchingRotation = 120,
            HatchingLineWidth = 1.75,
            PatternKind = "grid",
            PatternScale = 18,
        };
        var element = InkXml.BuildFmInkElement(ink, "uniformPath");
        var parsed = InkXml.ParseFmInkElement(element, out var tip);
        Assert(parsed is not null, "record parses");
        Assert(tip == "uniformPath", "brush tip raw survives");
        Assert(parsed!.Matches(ink), $"{rep}/{mode} round-trips exactly");
        // FM's own three attributes are present in FM's spellings.
        Assert((string?)element.Attribute("representationMode") ==
               RepresentationModeNames.ToFmRaw(rep), "FM representation raw value");
        Assert((string?)element.Attribute("mainColor") == "rgb(36,107,253)",
            "main colour in FM rgb() form");
    }
    // FM-written records (no paintFillMode / secondColor /
    // FMFillSettings) parse with the port's defaults for the rest.
    var fmElement = new System.Xml.Linq.XElement(
        System.Xml.Linq.XName.Get("FMInk", "http://www.noctivagous.com/fmkr/"),
        new System.Xml.Linq.XAttribute("brushTip", "rectangle"),
        new System.Xml.Linq.XAttribute("mainColor", "rgb(10,20,30)"),
        new System.Xml.Linq.XAttribute("representationMode", "inkColorIsFillOnly"));
    var fmInk = InkXml.ParseFmInkElement(fmElement, out var fmTip);
    Assert(fmInk is not null && fmTip == "rectangle", "FM record parses");
    Assert(fmInk!.StrokeColor == new SKColor(10, 20, 30), "FM main colour");
    Assert(fmInk.RepresentationMode == RepresentationModeNames.FillOnly, "FM mode maps");
    Assert(fmInk.PaintFillMode == PaintFillModeKind.Solid, "unwritten mode defaults to solid");
    Assert(InkXml.ParseFmInkElement(null, out _) is null, "absent record stays absent");
});

Check("hatch lines: spacing and rotation are document-space measures", () =>
{
    var bounds = new SKRect(0, 0, 100, 80);
    var horizontal = FillGeometry.HatchLines(bounds, 4, 0);
    // Lines at every 4 pt across the 80 pt height: offsets -40..40.
    Assert(horizontal.Count == 21, $"4 pt spacing over 80 pt: {horizontal.Count} lines");
    foreach (var (a, b) in horizontal)
    {
        Near(a.Y, b.Y, 1e-9, "0-degree lines are horizontal");
    }
    var ys = horizontal.Select(l => l.A.Y).OrderBy(y => y).ToList();
    for (var i = 1; i < ys.Count; i++)
        Near(ys[i] - ys[i - 1], 4, 1e-9, "perpendicular spacing is 4");
    var diagonal = FillGeometry.HatchLines(bounds, 4, 45);
    Assert(diagonal.Count > 21, "45 degrees spans the diagonal range");
    foreach (var (a, b) in diagonal)
        Near((b.Y - a.Y) / (b.X - a.X), 1, 1e-9, "45-degree slope");
    // Perpendicular distance between adjacent 45-degree lines.
    var sorted = diagonal.OrderBy(l => l.A.X - l.A.Y).ToList();
    var d = Math.Abs(sorted[1].A.X - sorted[1].A.Y - (sorted[0].A.X - sorted[0].A.Y)) / Math.Sqrt(2);
    Near(d, 4, 1e-9, "45-degree perpendicular spacing is 4");
    Assert(FillGeometry.HatchLines(bounds, 0, 45).Count == 0, "zero spacing rejected");
});

Check("pattern centres tile the bounds at the scale pitch", () =>
{
    var centres = FillGeometry.PatternCentres(new SKRect(0, 0, 100, 80), 12);
    Assert(centres.Count == 8 * 7, $"12 pt pitch over 100x80: {centres.Count}");
    NearPoint(centres[0], new Vec2(6, 6), 1e-9, "first centre at half pitch");
    Near(centres[1].X - centres[0].X, 12, 1e-9, "pitch in x");
});

Check("noise speckles are deterministic and amount-scaled", () =>
{
    var bounds = new SKRect(0, 0, 100, 80);
    var a = FillGeometry.NoiseSpeckles(bounds, 0.5, 1234);
    var b = FillGeometry.NoiseSpeckles(bounds, 0.5, 1234);
    Assert(a.Count == b.Count && a.Count == 800, $"count at 0.5: {a.Count}");
    for (var i = 0; i < a.Count; i++)
        Assert(a[i] == b[i], "same seed, same field");
    var c = FillGeometry.NoiseSpeckles(bounds, 0.5, 99);
    Assert(c.Where((s, i) => s != a[i]).Any(), "different seed, different field");
    Assert(FillGeometry.NoiseSpeckles(bounds, 0, 1).Count == 0, "zero amount, no speckles");
    foreach (var (rect, shade) in a)
    {
        Assert(rect.Left >= 0 && rect.Top >= 0 && rect.Right <= 100 && rect.Bottom <= 80,
            "speckles stay in bounds");
        Assert(shade >= 0 && shade < 1, "shade in range");
        Assert(rect.Width >= 0.99f && rect.Width <= 3.01f,
            "side 1..3, as FM's commented code (float storage tolerance)");
    }
});

Check("alternate palettes follow FM's segment formulas", () =>
{
    var baseColor = new SKColor(100, 150, 200);
    var shades = AlternatePalettes.PaletteFor(PaletteModeKind.Shades, baseColor);
    Assert(shades[0] == baseColor, "shade 0 is the colour (0% black)");
    Assert(shades[10] == SKColors.Black, "shade 10 is black (100% black)");
    Assert(shades[5] == new SKColor(50, 75, 100), "shade 5 blends halfway to black");
    var tints = AlternatePalettes.PaletteFor(PaletteModeKind.Tints, baseColor);
    Assert(tints[10] == SKColors.White, "tint 10 is white");
    Assert(tints[5] == new SKColor(178, 202, 228), "tint 5 blends halfway to white");
    var tones = AlternatePalettes.PaletteFor(PaletteModeKind.Tones, baseColor);
    Assert(tones[10] == new SKColor(128, 128, 128), "tone 10 is gray");
    var gray = AlternatePalettes.PaletteFor(PaletteModeKind.Grayscale, baseColor);
    Assert(gray[0] == SKColors.Black && gray[10] == SKColors.White, "grayscale ramp");
    Assert(gray[5] == new SKColor(128, 128, 128), "grayscale midpoint");
    var hues = AlternatePalettes.PaletteFor(PaletteModeKind.BasicHues, baseColor);
    Assert(hues[0] == SKColor.FromHsv(0, 50, 50), "hue 0 at FM's 0.5 sat/brightness");
    Assert(hues[5] == SKColor.FromHsv(180, 50, 50), "hue 5 is halfway round");
    var variations = AlternatePalettes.PaletteFor(PaletteModeKind.Variations, baseColor);
    var mid = variations[5];
    Assert(Math.Abs(mid.Red - baseColor.Red) <= 1 &&
           Math.Abs(mid.Green - baseColor.Green) <= 1 &&
           Math.Abs(mid.Blue - baseColor.Blue) <= 1,
        "variation 5 is the colour itself (HSV round trip)");
    Assert(variations[0] != variations[10], "variations vary");
});

Console.WriteLine($"TESTS: {passed + failed} run, {passed} passed, {failed} failed");
if (failures.Count > 0)
{
    Console.WriteLine("FAILURES:");
    foreach (var failure in failures) Console.WriteLine($"  {failure}");
}
return failed == 0 ? 0 : 1;

