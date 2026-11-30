using System.ComponentModel;
using System.Runtime.CompilerServices;
using FloatingMarkerWindows.Engine;

namespace FloatingMarkerWindows;

// The brush tip shapes of FMStroke's FMBrushTip enum, in the panel's
// segmented-control order (MainMenu.xib segmentLabelsString:
// "Ellipse Marker,Rectangle Marker,Pen,Pen2", captioned OVAL / CHISEL /
// UNIFORM / uniform path in the panel).
public enum BrushTipKind
{
    Ellipse = 0,     // FMBrushTip.ellipse
    Rectangle = 1,   // FMBrushTip.rectangle (FMInk's default tip)
    Uniform = 2,     // FMBrushTip.uniform
    UniformPath = 3, // FMBrushTip.uniformPath
}

// Shared state for the Marker Settings panel (FM's inkSettingsPanel,
// "Marker Settings ⌃U"). The values, ranges and defaults come from
// MainMenu.xib and InkAndLineSettingsManager.swift, whose properties
// are the settings: currentBrushTipWidth, heightFactor,
// startingStrokeWidth, coefficient, azimuthDegrees, altitudeDegrees,
// currentStrokeColor, fmBrushTip, appliesToEntireStroke. The Windows
// panel writes the same-named values here; the document window
// observes them (status readout mirror, tip outline at the cursor).
public sealed class MarkerSettings : INotifyPropertyChanged
{
    public static MarkerSettings Current { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ---- Brush tip width palette (FM: "Brush Tip Width Palette:") ----
    // NCTSegmentedControl with 11 segments labelled ~,1,2,3,4,5,6,7,8,9,0
    // (the number row + tilde). Segment 0 is the custom slot; segments
    // 1..10 compute their width from the starting width and coefficient
    // (brushTipWidthForSegment:, exponential distribution):
    //   segment 1 -> starting width
    //   segment i -> floor(starting + coefficient * i^1.65), capped 500.
    public const double MaxBrushWidth = 500;   // FM: maxStrokeWidth
    private double _startingWidth = 5.0;       // startingStrokeWidth = 5.0
    private double _coefficient = 1.0;         // coefficient = 1.0
    private double _customSlotWidth = 55.0;    // customSlotStrokeWidth = 55.0
    private int _paletteIndex = 1;
    private double _brushWidth = 5.0;          // palette segment 1 at defaults

    public double StartingWidth
    {
        get => _startingWidth;
        set
        {
            Set(ref _startingWidth, Math.Clamp(value, 1, 500));
            // FM: changing the starting width recomputes the width of
            // the selected palette segment.
            BrushWidth = PaletteWidth(_paletteIndex);
        }
    }

    public double Coefficient
    {
        get => _coefficient;
        set
        {
            Set(ref _coefficient, Math.Clamp(value, 0, 500));
            BrushWidth = PaletteWidth(_paletteIndex);
        }
    }

    public double CustomSlotWidth => _customSlotWidth;

    public double PaletteWidth(int index)
    {
        if (index <= 0) return _customSlotWidth;
        if (index == 1) return _startingWidth;
        var width = Math.Floor(_startingWidth + _coefficient * Math.Pow(index, 1.65));
        return Math.Min(width, MaxBrushWidth);
    }

    public int PaletteIndex
    {
        get => _paletteIndex;
        set
        {
            Set(ref _paletteIndex, Math.Clamp(value, 0, 10));
            BrushWidth = PaletteWidth(_paletteIndex);
        }
    }

    // FM: currentBrushTipWidth — clamped 1...500 and rounded. A width
    // set directly (the Width field, the arrow keys) that no longer
    // matches the selected palette segment moves into the custom slot
    // and selects segment 0.
    public double BrushWidth
    {
        get => _brushWidth;
        set
        {
            var width = Math.Round(Math.Clamp(value, 1, MaxBrushWidth));
            if (Math.Abs(width - PaletteWidth(_paletteIndex)) > 0.001 &&
                Math.Abs(width - _customSlotWidth) > 0.001)
            {
                _customSlotWidth = width;
            }
            if (Math.Abs(width - PaletteWidth(_paletteIndex)) > 0.001)
            {
                _paletteIndex = 0;
                Raise(nameof(PaletteIndex));
            }
            Set(ref _brushWidth, width);
        }
    }

    // Pass 12 (FM: strokeWidthIncrement/DecrementKeyPress, keycodes
    // 24/27 = and -): nudges bezierPathStrokeWidth by ±0.5 — a
    // FRACTIONAL width, so it cannot go through the rounding
    // BrushWidth setter. Same custom-slot rule as the setter: a
    // nudged width lives in segment 0.
    public void NudgeBrushWidth(double delta)
    {
        var width = Math.Clamp(_brushWidth + delta, 0.5, MaxBrushWidth);
        if (Math.Abs(width - PaletteWidth(_paletteIndex)) > 0.001)
        {
            _customSlotWidth = width;
            if (_paletteIndex != 0)
            {
                _paletteIndex = 0;
                Raise(nameof(PaletteIndex));
            }
        }
        Set(ref _brushWidth, width, nameof(BrushWidth));
    }

    // ---- Tip height (FM: heightFactor, "Height %") ----
    // heightFactor = 0.2 by default, clamped 0.001...1.0; the panel's
    // slider is 0...100 percent. Tip height = width * factor.
    private double _heightPercent = 20;

    public double HeightPercent
    {
        get => _heightPercent;
        set => Set(ref _heightPercent, Math.Clamp(value, 0, 100));
    }

    public double TipHeight => _brushWidth * _heightPercent / 100.0;

    // ---- Tip shape (FM: fmBrushTip / changeBrushTip:) ----
    private BrushTipKind _brushTip = BrushTipKind.Rectangle; // FMInk default

    public BrushTipKind BrushTip
    {
        get => _brushTip;
        set => Set(ref _brushTip, value);
    }

    public string BrushTipName => _brushTip switch
    {
        BrushTipKind.Ellipse => "OVAL",
        BrushTipKind.Rectangle => "CHISEL",
        BrushTipKind.Uniform => "UNIFORM",
        BrushTipKind.UniformPath => "UNIFORM PATH",
        _ => "",
    };

    // ---- Angles (FM: azimuthDegrees / altitudeDegrees) ----
    // changeAzimuth: rounds to whole degrees, then snaps to a multiple
    // of 5. Azimuth wraps into 0...359 (360 becomes 0).
    private double _azimuthDegrees;
    private double _altitudeDegrees;

    public double AzimuthDegrees
    {
        get => _azimuthDegrees;
        set
        {
            var snapped = Math.Round(value / 5.0) * 5.0;
            snapped = ((snapped % 360) + 360) % 360;
            Set(ref _azimuthDegrees, snapped);
        }
    }

    public double AltitudeDegrees
    {
        get => _altitudeDegrees;
        set => Set(ref _altitudeDegrees, Math.Clamp(Math.Floor(value), 0, 360));
    }

    // ---- Paint (FM: currentStrokeColor, the "Paint" colour well) ----
    private Color _inkColor = Colors.Black;   // currentStrokeColor = black

    public Color InkColor
    {
        get => _inkColor;
        set => Set(ref _inkColor, value);
    }

    // ---- Apply to (FM: appliesToEntireStroke) ----
    // The panel's segmented control: segment 0 "current point",
    // segment 1 "entire stroke".
    private bool _appliesToEntireStroke;

    public bool AppliesToEntireStroke
    {
        get => _appliesToEntireStroke;
        set => Set(ref _appliesToEntireStroke, value);
    }

    // ---- Tip crosshair (pass 8; pass 9: an OS cursor) ----
    // The drawn tip IS the cursor body in the hide-and-draw
    // regime (pass 8, user decision); a crosshair marks the exact
    // deposit point at its centre. Since pass 9 the crosshair is
    // a real OS cursor (a resource embedded in the exe since
    // pass 10 — CursorResources.dll in pass 9 — managed by
    // CursorManager) rendered over the drawn tip at
    // the physical pointer; this setting selects it: ON applies
    // the Crosshair cursor over the canvas, OFF applies the
    // transparent Blank. A canvas-drawn crosshair of the same
    // glyph remains for keyboard steering away from the pointer.
    // The user asked for the overlay and noted they may hide it
    // in future, so it is a real setting, default ON, with a
    // Switch in the Marker Settings strip ("Tip crosshair"). It
    // lives in MarkerSettings because it is a property of the
    // tip/cursor presentation, like the tip's shape, size and
    // azimuth.
    private bool _showCrosshair = true;

    public bool ShowCrosshair
    {
        get => _showCrosshair;
        set => Set(ref _showCrosshair, value);
    }

    // ---- Representation mode (panel titlebar accessory in FM) ----
    // RepresentationMode: inkColorIsStrokeOnly / inkColorIsFillOnly /
    // inkColorIsStrokeAndFill / inkColorIsStrokeWithSeparateFill.
    private string _representationMode = "stroke only";

    public string RepresentationMode
    {
        get => _representationMode;
        set => Set(ref _representationMode, value);
    }

    // The titlebar accessory's push/pull pair (⌃O / ⌃P) are momentary
    // actions on the current selection, not settings; they are surfaced
    // as notifications so the document window can report them.
    public void PushPaletteToSelected() => Raise(nameof(PushPaletteToSelected));
    public void PullSelectedToPalette() => Raise(nameof(PullSelectedToPalette));

    // ---- Ink Tray (pass 13): fill colour + paint-fill mode ----
    // FM's FMInk beyond the main colour: secondColor (the separate
    // fill), paintFillMode and its per-mode parameters. These are
    // the CURRENT ink's facets, edited in the Ink Tray drawer; the
    // document page applies them selection-aware (FM's rule: with a
    // selection they rewrite the selected drawables' ink; without
    // one they set the current/next stroke's ink) and snapshots
    // them onto each stroke at deposit.
    private Color _fillColor = Color.FromArgb("#246BFD"); // tray blue

    public Color FillColor
    {
        get => _fillColor;
        set => Set(ref _fillColor, value);
    }

    private PaintFillModeKind _paintFillMode = PaintFillModeKind.Solid;

    public PaintFillModeKind PaintFillMode
    {
        get => _paintFillMode;
        set => Set(ref _paintFillMode, value);
    }

    private Color _gradientEndColor = Colors.White;

    public Color GradientEndColor
    {
        get => _gradientEndColor;
        set => Set(ref _gradientEndColor, value);
    }

    private double _gradientAngle = 90;   // FM's gradient angle

    public double GradientAngle
    {
        get => _gradientAngle;
        set => Set(ref _gradientAngle, ((value % 360) + 360) % 360);
    }

    private double _noiseAmount = 0.5;

    public double NoiseAmount
    {
        get => _noiseAmount;
        // Rounded to 2 dp so stepped values serialise cleanly
        // (0.7, not 0.7000000000000002).
        set => Set(ref _noiseAmount, Math.Round(Math.Clamp(value, 0, 1), 2));
    }

    // FM's shading-dictionary defaults (hatchingSpacing 4.0,
    // hatchingRotation 45, hatchingLineWidth 1.0).
    private double _hatchingSpacing = 4.0;
    private double _hatchingRotation = 45.0;
    private double _hatchingLineWidth = 1.0;

    public double HatchingSpacing
    {
        get => _hatchingSpacing;
        set => Set(ref _hatchingSpacing, Math.Clamp(value, 0.5, 100));
    }

    public double HatchingRotation
    {
        get => _hatchingRotation;
        set => Set(ref _hatchingRotation, ((value % 360) + 360) % 360);
    }

    public double HatchingLineWidth
    {
        get => _hatchingLineWidth;
        set => Set(ref _hatchingLineWidth, Math.Clamp(value, 0.25, 20));
    }

    private string _patternKind = "dots";
    private double _patternScale = 12.0;

    public string PatternKind
    {
        get => _patternKind;
        set => Set(ref _patternKind, value);
    }

    public double PatternScale
    {
        get => _patternScale;
        set => Set(ref _patternScale, Math.Clamp(value, 2, 100));
    }

    // The tray palette's mode (FM: NCTWidthPaletteMode, gated by
    // usesAlternatePalettes in Drawing Settings' Palette Keys
    // Extra — "color arrays"). Widths is the plain colour row; the
    // others compute eleven swatches from the current (or
    // selected) colour.
    private PaletteModeKind _paletteMode = PaletteModeKind.Widths;

    public PaletteModeKind PaletteMode
    {
        get => _paletteMode;
        set => Set(ref _paletteMode, value);
    }

    // The current ink as a stroke record (deposit + push).
    public DocInk SnapshotInk() => new()
    {
        StrokeColor = FmkrFile.ToSk(InkColor),
        FillColor = FmkrFile.ToSk(FillColor),
        RepresentationMode = RepresentationMode,
        PaintFillMode = PaintFillMode,
        GradientEndColor = FmkrFile.ToSk(GradientEndColor),
        GradientAngle = GradientAngle,
        NoiseAmount = NoiseAmount,
        HatchingSpacing = HatchingSpacing,
        HatchingRotation = HatchingRotation,
        HatchingLineWidth = HatchingLineWidth,
        PatternKind = PatternKind,
        PatternScale = PatternScale,
    };

    // Load a stroke's ink into the current settings (pull, and the
    // tray's reflection of the selection). Each setter raises its
    // own change; callers that must not re-apply (the document
    // page's selection sync) guard on their side.
    public void ApplyInk(DocInk ink)
    {
        InkColor = ToColor(ink.StrokeColor);
        FillColor = ToColor(ink.FillColor);
        RepresentationMode = ink.RepresentationMode;
        PaintFillMode = ink.PaintFillMode;
        GradientEndColor = ToColor(ink.GradientEndColor);
        GradientAngle = ink.GradientAngle;
        NoiseAmount = ink.NoiseAmount;
        HatchingSpacing = ink.HatchingSpacing;
        HatchingRotation = ink.HatchingRotation;
        HatchingLineWidth = ink.HatchingLineWidth;
        PatternKind = ink.PatternKind;
        PatternScale = ink.PatternScale;
    }

    private static Color ToColor(SkiaSharp.SKColor c) => new(
        c.Red / 255f, c.Green / 255f, c.Blue / 255f, c.Alpha / 255f);
}
