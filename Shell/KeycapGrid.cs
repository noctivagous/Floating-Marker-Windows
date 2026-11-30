using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace FloatingMarkerWindows.ShellParts;

// KeycapGrid (app phase, 2026-11-30): the Keyboard Panel as one
// drawn control, per the UI design study — the keyboard does not
// look like stock controls. Every key is a keycap drawn on a
// SkiaSharp canvas: a dark body, a lighter face with a gradient,
// the glyph as the main legend and FM's caption as the small
// second legend underneath. The three drawer keys (J/K/L) carry
// the warm accent the design study gave them. A press — physical
// or on-screen — lights the cap with the app's accent colour
// through SetDown, driven by the page's existing key-visual flow.
//
// The grid owns geometry only: layout (FM's rows and offsets, the
// 3x3 nav cluster), drawing, and tap hit-testing, which reports
// the key identity to the page's one funnel (OnScreenKeyTap).
// Because the keys are drawn, they have no individual automation
// peers; KeyRectDip exposes each cap's rect for layout assertions.
public sealed class KeycapGrid : SKCanvasView
{
    public sealed record KeySpec(
        string Identity, string? Caption, string? Display = null, bool Accent = false);

    // FM's panel geometry (the Border-key layout this replaces):
    // main keys 64x54, rows offset like a staggered keyboard, the
    // nav cluster 52-wide cells at the right.
    private const float KeyW = 64, KeyH = 54, GapX = 4, GapY = 5;
    private const float NavW = 52, NavGap = 24;
    private static readonly float[] RowOffsets = { 0, 18, 42 };

    private readonly Action<string> _onTap;
    private readonly Dictionary<string, SKRect> _rects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KeySpec> _specs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _down = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _displayOverrides = new(StringComparer.Ordinal);
    private IReadOnlyList<IReadOnlyList<KeySpec>> _rows = Array.Empty<IReadOnlyList<KeySpec>>();
    private IReadOnlyList<KeySpec?> _nav = Array.Empty<KeySpec?>();

    public float ContentWidth { get; private set; }
    public float ContentHeight { get; private set; }

    public KeycapGrid(Action<string> onTap)
    {
        _onTap = onTap;
        EnableTouchEvents = true;
        PaintSurface += OnPaint;
        Touch += OnTouch;
    }

    // rows: FM's letter rows. nav: the 3x3 cluster, row-major,
    // null for an empty cell.
    public void SetKeys(
        IReadOnlyList<IReadOnlyList<KeySpec>> rows,
        IReadOnlyList<KeySpec?> nav)
    {
        _rows = rows;
        _nav = nav;
        LayoutKeys();
        WidthRequest = ContentWidth;
        HeightRequest = ContentHeight;
        InvalidateSurface();
    }

    private void LayoutKeys()
    {
        _rects.Clear();
        _specs.Clear();
        var y = 0f;
        var maxX = 0f;
        for (var r = 0; r < _rows.Count; r++)
        {
            var x = r < RowOffsets.Length ? RowOffsets[r] : 0;
            foreach (var key in _rows[r])
            {
                _rects[key.Identity] = new SKRect(x, y, x + KeyW, y + KeyH);
                _specs[key.Identity] = key;
                x += KeyW + GapX;
            }
            maxX = Math.Max(maxX, x - GapX);
            y += KeyH + GapY;
        }
        var rowsHeight = y - GapY;
        var navX = maxX + NavGap;
        for (var i = 0; i < _nav.Count && i < 9; i++)
        {
            var key = _nav[i];
            if (key is null)
                continue;
            var col = i % 3;
            var row = i / 3;
            var x = navX + col * (NavW + GapX);
            var yy = row * (KeyH + GapY);
            _rects[key.Identity] = new SKRect(x, yy, x + NavW, yy + KeyH);
            _specs[key.Identity] = key;
        }
        ContentWidth = navX + 3 * NavW + 2 * GapX;
        ContentHeight = Math.Max(rowsHeight, 3 * KeyH + 2 * GapY);
    }

    public void SetDown(string identity, bool down)
    {
        if (down ? _down.Add(identity) : _down.Remove(identity))
            InvalidateSurface();
    }

    // A key whose legend changes with state (the placement key's
    // INT/EXT). The spec's own Display is the initial text.
    public void SetDisplay(string identity, string display)
    {
        _displayOverrides[identity] = display;
        InvalidateSurface();
    }

    public SKRect? KeyRectDip(string identity) =>
        _rects.TryGetValue(identity, out var rect) ? rect : null;

