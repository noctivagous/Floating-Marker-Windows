using System.Xml.Linq;
using SkiaSharp;
using FloatingMarkerWindows.Engine;

namespace FloatingMarkerWindows;

// The document model for drawn strokes. A DocStroke is FMStroke's
// record: an ordered list of points, each carrying its location, its
// FMStrokePointType, the azimuth (radians, as in the .fmkr file) and
// the brush size in force when the point was deposited.

public enum DocPointKind
{
    BSpline,
    RoundedCorner,
    HardCorner,
    HardCornerBowedLine,
    RoundedCornerBowedLine,
    ArcByThreeP1,
    ArcByThreeP2,
    BezierFitCurve,
}

// FM's BowedInfo record (LineWorkInteractionEntity.swift), as stored
// in the fmkr:FMSPBowedInfo element.
public sealed record DocBow(
    bool FacingA,
    double NormalHeight,
    bool NormalHeightIsPercent,
    double LineInterpolationLocation,
    double LineInterpolationLocationMultiplier,
    bool IsArc,
    bool MakeCornered,
    bool CorneredAsHard,
    double LineInterpolationDualDistance)
{
    // FMStrokePoint's default BowedInfo.
    public static DocBow Default { get; } =
        new(true, 10, false, 0.5, 1.0, false, false, false, 0);
}

public sealed class DocPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public DocPointKind Kind { get; set; } = DocPointKind.BSpline;
    public double AzimuthRad { get; set; }
    public double BrushWidth { get; set; } = 10;
    public double BrushHeight { get; set; } = 10;
    // Rounded-corner record (fmkr:FMSPRoundedCornerInfo).
    public string CornerRoundingType { get; set; } = "bSpline";
    public double RoundedCornerSegmentLength { get; set; } = 10;
    public DocBow? Bow { get; set; }

    public Vec2 Pos => new(X, Y);

    public DocPoint Clone() => new()
    {
        X = X, Y = Y, Kind = Kind, AzimuthRad = AzimuthRad,
        BrushWidth = BrushWidth, BrushHeight = BrushHeight,
        CornerRoundingType = CornerRoundingType,
        RoundedCornerSegmentLength = RoundedCornerSegmentLength,
        Bow = Bow,
    };

    // The .fmkr type string (FMStrokePointType raw values).
    public string TypeString => Kind switch
    {
        DocPointKind.BSpline => "bSpline",
        DocPointKind.RoundedCorner => "roundedCorner",
        DocPointKind.HardCorner => "hardCorner",
        DocPointKind.HardCornerBowedLine => "hardCornerBowedLine",
        DocPointKind.RoundedCornerBowedLine => "roundedCornerBowedLine",
        DocPointKind.ArcByThreeP1 => "arcByThreeP1",
        DocPointKind.ArcByThreeP2 => "arcByThreeP2",
        DocPointKind.BezierFitCurve => "bezierFitCurve",
        _ => "hardCorner",
    };

    public static DocPointKind KindFromTypeString(string? type) => type switch
    {
        "bSpline" => DocPointKind.BSpline,
        "roundedCorner" => DocPointKind.RoundedCorner,
        "hardCorner" => DocPointKind.HardCorner,
        "hardCornerBowedLine" => DocPointKind.HardCornerBowedLine,
        "roundedCornerBowedLine" => DocPointKind.RoundedCornerBowedLine,
        "arcByThreeP1" => DocPointKind.ArcByThreeP1,
        "arcByThreeP2" => DocPointKind.ArcByThreeP2,
        "bezierFitCurve" => DocPointKind.BezierFitCurve,
        // FM's reader falls back to hardCorner for unknown types.
        _ => DocPointKind.HardCorner,
    };
}

public sealed class DocStroke
{
    public List<DocPoint> Points { get; } = new();

    // The stroke's ink (pass 13): FM's FMInk record — stroke
    // colour, fill colour, representation mode, paint-fill mode
    // and its per-mode parameters. InkColor and RepresentationMode
    // remain as forwarding properties: they are the two facets
    // every earlier pass reads and writes.
    public DocInk Ink { get; set; } = new();
    public SKColor InkColor
    {
        get => Ink.StrokeColor;
        set => Ink.StrokeColor = value;
    }
    // FM's RepresentationMode names, as shown in Marker Settings.
    public string RepresentationMode
    {
        get => Ink.RepresentationMode;
        set => Ink.RepresentationMode = value;
    }

    public BrushTipKind Tip { get; set; } = BrushTipKind.Rectangle;
    public bool Closed { get; set; }

