namespace FloatingMarkerWindows.Engine;

// Increment transforms for a selection of strokes (sixth pass), the
// geometry behind FM's rotateSelectedDrawablesBy /
// scaleSelectedDrawablesBy (PaperLayer.swift): every authored point
// is rotated or scaled about a pivot — FM's selection anchor point
// when one is set, otherwise the selection's centre — and a rotation
// also turns each point's brush-tip azimuth by the same angle (FM's
// rotateBrushTips). Coordinates here are the port's document space:
// y grows downward (screen space), so a positive angle rotates
// clockwise on screen, matching FM's clockwise key.
public static class SelectionTransform
{
    public static Vec2 Rotate(Vec2 point, Vec2 pivot, double degreesClockwise)
    {
        var radians = degreesClockwise * Math.PI / 180.0;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        var dx = point.X - pivot.X;
        var dy = point.Y - pivot.Y;
        // In y-down screen space this matrix turns clockwise.
        return new Vec2(
            pivot.X + dx * cos - dy * sin,
            pivot.Y + dx * sin + dy * cos);
    }

    public static Vec2 Scale(Vec2 point, Vec2 pivot, double factor) =>
        new(pivot.X + (point.X - pivot.X) * factor,
            pivot.Y + (point.Y - pivot.Y) * factor);

    // Azimuths wrap into [0, 2π) after a rotation step.
    public static double RotateAzimuth(double azimuthRad, double degreesClockwise)
    {
        var twoPi = 2 * Math.PI;
        var result = (azimuthRad + degreesClockwise * Math.PI / 180.0) % twoPi;
        return result < 0 ? result + twoPi : result;
    }
}