    private void OnTouch(object? sender, SKTouchEventArgs e)
    {
        if (e.ActionType != SKTouchAction.Pressed)
            return;
        var scale = Width > 0 ? CanvasSize.Width / (float)Width : 1f;
        var point = new SKPoint(e.Location.X / scale, e.Location.Y / scale);
        foreach (var (identity, rect) in _rects)
        {
            if (rect.Contains(point))
            {
                _onTap(identity);
                e.Handled = true;
                return;
            }
        }
    }

    private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        if (Width <= 0)
            return;
        var scale = CanvasSize.Width / (float)Width;
        canvas.Save();
        canvas.Scale(scale);
        foreach (var (identity, rect) in _rects)
            DrawKey(canvas, _specs[identity], rect, _down.Contains(identity));
        canvas.Restore();
    }

    private void DrawKey(SKCanvas canvas, KeySpec spec, SKRect rect, bool down)
    {
        var display = _displayOverrides.TryGetValue(spec.Identity, out var over)
            ? over
            : spec.Display ?? spec.Identity;

        using var bodyPaint = new SKPaint { Color = new SKColor(27, 27, 29) };
        canvas.DrawRoundRect(rect, 7, 7, bodyPaint);

        var face = new SKRect(rect.Left + 1.5f, rect.Top + 1.5f,
            rect.Right - 1.5f, rect.Bottom - (down ? 2.5f : 5.5f));
        using var facePaint = new SKPaint();
        if (down)
        {
            facePaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, face.Top), new SKPoint(0, face.Bottom),
                new[] { new SKColor(10, 132, 255), new SKColor(0, 100, 210) },
                null, SKShaderTileMode.Clamp);
        }
        else
        {
            facePaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, face.Top), new SKPoint(0, face.Bottom),
                new[] { new SKColor(61, 61, 64), new SKColor(46, 46, 48) },
                null, SKShaderTileMode.Clamp);
        }
        canvas.DrawRoundRect(face, 6, 6, facePaint);
        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1,
            Color = new SKColor(92, 92, 96),
        };
        canvas.DrawRoundRect(face, 6, 6, strokePaint);

        var glyphColor = down
            ? SKColors.White
            : spec.Accent ? new SKColor(255, 159, 10) : SKColors.White;
        using var glyphFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 15);
        using var glyphPaint = new SKPaint { Color = glyphColor, IsAntialias = true };
        var glyphWidth = glyphFont.MeasureText(display, glyphPaint);
        var hasCaption = !string.IsNullOrEmpty(spec.Caption);
        var glyphBaseline = hasCaption
            ? rect.Top + 21
            : rect.Top + rect.Height / 2 + 5.5f;
        canvas.DrawText(display, rect.MidX - glyphWidth / 2, glyphBaseline, glyphFont, glyphPaint);

        if (!hasCaption)
            return;
        var captionColor = spec.Accent && !down
            ? new SKColor(255, 179, 64)
            : new SKColor(201, 201, 204);
        using var captionFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Normal), 6.5f);
        using var captionPaint = new SKPaint { Color = captionColor, IsAntialias = true };
        var lines = Wrap(spec.Caption!, captionFont, captionPaint, rect.Width - 7);
        var lineY = rect.Top + 33;
        foreach (var line in lines)
        {
            var w = captionFont.MeasureText(line, captionPaint);
            canvas.DrawText(line, rect.MidX - w / 2, lineY, captionFont, captionPaint);
            lineY += 8;
        }
    }

    // Greedy word wrap to at most two lines (the second is
    // ellipsised if the caption still overflows).
    private static List<string> Wrap(string text, SKFont font, SKPaint paint, float maxWidth)
    {
        var words = text.Split(' ');
        var lines = new List<string>();
        var current = "";
        for (var i = 0; i < words.Length; i++)
        {
            var trial = current.Length == 0 ? words[i] : current + " " + words[i];
            if (font.MeasureText(trial, paint) <= maxWidth || current.Length == 0)
            {
                current = trial;
                continue;
            }
            lines.Add(current);
            var rest = string.Join(" ", words.Skip(i));
            if (font.MeasureText(rest, paint) > maxWidth)
            {
                while (rest.Length > 1 && font.MeasureText(rest + "…", paint) > maxWidth)
                    rest = rest[..^1];
                rest = rest.TrimEnd() + "…";
            }
            lines.Add(rest);
            return lines;
        }
        lines.Add(current);
        return lines;
    }
}
