using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FloatingMarkerWindows;

// Shared state for the Drawing Settings panel. The values and defaults
// come from Floating Marker's Drawing Settings panel (MainMenu.xib) and
// the action handlers in InkAndLineSettingsManager.swift: the manager's
// properties are the settings (angleSnapping, gridSnappingEdgeLength,
// vanishingPointCount, ...), and each panel control writes one of them.
// The Windows panel writes the same-named values here; the document
// window observes them for the settings that already have a visible
// effect (grid, background), and every change is mirrored into the
// document window's titlebar status readout.
public sealed class DrawingSettings : INotifyPropertyChanged
{
    public static DrawingSettings Current { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    // ---- Snapping (FM: SNAPPING:) ----
    private bool _snapAngle;                 // changeAngleSnapping: (default false)
    private double _snapAngleInterval = 10;  // angleSnappingInterval = 10 (degrees)
    private bool _snapLength;                // changeLengthSnapping:
    private double _snapLengthInterval = 5;  // "5 pt" field in the XIB
    private bool _snapPoints;                // changePointsSnapping:
    private bool _snapPaths;                 // changePathsSnapping:
    private bool _snapAlignment;             // changeAlignmentPointLinesSnapping:
    private bool _connectLivePath;           // changeConnectLivePathToPaths:

    public bool SnapAngle { get => _snapAngle; set => Set(ref _snapAngle, value); }
    public double SnapAngleInterval { get => _snapAngleInterval; set => Set(ref _snapAngleInterval, value); }
    public bool SnapLength { get => _snapLength; set => Set(ref _snapLength, value); }
    public double SnapLengthInterval { get => _snapLengthInterval; set => Set(ref _snapLengthInterval, value); }
    public bool SnapPoints { get => _snapPoints; set => Set(ref _snapPoints, value); }
    public bool SnapPaths { get => _snapPaths; set => Set(ref _snapPaths, value); }
    public bool SnapAlignment { get => _snapAlignment; set => Set(ref _snapAlignment, value); }
    public bool ConnectLivePath { get => _connectLivePath; set => Set(ref _connectLivePath, value); }

    public void ResetSnapping()
    {
        // FM: resetAllSnappingToOff:
        SnapAngle = false; SnapLength = false; SnapPoints = false;
        SnapPaths = false; SnapAlignment = false; GridSnapping = false;
    }

    // ---- Grid (FM: GRID:) ----
    private bool _showGrid = true;                       // changeShowGrid: show/hide
    private Color _gridColor = Color.FromArgb("#404040"); // gridColor = darkGray
    private string _gridType = "□ square (dots)";         // changeGridSnappingType:
    private double _gridSpacing = 5;                      // "5 pt" side-length field
    private bool _gridSnapping;                           // changeGridSnappingFromCheckbox:

    public bool ShowGrid { get => _showGrid; set => Set(ref _showGrid, value); }
    public Color GridColor { get => _gridColor; set => Set(ref _gridColor, value); }
    public string GridType { get => _gridType; set => Set(ref _gridType, value); }
    public double GridSpacing { get => _gridSpacing; set => Set(ref _gridSpacing, value); }
    public bool GridSnapping { get => _gridSnapping; set => Set(ref _gridSnapping, value); }

    // ---- Line Bowing (FM: LINE BOWING:) ----
    private int _bowPeakLocation = 5;              // slider 1..9, value 5
    private int _bowPeakFlatness;                  // slider 0..10
    private int _bowMultiplyOffset = 5;            // slider 0..10 (1x..2x)
    private bool _bowCorneredAsHard;               // segmented round/hard
    private bool _bowMakeCornered;                 // "make cornered:" checkbox
    private bool _bowModeIsArc;                    // segmented b-spline/arc
    private bool _bowHeightIsPercentage = true;    // "% of line length:" (on in XIB)
    private double _bowHeightPercent = 47.89;      // slider 1..100, XIB value
    private double _bowHeightFixed = 10;           // "fixed distance:" field

    public int BowPeakLocation { get => _bowPeakLocation; set => Set(ref _bowPeakLocation, value); }
    public int BowPeakFlatness { get => _bowPeakFlatness; set => Set(ref _bowPeakFlatness, value); }
    public int BowMultiplyOffset { get => _bowMultiplyOffset; set => Set(ref _bowMultiplyOffset, value); }
    public bool BowCorneredAsHard { get => _bowCorneredAsHard; set => Set(ref _bowCorneredAsHard, value); }
    public bool BowMakeCornered { get => _bowMakeCornered; set => Set(ref _bowMakeCornered, value); }
    public bool BowModeIsArc { get => _bowModeIsArc; set => Set(ref _bowModeIsArc, value); }
    public bool BowHeightIsPercentage { get => _bowHeightIsPercentage; set => Set(ref _bowHeightIsPercentage, value); }
    public double BowHeightPercent { get => _bowHeightPercent; set => Set(ref _bowHeightPercent, value); }
    public double BowHeightFixed { get => _bowHeightFixed; set => Set(ref _bowHeightFixed, value); }

    public void ResetBowing()
    {
        // FM: resetBowedLineSettings:
        BowPeakLocation = 5; BowPeakFlatness = 0; BowMultiplyOffset = 5;
        BowCorneredAsHard = false; BowMakeCornered = false; BowModeIsArc = false;
        BowHeightIsPercentage = true; BowHeightPercent = 47.89; BowHeightFixed = 10;
    }

    // ---- Corner Rounding (FM: CORNER ROUNDING:) ----
    private string _cornerRoundingType = "arc";  // segmented arc/b-spline/bevel
    private double _cornerLength = 10;           // "corner length:" field = 10

    public string CornerRoundingType { get => _cornerRoundingType; set => Set(ref _cornerRoundingType, value); }
    public double CornerLength { get => _cornerLength; set => Set(ref _cornerLength, value); }

    // ---- Shading Shapes (FM: SHADING SHAPES:) ----
    private bool _shadingShapesOn;          // shadingShapesModeIsOn = false
    private bool _strokesBuildUpShading;    // strokesAddShadeForSS = false

    public bool ShadingShapesOn { get => _shadingShapesOn; set => Set(ref _shadingShapesOn, value); }
    public bool StrokesBuildUpShading { get => _strokesBuildUpShading; set => Set(ref _strokesBuildUpShading, value); }

    // ---- Shape Keys (FM: SHAPE KEYS:) ----
    private string _ellipseSlot = "ellipse";
    private string _rectangleSlot = "rounded rectangle";
    private string _shapeInQuadSlot = "grid of lines";
    private bool _ellipseRadiusOnly;        // "radius only" checkbox

    public string EllipseSlot { get => _ellipseSlot; set => Set(ref _ellipseSlot, value); }
    public string RectangleSlot { get => _rectangleSlot; set => Set(ref _rectangleSlot, value); }
    public string ShapeInQuadSlot { get => _shapeInQuadSlot; set => Set(ref _shapeInQuadSlot, value); }
    public bool EllipseRadiusOnly { get => _ellipseRadiusOnly; set => Set(ref _ellipseRadiusOnly, value); }

    // ---- Perspective (FM: PERSPECTIVE:) ----
    private int _vanishingPointCount = 2;   // vanishingPointCount = 2 (1..3)
    private bool _vanishingPointGuides;     // on/off segmented
    private bool _vpSnapping;               // "v.p. snapping" checkbox
    private bool _vpRotate;                 // "rotate:" checkbox
    private double _vpRotateAngle;          // field = 0
    private double _vpSpacing;              // "spacing:" field = 0
    private Color _vpGridColor = Color.FromArgb("#808080");
    private bool _vpSinglePoint = true;     // "for single-point" (on in XIB)
    private bool _vpTwoPoint = true;        // "for two-point" (on in XIB)

    public int VanishingPointCount { get => _vanishingPointCount; set => Set(ref _vanishingPointCount, value); }
    public bool VanishingPointGuides { get => _vanishingPointGuides; set => Set(ref _vanishingPointGuides, value); }
    public bool VpSnapping { get => _vpSnapping; set => Set(ref _vpSnapping, value); }
    public bool VpRotate { get => _vpRotate; set => Set(ref _vpRotate, value); }
    public double VpRotateAngle { get => _vpRotateAngle; set => Set(ref _vpRotateAngle, value); }
    public double VpSpacing { get => _vpSpacing; set => Set(ref _vpSpacing, value); }
    public Color VpGridColor { get => _vpGridColor; set => Set(ref _vpGridColor, value); }
    public bool VpSinglePoint { get => _vpSinglePoint; set => Set(ref _vpSinglePoint, value); }
    public bool VpTwoPoint { get => _vpTwoPoint; set => Set(ref _vpTwoPoint, value); }

    // ---- Drawing Document (FM: DRAWING DOCUMENT:) ----
    private Color _documentBackground = Color.FromArgb("#808080"); // backgroundColor = white 0.5

    public Color DocumentBackground { get => _documentBackground; set => Set(ref _documentBackground, value); }

    // Rulers are a Windows-port addition (FM never had them; the user
    // authorised filling that gap). Default on.
    private bool _showRulers = true;

    public bool ShowRulers { get => _showRulers; set => Set(ref _showRulers, value); }

    // ---- Noising of Lines (FM: NOISING OF LINES:) ----
    private bool _noisingOn;                       // on/off segmented
    private string _noiseTarget = "exterior";      // segmented exterior / spline

    public bool NoisingOn { get => _noisingOn; set => Set(ref _noisingOn, value); }
    public string NoiseTarget { get => _noiseTarget; set => Set(ref _noiseTarget, value); }

    // ---- Anchor Points (FM: ANCHOR POINTS:) ----
    private bool _permanentAnchorShown = true;     // segmented show/hide
    private bool _usePermanentAnchor;              // on/off segmented

    public bool PermanentAnchorShown { get => _permanentAnchorShown; set => Set(ref _permanentAnchorShown, value); }
    public bool UsePermanentAnchor { get => _usePermanentAnchor; set => Set(ref _usePermanentAnchor, value); }

    // ---- Loaded Object (FM: LOADED OBJECT:) ----
    private bool _loadedObjectShown = true;        // segmented show/hide
    private bool _dabShowsLoadedObject;            // on/off segmented

    public bool LoadedObjectShown { get => _loadedObjectShown; set => Set(ref _loadedObjectShown, value); }
    public bool DabShowsLoadedObject { get => _dabShowsLoadedObject; set => Set(ref _dabShowsLoadedObject, value); }

    // ---- Live Combinatorics (FM: LIVE COMBINATORICS:) ----
    private bool _combinatoricsOn;                 // on/off segmented
    private string _combineMode = "union";         // segmented subtraction/intersection/union
    private bool _receiverDeterminesStyle = true;  // radio (on in XIB)
    private bool _depositIfNoOverlap = true;       // radio (on in XIB)
    private bool _separateSubtractionPieces = true;// radio (on in XIB)
    private bool _liveUnionWithLast;               // on/off segmented

    public bool CombinatoricsOn { get => _combinatoricsOn; set => Set(ref _combinatoricsOn, value); }
    public string CombineMode { get => _combineMode; set => Set(ref _combineMode, value); }
    public bool ReceiverDeterminesStyle { get => _receiverDeterminesStyle; set => Set(ref _receiverDeterminesStyle, value); }
    public bool DepositIfNoOverlap { get => _depositIfNoOverlap; set => Set(ref _depositIfNoOverlap, value); }
    public bool SeparateSubtractionPieces { get => _separateSubtractionPieces; set => Set(ref _separateSubtractionPieces, value); }
    public bool LiveUnionWithLast { get => _liveUnionWithLast; set => Set(ref _liveUnionWithLast, value); }

    // ---- Live Replication (FM: LIVE REPLICATION:) ----
    private bool _replicationOn;                   // on/off segmented
    private string _replicationMode = "radial";    // popup radial/mirror/2D/1D/along brush stroke/whorl
    private double _replicationFrameWidth = 100;   // "width:" field = 100
    private double _replicationFrameHeight = 100;  // "height:" field = 100
    private bool _replicationGuidelines = true;    // "draw guidelines" (on in XIB)
    private string _replicationOutput = "single shape"; // segmented single shape/multiple

    public bool ReplicationOn { get => _replicationOn; set => Set(ref _replicationOn, value); }
    public string ReplicationMode { get => _replicationMode; set => Set(ref _replicationMode, value); }
    public double ReplicationFrameWidth { get => _replicationFrameWidth; set => Set(ref _replicationFrameWidth, value); }
    public double ReplicationFrameHeight { get => _replicationFrameHeight; set => Set(ref _replicationFrameHeight, value); }
    public bool ReplicationGuidelines { get => _replicationGuidelines; set => Set(ref _replicationGuidelines, value); }
    public string ReplicationOutput { get => _replicationOutput; set => Set(ref _replicationOutput, value); }

    // ---- B-Spline (FM: B-SPLINE:) ----
    private bool _showLiveControlPoints;      // changeShowStrokeControlPoints:
    private bool _showFinishedControlPoints;  // changeShowAllControlPoints:
    private bool _showShapeGuidelines;

    public bool ShowLiveControlPoints { get => _showLiveControlPoints; set => Set(ref _showLiveControlPoints, value); }
    public bool ShowFinishedControlPoints { get => _showFinishedControlPoints; set => Set(ref _showFinishedControlPoints, value); }
    public bool ShowShapeGuidelines { get => _showShapeGuidelines; set => Set(ref _showShapeGuidelines, value); }

    // ---- Palette Keys Extra (FM: PALETTE KEYS EXTRA:) ----
    private bool _colorArraysOn;   // changeUsesAlternatePalettes:
    private bool _pushPullOn;      // changeUsesPushPullRelToPaletteKeys:

    public bool ColorArraysOn { get => _colorArraysOn; set => Set(ref _colorArraysOn, value); }
    public bool PushPullOn { get => _pushPullOn; set => Set(ref _pushPullOn, value); }

    // ---- Status Messages (FM: STATUS MESSAGES) ----
    private bool _statusMessagesOn;            // on/off segmented
    private int _messageImportance = 3;        // slider 1..3, value 3 (lowest..highest only)
    private bool _jumpToSectionOnCommand;      // on/off segmented

    public bool StatusMessagesOn { get => _statusMessagesOn; set => Set(ref _statusMessagesOn, value); }
    public int MessageImportance { get => _messageImportance; set => Set(ref _messageImportance, value); }
    public bool JumpToSectionOnCommand { get => _jumpToSectionOnCommand; set => Set(ref _jumpToSectionOnCommand, value); }
}
