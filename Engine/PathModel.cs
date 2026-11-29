namespace FloatingMarkerWindows.Engine;

// The composite path model, ported from NibGlider's NGPath.ts
// (src/engine/model/NGPath.ts). A composite path is a list of semantic
// points; each point's kind says how the spine behaves there, and a
// point's outgoing segment params say how the segment leaving it is
// drawn. Expansion (CompositeExpansion.cs) turns this into centreline
// commands; SplineInterpolation.cs samples those into a polyline.

public enum PointKind
{
    BSpline,
    HardCorner,
    RoundedCorner,
    Line,
    BowedLine,
    ArcByThreeStart,
    ArcByThreeEnd,
    // Clothoid family: present in NG's model. FM has no clothoid
    // vocabulary; the expansion samples these runs as B-splines (NG
    // used a dedicated clothoid sampler — see CompositeExpansion).
    G4,
    G2,
    ClothoidCorner,
    PrevConstraint,
    NextConstraint,
}

public enum SegmentKind
{
    Inherit,
    Line,
    BSpline,
    BowedLine,
    Arc,
}

public enum CornerRounding
{
    Arc,
    BSpline,
    Bevel,
}

public enum CorneredApex
{
    None,
    Rounded,
    Hard,
}

public sealed record CornerParams(CornerRounding Rounding, double Radius);

// The full bowed-line parameter record (NGPath.ts NGBowedParams).
// Facing 'A' bows to the left of travel, 'B' to the right (Floating
// Marker's facing convention). Amplitude is a percentage of the chord
// when AmplitudeIsPercent, else absolute points. The peak sits at
// PeakLocation x PeakLocationMultiplier along the chord. DualDistance
// straddles the peak into two peaks when nonzero. CorneredApex repeats
// the peak control (B-spline multiplicity): Rounded x2, Hard x3.
public sealed record BowedParams(
    char Facing,
    double Amplitude,
    bool AmplitudeIsPercent,
    double PeakLocation,
    double PeakLocationMultiplier,
    bool IsArc,
    double DualDistance,
    CorneredApex CorneredApex)
{
    // NG's DEFAULT_BOWED_PARAMS: legacy bow defaults (10% chord-length
    // amplitude at the midpoint) kept for existing fixtures.
    public static BowedParams LegacyDefaults { get; } = new(
        'A', 10, true, 0.5, 1, false, 0, CorneredApex.None);

    // NG's BOWED_DEFAULTS: the base a drawing session stamps from.
    public static BowedParams SessionDefaults { get; } = new(
        'A', 25, true, 0.5, 1, false, 0, CorneredApex.None);
}

public sealed record SegmentParams(SegmentKind Kind, BowedParams? Bow = null);

public sealed class PathPoint
{
    public required string Id { get; init; }
    public double X { get; set; }
    public double Y { get; set; }
    public PointKind Kind { get; set; } = PointKind.BSpline;
    public CornerParams? Corner { get; set; }
    public SegmentParams? Outgoing { get; set; }

    public Vec2 Pos => new(X, Y);
}

public sealed class CompositePath
{
    public required string Id { get; init; }
    public bool Closed { get; set; }
    public List<PathPoint> Points { get; } = new();
}

// Validation, ported from the composite-path portion of NG's
// validatePath (src/engine/model/serialization.ts): finite unique-id
// points, corner records only on rounded corners, bow ranges rejected
// (never repaired), and strict arc pairing — an arcByThreeStart must be
// followed by its arcByThreeEnd (wrapping the array seam when closed).
public static class PathValidation
{
    public static void Validate(CompositePath path)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var points = path.Points;
        for (var i = 0; i < points.Count; i++)
        {
            var q = points[i];
            if (string.IsNullOrEmpty(q.Id) || !ids.Add(q.Id))
                throw new ArgumentException($"path.points[{i}].id: unique point ID required");
            if (!double.IsFinite(q.X) || !double.IsFinite(q.Y))
                throw new ArgumentException($"path.points[{i}]: finite coordinates required");
            if (q.Corner is not null)
            {
                if (q.Kind != PointKind.RoundedCorner)
                    throw new ArgumentException($"path.points[{i}].corner: roundedCorner point required");
                if (!(q.Corner.Radius >= 0))
                    throw new ArgumentException($"path.points[{i}].corner.radius: must be >= 0");
            }
            if (q.Outgoing?.Bow is { } bow)
            {
                if (q.Outgoing.Kind != SegmentKind.BowedLine)
                    throw new ArgumentException($"path.points[{i}]: bowedLine segment required for bow");
                if (bow.Facing is not ('A' or 'B'))
                    throw new ArgumentException($"path.points[{i}].bow.facing: 'A' or 'B'");
                if (!(bow.Amplitude >= 0))
                    throw new ArgumentException($"path.points[{i}].bow.amplitude: must be >= 0");
                if (bow.PeakLocation is < 0 or > 1)
                    throw new ArgumentException($"path.points[{i}].bow.peakLocation: 0..1");
                if (bow.PeakLocationMultiplier is < 0 or > 2)
                    throw new ArgumentException($"path.points[{i}].bow.peakLocationMultiplier: 0..2");
                if (bow.DualDistance is < 0 or > 1)
                    throw new ArgumentException($"path.points[{i}].bow.dualDistance: 0..1");
            }
            if (q.Kind == PointKind.ArcByThreeStart)
            {
                var next = i + 1 < points.Count ? points[i + 1]
                    : path.Closed && points.Count > 0 ? points[0] : null;
                if (next?.Kind != PointKind.ArcByThreeEnd)
                    throw new ArgumentException($"path.points[{i}]: paired adjacent arc end required");
            }
            if (q.Kind == PointKind.ArcByThreeEnd)
            {
                var prev = i - 1 >= 0 ? points[i - 1]
                    : path.Closed && points.Count > 0 ? points[^1] : null;
                if (prev?.Kind != PointKind.ArcByThreeStart)
                    throw new ArgumentException($"path.points[{i}]: paired adjacent arc start required");
            }
        }
    }
}