    // fmkr:FMStroke child elements the reader does not consume
    // (FM's own fmkr:ShadingShapesArray, future records): carried
    // through load/save verbatim, per the standing .fmkr rule
    // (spec section 2a: preserve unknown fmkr: elements where
    // practical).
    public List<XElement> PreservedElements { get; } = new();

    // Shape-key record (batch 2): when a shape tool (U / Y / J)
    // deposited this stroke, the slot's shape name and the
    // authored mode points — FM's FMShapeKeyDrawable keeps exactly
    // this on the deposited drawable (pointsArrayForModeBounds).
    // Null for ordinary strokes.
    public string? ShapeKeyName { get; set; }
    // The tool that deposited it ("rectByTwoLines",
    // "ellipseByTwoAxes", "shapeInQuad"); the slot shape above is
    // FM's concept, this is the port's addition to the record.
    public string? ShapeTool { get; set; }
    public List<Vec2> ShapeModePoints { get; } = new();

    private SKPath? _outlineCache;
    private List<Vec2>? _spineCache;

    // Editing (fifth pass) mutates a committed stroke's points in
    // place; the resolved spine and swept outline are cached, so every
    // mutation must invalidate them or the stroke would keep rendering
    // its pre-edit geometry.
    public void Invalidate()
    {
        _outlineCache = null;
        _spineCache = null;
    }

    public DocStroke Clone()
    {
        var clone = new DocStroke
        {
            Ink = Ink.Clone(),
            Tip = Tip,
            Closed = Closed,
            ShapeKeyName = ShapeKeyName,
            ShapeTool = ShapeTool,
        };
        clone.Points.AddRange(Points.Select(p => p.Clone()));
        clone.ShapeModePoints.AddRange(ShapeModePoints);
        clone.PreservedElements.AddRange(PreservedElements.Select(e => new XElement(e)));
        return clone;
    }

    public TipShape TipShape => Tip switch
    {
        BrushTipKind.Ellipse => TipShape.Ellipse,
        BrushTipKind.Rectangle => TipShape.Rectangle,
        BrushTipKind.Uniform => TipShape.Uniform,
        BrushTipKind.UniformPath => TipShape.UniformPath,
        _ => TipShape.Rectangle,
    };

    // Map the FM point records onto NibGlider's composite model (the
    // multiplicity correspondence is FM's own: bSpline x1, rounded x2,
    // hard x3 — see pkStrokePointsArrayForFMStrokePoint and NG's
    // compositeExpansion).
    public CompositePath ToCompositePath()
    {
        var path = new CompositePath { Id = "stroke", Closed = Closed };
        for (var i = 0; i < Points.Count; i++)
        {
            var p = Points[i];
            var point = new PathPoint
            {
                Id = $"p{i}",
                X = p.X,
                Y = p.Y,
            };
            switch (p.Kind)
            {
                case DocPointKind.BSpline:
                    point.Kind = PointKind.BSpline;
                    break;
                case DocPointKind.HardCorner:
                    point.Kind = PointKind.HardCorner;
                    break;
                case DocPointKind.RoundedCorner:
                    point.Kind = PointKind.RoundedCorner;
                    point.Corner = new CornerParams(ParseRounding(p.CornerRoundingType),
                        Math.Max(0, p.RoundedCornerSegmentLength));
                    break;
                case DocPointKind.HardCornerBowedLine:
                case DocPointKind.RoundedCornerBowedLine:
                    point.Kind = p.Kind == DocPointKind.HardCornerBowedLine
                        ? PointKind.HardCorner
                        : PointKind.RoundedCorner;
                    if (point.Kind == PointKind.RoundedCorner)
                        point.Corner = new CornerParams(ParseRounding(p.CornerRoundingType),
                            Math.Max(0, p.RoundedCornerSegmentLength));
                    var bow = p.Bow ?? DocBow.Default;
                    point.Outgoing = new SegmentParams(SegmentKind.BowedLine, new BowedParams(
                        bow.FacingA ? 'A' : 'B',
                        bow.NormalHeight,
                        bow.NormalHeightIsPercent,
                        bow.LineInterpolationLocation,
                        bow.LineInterpolationLocationMultiplier,
                        bow.IsArc,
                        bow.LineInterpolationDualDistance,
                        bow.MakeCornered
                            ? bow.CorneredAsHard ? CorneredApex.Hard : CorneredApex.Rounded
                            : CorneredApex.None));
                    break;
                case DocPointKind.ArcByThreeP1:
                    // NG's triple is anchor/through/end where FM's is
                    // P1(through)/P2(end) after the previous point: the
                    // previous authored point is the arc's anchor, this
                    // point is the through point.
                    point.Kind = PointKind.ArcByThreeStart;
                    point.Outgoing = new SegmentParams(SegmentKind.Arc);
                    break;
                case DocPointKind.ArcByThreeP2:
                    point.Kind = PointKind.ArcByThreeEnd;
                    break;
                default: // BezierFitCurve: no engine counterpart this batch
                    point.Kind = PointKind.BSpline;
                    break;
            }
            path.Points.Add(point);
        }
        return path;
    }

