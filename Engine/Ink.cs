using System.Globalization;
using System.Xml.Linq;
using SkiaSharp;

namespace FloatingMarkerWindows.Engine;

// The ink model (pass 13, the Ink Tray). FM's FMInk record
// (FMDrawable.swift) carries: representationMode, paintFillMode,
// mainColor, secondColor, brushTip. The port's DocInk is that shape,
// completed where FM left it unfinished:
//
//   * FM writes fmkr:FMInk with brushTip / mainColor /
//     representationMode only — paintFillMode and secondColor are
//     never written or read back on the Mac. The port writes and
//     reads all of it (a port completion, in FM's house style).
//   * FM's per-mode fill rendering is mostly unwritten on the Mac
//     (standardNonSolidColorFillDisplay: gradient is a hardcoded
//     black-to-white NSGradient at 90 degrees, noise's drawing is
//     commented out, pattern and hatching branches are empty; the
//     XIB's noise/pattern/hatching/2nd-color tabs are empty). The
//     parameters below are the port's completion, with FM's own
//     defaults where FM states them (gradient angle 90; hatching
//     spacing 4.0 / rotation 45 / line width 1.0 from FM's shading
//     dictionary, FMDrawable.swift actsAsShadingShapeDictionary).
//
// This file is platform-free (SkiaSharp + BCL only) so the engine
// tests can cover the serialisation and the fill geometry.

public enum PaintFillModeKind
{
    Solid = 0,
    Gradient = 1,
    Noise = 2,
    Hatching = 3,
    Pattern = 4,
}

public static class PaintFillModeNames
{
    // FM's PaintFillMode raw values (FMDrawable.swift). Note FM's
    // rawIntEquiv table spells the first entry "solidColorFill"
    // while the enum raw value is "solidFill"; the raw value is
    // what a file would carry, so it wins here.
    public static string ToFmRaw(PaintFillModeKind mode) => mode switch
    {
        PaintFillModeKind.Solid => "solidFill",
        PaintFillModeKind.Gradient => "gradient",
        PaintFillModeKind.Noise => "noise",
        PaintFillModeKind.Hatching => "hatching",
        PaintFillModeKind.Pattern => "pattern",
        _ => "solidFill",
    };

    public static PaintFillModeKind FromFmRaw(string? raw) => raw switch
    {
        "gradient" => PaintFillModeKind.Gradient,
        "noise" => PaintFillModeKind.Noise,
        "hatching" => PaintFillModeKind.Hatching,
        "pattern" => PaintFillModeKind.Pattern,
        // FM's rawInt table spelling, accepted on read.
        "solidColorFill" => PaintFillModeKind.Solid,
        _ => PaintFillModeKind.Solid,
    };

    public static string Display(PaintFillModeKind mode) => mode switch
    {
        PaintFillModeKind.Solid => "solid",
        PaintFillModeKind.Gradient => "gradient",
        PaintFillModeKind.Noise => "noise",
        PaintFillModeKind.Hatching => "hatching",
        PaintFillModeKind.Pattern => "pattern",
        _ => "solid",
    };
}

// Representation modes: the port's display strings (Marker Settings'
// picker values since pass 3) mapped to FM's RepresentationMode raw
// values for the file.
public static class RepresentationModeNames
{
    public const string StrokeOnly = "stroke only";
    public const string FillOnly = "fill only";
    public const string StrokeAndFill = "fill & stroke";
    public const string SeparateFill = "stroke + separate fill";

    public static string ToFmRaw(string? mode) => mode switch
    {
        FillOnly => "inkColorIsFillOnly",
        StrokeAndFill => "inkColorIsStrokeAndFill",
        SeparateFill => "inkColorIsStrokeWithSeparateFill",
        _ => "inkColorIsStrokeOnly",
    };

    public static string FromFmRaw(string? raw) => raw switch
    {
        "inkColorIsFillOnly" => FillOnly,
        "inkColorIsStrokeAndFill" => StrokeAndFill,
        "inkColorIsStrokeWithSeparateFill" => SeparateFill,
        _ => StrokeOnly,
    };

