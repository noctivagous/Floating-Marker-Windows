namespace FloatingMarkerWindows.Engine;

// A 2D point/vector in document coordinates. Ported from NibGlider's
// Vec2 (src/engine/model/geometryResolution.ts): plain { x, y } doubles.
public readonly record struct Vec2(double X, double Y)
{
    public static double Distance(Vec2 a, Vec2 b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
}
