using System.Globalization;
using System.Xml.Linq;
using SkiaSharp;
using FloatingMarkerWindows.Engine;

namespace FloatingMarkerWindows;

// .fmkr save/open. The format is FM's own (FMDocument.swift,
// PaperLayer.xmlElement, FMStroke.xmlElements, FMStrokePoint): an SVG
// document with the fmkr namespace (http://www.noctivagous.com/fmkr/)
// carrying the semantic records —
//
//   svg
//     defs (fmkr:Defs="DocumentInformation")
//       fmkr:FloatingMarker version="1.0"
//       fmkr:DrawingBoardSettings margin="…"
//     rect (fmkr:RectType="DrawingPageBackground", fill=page colour)
//     g (fmkr:groupType="DrawingPage", fmkr:currentPaperLayerIndex)
//       g (fmkr:groupType="PaperLayer", fmkr:name, fmkr:isHidden)
//         path (id="fmd<drawing order>", d=<visible outline>,
//               fill/stroke per representation mode,
//               fmkr:DrawableType="FMStroke")
//           fmkr:FMStroke
//             fmkr:FMInk (brushTip, mainColor, representationMode,
//               paintFillMode, secondColor)          (pass 13)
//               fmkr:FMFillSettings (per-mode params) (pass 13)
//             fmkr:FMStrokePoint (type, location="x,y",
//               azimuth=<radians>, brushSize="w,h")
//               [fmkr:FMSPRoundedCornerInfo]
//               [fmkr:FMSPBowedInfo]
//             [fmkr:FMSPShapeKeyInfo] (batch 2: shape-tool record)
//             [unknown fmkr: children, preserved verbatim]
//
// Numbers are invariant-culture (the byte-level format is the
// contract; the writing machinery is .NET's, per the port's standing
// direction). Saves are atomic: write to a temp file, then replace.
public static class FmkrFile
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly XNamespace Fmkr = "http://www.noctivagous.com/fmkr/";
    private static readonly XNamespace Xlink = "http://www.w3.org/1999/xlink";

    private static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);

    // FM writes rgb(r,g,b) with 0-255 components (its writer multiplies
    // the 0-1 components by 255); SKColor components are already bytes.
    private static string Rgb(SKColor c) => $"rgb({c.Red},{c.Green},{c.Blue})";

    public static XDocument BuildDocument(FmDocument document, Color background)
    {
        var root = new XElement(Svg + "svg",
            new XAttribute(XNamespace.Xmlns + "svg", Svg.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "fmkr", Fmkr.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "xlink", Xlink.NamespaceName));

        var defs = new XElement(Svg + "defs",
            new XAttribute(Fmkr + "Defs", "DocumentInformation"),
            new XElement(Fmkr + "FloatingMarker",
                new XAttribute("version", "1.0")),
            new XElement(Fmkr + "DrawingBoardSettings",
                new XAttribute("margin", "0")));
        root.Add(defs);

        root.Add(new XElement(Svg + "rect",
            new XAttribute("width", "100%"),
            new XAttribute("height", "100%"),
            new XAttribute("fill", Rgb(ToSk(background))),
            new XAttribute(Fmkr + "RectType", "DrawingPageBackground")));

        var page = new XElement(Svg + "g",
            new XAttribute(Fmkr + "groupType", "DrawingPage"),
            new XAttribute(Fmkr + "currentPaperLayerIndex",
                document.ActiveLayerIndex.ToString(CultureInfo.InvariantCulture)));
        root.Add(page);

        var drawingOrder = 0;
        foreach (var layer in document.Layers)
        {
            var layerElement = new XElement(Svg + "g",
                new XAttribute(Fmkr + "groupType", "PaperLayer"),
                new XAttribute(Fmkr + "name", layer.Name),
                new XAttribute(Fmkr + "isHidden", layer.IsHidden ? "true" : "false"));
            if (layer.IsHidden)
                layerElement.Add(new XAttribute("visibility", "hidden"));
            foreach (var stroke in layer.Strokes)
                layerElement.Add(BuildStrokeElement(stroke, drawingOrder++));
            page.Add(layerElement);
        }

        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"), root);
    }

    private static XElement BuildStrokeElement(DocStroke stroke, int drawingOrder)
    {
        var path = new XElement(Svg + "path",
            new XAttribute("id", $"fmd{drawingOrder}"));

        // The visible path: FM writes the stroke's rendered outline as
        // the path data (its bezierPath). Uniform-path tips render as
        // the spine itself in FM, so their spine is the path.
        string d;
        if (stroke.Tip == BrushTipKind.UniformPath)
        {
            d = TipSweep.PolylinePathData(stroke.SpineSamples(), stroke.Closed);
        }
        else
        {
            var outline = stroke.OutlinePath();
            d = outline.IsEmpty
                ? TipSweep.PolylinePathData(stroke.SpineSamples(), stroke.Closed)
                : TipSweep.ToSvgPathData(outline);
        }
        path.Add(new XAttribute("d", d));

        // Fill/stroke attributes follow FM's
        // applyFillAndStrokeSVGPathAttributes per representation mode.
        var rgb = Rgb(stroke.InkColor);
        switch (stroke.RepresentationMode)
        {
            case "fill only":
                path.Add(new XAttribute("fill", rgb));
                path.Add(new XAttribute("stroke", "none"));
                break;
            case "fill & stroke":
                path.Add(new XAttribute("stroke", rgb));
                path.Add(new XAttribute("fill", rgb));
                break;
            case "stroke + separate fill":
                // FM: the fill is the second colour.
                path.Add(new XAttribute("stroke", rgb));
                path.Add(new XAttribute("fill", Rgb(stroke.Ink.FillColor)));
                break;
            default: // "stroke only"
                path.Add(new XAttribute("stroke", rgb));
                path.Add(new XAttribute("fill", "none"));
                break;
        }

        path.Add(new XAttribute(Fmkr + "DrawableType", "FMStroke"));

        var record = new XElement(Fmkr + "FMStroke");
        // FM's ink record, first child of fmkr:FMStroke (FM adds it
        // via addAccompanyingFMKRTagsInkShadingShapes before the
        // points). Pass 13 completes it: FM writes brushTip /
        // mainColor / representationMode; the port adds
        // paintFillMode / secondColor / fmkr:FMFillSettings.
        record.Add(InkXml.BuildFmInkElement(stroke.Ink, TipRaw(stroke.Tip)));
        if (stroke.Tip == BrushTipKind.Uniform)
            record.Add(new XAttribute("closeUniformBezier", stroke.Closed ? "true" : "false"));
        // Closed-ness for every tip (batch 2): the visible path
        // data cannot carry it for shape tips (their outline is a
        // closed path either way), so the record states it. Only
        // written when true, so open strokes' files are unchanged.
        if (stroke.Closed)
            record.Add(new XAttribute("closed", "true"));
        foreach (var point in stroke.Points)
            record.Add(BuildPointElement(point));
        if (stroke.ShapeKeyName is not null)
        {
            var shapeInfo = new XElement(Fmkr + "FMSPShapeKeyInfo",
                new XAttribute("shape", stroke.ShapeKeyName),
                new XAttribute("modePoints",
                    string.Join(";", stroke.ShapeModePoints.Select(p => $"{Num(p.X)},{Num(p.Y)}"))));
            if (stroke.ShapeTool is not null)
                shapeInfo.Add(new XAttribute("tool", stroke.ShapeTool));
            record.Add(shapeInfo);
        }
        // Unknown fmkr: children carried through from load,
        // re-emitted verbatim after the known records.
        foreach (var preserved in stroke.PreservedElements)
            record.Add(new XElement(preserved));
        path.Add(record);
        return path;
    }

    // FMBrushTip raw values (FMStroke.swift).
    private static string TipRaw(BrushTipKind tip) => tip switch
    {
        BrushTipKind.Ellipse => "ellipse",
        BrushTipKind.Rectangle => "rectangle",
        BrushTipKind.Uniform => "uniform",
        BrushTipKind.UniformPath => "uniformPath",
        _ => "rectangle",
    };

    private static BrushTipKind TipFromRaw(string? raw) => raw switch
    {
        "ellipse" => BrushTipKind.Ellipse,
        "uniform" => BrushTipKind.Uniform,
        "uniformPath" => BrushTipKind.UniformPath,
        _ => BrushTipKind.Rectangle,
    };

    private static XElement BuildPointElement(DocPoint point)
    {
        var element = new XElement(Fmkr + "FMStrokePoint",
            new XAttribute("type", point.TypeString),
            new XAttribute("location", $"{Num(point.X)},{Num(point.Y)}"),
            new XAttribute("azimuth", Num(point.AzimuthRad)),
            new XAttribute("brushSize", $"{Num(point.BrushWidth)},{Num(point.BrushHeight)}"));
        if (point.Kind is DocPointKind.RoundedCorner or DocPointKind.RoundedCornerBowedLine)
        {
            element.Add(new XElement(Fmkr + "FMSPRoundedCornerInfo",
                new XAttribute("cornerRoundingType", point.CornerRoundingType),
                new XAttribute("roundedCornerSegmentLength", Num(point.RoundedCornerSegmentLength))));
        }
        if (point.Kind is DocPointKind.HardCornerBowedLine or DocPointKind.RoundedCornerBowedLine)
        {
            var bow = point.Bow ?? DocBow.Default;
            element.Add(new XElement(Fmkr + "FMSPBowedInfo",
                new XAttribute("isFacingA", bow.FacingA ? "true" : "false"),
                new XAttribute("normalHeight", Num(bow.NormalHeight)),
                new XAttribute("normalHeightIsPercentageOfLineLength", bow.NormalHeightIsPercent ? "true" : "false"),
                new XAttribute("lineInterpolationLocation", Num(bow.LineInterpolationLocation)),
                new XAttribute("lineInterpolationLocationMultiplier", Num(bow.LineInterpolationLocationMultiplier)),
                new XAttribute("isArc", bow.IsArc ? "true" : "false"),
                new XAttribute("makeCornered", bow.MakeCornered ? "true" : "false"),
                new XAttribute("corneredAsHard", bow.CorneredAsHard ? "true" : "false"),
                new XAttribute("lineInterpolationDualDistance", Num(bow.LineInterpolationDualDistance))));
        }
        return element;
    }

    public static void Save(FmDocument document, string filePath, Color background)
    {
        var doc = BuildDocument(document, background);
        var tempPath = filePath + ".tmp";
        using (var stream = File.Create(tempPath))
            doc.Save(stream);
        // Atomic replace of the destination.
        if (File.Exists(filePath))
            File.Replace(tempPath, filePath, null);
        else
            File.Move(tempPath, filePath);
    }

    public static SKColor ToSk(Color color) => new(
        (byte)Math.Round(color.Red * 255),
        (byte)Math.Round(color.Green * 255),
        (byte)Math.Round(color.Blue * 255),
        (byte)Math.Round(color.Alpha * 255));

    // ---------- reading ----------

    public static FmDocument Load(string filePath)
    {
        var doc = XDocument.Load(filePath);
        var root = doc.Root ?? throw new InvalidDataException("Empty .fmkr file");
        var document = new FmDocument();

        var pageGroup = root.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "g" &&
                                 (string?)e.Attribute(Fmkr + "groupType") == "DrawingPage")
            ?? root;
        var layerGroups = pageGroup.Elements()
            .Where(e => e.Name.LocalName == "g" &&
                        (string?)e.Attribute(Fmkr + "groupType") == "PaperLayer")
            .ToList();
        if (layerGroups.Count == 0)
        {
            // No layer structure: every FMStroke path in the file lands
            // on a single layer.
            var layer = new DocLayer { Name = "Layer 1" };
            foreach (var pathElement in root.Descendants().Where(IsFmStrokePath))
                if (ParseStroke(pathElement) is { } stroke)
                    layer.Strokes.Add(stroke);
            document.ReplaceAll(new List<DocLayer> { layer }, 0);
            return document;
        }

        var layers = new List<DocLayer>();
        foreach (var layerGroup in layerGroups)
        {
            var layer = new DocLayer
            {
                Name = (string?)layerGroup.Attribute(Fmkr + "name") ?? $"Layer {layers.Count + 1}",
                IsHidden = ((string?)layerGroup.Attribute(Fmkr + "isHidden")) == "true" ||
                           ((string?)layerGroup.Attribute("visibility")) == "hidden",
            };
            foreach (var pathElement in layerGroup.Descendants().Where(IsFmStrokePath))
                if (ParseStroke(pathElement) is { } stroke)
                    layer.Strokes.Add(stroke);
            layers.Add(layer);
        }
        var active = int.TryParse(
            (string?)pageGroup.Attribute(Fmkr + "currentPaperLayerIndex"),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
        document.ReplaceAll(layers, active);
        return document;
    }

    private static bool IsFmStrokePath(XElement element) =>
        element.Name.LocalName == "path" &&
        element.Elements().Any(c => c.Name.LocalName == "FMStroke");

    private static DocStroke? ParseStroke(XElement pathElement)
    {
        var record = pathElement.Elements()
            .FirstOrDefault(c => c.Name.LocalName == "FMStroke");
        if (record is null) return null;
        var stroke = new DocStroke
        {
            InkColor = ParsePathColor(pathElement),
            // FM's per-stroke record does not carry the brush tip; the
            // panel default (FMInk's) is the rectangle tip.
            Tip = BrushTipKind.Rectangle,
        };
        var fill = (string?)pathElement.Attribute("fill");
        var strokeAttr = (string?)pathElement.Attribute("stroke");
        stroke.RepresentationMode =
            fill is not (null or "none") && strokeAttr is not (null or "none") ? "fill & stroke"
            : fill is not (null or "none") ? "fill only"
            : "stroke only";
        // The ink record (pass 13): when fmkr:FMInk is present it
        // is authoritative — main colour, representation mode,
        // brush tip, and the port's paint-fill completion — exactly
        // as FM's reader prefers the record over the path
        // attributes. Unknown fmkr:FMStroke children are preserved
        // for re-emission.
        var inkElement = record.Elements()
            .FirstOrDefault(c => c.Name.LocalName == "FMInk");
        if (InkXml.ParseFmInkElement(inkElement, out var brushTipRaw) is { } ink)
        {
            stroke.Ink = ink;
            stroke.Tip = TipFromRaw(brushTipRaw ?? "uniform");
        }
        foreach (var child in record.Elements())
        {
            if (child.Name.LocalName is "FMStrokePoint" or "FMSPShapeKeyInfo" or "FMInk")
                continue;
            stroke.PreservedElements.Add(new XElement(child));
        }
        foreach (var pointElement in record.Elements()
                     .Where(c => c.Name.LocalName == "FMStrokePoint"))
        {
            var point = new DocPoint
            {
                Kind = DocPoint.KindFromTypeString((string?)pointElement.Attribute("type")),
            };
            var location = ((string?)pointElement.Attribute("location") ?? "0,0").Split(',');
            if (location.Length > 1)
            {
                point.X = ParseNum(location[0]);
                point.Y = ParseNum(location[1]);
            }
            point.AzimuthRad = ParseNum((string?)pointElement.Attribute("azimuth") ?? "0");
            var brushSize = ((string?)pointElement.Attribute("brushSize") ?? "10,10").Split(',');
            if (brushSize.Length > 1)
            {
                point.BrushWidth = ParseNum(brushSize[0], 10);
                point.BrushHeight = ParseNum(brushSize[1], 10);
            }
            var rounded = pointElement.Elements()
                .FirstOrDefault(c => c.Name.LocalName == "FMSPRoundedCornerInfo");
            if (rounded is not null)
            {
                point.CornerRoundingType =
                    (string?)rounded.Attribute("cornerRoundingType") ?? "bSpline";
                point.RoundedCornerSegmentLength =
                    ParseNum((string?)rounded.Attribute("roundedCornerSegmentLength") ?? "5", 5);
            }
            var bowed = pointElement.Elements()
                .FirstOrDefault(c => c.Name.LocalName == "FMSPBowedInfo");
            if (bowed is not null)
            {
                // Defaults per BowedInfo.init(xmlElement:) in FM.
                point.Bow = new DocBow(
                    ParseBool((string?)bowed.Attribute("isFacingA"), true),
                    ParseNum((string?)bowed.Attribute("normalHeight") ?? "10", 10),
                    ParseBool((string?)bowed.Attribute("normalHeightIsPercentageOfLineLength"), true),
                    Math.Clamp(ParseNum((string?)bowed.Attribute("lineInterpolationLocation") ?? "0.5", 0.5), 0, 1),
                    ParseNum((string?)bowed.Attribute("lineInterpolationLocationMultiplier") ?? "0.5", 0.5),
                    ParseBool((string?)bowed.Attribute("isArc"), false),
                    ParseBool((string?)bowed.Attribute("makeCornered"), false),
                    ParseBool((string?)bowed.Attribute("corneredAsHard"), false),
                    Math.Clamp(ParseNum((string?)bowed.Attribute("lineInterpolationDualDistance") ?? "0"), 0, 1));
            }
            stroke.Points.Add(point);
        }
        // Closed-ness (batch 2): read back the record attribute;
        // closeUniformBezier covers files written before it (the
        // flag was previously dropped on load, so closed strokes
        // reopened as open).
        stroke.Closed =
            (string?)record.Attribute("closed") == "true" ||
            (string?)record.Attribute("closeUniformBezier") == "true";
        var shapeInfo = record.Elements()
            .FirstOrDefault(c => c.Name.LocalName == "FMSPShapeKeyInfo");
        if (shapeInfo is not null)
        {
            stroke.ShapeKeyName = (string?)shapeInfo.Attribute("shape");
            stroke.ShapeTool = (string?)shapeInfo.Attribute("tool");
            var modePoints = (string?)shapeInfo.Attribute("modePoints");
            if (!string.IsNullOrEmpty(modePoints))
            {
                foreach (var pair in modePoints.Split(';'))
                {
                    var xy = pair.Split(',');
                    if (xy.Length > 1)
                        stroke.ShapeModePoints.Add(
                            new Vec2(ParseNum(xy[0]), ParseNum(xy[1])));
                }
            }
        }
        return stroke.Points.Count > 0 ? stroke : null;
    }

    private static SKColor ParsePathColor(XElement pathElement)
    {
        foreach (var attr in new[] { "fill", "stroke" })
        {
            var value = (string?)pathElement.Attribute(attr);
            if (value is null || value == "none") continue;
            if (TryParseRgb(value, out var color)) return color;
        }
        return SKColors.Black;
    }

    private static bool TryParseRgb(string value, out SKColor color)
    {
        color = SKColors.Black;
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

    private static double ParseNum(string? value, double fallback = 0) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;

    private static bool ParseBool(string? value, bool fallback) =>
        value is null ? fallback : value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
}