    public static bool IncludesFill(string? mode) =>
        mode is FillOnly or StrokeAndFill or SeparateFill;

    public static bool IncludesStroke(string? mode) =>
        mode is not FillOnly;
}

// One stroke's ink: FM's FMInk, completed. The stroke colour is
// FM's mainColor; the fill colour is FM's secondColor (used by the
// separate-fill representation mode; FM leaves it nil to fall back
// to the main colour — the port always carries a value, defaulting
// to the tray's blue, so the mode is visibly distinct out of the
// box; a port completion).
public sealed class DocInk
{
    public SKColor StrokeColor { get; set; } = SKColors.Black;
    public SKColor FillColor { get; set; } = new(0x24, 0x6B, 0xFD);
    public string RepresentationMode { get; set; } = RepresentationModeNames.StrokeOnly;
    public PaintFillModeKind PaintFillMode { get; set; } = PaintFillModeKind.Solid;

    // Gradient (port completion; FM draws black-to-white at 90
    // degrees — the end colour defaults to white and the angle to
    // FM's 90, the start is the fill colour).
    public SKColor GradientEndColor { get; set; } = SKColors.White;
    public double GradientAngle { get; set; } = 90;

    // Noise (port completion; FM's noise branch is commented out.
    // Amount is the speckle coverage, 0..1).
    public double NoiseAmount { get; set; } = 0.5;

    // Hatching (FM's shading-dictionary defaults).
    public double HatchingSpacing { get; set; } = 4.0;
    public double HatchingRotation { get; set; } = 45.0;
    public double HatchingLineWidth { get; set; } = 1.0;

    // Pattern (port completion; FM's pattern branch and tab are
    // empty). Kind: "dots" | "grid" | "cross". Scale is the motif
    // pitch in document points.
    public string PatternKind { get; set; } = "dots";
    public double PatternScale { get; set; } = 12.0;

    public DocInk Clone() => new()
    {
        StrokeColor = StrokeColor,
        FillColor = FillColor,
        RepresentationMode = RepresentationMode,
        PaintFillMode = PaintFillMode,
        GradientEndColor = GradientEndColor,
        GradientAngle = GradientAngle,
        NoiseAmount = NoiseAmount,
        HatchingSpacing = HatchingSpacing,
        HatchingRotation = HatchingRotation,
        HatchingLineWidth = HatchingLineWidth,
        PatternKind = PatternKind,
        PatternScale = PatternScale,
    };

    public bool Matches(DocInk other) =>
        StrokeColor == other.StrokeColor &&
        FillColor == other.FillColor &&
        RepresentationMode == other.RepresentationMode &&
        PaintFillMode == other.PaintFillMode &&
        GradientEndColor == other.GradientEndColor &&
        GradientAngle == other.GradientAngle &&
        NoiseAmount == other.NoiseAmount &&
        HatchingSpacing == other.HatchingSpacing &&
        HatchingRotation == other.HatchingRotation &&
        HatchingLineWidth == other.HatchingLineWidth &&
        PatternKind == other.PatternKind &&
        PatternScale == other.PatternScale;
}

// The fmkr:FMInk record: FM's element (a child of fmkr:FMStroke,
// written by FMInk.xmlElement with attributes brushTip / mainColor
// / representationMode), extended with paintFillMode + secondColor
// attributes and one fmkr:FMFillSettings child carrying the
// per-mode parameters — the house style of fmkr:FMSPBowedInfo
// (a namespaced child element with unprefixed attributes).
public static class InkXml
{
    private static readonly XNamespace Fmkr = "http://www.noctivagous.com/fmkr/";