    private static CornerRounding ParseRounding(string? type) => type switch
    {
        "arc" => CornerRounding.Arc,
        "bevel" => CornerRounding.Bevel,
        _ => CornerRounding.BSpline,
    };

    public List<Vec2> SpineSamples() =>
        _spineCache ??= CompositeExpansion.ResolveCompositePath(ToCompositePath());

    // Brush samples along the spine: resampled at a distance stride
    // (FM's interpolation distance), with width/height/azimuth
    // interpolated between the authored points by arc length — the
    // pen-property interpolation PencilKit provided in FM.
    public List<StrokeSample> BrushSamples()
    {
        var spine = SpineSamples();
        var samples = new List<StrokeSample>();
        if (Points.Count == 0 || spine.Count == 0) return samples;
        if (Points.Count == 1 || spine.Count == 1)
        {
            var p = Points[0];
            samples.Add(new StrokeSample(p.Pos, p.BrushWidth, p.BrushHeight,
                p.AzimuthRad, TipShape));
            return samples;
        }
        // Cumulative arc length of the spine polyline, and each
        // authored point's arc-length position (projected onto the
        // nearest spine segment; authored points lie on or near the
        // spine — endpoints are exact).
        var cumulative = new double[spine.Count];
        for (var i = 1; i < spine.Count; i++)
            cumulative[i] = cumulative[i - 1] + Vec2.Distance(spine[i - 1], spine[i]);
        var total = cumulative[^1];
        var authoredAt = Points.Select(p => ProjectDistance(spine, cumulative, p.Pos)).ToArray();

        var minDimension = Points.Min(p => Math.Min(p.BrushWidth, p.BrushHeight));
        var step = Math.Clamp(minDimension * 0.5, 1.5, 12);
        var resampled = TipSweep.ResampleByDistance(spine, step);
        foreach (var r in resampled)
        {
            // The resampled point's own arc-length position, then the
            // brush properties interpolated between the authored points
            // bracketing it (azimuth along the shortest wrap).
            var d = ProjectDistance(spine, cumulative, r);
            var i = 0;
            while (i < authoredAt.Length - 2 && authoredAt[i + 1] < d) i++;
            var a = Points[i];
            var b = Points[Math.Min(i + 1, Points.Count - 1)];
            var span = authoredAt[Math.Min(i + 1, authoredAt.Length - 1)] - authoredAt[i];
            var t = span > 1e-9 ? Math.Clamp((d - authoredAt[i]) / span, 0, 1) : 0;
            var delta = (b.AzimuthRad - a.AzimuthRad) % (2 * Math.PI);
            if (delta > Math.PI) delta -= 2 * Math.PI;
            if (delta < -Math.PI) delta += 2 * Math.PI;
            samples.Add(new StrokeSample(
                r,
                a.BrushWidth + (b.BrushWidth - a.BrushWidth) * t,
                a.BrushHeight + (b.BrushHeight - a.BrushHeight) * t,
                a.AzimuthRad + delta * t,
                TipShape));
        }
        return samples;
    }

    private static double ProjectDistance(
        IReadOnlyList<Vec2> spine, IReadOnlyList<double> cumulative, Vec2 point)
    {
        var best = double.MaxValue;
        var bestDistance = 0.0;
        for (var i = 0; i + 1 < spine.Count; i++)
        {
            var d = ProjectDistanceOnSegment(spine, cumulative, i, point, out var closeness);
            if (closeness < best)
            {
                best = closeness;
                bestDistance = d;
            }
        }
        return bestDistance;
    }

