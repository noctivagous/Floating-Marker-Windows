namespace FloatingMarkerWindows.Engine;

// Shape constructions for the batch-2 shape tools (U / Y / J),
// following Floating Marker's multistate drawing entities:
//
//   Rectangle By Two Lines (RectangleDrawingEntity.byTwoLines):
//   three key deposits — P0, P1 (the first perimeter line), P2
//   (the second line, from P1). FM Mac collects the points and
//   previews the two lines but never built the final rectangle
//   (its depositDrawable is never set — the entity is unfinished
//   on the Mac, like the rulers FM never had). The completion
//   here is the parallelogram rule: the fourth corner is
//   P0 + (P2 − P1), so the two authored lines stay exact sides
//   of the deposited rectangle.
//
//   Ellipse By Two Axes (EllipseDrawingEntity.byTwoAxes): also
//   unfinished on the Mac. The completion follows NibGlider's
//   shipped three-point ellipse tool (simpleGeometry /
//   simpleToolCommit in NG's engine): the FIRST point is the
//   centre, and the radii are the DISTANCES from the centre to
//   the second and third points — an axis-aligned ellipse.
//   NG renders it as four kappa Bézier arcs; this engine has no
//   cubic-handle point kind, so the ellipse is sampled
//   parametrically instead — the same flattening FM itself
//   applies to the shape before the quad transform
//   (NSBezierPath.flattened in NCTQuad.pathTransformed).
//
//   Shape in Quad (ShapeInQuadDrawingEntity + NCTQuad): the one
//   construction FM finished. Four deposits are the quad's
//   corners in order (top-left, top-right, bottom-right,
//   bottom-left); the current shape-key shape — FM's default for
//   this slot is the ellipse — is generated inside the quad
//   bounds' rect, flattened, and mapped through NCTQuad's
//   homography (origin at the bottom-left corner; coefficients
//   solved exactly as in NCTQuad.solvePerspective). The port
//   works in y-down document coordinates, so the source V is
//   measured from the bounds' bottom (V = (maxY − y) / height),
//   which keeps the corner correspondence TL→q0, TR→q1, BR→q2,
//   BL→q3 with NCTQuad's algebra unchanged.
public static class Shapes
{
    // Sample count for a full ellipse (5° steps). Deterministic,
    // so saved files diff exactly.
    public const int EllipseSegments = 72;

    // The four corners of the rectangle whose first two perimeter
    // lines are p0→p1 and p1→p2, in authored order.
    public static Vec2[] RectangleByTwoLines(Vec2 p0, Vec2 p1, Vec2 p2) =>
        new[] { p0, p1, p2, new Vec2(p0.X + p2.X - p1.X, p0.Y + p2.Y - p1.Y) };

    // Points on the axis-aligned ellipse with the given centre
    // and radii, starting at (cx + rx, cy) and sweeping in
    // increasing angle (y-down: visually clockwise). The first
    // point is NOT repeated at the end; callers close the path.
    public static List<Vec2> EllipsePoints(Vec2 center, double rx, double ry,
        int segments = EllipseSegments)
    {
        var points = new List<Vec2>();
        rx = Math.Abs(rx);
        ry = Math.Abs(ry);
        if (rx <= 0 || ry <= 0 || segments < 4) return points;
        for (var i = 0; i < segments; i++)
        {
            var t = 2 * Math.PI * i / segments;
            points.Add(new Vec2(
                center.X + rx * Math.Cos(t),
                center.Y + ry * Math.Sin(t)));
        }
        return points;
    }

    // Ellipse By Two Axes from the three authored points:
    // centre = p0, rx = |p1 − p0|, ry = |p2 − p0|.
    public static List<Vec2> EllipseByTwoAxes(Vec2 p0, Vec2 p1, Vec2 p2,
        int segments = EllipseSegments) =>
        EllipsePoints(p0,
            Math.Sqrt((p1.X - p0.X) * (p1.X - p0.X) + (p1.Y - p0.Y) * (p1.Y - p0.Y)),
            Math.Sqrt((p2.X - p0.X) * (p2.X - p0.X) + (p2.Y - p0.Y) * (p2.Y - p0.Y)),
            segments);

    // NCTQuad's homography, ported line for line (bottom-left
    // origin). Solve() computes the coefficients for the quad
    // (tl, tr, br, bl); Map() sends a normalized (U, V) — U from
    // the left, V from the BOTTOM — into the quad.
    public sealed class QuadHomography
    {
        private readonly Vec2 _bl;
        private readonly double _a, _b, _d, _e, _g, _h;

        // False when the quad is degenerate (zero-area solve).
        public bool Valid { get; }

        public QuadHomography(Vec2 tl, Vec2 tr, Vec2 br, Vec2 bl)
        {
            _bl = bl;
            var t = (tr.X - br.X) * (tr.Y - tl.Y) - (tr.X - tl.X) * (tr.Y - br.Y);
            if (Math.Abs(t) < 1e-9)
            {
                Valid = false;
                return;
            }
            var g = ((tr.X - bl.X) * (tr.Y - tl.Y) - (tr.X - tl.X) * (tr.Y - bl.Y)) / t;
            var h = ((tr.X - br.X) * (tr.Y - bl.Y) - (tr.X - bl.X) * (tr.Y - br.Y)) / t;
            _a = g * (br.X - bl.X);
            _d = g * (br.Y - bl.Y);
            _b = h * (tl.X - bl.X);
            _e = h * (tl.Y - bl.Y);
            _g = g - 1;
            _h = h - 1;
            Valid = true;
        }

        public Vec2 Map(double u, double v)
        {
            var t = _g * u + _h * v + 1;
            return new Vec2(
                (_a * u + _b * v) / t + _bl.X,
                (_d * u + _e * v) / t + _bl.Y);
        }
    }

    // The bounds rect of the four quad corners.
    public static (double MinX, double MinY, double W, double H) BoundsOf(
        IReadOnlyList<Vec2> points)
    {
        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxY = points.Max(p => p.Y);
        return (minX, minY, maxX - minX, maxY - minY);
    }

    // Shape in Quad with FM's default slot shape (ellipse): the
    // ellipse inscribed in the quad bounds' rect, sampled, each
    // sample mapped through the quad homography. Returns an
    // empty list for a degenerate quad or bounds.
    public static List<Vec2> ShapeInQuadEllipse(
        Vec2 q0, Vec2 q1, Vec2 q2, Vec2 q3, int segments = EllipseSegments)
    {
        var result = new List<Vec2>();
        var quad = new QuadHomography(q0, q1, q2, q3);
        if (!quad.Valid) return result;
        var (minX, minY, w, h) = BoundsOf(new[] { q0, q1, q2, q3 });
        if (w <= 0 || h <= 0) return result;
        var source = EllipsePoints(
            new Vec2(minX + w / 2, minY + h / 2), w / 2, h / 2, segments);
        foreach (var p in source)
        {
            var u = (p.X - minX) / w;
            var v = (minY + h - p.Y) / h; // from the bottom (y-down)
            result.Add(quad.Map(u, v));
        }
        return result;
    }
}