    private static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);

    // FM writes rgb(r,g,b) with 0-255 components, rgba(r,g,b,a)
    // with a 0-1 alpha when the colour is not opaque
    // (xmlRGBAttributeStringContent).
    public static string Rgb(SKColor c) => c.Alpha == 255
        ? $"rgb({c.Red},{c.Green},{c.Blue})"
        : $"rgba({c.Red},{c.Green},{c.Blue},{Num(c.Alpha / 255.0)})";

    public static bool TryParseRgb(string? value, out SKColor color)
    {
        color = SKColors.Black;
        if (string.IsNullOrEmpty(value)) return false;
        var open = value.IndexOf('(');
        var close = value.IndexOf(')');
        if (open < 0 || close <= open) return false;
        var parts = value[(open + 1)..close].Split(',');
        if (parts.Length < 3) return false;
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var g) ||
            !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
            return false;
        var a = 255.0;
        if (parts.Length > 3 &&
            double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var alpha))
            a = alpha <= 1 ? alpha * 255 : alpha;
        color = new SKColor(
            (byte)Math.Clamp(Math.Round(r), 0, 255),
            (byte)Math.Clamp(Math.Round(g), 0, 255),
            (byte)Math.Clamp(Math.Round(b), 0, 255),
            (byte)Math.Clamp(Math.Round(a), 0, 255));
        return true;
    }

    private static double ParseNum(string? value, double fallback) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;

    public static XElement BuildFmInkElement(DocInk ink, string brushTipRaw)
    {
        var element = new XElement(Fmkr + "FMInk",
            new XAttribute("brushTip", brushTipRaw),
            new XAttribute("mainColor", Rgb(ink.StrokeColor)),
            new XAttribute("representationMode",
                RepresentationModeNames.ToFmRaw(ink.RepresentationMode)),
            // Port completion: FM never writes these two.
            new XAttribute("paintFillMode", PaintFillModeNames.ToFmRaw(ink.PaintFillMode)),
            new XAttribute("secondColor", Rgb(ink.FillColor)));
        element.Add(new XElement(Fmkr + "FMFillSettings",
            new XAttribute("gradientEndColor", Rgb(ink.GradientEndColor)),
            new XAttribute("gradientAngle", Num(ink.GradientAngle)),
            new XAttribute("noiseAmount", Num(ink.NoiseAmount)),
            new XAttribute("hatchingSpacing", Num(ink.HatchingSpacing)),
            new XAttribute("hatchingRotation", Num(ink.HatchingRotation)),
            new XAttribute("hatchingLineWidth", Num(ink.HatchingLineWidth)),
            new XAttribute("pattern", ink.PatternKind),
            new XAttribute("patternScale", Num(ink.PatternScale))));
        return element;
    }

    // Parse an fmkr:FMInk element. Returns null when the element is
    // absent (files written before pass 13, or by FM without the
    // record); the caller then falls back to the path attributes,
    // as FM's reader falls back to defaults.
    public static DocInk? ParseFmInkElement(XElement? element, out string? brushTipRaw)
    {
        brushTipRaw = null;
        if (element is null) return null;
        var ink = new DocInk();
        if (TryParseRgb((string?)element.Attribute("mainColor"), out var main))
            ink.StrokeColor = main;
        ink.RepresentationMode = RepresentationModeNames.FromFmRaw(
            (string?)element.Attribute("representationMode"));
        ink.PaintFillMode = PaintFillModeNames.FromFmRaw(
            (string?)element.Attribute("paintFillMode"));
        if (TryParseRgb((string?)element.Attribute("secondColor"), out var second))
            ink.FillColor = second;
        brushTipRaw = (string?)element.Attribute("brushTip");
        var settings = element.Elements()
            .FirstOrDefault(c => c.Name.LocalName == "FMFillSettings");
        if (settings is not null)
        {
            if (TryParseRgb((string?)settings.Attribute("gradientEndColor"), out var end))
                ink.GradientEndColor = end;
            ink.GradientAngle = ParseNum((string?)settings.Attribute("gradientAngle"), ink.GradientAngle);
            ink.NoiseAmount = ParseNum((string?)settings.Attribute("noiseAmount"), ink.NoiseAmount);
            ink.HatchingSpacing = ParseNum((string?)settings.Attribute("hatchingSpacing"), ink.HatchingSpacing);
            ink.HatchingRotation = ParseNum((string?)settings.Attribute("hatchingRotation"), ink.HatchingRotation);
            ink.HatchingLineWidth = ParseNum((string?)settings.Attribute("hatchingLineWidth"), ink.HatchingLineWidth);
            ink.PatternKind = (string?)settings.Attribute("pattern") ?? ink.PatternKind;
            ink.PatternScale = ParseNum((string?)settings.Attribute("patternScale"), ink.PatternScale);
        }
        return ink;
    }
}