    private static double ProjectDistanceOnSegment(
        IReadOnlyList<Vec2> spine, IReadOnlyList<double> cumulative, int seg, Vec2 point,
        out double closeness)
    {
        var a = spine[seg];
        var b = spine[Math.Min(seg + 1, spine.Count - 1)];
        var abx = b.X - a.X;
        var aby = b.Y - a.Y;
        var len2 = abx * abx + aby * aby;
        var t = len2 > 1e-12
            ? Math.Clamp(((point.X - a.X) * abx + (point.Y - a.Y) * aby) / len2, 0, 1)
            : 0;
        var px = a.X + abx * t;
        var py = a.Y + aby * t;
        closeness = Math.Sqrt(Math.Pow(point.X - px, 2) + Math.Pow(point.Y - py, 2));
        return cumulative[seg] + Math.Sqrt(len2) * t;
    }

    public SKPath OutlinePath() =>
        _outlineCache ??= TipSweep.BuildOutline(BrushSamples(), Closed);
}

public sealed class DocLayer
{
    public required string Name { get; set; }
    public bool IsHidden { get; set; }
    public List<DocStroke> Strokes { get; } = new();

    public DocLayer Clone()
    {
        var clone = new DocLayer { Name = Name, IsHidden = IsHidden };
        clone.Strokes.AddRange(Strokes.Select(s => s.Clone()));
        return clone;
    }
}

// The document: layers in file order (first layer = bottom), an active
// layer, and stroke-level undo/redo by snapshot (a commit is one
// undoable step, as in FM's deposit undo).
public sealed class FmDocument
{
    public List<DocLayer> Layers { get; private set; } = new();
    public int ActiveLayerIndex { get; set; }

    public event Action? Changed;

    private readonly Stack<(List<DocLayer> Layers, int Active)> _undo = new();
    private readonly Stack<(List<DocLayer> Layers, int Active)> _redo = new();

    public static FmDocument CreateDefault()
    {
        var doc = new FmDocument();
        doc.Layers.Add(new DocLayer { Name = "Layer 1" });
        doc.Layers.Add(new DocLayer { Name = "Layer 2" });
        doc.Layers.Add(new DocLayer { Name = "Layer 3" });
        doc.ActiveLayerIndex = 0;
        return doc;
    }

    public DocLayer ActiveLayer =>
        Layers[Math.Clamp(ActiveLayerIndex, 0, Layers.Count - 1)];

    public int StrokeCount => Layers.Sum(l => l.Strokes.Count);

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    private (List<DocLayer>, int) Snapshot() =>
        (Layers.Select(l => l.Clone()).ToList(), ActiveLayerIndex);

    // Editing operations (fifth pass) record one undo step, then
    // mutate the model directly and call NotifyChanged. A contiguous
    // gesture (a carry, a run of point moves) pushes once at its
    // start; the page tracks that.
    public void PushUndoSnapshot()
    {
        _undo.Push(Snapshot());
        _redo.Clear();
    }

    public void NotifyChanged() => Changed?.Invoke();

    public void RemoveStrokeAt(int layerIndex, int strokeIndex)
    {
        if (layerIndex < 0 || layerIndex >= Layers.Count) return;
        var strokes = Layers[layerIndex].Strokes;
        if (strokeIndex < 0 || strokeIndex >= strokes.Count) return;
        strokes.RemoveAt(strokeIndex);
        Changed?.Invoke();
    }

    public void InsertStrokeAt(int layerIndex, int strokeIndex, DocStroke stroke)
    {
        if (layerIndex < 0 || layerIndex >= Layers.Count) return;
        var strokes = Layers[layerIndex].Strokes;
        strokes.Insert(Math.Clamp(strokeIndex, 0, strokes.Count), stroke);
        Changed?.Invoke();
    }

    public void CommitStroke(DocStroke stroke)
    {
        _undo.Push(Snapshot());
        _redo.Clear();
        var layer = ActiveLayer;
        // FM: depositing onto a hidden layer unhides it
        // (addDrawableToCurrentLayer toggles isHidden off).
        layer.IsHidden = false;
        layer.Strokes.Add(stroke);
        Changed?.Invoke();
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        _redo.Push(Snapshot());
        var (layers, active) = _undo.Pop();
        Layers = layers;
        ActiveLayerIndex = active;
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(Snapshot());
        var (layers, active) = _redo.Pop();
        Layers = layers;
        ActiveLayerIndex = active;
        Changed?.Invoke();
        return true;
    }

    public void SetLayerHidden(int index, bool hidden)
    {
        if (index < 0 || index >= Layers.Count) return;
        Layers[index].IsHidden = hidden;
        Changed?.Invoke();
    }

    public void ReplaceAll(List<DocLayer> layers, int activeLayerIndex)
    {
        Layers = layers.Count > 0 ? layers : CreateDefault().Layers;
        ActiveLayerIndex = Math.Clamp(activeLayerIndex, 0, Layers.Count - 1);
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }
}