// Fill geometry in document coordinates (the canvas clips these to
// the fill region; the numbers a render proof measures are these).
public static class FillGeometry
{
    // Parallel hatch lines across a bounds rect: lines at the given
    // rotation (degrees, document axes — 0 is horizontal, positive
    // rotates counterclockwise in document space, where y grows
    // downward on screen, matching FM's 45-degree default look),
    // spaced `spacing` points apart measured perpendicular to the
    // lines. Each returned segment spans the bounds.
    public static List<(Vec2 A, Vec2 B)> HatchLines(
        SKRect bounds, double spacing, double rotationDegrees)
    {
        var lines = new List<(Vec2, Vec2)>();
        if (spacing <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return lines;
        var theta = rotationDegrees * Math.PI / 180.0;
        var dir = new Vec2(Math.Cos(theta), Math.Sin(theta));
        var normal = new Vec2(-dir.Y, dir.X);
        var cx = (bounds.Left + bounds.Right) / 2.0;
        var cy = (bounds.Top + bounds.Bottom) / 2.0;
        // Project the corners onto the normal: lines sit at every
        // multiple of the spacing inside that range.
        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var (x, y) in new[]
                 {
                     (bounds.Left, bounds.Top), (bounds.Right, bounds.Top),
                     (bounds.Left, bounds.Bottom), (bounds.Right, bounds.Bottom),
                 })
        {
            var d = (x - cx) * normal.X + (y - cy) * normal.Y;
            min = Math.Min(min, d);
            max = Math.Max(max, d);
        }
        var half = Math.Sqrt(
            Math.Pow(bounds.Width / 2.0, 2) + Math.Pow(bounds.Height / 2.0, 2));
        for (var offset = Math.Ceiling(min / spacing) * spacing;
             offset <= max;
             offset += spacing)
        {
            var px = cx + normal.X * offset;
            var py = cy + normal.Y * offset;
            lines.Add((new Vec2(px - dir.X * half, py - dir.Y * half),
                       new Vec2(px + dir.X * half, py + dir.Y * half)));
        }
        return lines;
    }

    // Motif centres for the pattern fill: a square grid of the
    // given pitch over the bounds, anchored at the bounds' top-left
    // so the pattern is stable for a stable region.
    public static List<Vec2> PatternCentres(SKRect bounds, double scale)
    {
        var centres = new List<Vec2>();
        if (scale <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return centres;
        for (var y = bounds.Top + scale / 2; y < bounds.Bottom; y += scale)
            for (var x = bounds.Left + scale / 2; x < bounds.Right; x += scale)
                centres.Add(new Vec2(x, y));
        return centres;
    }

    // Deterministic noise speckles (port completion of FM's
    // commented-out speckle code: squares of side 1-3 sprinkled in
    // the region). A hash PRNG seeded by the caller keeps the field
    // identical between redraws of the same stroke. Amount 0..1 is
    // the coverage: speckles per square point = amount / 5 (FM's
    // commented density was one per 5 square points at full
    // strength). Shade is 0..1: 0 = full dark variant, 1 = full
    // light variant of the fill colour.
    public static List<(SKRect Rect, double Shade)> NoiseSpeckles(
        SKRect bounds, double amount, int seed)
    {
        var speckles = new List<(SKRect, double)>();
        if (amount <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return speckles;
        var count = (int)Math.Round(bounds.Width * bounds.Height * amount / 5.0);
        var state = unchecked((uint)seed * 2654435761u + 2246822519u);
        double Next()
        {
            // xorshift32 — deterministic across runs and platforms.
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state / 4294967296.0;
        }
        for (var i = 0; i < count; i++)
        {
            var side = 1 + (int)(Next() * 3); // 1..3, as FM's comment
            var x = bounds.Left + Next() * Math.Max(0, bounds.Width - side);
            var y = bounds.Top + Next() * Math.Max(0, bounds.Height - side);
            speckles.Add((new SKRect((float)x, (float)y,
                (float)(x + side), (float)(y + side)), Next()));
        }
        return speckles;
    }

    // A stable per-stroke seed for the noise field, from the
    // stroke's own geometry (so the field survives save/load and
    // does not shimmer between frames).
    public static int StrokeSeed(IReadOnlyList<Vec2> spine)
    {
        unchecked
        {
            var hash = 17;
            foreach (var p in spine)
            {
                hash = hash * 31 + (int)Math.Round(p.X * 8);
                hash = hash * 31 + (int)Math.Round(p.Y * 8);
            }
            return hash;
        }
    }
}

// The width palette's alternate modes (FM: NCTWidthPaletteMode).
// FM computes the eleven segment colours from the current (or
// selected) stroke colour with these formulas — the segment draw
// code in InkAndLineSettingsManager.swift: segment i of 0..10,
// fraction f = i/10:
//   shades:    blend(current, f, black)   ("SHADE ADDS BLACK")
//   grayscale: gray level f
//   tints:     blend(current, f, white)   ("TINT ADDS WHITE")
//   tones:     blend(current, f, gray)    ("TONE ADDS GRAY")
//   basicHues: HSB(hue f, basicHuesSaturation, basicHuesBrightness)
//              — FM's defaults for both are 0.5.
// FM never implemented variations' colours (the case exists; no
// draw code) nor the segment-tap action for any alternate mode;
// the variations ramp (hue rotated about the current colour) and
// the tap-to-apply are port completions.
public enum PaletteModeKind
{
    Widths = 0,
    Grayscale = 1,
    Shades = 2,
    Tints = 3,
    Tones = 4,
    BasicHues = 5,
    Variations = 6,
}

public static class AlternatePalettes
{
    public static SKColor Blend(SKColor color, double fraction, SKColor toward)
    {
        var f = Math.Clamp(fraction, 0, 1);
        return new SKColor(
            (byte)Math.Round(color.Red + (toward.Red - color.Red) * f),
            (byte)Math.Round(color.Green + (toward.Green - color.Green) * f),
            (byte)Math.Round(color.Blue + (toward.Blue - color.Blue) * f),
            color.Alpha);
    }

    public static SKColor[] PaletteFor(PaletteModeKind mode, SKColor baseColor)
    {
        var palette = new SKColor[11];
        for (var i = 0; i <= 10; i++)
        {
            var f = i / 10.0;
            palette[i] = mode switch
            {
                PaletteModeKind.Grayscale =>
                    new SKColor((byte)Math.Round(255 * f),
                        (byte)Math.Round(255 * f), (byte)Math.Round(255 * f)),
                PaletteModeKind.Shades => Blend(baseColor, f, SKColors.Black),
                PaletteModeKind.Tints => Blend(baseColor, f, SKColors.White),
                PaletteModeKind.Tones => Blend(baseColor, f, new SKColor(128, 128, 128)),
                PaletteModeKind.BasicHues => SKColor.FromHsv((float)(f * 360), 50, 50),
                PaletteModeKind.Variations => Vary(baseColor, i),
                _ => baseColor,
            };
        }
        return palette;
    }

    // Port completion (FM has no variations colours): hue rotates
    // about the current colour's hue, -36..+36 degrees across the
    // eleven segments, saturation and value unchanged; segment 5
    // is the colour itself.
    private static SKColor Vary(SKColor color, int segment)
    {
        color.ToHsv(out var h, out var s, out var v);
        var hue = (h + (segment - 5) * 7.2f) % 360;
        if (hue < 0) hue += 360;
        return SKColor.FromHsv(hue, s, v);
    }
}
