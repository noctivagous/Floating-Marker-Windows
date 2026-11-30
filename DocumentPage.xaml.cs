using Microsoft.Maui.Storage;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using FloatingMarkerWindows.Engine;
#if WINDOWS
using System.Runtime.InteropServices;
using Windows.System;
#endif

namespace FloatingMarkerWindows;

// Floating Marker's document window: an in-window titlebar band, a paper
// canvas, and the Ink Tray / Layers / Keyboard interior drawers. The
// drawers are overlays in this window, following FMInteriorPanel's role in
// the Mac app; Marker Settings and Drawing Settings remain free windows.
//
// Drawer key mapping (user direction, 2026-11-30 — J/K/L are the
// drawer keys):
//   Ink Tray:  J     (chip: "Ink Tray · J")
//   Keyboard:  K     (chip: "Keyboard · K"; Ctrl+K also works —
//                     FM's Command+K, kept as an alias)
//   Layers:    L     (chip: "Layers · L")
//   Shading:   Ctrl+H (FM chip: "Shading · ^H")
// This supersedes the port's earlier K = Ink binding. J's old jobs
// move: Shape in Quad (FM's J) is on Shift+J, and the J cursor-down
// alias is retired — cursor movement is the arrow keys plus H
// (left); J/K/L are not HJKL movement keys.
//
// Drawing keys (fourth pass), from FM's Keyboard Panel definitions and
// LineWorkInteractionEntity's key presses. FM's scheme: a point key
// deposits a point at the cursor (the "current point in the active
// layer"), retyping the trailing live point to the pressed kind; End
// deposits the stroke onto the page. This build keeps the user-visible
// contract — one key-click at the cursor deposits one point of that
// kind — without FM's trailing rubber point:
//   F  B-Spline point        S  Smoothed point (bSpline deposit)
//   D  Rounded Corner        G  Hard Corner
//   E  Rounded Corner Bow, facing A    C  Rounded Corner Bow, facing B
//   T  Hard Corner Bow, facing A       B  Hard Corner Bow, facing B
//   A  End (finish + deposit the stroke)   R  Complete Shape (finish closed)
//   W  Stamp Line (deposit, keep drawing from the last point)
//   Q / Escape  Quit the live stroke (cancel)
//   Backspace  Erase the last live point
//   Z  Undo (when not drawing; while drawing Z erases the last point,
//      as on NibGlider's spline board)   X  Redo
//   Ctrl+Z / Ctrl+Shift+Z / Ctrl+Y  Undo / Redo
//   Ctrl+S  Save .fmkr (direct once the document is named;
//           Save-As picker only while it is still Untitled)
//   Ctrl+Shift+S  Save As .fmkr    Ctrl+O  Open .fmkr
//
// Selection & editing keys (fifth pass). FM's own bindings, from
// keyboardMappingsDescriptions.plist: keycode 48 (Tab) is Select
// (PaperLayer.selectAtCursor hit-tests at the cursor and makes the hit
// drawable the selection; the titlebar shows "selected: N"), keycode
// 49 (Space) is Cart (carting locks the selection to the cursor until
// Space is pressed again), keycode 51 (Backspace) is Delete Selected
// Objects. FM has no point-editing of committed strokes, so the
// point-editing bindings below are this port's, built from the same
// vocabulary (the deposit keys retype the point being edited, as FM's
// point keys retype the trailing live point):
//   Tab            Select the stroke at the cursor (Shift+Tab or a
//                  repeated Tab at one spot cycles overlapping strokes)
//   Space          Begin / end carting the selected stroke
//   Backspace / Delete (idle, selection)  Delete the selected stroke
//   Ctrl+D         Duplicate the selected stroke (invented binding)
//   Enter          Enter / leave point editing on the selected stroke
//   In point editing:
//     Tab / Shift+Tab   Next / previous point
//     Arrows, H, J      Move the current point (the cursor follows)
//     F/S/D/G/E/C/T/B   Retype the current point to that kind
//     I                 Insert a point after the current one, at the
//                       cursor (invented binding)
//     Backspace/Delete  Delete the current point
//     Escape            Leave point editing (selection stays)
//   Escape (selection, idle)  Clear the selection
//
// Mouse steering and the completed selection (sixth pass). FM's
// model (the user's account, confirmed in the Mac source): the mouse
// cursor as it moves determines what gets drawn — ActivePenLayer's
// mouseMoved sets the current point and LineWorkInteractionEntity
// moves the live stroke's trailing point to it — and key-clicks act
// at that cursor. Inside the canvas the brush tip IS the cursor
// (ActivePenLayer renders the tip as the cursor image): here the OS
// cursor over the canvas is a real custom cursor whose image is the
// current tip rendered from Marker Settings (CanvasTipCursor),
// regenerated whenever the tip's appearance changes; the Skia tip
// outline drawn at the document cursor covers keyboard steering
// (when the pointer is elsewhere) and is suppressed while the
// pointer is over the canvas, where the OS cursor already shows
// the tip. Mouse clicks follow PaperLayer.mouseDown: click selects
// (clearing first), Shift+click toggles membership, click on empty
// clears; dragging a selected object moves the whole selection (one
// undo step, FM's "Drag/Cart Objects"). FM's rectangle select is
// key-driven — C begins/ends it, the mouse steers the rectangle, and
// the selection live-updates from the rectangle
// (makeSelectedDrawablesFromRect) — and a mouse drag on empty canvas
// is this port's conventional equivalent of the same rectangle.
// Rotate/scale keys (FM's azimuth and stroke-scale keys, from
// InputInteractionManager): ' clockwise / ; counterclockwise and
// ] increment / [ decrement, with Shift = the upper tier and
// Alt = the lower tier. With a selection (idle) they transform the
// selection about the selection anchor (rotate ' +5/+15/+1 degrees,
// scale x1.1/x1.5/x1.05 and x0.9/x0.5/x0.97); without one they adjust
// the tip (' ; turn Marker Settings' azimuth -/+10/45/5 degrees; the
// plain [ ] keys grow/shrink the brush width by FM's formula, and
// the upper/lower scale tiers are inert, as in FM). X (FM's "Move
// Selection Anchor Point", keycode 7) places the purple anchor at
// the cursor when a selection exists; with none it stays Redo.
// Control points are NOT shown for a selection by default: Return
// (Enter) activates point display/editing, as the fifth pass built
// it; leaving point editing hides them again.
//
// Seventh pass (2026-11-29, same day): the sixth pass's mouse and
// cursor claims were HARNESS-proven only and did NOT hold for a
// physical mouse. The user, with the pass-6 build open, reported
// the drawing cursor moved only by the arrow keys and the pointer
// stayed the default arrow. The diagnostic log backs them: in the
// running instance the bridge subclass recorded exactly two
// WM_MOUSEMOVEs (both at startup, same position) and no presses
// across minutes of physical use, while physical key presses
// logged throughout; the tip cursor's WM_SETCURSOR application
// fired once, at startup. Physical mouse messages are simply not
// delivered to the subclassed bridge HWND in usable quantity in
// this WinUI island (the harness had posted WM_MOUSE* straight to
// that HWND, and the app's own self-test injected through its own
// process — neither proves physical delivery). The fix is a
// polling channel that reads the pointer's global state
// (GetCursorPos / GetAsyncKeyState / WindowFromPoint) on a 16 ms
// timer and feeds the same OnCanvasMove/Press/Release pipeline,
// gated on this app being the foreground process and the pointer
// being over this window's canvas; the tip cursor is applied by
// SetCursor on every poll tick while over the canvas, not only
// via WM_SETCURSOR. The bridge subclass remains as a second
// channel; a shared press-episode flag keeps the two from
// double-firing a press. Arrow keys keep working: last-moved
// input wins, as before.
// Cursor outcome, measured not assumed: even with SetCursor
// applied from the WM_SETCURSOR handlers (bridge and top
// window, after the framework's own handling) and from the poll
// every 16 ms, the island's framework re-asserts its own
// (arrow) cursor within ~100 ms of the pointer stopping —
// GetCursorInfo sampled in-app immediately after SetCursor
// shows the tip only transiently during pointer movement, and
// an external GetCursorInfo over the parked canvas reads the
// arrow handle (0x10003, hotspot 0,0). So in this island the OS
// cursor cannot be held as the tip by application code. The
// effective presentation is therefore FM's draw half: the tip
// outline is drawn at the pointer whenever the tip is not
// verifiably the current cursor (CanvasTipCursor.LastApply-
// Matched gates it), so the marker tip the user sees at the
// mouse is the true tip — shape, size, azimuth, colour — while
// the arrow also remains. If a future framework version lets
// SetCursor hold, the outline stands down automatically.
//
// Eighth pass (2026-11-29, user decision): the user chose
// hide-and-draw — FM's original technique — over the arrow-plus-
// drawn-tip presentation above. The arrow is hidden over the
// canvas by the framework's own cursor mechanism for this
// island: the ContentIsland's InputPointerSource.Cursor, set by
// the poll to a blank framework cursor (an InputDesktopResource-
// Cursor loaded from BlankCursor.dll) exactly while the pointer
// is over the canvas and restored to default off it — the
// island cursor is window-wide, so the poll's canvas gate is
// what scopes the hide. (Measured along the way: UIElement
// .ProtectedCursor, set on the canvas view by reflection with a
// good readback, is NOT consulted by this island — a Cross
// cursor set there still sampled as the arrow; the same Cross
// on InputPointerSource.Cursor sampled as the cross.) The
// drawn tip is drawn ALWAYS and is the cursor, and a crosshair
// — a fixed 24 px screen-space span, the cursor's own glyph —
// is overlaid on the tip, centred on its centre, hideable via
// MarkerSettings.ShowCrosshair ("Tip crosshair" switch in
// Marker Settings). The SetCursor machinery (CanvasTipCursor)
// remains in place but is no longer applied by the poll; the
// stand-down gating is gone.
//
// Ninth pass (2026-11-29, user direction): "if it accepts a
// transparent image for the cursor then we can give it our own
// custom crosshair and it would be that which sits on top of
// the drawn brush tip" — "so then we would have a cursor
// management system in case we want to customize the cursor."
// Pass 8's blank proved the island accepts a transparent cursor
// RESOURCE through the framework, so the crosshair is now such
// a resource itself (CursorResources.dll, built by the
// generator in Cursors/): the OS renders it over the canvas at
// the physical pointer, on top of the drawn brush tip, with no
// redraw lag, and as a hardware cursor it cannot scale with
// magnification or tip size. Ownership moves to CursorManager
// (CursorManager.cs): a named registry — None (framework
// default), Blank (transparent), Crosshair — one owner of the
// island slot, with how-to-add-a-cursor written into it. The
// poll's selection rule: over the canvas, Crosshair when the
// "Tip crosshair" setting is on, Blank when it is off; off the
// canvas, the explicit Arrow (leaving the slot null there was
// measured to leave the current cursor reading hidden over the
// window's own header band — the manager holds the arrow
// itself; FmCursor.None remains for "no managed cursor"). The canvas-drawn crosshair remains for
// exactly one case: the document cursor keyboard-steered away
// from the pointer (or the pointer off the canvas), where no OS
// crosshair marks the acting point — exactly one crosshair
// marks the acting point at any time.
//
// Arc by three points (fifth pass): FM's key is 6 ("Arc By Three
// Points": pressed at three locations — start, through, end;
// LineWorkInteractionEntity.arcByThreePointsKeyPress). In this port's
// deposit model: with points already down, the last point is the
// start and two 6-presses deposit the through (arcByThreeP1) and end
// (arcByThreeP2) points; from an empty stroke the first 6 deposits
// the start as a hard corner. Sequencing follows NibGlider's
// PathDrawingSession: any other point key while the end is pending
// completes the arc as its end. Escape/Q cancels the whole live
// stroke, FM's escape semantics (pass 12 reversed the fifth pass's
// arc-points-only cancel — see CancelLiveStroke).
//
// Infinite-canvas navigation (batch 1, after pass 10): the canvas
// is a viewport over an unbounded document. The view state is the
// magnification plus a view offset in document units (_viewOffsetX/
// _viewOffsetY: the document point at the canvas' top-left). Every
// screen<->document conversion adds the offset; rendering
// translates by it; the rulers read document coordinates through
// it. Content coordinates are never touched by navigation — a
// .fmkr saved after any amount of panning/zooming is identical to
// one saved before (proven by file diff in the batch-1 harness).
// Document points are bounded only by a generous sanity clamp
// (±100000 pt, DocBound) that replaces the old 1200x900 page clamp.
//
// Gestures (chosen against FM's scheme, which leaves both free):
//   - Scrollwheel zoom AT THE POINTER: the document point under
//     the pointer stays under the pointer. Steps walk the same
//     ladder as the magnification menu (25..400%). The wheel does
//     not arrive as window messages in this WinUI island (the
//     pass-7 finding for mouse messages generally), so it is read
//     from a low-level mouse hook (WheelHook in TipCursor.cs) and
//     gated exactly like the pointer poll: foreground process is
//     this app, the pointer is over this window, and the canvas
//     gate accepts the point.
//   - Middle-button drag pans. FM assigns the left button
//     completely (click select / drag-move / rectangle), and this
//     port's pass 6 kept that; the middle button is unused by FM
//     and is the Windows CAD convention for pan, so the drag
//     fights nothing: it can start whenever no left-button drag
//     is in progress, and while it runs the left-button feed is
//     suspended for those ticks. The grabbed document point stays
//     under the pointer for the whole drag.
// The magnification menu zooms about the canvas centre through
// the same ApplyMagnification, so menu, wheel and status readout
// (Zoom + View) never disagree.
//
// Shape tools (batch 2): FM's multistate drawing entities, on
// their own keys (FM's keyboard map, Mac keycodes -> the same
// physical keys): U = Rectangle By Two Lines, Y = Ellipse By Two
// Axes, J = Shape in Quad. The scheme is FM's: each press of the
// tool's key deposits the steered cursor as the next authored
// point; steering between presses trails the next point live;
// the End key (A) deposits early from the final state or escapes
// before it (DrawingEntity.end()); Escape/Q escapes; pressing
// another entity's key escapes the current one first. Rect takes
// 3 points, ellipse 3, quad 4. The constructions live in
// Engine/Shapes.cs: the quad is FM's own NCTQuad homography of
// the slot shape (default ellipse, flattened — FM's own
// pipeline); the rectangle (parallelogram completion of the two
// perimeter lines) and the ellipse (NibGlider's centre + two
// radius distances) complete constructions FM Mac left
// unfinished — its rect/ellipse entities collect the points and
// preview the lines but never build or deposit a shape. A
// deposited shape is an ordinary closed stroke (hard-corner
// points) carrying FM's shape-key record: the slot shape name
// and the authored mode points (FMShapeKeyDrawable's
// pointsArrayForModeBounds), saved in fmkr:FMSPShapeKeyInfo.
//
// Brush tip palette keys (batch 3, corrected by pass 12): the
// number row selects palette segments directly, using the
// palette's own segment labels (FM's Brush Tip Width Palette
// is an 11-segment control labelled ~,1,2,3,4,5,6,7,8,9,0):
// ` selects the custom slot (segment 0), 1..9 select segments
// 1..9, and 0 selects segment 10. Batch 3 recorded that "FM
// Mac binds no digit keys at all" — that was wrong: the
// binding is not in FM's plist but in its code.
// InputInteractionManager.keyDown checks numKeysAndTildeDict
// (keycodes 50,18..29 -> segments 0..10) BEFORE dispatching
// to the plist functions, in ANY drawing state, and returns —
// so in FM a digit selects its segment mid-stroke and
// mid-entity too, and the sequence in progress is never
// disturbed. Pass 12 matches that: the palette branch in
// HandleKeyClick is gated only by the modal branches above
// it, exactly as FM's rectangle-select check pre-empts its
// digit check. (FM's = / - palette increment keys, plist
// keycodes 24/27, remain unbound in this port, as before.)
// The one deliberate divergence is digit 6. FM's plist arc
// entry "6" is a KEYCODE: Mac keycode 6 is the physical Z
// key, and FM's digit 6 (keycode 22) selects segment 6 like
// every other digit — FM has no collision. The fifth pass
// read the plist keycode as the digit character, and the
// user directed (2026-11-30) that the port's arc entry be
// restored on digit 6 as a Path key in every state; so in
// this port digit 6 is the arc, and segment 6 is selected by
// clicking the strip. Selecting a segment applies its width
// (and with it the tip height, width x Height %) through the
// existing MarkerSettings.PaletteIndex path: the palette
// strip in Marker Settings moves, the status readout reports
// the change, and the drawn tip and tip cursor take the new
// size.
//
// Sequence families (pass 12): the drawing dispatch is
// organised as the user's sequence-family model — Path keys
// and Shape keys are separate families; every Path key can
// start and contribute to the one live path, mixing freely;
// Shape keys have individual sequences and do not flow into
// each other; a Shape key during a Path sequence stops the
// Path (discarded — FM's escape) and begins the Shape; End
// (A) finalizes and Q cancels in both families. The audit
// against FM Mac source and every fix it produced are
// recorded in the picture doc, entry 2p. All drawing-key
// meaning lives in the KeyMap table (see the family section
// above TryDrawingKey): the dispatch consumes the map, so
// FM's future selectable keyboard layouts swap the map, not
// the dispatch.
//
// Brush tip keys and the keymap census (pass 12, item g):
// I/O/P set the tip shape (Shift+P = uniform path, Alt+P =
// FM's thin-line-work variant), = / - nudge the width by
// 0.5 (MarkerSettings.NudgeBrushWidth), and the keypad
// digits are an absolute-azimuth compass — all read from
// the same KeyMap. The full census of FM's 132-entry
// keyboardMappingsDescriptions.plist against the port is
// FM-Keymap-Census.md in the study folder; the small
// dispatch corrections it produced (Shift+D corner-type
// cycle, Ctrl+A/G/P/L snapping toggles, Alt+G grid
// visibility, Ctrl+1..4 layer activation, the Shift gate on
// the drawing dispatch) are marked "pass 12 census fix" at
// their branches.
public partial class DocumentPage : ContentPage
{
    private enum KeySource { Physical, OnScreen, Control }

    private readonly record struct KeyStroke(string Identity, bool Control, bool Shift, bool Alt = false);

    private sealed record FmKey(string Identity, string Caption);

    private const double CursorStep = 10;
    // Batch 1: document points live on an infinite canvas; the
    // only bound is this sanity clamp (replaces the 1200x900 page
    // clamp the fixed-page model used).
    private const double DocBound = 100000;
    private const double InkTrayHeight = 182;
    private const double LayersWidth = 292;
    private const double KeyboardHeight = 196;

    private readonly Dictionary<string, Border> _keyViews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _chipViews = new(StringComparer.Ordinal);
    // Ink Tray (pass 13) views, rebuilt by RefreshTray as the ink
    // state changes: the colour row's swatches and the per-mode
    // settings row. Segmented strips register their segment borders
    // here by strip name for selection repainting.
    private HorizontalStackLayout? _traySwatchRow;
    private HorizontalStackLayout? _traySettingsRow;
    private Label? _trayColorLabel;
    private readonly Dictionary<string, List<Border>> _trayStrips = new();
    private readonly List<Border> _traySwatchViews = new();
    // True while the page loads a selection's ink into
    // MarkerSettings: the facet applier must not treat the load as
    // a user edit (no undo snapshot, no re-application).
    private bool _syncingInk;
    private readonly Dictionary<string, Border> _layerViews = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Border> _magnificationViews = new();

    private SKPoint _cursor = new(300, 220);
    private string _lastKey = "—";
    private string _lastSetting = "";
    private string _activeLayer = "Layer 1";

    // The document and the live (in-progress) stroke. Committed
    // strokes live in the document model on their layers; the live
    // stroke is the point list being key-clicked together.
    private readonly FmDocument _document = FmDocument.CreateDefault();
    private readonly List<DocPoint> _livePoints = new();
    private DocStroke? _liveStrokeCache;

    // Selection & editing (fifth pass). The mode is always visible in
    // the status readout: a selection names itself, point editing
    // names the current point, carting names itself.
    private enum EditMode { Idle, Selected, PointEditing, Carrying }

    private EditMode _mode = EditMode.Idle;
    private int _selLayer = -1;
    private int _selStroke = -1;
    private int _selPoint = -1;
    // The full selection set (sixth pass: multi-stroke selection).
    // _selLayer/_selStroke stay the primary selection — the stroke
    // point editing works on and the one the status names when the
    // set has a single member. The set always contains the primary
    // while a selection exists.
    private readonly HashSet<(int Layer, int Stroke)> _selection = new();
    // FM's selection anchor point for increment transforms (the
    // purple anchor, PaperLayer.anchorPointForIncrementTransform):
    // when set, rotate/scale pivot on it; when null, the pivot is
    // the selection's centre and the first transform latches it.
    private SKPoint? _anchor;
    // Rectangle select (sixth pass): FM's C-key mode and the mouse
    // drag on empty canvas share this state. _rectA/_rectB are the
    // rectangle's corners in document coordinates; the selection
    // live-updates from the rectangle while it is open.
    private bool _rectActive;
    private SKPoint _rectA;
    private SKPoint _rectB;
    private List<(int Layer, int Stroke)>? _selectionBeforeRect;
    // Mouse drag state: a press on a stroke arms a drag-move of the
    // selection; a press on empty canvas arms the rectangle. The
    // undo snapshot for a drag is pushed on the first real movement,
    // so a plain click costs no undo step.
    private enum MouseDrag { None, MoveSelection, Rectangle }
    private MouseDrag _mouseDrag = MouseDrag.None;
    private SKPoint _mouseLastDoc;
    private bool _mouseDragMoved;
    // Tab-cycling memory: the cursor spot and hit-list position of the
    // last Tab selection, so a repeated Tab walks overlapping strokes.
    private SKPoint _tabSpot;
    private int _tabIndex = -1;
    // One undo step per contiguous editing action: the tag of the
    // action that already pushed its snapshot, reset whenever the
    // action type or target changes.
    private string? _editUndoTag;
    private SKPoint _carryLast;

    // The arc-by-three-points sequence: None, Through (start down,
    // through point pending), End (through down, end pending).
    // _arcOwnPoints counts the points this sequence itself deposited,
    // so cancelling removes exactly those.
    private enum ArcStage { None, Through, End }

    private ArcStage _arcStage = ArcStage.None;
    private int _arcOwnPoints;

    // Shape tools (batch 2): the active multistate entity and its
    // FIXED authored points; the trailing point is the cursor
    // itself, exactly as FM's entities keep pointsArrayForCurrent
    // Mode with the last point following the mouse.
    private enum ShapeKind { None, RectByTwoLines, EllipseByTwoAxes, ShapeInQuad }

    private ShapeKind _shapeKind = ShapeKind.None;
    private readonly List<SKPoint> _shapePoints = new();

    private static int ShapePressesNeeded(ShapeKind kind) =>
        kind == ShapeKind.ShapeInQuad ? 4 : 3;

    private string ShapeStatusName() => _shapeKind switch
    {
        ShapeKind.RectByTwoLines => "RectByTwoLines",
        ShapeKind.EllipseByTwoAxes => "EllipseByTwoAxes",
        ShapeKind.ShapeInQuad => "ShapeInQuad",
        _ => "",
    };

    // The palette segment a number-row key selects, read from
    // the keymap's Palette bindings (the palette's own segment
    // labels ~,1..9,0: the backquote is the custom slot, segment
    // 0, and 0 is segment 10). Digit 6 has no Palette binding —
    // it is the Arc binding (pass 12).
    private static int? PaletteKeyIndex(string identity) =>
        BindingFor(identity) is { Role: KeyRole.Palette } binding
            ? binding.PaletteSegment
            : null;
    private string? _currentFilePath;
    private bool _inkOpen = true;
    private bool _layersOpen = true;
    private bool _keyboardOpen = true;
    private bool _shadingOn;
    private bool _magnificationMenuOpen;
    private double _magnification = 1.0;
    // Batch 1: the view offset — the document point shown at the
    // canvas' top-left corner. View-only state: it is never
    // written to the document or the .fmkr file.
    private double _viewOffsetX;
    private double _viewOffsetY;
    // The magnification ladder shared by the menu and the wheel.
    private static readonly int[] MagnificationLadder =
        { 25, 50, 100, 150, 200, 250, 300, 400 };
    private bool _physicalControlDown;
    private bool _physicalShiftDown;
    private bool _physicalAltDown;
    private bool _onScreenControlLatch;
    private bool _nativeKeyHandlersAttached;

    private static readonly Color KeyBackground = Color.FromArgb("#303032");
    private static readonly Color KeyDownBackground = Color.FromArgb("#0A84FF");
    private static readonly Color ChipBackground = Color.FromArgb("#3A3A3C");
    private static readonly Color ChipSelectedBackground = Color.FromArgb("#0A84FF");
    private static readonly Color ControlBackground = Color.FromArgb("#38383A");

    public DocumentPage()
    {
        InitializeComponent();
        // Mouse steering: sixth pass read the pointer off the
        // window's DesktopChildSiteBridge HWND by a Win32 subclass
        // (CanvasBridgePointer, installed from AttachNativeKey-
        // Handlers); seventh pass added the primary channel, a
        // poll of the pointer's global state (PollPointer), after
        // the subclass proved to receive no usable physical mouse
        // input — see the seventh-pass header note.
        BuildTitlebarControls();
        BuildInkTray();
        BuildLayers();
        BuildMagnificationOptions();
        BuildKeyboardPanel();
        // Stage 2: the interior drawers slide (Drawer component).
        // Extents park each drawer just past its host edge; the
        // CanvasHost clips, so a parked drawer is inside the clip.
        _inkDrawer = new ShellParts.Drawer(InkTrayDrawer, ShellParts.DrawerEdge.Top,
            InkTrayHeight + 8, _inkOpen);
        _layersDrawer = new ShellParts.Drawer(LayersDrawer, ShellParts.DrawerEdge.Right,
            LayersWidth + 8, _layersOpen);
        _keyboardDrawer = new ShellParts.Drawer(KeyboardDrawer, ShellParts.DrawerEdge.Bottom,
            KeyboardHeight, _keyboardOpen);
        // Stage 3: the Drawing Settings edge-square rail. The rail
        // is built from the static section catalog (FM order); the
        // section cards themselves are built lazily on first use —
        // 17 sections of controls should not slow the window open.
        _rail = new ShellParts.EdgeSquareRail(SectionCatalog, OnRailSelect);
        RailScroll.Content = _rail.Root;
        _sectionDrawer = new ShellParts.Drawer(SectionPanelDrawer,
            ShellParts.DrawerEdge.Right, 356, open: false);
        SectionPanelClose.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(CloseSectionPanel),
        });
        UpdateStatus();
        DrawingSettings.Current.PropertyChanged += OnDrawingSettingsChanged;
        MarkerSettings.Current.PropertyChanged += OnMarkerSettingsChanged;
        _document.Changed += OnDocumentChanged;
        Loaded += (_, _) =>
        {
            AttachNativeKeyHandlers();
            ApplyRulerVisibility();
            // Opening a file passed on the command line is the Windows
            // convention for "open with"; it also gives the round-trip
            // test a deterministic reopen path.
            var argPath = Environment.GetCommandLineArgs()
                .Skip(1)
                .FirstOrDefault(a => a.EndsWith(".fmkr", StringComparison.OrdinalIgnoreCase) &&
                                     File.Exists(a));
            if (argPath is not null)
                LoadDocumentFromPath(argPath);
            if (Environment.GetCommandLineArgs()
                    .Any(a => a == "--pointer-selftest"))
                _ = RunPointerSelfTest();
        };
        Appearing += (_, _) => AttachNativeKeyHandlers();
        HandlerChanged += (_, _) => AttachNativeKeyHandlers();
    }

    // ---------- window chrome (stage 1) ----------

#if WINDOWS
    private ShellParts.WindowChrome? _windowChrome;

    private void TryInstallWindowChrome()
    {
        if (_windowChrome is not null)
            return;
        try
        {
            if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window nativeWindow)
            {
                _windowChrome = ShellParts.WindowChrome.Install(
                    nativeWindow, GetChromeRegions,
                    msg => CanvasTipCursor.Log(msg));
                if (_windowChrome is not null)
                {
                    _windowChrome.StateChanged += () => Dispatcher.Dispatch(() =>
                    {
                        RefreshCaptionGlyphs();
                        _windowChrome?.RefreshRegions();
                        RestartChromeRegionTimer();
                    });
                    TitlebarBand.SizeChanged += (_, _) => _windowChrome?.RefreshRegions();
                    // The framework finishes setting up the window
                    // after install (frame bits re-applied at show,
                    // titlebar strip added late); one delayed
                    // re-assert catches the settled state. The
                    // chrome's ApplyFrame is idempotent and logs
                    // only what it changed.
                    var timer = Dispatcher.CreateTimer();
                    timer.Interval = TimeSpan.FromSeconds(3);
                    timer.IsRepeating = false;
                    timer.Tick += (_, _) => _windowChrome?.ReassertFrame();
                    timer.Start();
                }
            }
        }
        catch
        {
            // The native frame stays if the chrome cannot install;
            // the app must never go down over its own titlebar.
        }
    }

    // The chrome's regions, from the band's laid-out boxes (the
    // layout kit's convention: the caption.* / drag.* boxes ARE the
    // hit regions). Null until the band has been laid out. The chip
    // bar is carved out of the drag region so its buttons keep
    // their clicks.
    private ShellParts.ChromeRegions? GetChromeRegions()
    {
        var band = TitlebarBand.Bounds;
        if (band.Width <= 0 || CaptionBar.Width <= 0)
            return null;
        Rect Button(Border b) => new(
            band.X + CaptionBar.Bounds.X + b.Bounds.X,
            band.Y + CaptionBar.Bounds.Y + b.Bounds.Y,
            b.Bounds.Width, b.Bounds.Height);
        var chips = ChipBar.Bounds;
        return new ShellParts.ChromeRegions(
            Drag: new Rect(band.X, band.Y, band.Width, band.Height),
            Minimize: Button(CaptionMinButton),
            Maximize: Button(CaptionMaxButton),
            Close: Button(CaptionCloseButton),
            Excluded: new[] { new Rect(band.X + chips.X, band.Y + chips.Y, chips.Width, chips.Height) });
    }

    private void RefreshCaptionGlyphs()
    {
        if (_windowChrome is not null)
            CaptionMaxGlyph.Text = _windowChrome.IsMaximized ? "❐" : "▢";
    }

    // After a window state change the band's final Bounds settle
    // a beat after WM_SIZE; a second region refresh on a short
    // timer keeps the pointer source's regions matched to the
    // laid-out band (measured: without it the regions stayed at
    // the pre-maximise width and the caption buttons went dead
    // in the maximised state).
    private Microsoft.Maui.Dispatching.IDispatcherTimer? _chromeRegionTimer;

    private void RestartChromeRegionTimer()
    {
        if (_chromeRegionTimer is null)
        {
            _chromeRegionTimer = Dispatcher.CreateTimer();
            _chromeRegionTimer.Interval = TimeSpan.FromMilliseconds(180);
            _chromeRegionTimer.IsRepeating = false;
            _chromeRegionTimer.Tick += (_, _) => _windowChrome?.RefreshRegions();
        }
        _chromeRegionTimer.Stop();
        _chromeRegionTimer.Start();
    }
#endif

    // ---------- titlebar band and controls ----------

    private void BuildTitlebarControls()
    {
        AddChip("Open", "OpenChip", () => _ = OpenDocumentAsync());
        AddChip("Save", "SaveChip", () => _ = SaveDocumentAsync());
        AddChip("Save As", "SaveAsChip", () => _ = SaveDocumentAsAsync());
        AddChip("Ink Tray · J", "InkTrayChip",
            () => HandleKeyClick(new KeyStroke("J", false, false), KeySource.Control, false));
        AddChip("Keyboard · K", "KeyboardChip",
            () => HandleKeyClick(new KeyStroke("K", false, false), KeySource.Control, false));
        AddChip("Layers · L", "LayersChip",
            () => HandleKeyClick(new KeyStroke("L", false, false), KeySource.Control, false));
        AddChip("Shading · ^H", "ShadingChip",
            () => HandleKeyClick(new KeyStroke("H", true, false), KeySource.Control, false));

        var magnificationLabel = new Label
        {
            Text = "100%",
            TextColor = Colors.White,
            FontSize = 12,
            VerticalOptions = LayoutOptions.Center,
        };
        magnificationLabel.SetBinding(Label.TextProperty, new Binding(nameof(MagnificationLabelText), source: this));
        var magnificationBorder = new Border
        {
            AutomationId = "MagnificationControl",
            BackgroundColor = ChipBackground,
            Stroke = Color.FromArgb("#66666A"),
            StrokeThickness = 1,
            Padding = new Thickness(9, 5),
            Content = magnificationLabel,
        };
        SemanticProperties.SetDescription(magnificationBorder, "Magnification");
        magnificationBorder.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(() =>
            {
                _magnificationMenuOpen = !_magnificationMenuOpen;
                MagnificationMenu.IsVisible = _magnificationMenuOpen;
            }),
        });
        ChipBar.Add(magnificationBorder);
        RefreshChipStates();
    }

    public string MagnificationLabelText => $"{_magnification * 100:0}%";

    private void AddChip(string text, string automationId, Action action)
    {
        var border = new Border
        {
            AutomationId = automationId,
            BackgroundColor = ChipBackground,
            Stroke = Color.FromArgb("#66666A"),
            StrokeThickness = 1,
            Padding = new Thickness(9, 5),
            Content = new Label
            {
                Text = text,
                TextColor = Colors.White,
                FontSize = 12,
                VerticalOptions = LayoutOptions.Center,
            },
        };
        border.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(action),
        });
        SemanticProperties.SetDescription(border, text);
        _chipViews[automationId] = border;
        ChipBar.Add(border);
    }

    private void RefreshChipStates()
    {
        SetChipState("InkTrayChip", _inkOpen);
        SetChipState("KeyboardChip", _keyboardOpen);
        SetChipState("LayersChip", _layersOpen);
        SetChipState("ShadingChip", _shadingOn);
    }

    private void SetChipState(string automationId, bool selected)
    {
        if (_chipViews.TryGetValue(automationId, out var chip))
            chip.BackgroundColor = selected ? ChipSelectedBackground : ChipBackground;
    }

    // ---------- interior drawer content ----------

    // ---------- the Ink Tray (pass 13) ----------
    // FM's Paint/Fill Mode Tray (FMPaintFillModeTrayPanel): a
    // representation-mode segmented control, a paint-fill-mode
    // segmented control, and a tab view with one tab per paint
    // mode carrying that mode's settings. FM's own tray is
    // unfinished (the noise/pattern/hatching/2nd-color tabs are
    // empty in the XIB; the fill rendering behind them is mostly
    // unwritten) — this build retains its structure and completes
    // the functionality, per the user's standing direction.
    // Control forms follow the standing rules: N-way choices are
    // segmented strips on one line with their label; numbers are
    // steppers (the document window stays free of text entries, so
    // the key-click capture never has to arbitrate with a text
    // field — the floater panels carry the entries).
    private static readonly (string Name, string Hex)[] TrayPresetColors =
    {
        ("Black", "#000000"), ("Blue", "#246BFD"), ("Red", "#D64541"),
        ("Green", "#2E9E5B"), ("Gold", "#C99700"), ("White", "#FFFFFF"),
    };

    private const double TrayLabelWidth = 86;

    private static Label TrayRowLabel(string text, bool title = false) => new()
    {
        Text = text,
        TextColor = title ? Colors.White : Color.FromArgb("#C9C9CC"),
        FontSize = title ? 13 : 11,
        FontAttributes = title ? FontAttributes.Bold : FontAttributes.None,
        WidthRequest = TrayLabelWidth,
        VerticalOptions = LayoutOptions.Center,
    };

    // One segmented strip (FM's NCTSegmentedControl form): segments
    // on one line, the selected one in the accent colour. Segments
    // register under `stripName` so RefreshTray can repaint the
    // selection from state (the strip is a view of MarkerSettings,
    // never its own source of truth).
    private HorizontalStackLayout TrayStrip(
        string stripName, string idPrefix, IReadOnlyList<string> labels,
        Action<int> onSelect, double fontSize = 11)
    {
        var row = new HorizontalStackLayout { Spacing = 0 };
        var segments = new List<Border>();
        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var segment = new Border
            {
                AutomationId = $"{idPrefix}{index}",
                BackgroundColor = ControlBackground,
                Stroke = Color.FromArgb("#5A5A5E"),
                StrokeThickness = 1,
                Padding = new Thickness(8, 4),
                Content = new Label
                {
                    Text = labels[i],
                    TextColor = Colors.White,
                    FontSize = fontSize,
                    VerticalOptions = LayoutOptions.Center,
                },
            };
            SemanticProperties.SetDescription(segment, labels[i]);
            segment.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() => onSelect(index)),
            });
            segments.Add(segment);
            row.Add(segment);
        }
        _trayStrips[stripName] = segments;
        return row;
    }

    private void PaintTrayStrip(string stripName, int selected)
    {
        if (!_trayStrips.TryGetValue(stripName, out var segments)) return;
        for (var i = 0; i < segments.Count; i++)
            segments[i].BackgroundColor =
                i == selected ? ChipSelectedBackground : ControlBackground;
    }

    // A numeric stepper on one line: label, minus, value, plus —
    // tap borders, like the palette segments.
    private View TrayStepper(string id, string label, Func<string> text,
        Action<double> step, double delta)
    {
        var valueLabel = new Label
        {
            AutomationId = $"{id}Value",
            Text = text(),
            TextColor = Colors.White,
            FontSize = 12,
            WidthRequest = 44,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        SemanticProperties.SetDescription(valueLabel, label);
        Border Step(string suffix, string glyph, double signed)
        {
            var border = new Border
            {
                AutomationId = $"{id}{suffix}",
                BackgroundColor = ControlBackground,
                Stroke = Color.FromArgb("#5A5A5E"),
                StrokeThickness = 1,
                Padding = new Thickness(7, 2),
                Content = new Label
                {
                    Text = glyph, TextColor = Colors.White, FontSize = 12,
                    VerticalOptions = LayoutOptions.Center,
                },
            };
            SemanticProperties.SetDescription(border, $"{label} {glyph}");
            border.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    step(signed);
                    valueLabel.Text = text();
                }),
            });
            return border;
        }
        var row = new HorizontalStackLayout { Spacing = 4 };
        row.Add(new Label
        {
            Text = label, TextColor = Color.FromArgb("#C9C9CC"), FontSize = 11,
            VerticalOptions = LayoutOptions.Center,
        });
        row.Add(Step("Minus", "−", -delta));
        row.Add(valueLabel);
        row.Add(Step("Plus", "+", delta));
        return row;
    }

    private Border TraySwatch(string id, SKColor color, double size, Action onTap)
    {
        var swatch = new Border
        {
            AutomationId = id,
            WidthRequest = size,
            HeightRequest = size,
            BackgroundColor = new Color(
                color.Red / 255f, color.Green / 255f,
                color.Blue / 255f, color.Alpha / 255f),
            Stroke = Colors.Transparent,
            StrokeThickness = 2,
        };
        SemanticProperties.SetDescription(swatch,
            $"Colour {color.Red},{color.Green},{color.Blue}");
        swatch.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(onTap),
        });
        _traySwatchViews.Add(swatch);
        return swatch;
    }

    private void BuildInkTray()
    {
        var m = MarkerSettings.Current;
        // Row 0: title + representation strip (FM's four modes).
        var row0 = new HorizontalStackLayout { Spacing = 6 };
        row0.Add(TrayRowLabel("Ink Tray", title: true));
        row0.Add(TrayStrip("Representation", "RepSeg",
            new[] { "Stroke", "Fill", "Stroke + Fill", "Separate Fill" },
            i => m.RepresentationMode = i switch
            {
                1 => RepresentationModeNames.FillOnly,
                2 => RepresentationModeNames.StrokeAndFill,
                3 => RepresentationModeNames.SeparateFill,
                _ => RepresentationModeNames.StrokeOnly,
            }));
        InkTrayStack.Add(row0);

        // Row 1: paint-fill-mode strip (FM's five modes).
        var row1 = new HorizontalStackLayout { Spacing = 6 };
        row1.Add(TrayRowLabel("Paint"));
        row1.Add(TrayStrip("PaintMode", "PaintSeg",
            new[] { "Solid", "Gradient", "Noise", "Hatching", "Pattern" },
            i => m.PaintFillMode = (PaintFillModeKind)i));
        InkTrayStack.Add(row1);

        // Row 2: the colour row. Its label follows FM's tray
        // (stroke color / fill color / fill-stroke color); in the
        // separate-fill mode the row sets the FILL colour, in every
        // other mode the main colour. When a palette mode other
        // than Widths is chosen below, this row becomes that
        // palette's eleven swatches.
        var row2 = new HorizontalStackLayout { Spacing = 6 };
        _trayColorLabel = TrayRowLabel("Stroke colour");
        row2.Add(_trayColorLabel);
        _traySwatchRow = new HorizontalStackLayout { Spacing = 7 };
        row2.Add(_traySwatchRow);
        InkTrayStack.Add(row2);

        // Row 3: the per-paint-mode settings (FM's tab view).
        _traySettingsRow = new HorizontalStackLayout { Spacing = 10 };
        var row3 = new HorizontalStackLayout { Spacing = 6 };
        row3.Add(TrayRowLabel("Settings"));
        row3.Add(_traySettingsRow);
        InkTrayStack.Add(row3);

        // Row 4: palette mode (FM: NCTWidthPaletteMode, gated by
        // the "color arrays" switch in Drawing Settings' Palette
        // Keys Extra; FM's modifier-held doubling of the width
        // palette is expressed here as an explicit strip, and
        // FM's segment action for alternate modes — never
        // implemented on the Mac — is completed: a tap applies
        // the colour).
        var row4 = new HorizontalStackLayout { Spacing = 6 };
        row4.Add(TrayRowLabel("Palette"));
        row4.Add(TrayStrip("PaletteMode", "PaletteSeg",
            new[] { "Widths", "Gray", "Shades", "Tints", "Tones", "Hues", "Variations" },
            i => m.PaletteMode = (PaletteModeKind)i, fontSize: 10));
        InkTrayStack.Add(row4);

        RefreshTray();
    }

    // The colour the tray's colour row reads and writes: the fill
    // colour in separate-fill mode, the main colour otherwise
    // (FM's rule — in separate mode the tray's colour segment is
    // labelled "fill color" and the stroke colour stays with
    // Marker Settings' Paint well).
    private bool TrayTargetsFill =>
        MarkerSettings.Current.RepresentationMode == RepresentationModeNames.SeparateFill;

    private SKColor TrayTargetColor
    {
        get => FmkrFile.ToSk(TrayTargetsFill
            ? MarkerSettings.Current.FillColor
            : MarkerSettings.Current.InkColor);
    }

    private void SetTrayTargetColor(SKColor color)
    {
        var m = MarkerSettings.Current;
        var maui = new Color(
            color.Red / 255f, color.Green / 255f,
            color.Blue / 255f, color.Alpha / 255f);
        if (TrayTargetsFill) m.FillColor = maui;
        else m.InkColor = maui;
    }

    // The base colour for an alternate palette: the first selected
    // stroke's target colour when a selection exists (FM computes
    // from colorBasedOnSelectedOrCurrentStroke), else the current.
    private SKColor PaletteBaseColor()
    {
        if (_selection.Count > 0 && _mode == EditMode.Selected)
        {
            var first = SelectionInOrder()[0];
            var ink = _document.Layers[first.Layer].Strokes[first.Stroke].Ink;
            return TrayTargetsFill ? ink.FillColor : ink.StrokeColor;
        }
        return TrayTargetColor;
    }

    private void RefreshTray()
    {
        var m = MarkerSettings.Current;
        PaintTrayStrip("Representation", m.RepresentationMode switch
        {
            RepresentationModeNames.FillOnly => 1,
            RepresentationModeNames.StrokeAndFill => 2,
            RepresentationModeNames.SeparateFill => 3,
            _ => 0,
        });
        PaintTrayStrip("PaintMode", (int)m.PaintFillMode);
        PaintTrayStrip("PaletteMode", (int)m.PaletteMode);
        if (_trayColorLabel is not null)
            _trayColorLabel.Text = m.RepresentationMode switch
            {
                RepresentationModeNames.FillOnly => "Fill colour",
                RepresentationModeNames.StrokeAndFill => "Fill/Stroke colour",
                RepresentationModeNames.SeparateFill => "Fill colour",
                _ => "Stroke colour",
            };
        RefreshTraySwatches();
        RefreshTraySettings();
    }

    private void RefreshTraySwatches()
    {
        if (_traySwatchRow is null) return;
        _traySwatchRow.Clear();
        _traySwatchViews.Clear();
        var m = MarkerSettings.Current;
        var target = TrayTargetColor;
        if (m.PaletteMode == PaletteModeKind.Widths ||
            !DrawingSettings.Current.ColorArraysOn)
        {
            foreach (var (name, hex) in TrayPresetColors)
            {
                var captured = hex;
                var swatch = TraySwatch($"InkSwatch{name}",
                    FmkrFile.ToSk(Color.FromArgb(hex)), 26,
                    () => SetTrayTargetColor(FmkrFile.ToSk(Color.FromArgb(captured))));
                if (FmkrFile.ToSk(Color.FromArgb(hex)) == target)
                    swatch.Stroke = Colors.White;
                _traySwatchRow.Add(swatch);
            }
            return;
        }
        var palette = AlternatePalettes.PaletteFor(m.PaletteMode, PaletteBaseColor());
        for (var i = 0; i < palette.Length; i++)
        {
            var captured = palette[i];
            var swatch = TraySwatch($"PaletteSwatch{i}", captured, 20,
                () => SetTrayTargetColor(captured));
            if (captured == target)
                swatch.Stroke = Colors.White;
            _traySwatchRow.Add(swatch);
        }
    }

    private void RefreshTraySettings()
    {
        if (_traySettingsRow is null) return;
        _traySettingsRow.Clear();
        var m = MarkerSettings.Current;
        switch (m.PaintFillMode)
        {
            case PaintFillModeKind.Solid:
                _traySettingsRow.Add(new Label
                {
                    AutomationId = "TrayDetail",
                    Text = $"{InkColorDisplayName(TrayTargetsFill ? m.FillColor : m.InkColor)}" +
                           $" · {PaintFillModeNames.Display(m.PaintFillMode)}" +
                           $" · {m.RepresentationMode}",
                    TextColor = Color.FromArgb("#CCCCCC"),
                    FontSize = 12,
                    VerticalOptions = LayoutOptions.Center,
                });
                break;
            case PaintFillModeKind.Gradient:
            {
                var endLabel = new Label
                {
                    Text = "End", TextColor = Color.FromArgb("#C9C9CC"),
                    FontSize = 11, VerticalOptions = LayoutOptions.Center,
                };
                _traySettingsRow.Add(endLabel);
                foreach (var (name, hex) in TrayPresetColors)
                {
                    var captured = hex;
                    var swatch = TraySwatch($"GradEndSwatch{name}",
                        FmkrFile.ToSk(Color.FromArgb(hex)), 20,
                        () => m.GradientEndColor = Color.FromArgb(captured));
                    if (FmkrFile.ToSk(Color.FromArgb(hex)) == FmkrFile.ToSk(m.GradientEndColor))
                        swatch.Stroke = Colors.White;
                    _traySettingsRow.Add(swatch);
                }
                _traySettingsRow.Add(TrayStepper("GradientAngle", "Angle",
                    () => $"{m.GradientAngle:0}°",
                    d => m.GradientAngle += d, 5));
                break;
            }
            case PaintFillModeKind.Noise:
                _traySettingsRow.Add(TrayStepper("NoiseAmount", "Amount",
                    () => $"{m.NoiseAmount * 100:0}%",
                    d => m.NoiseAmount += d / 100.0, 5));
                break;
            case PaintFillModeKind.Hatching:
                _traySettingsRow.Add(TrayStepper("HatchingSpacing", "Spacing",
                    () => $"{m.HatchingSpacing:0.#}",
                    d => m.HatchingSpacing += d, 0.5));
                _traySettingsRow.Add(TrayStepper("HatchingRotation", "Rotation",
                    () => $"{m.HatchingRotation:0}°",
                    d => m.HatchingRotation += d, 5));
                _traySettingsRow.Add(TrayStepper("HatchingLineWidth", "Line",
                    () => $"{m.HatchingLineWidth:0.##}",
                    d => m.HatchingLineWidth += d, 0.25));
                break;
            case PaintFillModeKind.Pattern:
                _traySettingsRow.Add(TrayStrip("PatternKind", "PatternSeg",
                    new[] { "Dots", "Grid", "Cross" },
                    i => m.PatternKind = i switch
                    {
                        1 => "grid",
                        2 => "cross",
                        _ => "dots",
                    }, fontSize: 10));
                PaintTrayStrip("PatternKind", m.PatternKind switch
                {
                    "grid" => 1,
                    "cross" => 2,
                    _ => 0,
                });
                _traySettingsRow.Add(TrayStepper("PatternScale", "Scale",
                    () => $"{m.PatternScale:0}",
                    d => m.PatternScale += d, 2));
                break;
        }
    }

    // Layer rows are the document's real layers, topmost first (the
    // drawer lists Layer 3 above Layer 1, as FM's panel does). A row
    // tap makes the layer active; the row's right-hand toggle shows or
    // hides the layer — hidden layers' strokes do not render.
    private void BuildLayers() => RebuildLayerRows();

    private void RebuildLayerRows()
    {
        LayerRows.Clear();
        _layerViews.Clear();
        for (var index = _document.Layers.Count - 1; index >= 0; index--)
        {
            var layer = _document.Layers[index];
            var capturedIndex = index;
            var nameLabel = new Label
            {
                Text = layer.Name,
                TextColor = Colors.White,
                FontSize = 13,
                VerticalOptions = LayoutOptions.Center,
            };
            var visLabel = new Label
            {
                Text = layer.IsHidden ? "Hidden" : "Shown",
                TextColor = Color.FromArgb("#C9C9CC"),
                FontSize = 11,
                VerticalOptions = LayoutOptions.Center,
            };
            var visToggle = new Border
            {
                AutomationId = $"LayerVis{layer.Name.Replace(" ", "")}",
                Padding = new Thickness(7, 3),
                BackgroundColor = Color.FromArgb("#2C2C2E"),
                Stroke = Color.FromArgb("#5A5A5E"),
                StrokeThickness = 1,
                Content = visLabel,
            };
            SemanticProperties.SetDescription(visToggle, $"Toggle {layer.Name} visibility");
            visToggle.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    _document.SetLayerHidden(capturedIndex,
                        !_document.Layers[capturedIndex].IsHidden);
                }),
            });
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto),
                },
            };
            grid.Add(nameLabel, 0, 0);
            grid.Add(visToggle, 1, 0);
            var row = new Border
            {
                AutomationId = $"LayerRow{layer.Name.Replace(" ", "")}",
                HeightRequest = 40,
                Padding = new Thickness(9, 6),
                BackgroundColor = ControlBackground,
                Stroke = Color.FromArgb("#5A5A5E"),
                StrokeThickness = 1,
                Content = grid,
            };
            SemanticProperties.SetDescription(row, layer.Name);
            row.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    // Selection indices are per-layer; switching the
                    // active layer drops any selection.
                    ResetEditState();
                    _document.ActiveLayerIndex = capturedIndex;
                    _activeLayer = _document.ActiveLayer.Name;
                    RefreshLayerRows();
                    UpdateStatus();
                }),
            });
            _layerViews[layer.Name] = row;
            LayerRows.Add(row);
        }
        RefreshLayerRows();
    }

    private void RefreshLayerRows()
    {
        foreach (var (name, row) in _layerViews)
            row.BackgroundColor = name == _activeLayer
                ? Color.FromArgb("#155A9E")
                : ControlBackground;
    }

    private void OnDocumentChanged()
    {
        Dispatcher.Dispatch(() =>
        {
            _activeLayer = _document.ActiveLayer.Name;
            RebuildLayerRows();
            InvalidateCanvas();
            UpdateStatus();
        });
    }

    private void BuildMagnificationOptions()
    {
        foreach (var percent in MagnificationLadder)
        {
            var option = new Border
            {
                AutomationId = $"Magnification{percent}",
                Padding = new Thickness(8, 4),
                BackgroundColor = ControlBackground,
                Content = new Label
                {
                    Text = $"{percent}%",
                    TextColor = Colors.White,
                    FontSize = 12,
                },
            };
            SemanticProperties.SetDescription(option, $"Magnification {percent}%");
            var captured = percent;
            option.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    _magnificationMenuOpen = false;
                    MagnificationMenu.IsVisible = false;
                    // The menu zooms about the canvas centre, via
                    // the same path the wheel uses (batch 1).
                    if (CanvasDipRect() is { } dip)
                    {
                        var anchor = DocPointFromDip(
                            dip.Width / 2, dip.Height / 2);
                        ApplyMagnification(captured / 100.0, anchor,
                            dip.Width / 2, dip.Height / 2, dip.Scale);
                    }
                    else
                    {
                        _magnification = captured / 100.0;
                        RefreshMagnificationOptions();
                        OnPropertyChanged(nameof(MagnificationLabelText));
                        InvalidateCanvas();
                        RegenerateTipCursor();
                        UpdateStatus();
                    }
                }),
            });
            _magnificationViews[percent] = option;
            MagnificationOptions.Add(option);
        }
        RefreshMagnificationOptions();
    }

    private void RefreshMagnificationOptions()
    {
        foreach (var (percent, option) in _magnificationViews)
            option.BackgroundColor = Math.Abs(_magnification - percent / 100.0) < 0.001
                ? Color.FromArgb("#155A9E")
                : ControlBackground;
    }

    // Batch 1: the one magnification path. The anchor document
    // point stays at the anchor DIP position (relative to the
    // canvas) across the change: the view offset is recomputed
    // from the anchor, never accumulated, so repeated zooms do
    // not drift. anchorDip is in canvas-relative DIPs and
    // rasterScale is the XAML rasterization scale, matching
    // DocPointFromDip's arithmetic (doc = dip*scale/mag + offset).
    private void ApplyMagnification(double newMag, SKPoint anchorDoc,
        double anchorDipX, double anchorDipY, double rasterScale)
    {
        newMag = Math.Clamp(newMag,
            MagnificationLadder[0] / 100.0,
            MagnificationLadder[^1] / 100.0);
        _viewOffsetX = anchorDoc.X - anchorDipX * rasterScale / newMag;
        _viewOffsetY = anchorDoc.Y - anchorDipY * rasterScale / newMag;
        _magnification = newMag;
        RefreshMagnificationOptions();
        OnPropertyChanged(nameof(MagnificationLabelText));
        InvalidateCanvas();
        RegenerateTipCursor();
        UpdateStatus();
    }

    // The 26 labelled keys are FM's own panel definition, read from
    // MainMenu.xib: each KeyboardButton has a buttonName (the key) and a
    // buttonText (its FM function). Rows follow the XIB frames: Q-U on the
    // top row, A-L through the middle, Z-/ along the bottom. A compact
    // navigation cluster is added at the right for the arrow/modifier keys
    // FM expects from the physical keyboard.
    private void BuildKeyboardPanel()
    {
        var fmRows = new[]
        {
            new[]
            {
                new FmKey("Q", "Quit Current Point"), new FmKey("W", "Stamp Line"),
                new FmKey("E", "Rounded Corner Bow ↻"), new FmKey("R", "Complete Shape"),
                new FmKey("T", "Hard Corner Bow ↻"), new FmKey("Y", "Ellipse by Two Axes"),
                new FmKey("U", "Rectangle by Two Lines"),
            },
            new[]
            {
                new FmKey("A", "End"), new FmKey("S", "Smoothed Points"),
                new FmKey("D", "Rounded Corner"), new FmKey("F", "B-Spline"),
                new FmKey("G", "Hard Corner"), new FmKey("H", "Fill Mode Toggle"),
                new FmKey("J", "Ink Settings"), new FmKey("K", "Keyboard Panel"),
                new FmKey("L", "Layers Panel"),
            },
            new[]
            {
                new FmKey("Z", "Undo"), new FmKey("X", "Redo"),
                new FmKey("C", "Rounded Corner Bow ↺"), new FmKey("V", "Vanishing Point"),
                new FmKey("B", "Hard Corner Bow ↺"), new FmKey("N", "Nozzle Subtract"),
                new FmKey("M", "Nozzle Add"), new FmKey(",", "Union"),
                new FmKey(".", "Intersection"), new FmKey("/", "Subtraction"),
            },
        };

        var rows = new VerticalStackLayout { Spacing = 5, VerticalOptions = LayoutOptions.Center };
        for (var i = 0; i < fmRows.Length; i++)
        {
            var row = new HorizontalStackLayout
            {
                Spacing = 4,
                Margin = new Thickness(i == 1 ? 18 : i == 2 ? 42 : 0, 0, 0, 0),
            };
            foreach (var key in fmRows[i])
                row.Add(CreateKey(key.Identity, key.Caption, 64));
            rows.Add(row);
        }
        KeyboardPanelHost.Add(rows, 0, 0);

        var nav = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Star),
            },
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star),
            },
            RowSpacing = 4,
            ColumnSpacing = 4,
            WidthRequest = 164,
            VerticalOptions = LayoutOptions.Center,
        };
        AddNavKey(nav, "Up", "↑", 0, 1);
        AddNavKey(nav, "Left", "←", 1, 0);
        AddNavKey(nav, "Down", "↓", 1, 1);
        AddNavKey(nav, "Right", "→", 1, 2);
        AddNavKey(nav, "Control", "Ctrl", 2, 0);
        AddNavKey(nav, "Shift", "Shift", 2, 1);
        AddNavKey(nav, "Escape", "Esc", 2, 2);
        // Stage 2: the placement key (top-left nav cell) flips the
        // Keyboard Panel between its interior drawer and the
        // exterior drawer under the window. Its label names the
        // current placement: INT / EXT.
        _placementKey = CreateKey("##placement", null, 52, "INT");
        nav.Add(_placementKey, 0, 0);
        if (_placementKey.Content is VerticalStackLayout placementStack &&
            placementStack.Children.FirstOrDefault() is Label placementLabel)
            _placementKeyLabel = placementLabel;
        KeyboardPanelHost.Add(nav, 2, 0);
    }

    private void AddNavKey(Grid nav, string identity, string label, int row, int column)
    {
        var key = CreateKey(identity, null, 52, label);
        nav.Add(key, column, row);
    }

    private Border CreateKey(string identity, string? caption, double width, string? display = null)
    {
        var stack = new VerticalStackLayout
        {
            Spacing = 0,
            VerticalOptions = LayoutOptions.Center,
        };
        stack.Add(new Label
        {
            Text = display ?? identity,
            TextColor = Colors.White,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
        });
        if (!string.IsNullOrEmpty(caption))
        {
            stack.Add(new Label
            {
                Text = caption,
                TextColor = Color.FromArgb("#C9C9CC"),
                FontSize = 6.5,
                HorizontalTextAlignment = TextAlignment.Center,
                LineBreakMode = LineBreakMode.WordWrap,
                MaxLines = 2,
            });
        }

        var key = new Border
        {
            AutomationId = $"Key{AutomationSuffix(identity)}",
            WidthRequest = width,
            HeightRequest = 54,
            Padding = new Thickness(3, 2),
            BackgroundColor = KeyBackground,
            Stroke = Color.FromArgb("#5C5C60"),
            StrokeThickness = 1,
            Content = stack,
        };
        SemanticProperties.SetDescription(key, $"Key {identity}");
        key.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(() => OnScreenKeyTap(identity)),
        });
        _keyViews[identity] = key;
        return key;
    }

    private static string AutomationSuffix(string identity) => identity switch
    {
        "," => "Comma",
        "." => "Period",
        "/" => "Slash",
        _ => identity,
    };

    // ---------- the one key-click handler ----------

    private void OnScreenKeyTap(string identity)
    {
        if (identity == "##placement")
        {
            ToggleKeyboardPlacement();
            return;
        }
        if (identity == "Control")
        {
            _onScreenControlLatch = !_onScreenControlLatch;
            SetKeyVisual("Control", _onScreenControlLatch);
            return;
        }
        if (identity == "Shift")
        {
            SetKeyVisual("Shift", true);
            HandleKeyClick(new KeyStroke(identity, _physicalControlDown || _onScreenControlLatch, true),
                KeySource.OnScreen, false);
            _ = ClearKeyVisualSoonAsync("Shift");
            return;
        }

        SetKeyVisual(identity, true);
        HandleKeyClick(
            new KeyStroke(identity, _physicalControlDown || _onScreenControlLatch, _physicalShiftDown),
            KeySource.OnScreen, false);
        _onScreenControlLatch = false;
        SetKeyVisual("Control", _physicalControlDown);
        _ = ClearKeyVisualSoonAsync(identity);
    }

    private async Task ClearKeyVisualSoonAsync(string identity)
    {
        await Task.Delay(140);
        if (!IsPhysicallyDown(identity))
            SetKeyVisual(identity, false);
    }

    private bool IsPhysicallyDown(string identity) => identity switch
    {
        "Control" => _physicalControlDown,
        "Shift" => _physicalShiftDown,
        _ => _physicalDown.Contains(identity),
    };

    private readonly HashSet<string> _physicalDown = new(StringComparer.Ordinal);

    private void HandleKeyClick(KeyStroke stroke, KeySource source, bool isRepeat)
    {
        var identity = stroke.Identity;
        _lastKey = stroke.Control && identity != "Control"
            ? $"Ctrl+{identity}"
            : stroke.Alt && identity != "Alt"
                ? $"Alt+{identity}"
                : stroke.Shift && identity.Length == 1
                    ? $"Shift+{identity}"
                    : identity;

        if (stroke.Control && identity == "Z")
        {
            if (stroke.Shift) _document.Redo(); else _document.Undo();
            ResetEditState();
        }
        else if (stroke.Control && identity == "Y")
        {
            _document.Redo();
            ResetEditState();
        }
        else if (stroke.Control && identity == "D" && _selection.Count > 0)
        {
            DuplicateSelected();
        }
        else if (stroke.Control && identity == "S")
        {
            if (stroke.Shift) _ = SaveDocumentAsAsync();
            else _ = SaveDocumentAsync();
        }
        else if (stroke.Control && identity == "O")
        {
            _ = OpenDocumentAsync();
        }
        else if (stroke.Control && identity == "K")
        {
            ToggleKeyboardDrawer();
        }
        else if (stroke.Control && identity == "H")
        {
            _shadingOn = !_shadingOn;
            RefreshChipStates();
        }
        else if (stroke.Control && identity == "A")
        {
            // FM ^0: Toggle Angle Snapping (pass 12 census fix —
            // the snapping toggles exist in Drawing Settings; FM
            // binds them to Ctrl+letter keys).
            DrawingSettings.Current.SnapAngle =
                !DrawingSettings.Current.SnapAngle;
        }
        else if (stroke.Control && identity == "G")
        {
            // FM ^5: Toggle Grid Snapping.
            DrawingSettings.Current.GridSnapping =
                !DrawingSettings.Current.GridSnapping;
        }
        else if (stroke.Control && identity == "P")
        {
            // FM ^35: Toggle Point Snapping.
            DrawingSettings.Current.SnapPoints =
                !DrawingSettings.Current.SnapPoints;
        }
        else if (stroke.Control && identity == "L")
        {
            // FM ^37: Toggle Length Snapping. Plain L stays the
            // Layers drawer toggle, as in FM.
            DrawingSettings.Current.SnapLength =
                !DrawingSettings.Current.SnapLength;
        }
        else if (stroke.Control && identity is ("1" or "2" or "3" or "4"))
        {
            // FM @18-@21 (Cmd+1..4): activate layer 1-4 (pass 12
            // census fix; Ctrl stands in for Cmd as elsewhere in
            // the port). Mirrors the layer-row tap handler.
            var index = identity[0] - '1';
            if (index < _document.Layers.Count &&
                index != _document.ActiveLayerIndex)
            {
                ResetEditState();
                _document.ActiveLayerIndex = index;
                _activeLayer = _document.ActiveLayer.Name;
                RefreshLayerRows();
            }
        }
        else if (!stroke.Control && _rectActive && _livePoints.Count == 0)
        {
            // Rectangle select is open (FM's C-key mode): the cursor
            // steers the rectangle's second corner and the selection
            // live-updates; C or Enter ends the mode keeping the
            // selection, Escape cancels back to the selection that
            // was in force when the mode began. Movement keys move
            // the cursor (and with it the corner); all other keys
            // are ignored while the rectangle is open.
            if (identity == "Escape")
                CancelRectSelect();
            else if (identity is ("C" or "Enter"))
                EndRectSelect();
            else
                MoveCursor(identity, carry: false);
        }
        else if (!stroke.Control && _mode == EditMode.Carrying)
        {
            // Carting (FM: Space locks the selection to the cursor
            // until Space is pressed again): Space/Enter/Escape set
            // the stroke down where it is; movement keys carry it;
            // every other key is ignored until it is set down.
            if (identity is ("Space" or "Enter" or "Escape"))
                EndCarry();
            else
                MoveCursor(identity, carry: true);
        }
        else if (!stroke.Control && _mode == EditMode.PointEditing)
        {
            TryPointEditKey(identity, stroke);
        }
        else if (!stroke.Control && identity == "Tab" && _livePoints.Count == 0 &&
                 _shapeKind == ShapeKind.None)
        {
            SelectAtCursor(backward: stroke.Shift);
        }
        else if (!stroke.Control && identity == "Space" && _mode == EditMode.Selected)
        {
            StartCarry();
        }
        else if (!stroke.Control && identity == "Enter" && _mode == EditMode.Selected)
        {
            EnterPointEditing();
        }
        else if (!stroke.Control && identity == "Escape" && _mode == EditMode.Selected)
        {
            ClearSelection();
        }
        else if (!stroke.Control && identity is ("Backspace" or "Delete") &&
                 _mode == EditMode.Selected && _livePoints.Count == 0)
        {
            DeleteSelected();
        }
        else if (!stroke.Control && identity == "C" && _livePoints.Count == 0 &&
                 _shapeKind == ShapeKind.None &&
                 _mode is EditMode.Idle or EditMode.Selected)
        {
            // FM's Rectangle Select key. C is also the facing-B bow
            // deposit while drawing; with no live stroke it begins
            // the rectangle instead (FM's own tables claim the key
            // both ways — the port resolves it by state).
            BeginRectSelect();
        }
        else if (!stroke.Control && identity == "X" && _livePoints.Count == 0 &&
                 _mode == EditMode.Selected && _selection.Count > 0)
        {
            // FM's Move Selection Anchor Point (keycode 7): the
            // anchor the rotate/scale keys pivot on goes to the
            // cursor. With no selection, X stays Redo (TryDrawingKey).
            SetAnchorAtCursor();
        }
        else if (!stroke.Control && identity is ("'" or ";" or "[" or "]"))
        {
            // FM's azimuth (rotate) and stroke-scale keys: they
            // transform the selection when there is one, and adjust
            // the brush tip when there is not.
            TryTransformKey(identity, stroke);
        }
        else if (!stroke.Control && !stroke.Shift &&
                 PaletteKeyIndex(identity) is { } paletteIndex)
        {
            // Number-row palette keys: FM handles the digit row
            // BEFORE its function dispatch, in any drawing state
            // (InputInteractionManager.keyDown: the
            // numKeysAndTildeDict check returns before the plist
            // dispatch), so a digit selects its segment mid-Path
            // and mid-Shape too and never disturbs the active
            // sequence — later points simply carry the new width.
            // The modal branches above (rectangle select, cart,
            // point editing) still pre-empt, as FM's
            // rectangle-select check pre-empts its digit check.
            // Digit 6 is not a palette key in this port: it is
            // the arc (pass 12; see the header comment).
            MarkerSettings.Current.PaletteIndex = paletteIndex;
            InvalidateCanvas();
            UpdateStatus();
        }
        else if (!stroke.Control &&
                 BindingFor(identity)?.Role == KeyRole.TipShape)
        {
            // Brush tip shape keys (pass 12 item g; FM plist
            // keycodes 34/31/35, InputInteractionManager.swift:
            // 1238-1262): I ellipse, O rectangle, P uniform.
            // Shift+P is FM's uniformPathBrushTipKeyPress; Alt+P
            // is its thin-line-work variant (uniform path, stroke
            // only, 1 pt). They act in any drawing state and never
            // disturb the active sequence. Plain I inside point
            // editing stays Insert — the modal branch above
            // pre-empts this one.
            var marker = MarkerSettings.Current;
            if (identity == "P" && stroke.Alt)
            {
                marker.BrushTip = BrushTipKind.UniformPath;
                marker.RepresentationMode = "stroke only";
                marker.BrushWidth = 1;
            }
            else if (identity == "P" && stroke.Shift)
            {
                marker.BrushTip = BrushTipKind.UniformPath;
            }
            else
            {
                marker.BrushTip = BindingFor(identity)!.Value.Tip;
            }
            InvalidateCanvas();
        }
        else if (!stroke.Control && !stroke.Shift &&
                 BindingFor(identity)?.Role == KeyRole.WidthNudge)
        {
            // FM keycodes 24/27 and their Option tiers (~24/~27):
            // bezierPathStrokeWidth ± 0.5 (pass 12 item g).
            MarkerSettings.Current.NudgeBrushWidth(
                BindingFor(identity)!.Value.Amount);
            InvalidateCanvas();
        }
        else if (!stroke.Control && !stroke.Shift && !stroke.Alt &&
                 BindingFor(identity)?.Role == KeyRole.Compass)
        {
            // FM keypad compass (keycodes 83-92): an absolute
            // brush angle. The AzimuthDegrees setter snaps to
            // multiples of 5; every compass angle is a multiple
            // of 45.
            MarkerSettings.Current.AzimuthDegrees =
                (int)BindingFor(identity)!.Value.Amount;
            InvalidateCanvas();
        }
        else if (!stroke.Control && stroke.Shift && identity == "D")
        {
            // FM $2 (Shift+D): Switch Rounded Corner — cycles the
            // corner rounding type arc -> b-spline -> bevel (pass
            // 12 census fix; the type itself is Drawing Settings
            // state the D deposit already honours).
            var types = new[] { "arc", "b-spline", "bevel" };
            var current = Array.IndexOf(types,
                DrawingSettings.Current.CornerRoundingType);
            DrawingSettings.Current.CornerRoundingType =
                types[(current + 1) % types.Length];
        }
        else if (!stroke.Control && !stroke.Shift && stroke.Alt &&
                 identity == "G")
        {
            // FM ~5 (Option+G): Toggle Grid Visibility (pass 12
            // census fix).
            DrawingSettings.Current.ShowGrid =
                !DrawingSettings.Current.ShowGrid;
        }
        else if (!stroke.Control && !stroke.Shift && !stroke.Alt && identity == "J")
        {
            // J = Ink Tray (user key mapping, 2026-11-30: the
            // drawer keys are J/K/L). Placed before the drawing
            // dispatch: J no longer starts Shape in Quad.
            ToggleInkDrawer();
        }
        else if (!stroke.Control && stroke.Shift && !stroke.Alt && identity == "J")
        {
            // Shift+J = Shape in Quad (FM's J, kept one modifier
            // away by the remap above).
            var binding = BindingFor("J");
            if (binding?.Role == KeyRole.Shape)
                ShapeKeyPress(binding.Value.Shape);
        }
        else if (!stroke.Control && !stroke.Shift && TryDrawingKey(identity))
        {
            // Handled by the drawing dispatch (deposit / finish /
            // cancel / erase / undo / redo). Shift is gated out
            // (pass 12 census): in FM a shifted letter is a
            // separate plist entry, and the only shifted entry in
            // this dispatch's territory ($2, Shift+D) is handled
            // above — an unlisted shifted drawing key is inert in
            // FM, so it deposits nothing here either.
        }
        else if (!stroke.Control && identity == "K")
        {
            // K = Keyboard Panel (user key mapping, 2026-11-30).
            ToggleKeyboardDrawer();
        }
        else if (!stroke.Control && identity == "L")
        {
            ToggleLayersDrawer();
        }
        else
        {
            MoveCursor(identity, carry: false);
        }

        UpdateStatus();
        WriteKeyLog(source, stroke, isRepeat);
    }

    private static (double Dx, double Dy) MovementDelta(string identity) => identity switch
    {
        "Left" or "H" => (-CursorStep, 0),
        "Right" => (CursorStep, 0),
        "Up" => (0, -CursorStep),
        "Down" => (0, CursorStep),
        _ => (0, 0),
    };

    // Cursor movement: arrows plus H (left); J, K and L are the
    // drawer keys, not movement keys. While carting, every
    // selected stroke is translated by the cursor's actual (clamped)
    // delta. While the selection rectangle is open, the rectangle's
    // second corner follows the cursor and the selection live-updates
    // (FM's makeSelectedDrawablesFromRect on every mouse move; here
    // the corner is steered by mouse or keys alike).
    private void MoveCursor(string identity, bool carry)
    {
        var (dx, dy) = MovementDelta(identity);
        if (dx == 0 && dy == 0)
            return;
        _cursor = new SKPoint(
            (float)Math.Clamp(_cursor.X + dx, -DocBound, DocBound),
            (float)Math.Clamp(_cursor.Y + dy, -DocBound, DocBound));
        if (carry && _selection.Count > 0)
        {
            var ddx = _cursor.X - _carryLast.X;
            var ddy = _cursor.Y - _carryLast.Y;
            if (ddx != 0 || ddy != 0)
            {
                TranslateSelection(ddx, ddy);
                _document.NotifyChanged();
            }
            _carryLast = _cursor;
        }
        if (_rectActive)
        {
            _rectB = _cursor;
            UpdateRectSelection();
        }
        InvalidateCanvas();
    }

    // Translate every selected stroke by a delta (carting, mouse
    // drags). Callers own the undo snapshot and the change refresh.
    private void TranslateSelection(double dx, double dy)
    {
        foreach (var (layer, strokeIndex) in _selection)
        {
            if (layer < 0 || layer >= _document.Layers.Count)
                continue;
            var strokes = _document.Layers[layer].Strokes;
            if (strokeIndex < 0 || strokeIndex >= strokes.Count)
                continue;
            var stroke = strokes[strokeIndex];
            foreach (var p in stroke.Points)
            {
                p.X += dx;
                p.Y += dy;
            }
            stroke.Invalidate();
        }
    }

    // ---------- selection & editing (fifth pass) ----------

    private DocStroke? SelectedStroke =>
        _selLayer >= 0 && _selLayer < _document.Layers.Count &&
        _selStroke >= 0 && _selStroke < _document.Layers[_selLayer].Strokes.Count
            ? _document.Layers[_selLayer].Strokes[_selStroke]
            : null;

    private void ResetEditState()
    {
        _mode = EditMode.Idle;
        _selLayer = -1;
        _selStroke = -1;
        _selPoint = -1;
        _selection.Clear();
        _anchor = null;
        _rectActive = false;
        _selectionBeforeRect = null;
        _mouseDrag = MouseDrag.None;
        _editUndoTag = null;
        InvalidateCanvas();
    }

    // Make a set of strokes the selection. The primary (the member
    // point editing and the status name) is the last listed, or the
    // given primary. A fresh selection drops the transform anchor:
    // FM's anchor belongs to the selection it was placed for.
    private void SetSelection(List<(int Layer, int Stroke)> members,
        (int Layer, int Stroke)? primary = null)
    {
        _selection.Clear();
        foreach (var member in members)
            _selection.Add(member);
        _anchor = null;
        _editUndoTag = null;
        if (_selection.Count == 0)
        {
            _selLayer = -1;
            _selStroke = -1;
            _selPoint = -1;
            if (_mode is EditMode.Selected or EditMode.PointEditing)
                _mode = EditMode.Idle;
            return;
        }
        var p = primary ?? members[^1];
        _selLayer = p.Layer;
        _selStroke = p.Stroke;
        _selPoint = -1;
        if (_mode is EditMode.Idle)
            _mode = EditMode.Selected;
        // The tray reflects the selection's ink (FM updates its
        // controls from the first selected drawable): load the
        // primary stroke's ink into the current settings, guarded
        // so the load is not mistaken for a user edit.
        SyncInkFromSelection();
    }

    private void SyncInkFromSelection()
    {
        if (_selection.Count == 0 || _mode != EditMode.Selected)
            return;
        var first = SelectionInOrder()[0];
        var stroke = StrokeAt(first.Layer, first.Stroke);
        if (stroke is null) return;
        _syncingInk = true;
        try { MarkerSettings.Current.ApplyInk(stroke.Ink.Clone()); }
        finally { _syncingInk = false; }
        RefreshTray();
    }

    // The selected strokes in document order (layer, then stroke
    // index) — the order file diffs and set operations walk.
    private List<(int Layer, int Stroke)> SelectionInOrder() =>
        _selection
            .OrderBy(m => m.Layer)
            .ThenBy(m => m.Stroke)
            .ToList();

    private DocStroke? StrokeAt(int layer, int strokeIndex) =>
        layer >= 0 && layer < _document.Layers.Count &&
        strokeIndex >= 0 && strokeIndex < _document.Layers[layer].Strokes.Count
            ? _document.Layers[layer].Strokes[strokeIndex]
            : null;

    private void ClearSelection() => ResetEditState();

    // One undo step per contiguous editing action: the first call for
    // a tag pushes the snapshot; repeats (a run of point moves, a
    // carry) reuse it. Structural edits push directly and reset the
    // tag.
    private void PushEditUndo(string tag)
    {
        if (_editUndoTag == tag)
            return;
        _document.PushUndoSnapshot();
        _editUndoTag = tag;
    }

    // FM: selectAtCursor hit-tests at the cursor and makes the hit
    // drawable the selection. A stroke is hit when the cursor lies
    // inside its swept outline or within reach of its spine. Repeated
    // Tab at one spot cycles the hits, nearest first (Shift+Tab walks
    // backwards) — the cycling is this port's extension; FM selects
    // the single hit.
    private void SelectAtCursor(bool backward)
    {
        var hits = new List<(int Layer, int Stroke, double Distance)>();
        for (var li = _document.Layers.Count - 1; li >= 0; li--)
        {
            var layer = _document.Layers[li];
            if (layer.IsHidden)
                continue;
            for (var si = layer.Strokes.Count - 1; si >= 0; si--)
            {
                var s = layer.Strokes[si];
                if (s.Points.Count == 0)
                    continue;
                var reach = Math.Max(12,
                    s.Points.Max(p => Math.Max(p.BrushWidth, p.BrushHeight)) * 0.75);
                var d = DistanceToStroke(s, _cursor);
                if (d <= reach)
                    hits.Add((li, si, d));
            }
        }
        if (hits.Count == 0)
        {
            _tabIndex = -1;
            ClearSelection();
            return;
        }
        hits.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        var sameSpot = _tabIndex >= 0 &&
                       Math.Abs(_cursor.X - _tabSpot.X) < 0.5 &&
                       Math.Abs(_cursor.Y - _tabSpot.Y) < 0.5;
        var idx = sameSpot
            ? ((_tabIndex + (backward ? -1 : 1)) % hits.Count + hits.Count) % hits.Count
            : backward ? hits.Count - 1 : 0;
        _tabSpot = _cursor;
        _tabIndex = idx;
        var hit = hits[idx];
        SetSelection(new List<(int, int)> { (hit.Layer, hit.Stroke) });
        _mode = EditMode.Selected;
        InvalidateCanvas();
    }

    private static double DistanceToStroke(DocStroke stroke, SKPoint point)
    {
        try
        {
            if (stroke.Tip != BrushTipKind.UniformPath)
            {
                var outline = stroke.OutlinePath();
                if (!outline.IsEmpty && outline.Contains(point.X, point.Y))
                    return 0;
            }
        }
        catch
        {
            // An unresolvable stroke still hit-tests by its spine.
        }
        var spine = stroke.SpineSamples();
        var best = double.MaxValue;
        // The authored points are part of the hit shape: a B-spline
        // spine approximates its control points rather than passing
        // through them, so a click (or Tab) exactly on a deposited
        // point can sit further from the spine than the reach. The
        // polyline through the authored points is the shape the
        // user deposited; test it alongside the rendered spine.
        for (var i = 0; i + 1 < stroke.Points.Count; i++)
        {
            var a = stroke.Points[i];
            var b = stroke.Points[i + 1];
            var abx = b.X - a.X;
            var aby = b.Y - a.Y;
            var len2 = abx * abx + aby * aby;
            var t = len2 > 1e-12
                ? Math.Clamp(((point.X - a.X) * abx + (point.Y - a.Y) * aby) / len2, 0, 1)
                : 0;
            var px = a.X + abx * t;
            var py = a.Y + aby * t;
            var d = Math.Sqrt(Math.Pow(point.X - px, 2) + Math.Pow(point.Y - py, 2));
            if (d < best)
                best = d;
        }
        for (var i = 0; i + 1 < spine.Count; i++)
        {
            var a = spine[i];
            var b = spine[i + 1];
            var abx = b.X - a.X;
            var aby = b.Y - a.Y;
            var len2 = abx * abx + aby * aby;
            var t = len2 > 1e-12
                ? Math.Clamp(((point.X - a.X) * abx + (point.Y - a.Y) * aby) / len2, 0, 1)
                : 0;
            var px = a.X + abx * t;
            var py = a.Y + aby * t;
            var d = Math.Sqrt(Math.Pow(point.X - px, 2) + Math.Pow(point.Y - py, 2));
            if (d < best)
                best = d;
        }
        if (spine.Count == 1)
            best = Math.Sqrt(
                Math.Pow(point.X - spine[0].X, 2) + Math.Pow(point.Y - spine[0].Y, 2));
        return best;
    }

    // Carting (FM's Space key): the selection locks to the cursor and
    // follows it until Space is pressed again. The whole carry is one
    // undo step, pushed here at the start.
    private void StartCarry()
    {
        if (_selection.Count == 0)
            return;
        _document.PushUndoSnapshot();
        _editUndoTag = null;
        _carryLast = _cursor;
        _mode = EditMode.Carrying;
        InvalidateCanvas();
    }

    private void EndCarry()
    {
        if (_mode != EditMode.Carrying)
            return;
        _mode = EditMode.Selected;
        InvalidateCanvas();
    }

    private void DeleteSelected()
    {
        if (_selection.Count == 0)
            return;
        _document.PushUndoSnapshot();
        // Remove highest indices first so lower ones stay valid.
        foreach (var (layer, strokeIndex) in _selection
                     .OrderByDescending(m => m.Layer)
                     .ThenByDescending(m => m.Stroke))
            _document.RemoveStrokeAt(layer, strokeIndex);
        ResetEditState();
    }

    private void DuplicateSelected()
    {
        if (_selection.Count == 0)
            return;
        _document.PushUndoSnapshot();
        // Insert copies highest-index first (each copy lands right
        // after its source). Insertions shift the indices of copies
        // already placed in the same layer, so the copies are tracked
        // by reference and re-located once all insertions are done.
        var placed = new List<(int Layer, DocStroke Copy)>();
        foreach (var (layer, strokeIndex) in _selection
                     .OrderByDescending(m => m.Layer)
                     .ThenByDescending(m => m.Stroke))
        {
            var source = StrokeAt(layer, strokeIndex);
            if (source is null)
                continue;
            var copy = source.Clone();
            foreach (var p in copy.Points)
            {
                p.X += 20;
                p.Y += 20;
            }
            _document.InsertStrokeAt(layer, strokeIndex + 1, copy);
            placed.Add((layer, copy));
        }
        if (placed.Count == 0)
            return;
        var copies = new List<(int Layer, int Stroke)>();
        foreach (var (layer, copy) in placed)
        {
            var index = _document.Layers[layer].Strokes.IndexOf(copy);
            if (index >= 0)
                copies.Add((layer, index));
        }
        SetSelection(copies);
        _mode = EditMode.Selected;
        InvalidateCanvas();
    }

    // ---------- point editing (fifth pass; FM has no equivalent) ----------

    private void EnterPointEditing()
    {
        var stroke = SelectedStroke;
        if (stroke is null || stroke.Points.Count == 0)
            return;
        _mode = EditMode.PointEditing;
        _selPoint = 0;
        _editUndoTag = null;
        var p = stroke.Points[0];
        _cursor = new SKPoint((float)p.X, (float)p.Y);
        InvalidateCanvas();
    }

    private void ExitPointEditing()
    {
        _mode = EditMode.Selected;
        _selPoint = -1;
        _editUndoTag = null;
        InvalidateCanvas();
    }

    private void TryPointEditKey(string identity, KeyStroke stroke)
    {
        if (SelectedStroke is null)
        {
            ResetEditState();
            return;
        }
        switch (identity)
        {
            case "Enter":
            case "Escape":
                ExitPointEditing();
                return;
            case "Tab":
                CyclePoint(stroke.Shift ? -1 : 1);
                return;
            case "I":
                InsertPointAfterCurrent();
                return;
            case "Backspace":
            case "Delete":
                DeleteCurrentPoint();
                return;
            // The deposit keys retype the point being edited, as FM's
            // point keys retype the trailing live point.
            case "F":
            case "S":
                RetypeCurrentPoint(DocPointKind.BSpline);
                return;
            case "D":
                RetypeCurrentPoint(DocPointKind.RoundedCorner);
                return;
            case "G":
                RetypeCurrentPoint(DocPointKind.HardCorner);
                return;
            case "E":
                RetypeCurrentPoint(DocPointKind.RoundedCornerBowedLine, CurrentBow(facingA: true));
                return;
            case "C":
                RetypeCurrentPoint(DocPointKind.RoundedCornerBowedLine, CurrentBow(facingA: false));
                return;
            case "T":
                RetypeCurrentPoint(DocPointKind.HardCornerBowedLine, CurrentBow(facingA: true));
                return;
            case "B":
                RetypeCurrentPoint(DocPointKind.HardCornerBowedLine, CurrentBow(facingA: false));
                return;
        }
        var (dx, dy) = MovementDelta(identity);
        if (dx != 0 || dy != 0)
            MoveCurrentPoint(dx, dy);
        // Every other key is ignored while point editing. (Ctrl+arrows
        // fall through the main dispatch and move the cursor alone,
        // which is how a spot is chosen for Insert.)
    }

    private void CyclePoint(int direction)
    {
        var stroke = SelectedStroke;
        if (stroke is null || stroke.Points.Count == 0)
            return;
        _selPoint = ((_selPoint + direction) % stroke.Points.Count
                     + stroke.Points.Count) % stroke.Points.Count;
        _editUndoTag = null;
        var p = stroke.Points[_selPoint];
        _cursor = new SKPoint((float)p.X, (float)p.Y);
        InvalidateCanvas();
    }

    private void MoveCurrentPoint(double dx, double dy)
    {
        var stroke = SelectedStroke;
        if (stroke is null || _selPoint < 0 || _selPoint >= stroke.Points.Count)
            return;
        PushEditUndo($"move-point:{_selLayer}:{_selStroke}:{_selPoint}");
        var p = stroke.Points[_selPoint];
        p.X = Math.Clamp(p.X + dx, -DocBound, DocBound);
        p.Y = Math.Clamp(p.Y + dy, -DocBound, DocBound);
        stroke.Invalidate();
        _cursor = new SKPoint((float)p.X, (float)p.Y);
        _document.NotifyChanged();
        InvalidateCanvas();
    }

    private void RetypeCurrentPoint(DocPointKind kind, DocBow? bow = null)
    {
        var stroke = SelectedStroke;
        if (stroke is null || _selPoint < 0 || _selPoint >= stroke.Points.Count)
            return;
        PushEditUndo($"retype:{_selLayer}:{_selStroke}:{_selPoint}");
        BreakArcPair(stroke, _selPoint);
        var point = stroke.Points[_selPoint];
        point.Kind = kind;
        point.Bow = bow;
        stroke.Invalidate();
        _document.NotifyChanged();
        InvalidateCanvas();
    }

    // An arc's through/end records are a pair: retyping or deleting
    // one side leaves the other meaningless (and the engine refuses an
    // unpaired arc), so the partner reverts to a plain B-spline point.
    private static void BreakArcPair(DocStroke stroke, int index)
    {
        var kind = stroke.Points[index].Kind;
        if (kind == DocPointKind.ArcByThreeP1 && index + 1 < stroke.Points.Count &&
            stroke.Points[index + 1].Kind == DocPointKind.ArcByThreeP2)
            stroke.Points[index + 1].Kind = DocPointKind.BSpline;
        if (kind == DocPointKind.ArcByThreeP2 && index - 1 >= 0 &&
            stroke.Points[index - 1].Kind == DocPointKind.ArcByThreeP1)
            stroke.Points[index - 1].Kind = DocPointKind.BSpline;
    }

    private void DeleteCurrentPoint()
    {
        var stroke = SelectedStroke;
        if (stroke is null || _selPoint < 0 || _selPoint >= stroke.Points.Count)
            return;
        _document.PushUndoSnapshot();
        _editUndoTag = null;
        BreakArcPair(stroke, _selPoint);
        stroke.Points.RemoveAt(_selPoint);
        if (stroke.Points.Count == 0)
        {
            _document.RemoveStrokeAt(_selLayer, _selStroke);
            ResetEditState();
            return;
        }
        stroke.Invalidate();
        _selPoint = Math.Min(_selPoint, stroke.Points.Count - 1);
        var p = stroke.Points[_selPoint];
        _cursor = new SKPoint((float)p.X, (float)p.Y);
        _document.NotifyChanged();
        InvalidateCanvas();
    }

    private void InsertPointAfterCurrent()
    {
        var stroke = SelectedStroke;
        if (stroke is null || _selPoint < 0 || _selPoint >= stroke.Points.Count)
            return;
        _document.PushUndoSnapshot();
        _editUndoTag = null;
        var insertAt = _selPoint + 1;
        // Never split an arc pair: inserting between the through point
        // and its end would unpair them, so the new point goes after
        // the end point instead.
        if (stroke.Points[_selPoint].Kind == DocPointKind.ArcByThreeP1 &&
            insertAt < stroke.Points.Count &&
            stroke.Points[insertAt].Kind == DocPointKind.ArcByThreeP2)
            insertAt++;
        var point = stroke.Points[_selPoint].Clone();
        point.X = _cursor.X;
        point.Y = _cursor.Y;
        stroke.Points.Insert(insertAt, point);
        stroke.Invalidate();
        _selPoint = insertAt;
        _document.NotifyChanged();
        InvalidateCanvas();
    }

    // ---------- rotate / scale keys, anchor, rectangle (sixth pass) ----------

    private enum TransformTier { Medium, Upper, Lower }

    // FM's azimuth (rotate) and stroke-scale keys
    // (InputInteractionManager.swift:567-741; keycodes from
    // keyboardMappingsDescriptions.plist: ' = 39, ; = 41, ] = 30,
    // [ = 33; Shift is the upper tier, Alt — FM's Option — the
    // lower). With a selection the keys transform the selection;
    // without one they adjust the brush tip. While point editing the
    // keys do not reach here (the point-editing dispatch owns them).
    private void TryTransformKey(string identity, KeyStroke stroke)
    {
        var tier = stroke.Shift ? TransformTier.Upper
            : stroke.Alt ? TransformTier.Lower
            : TransformTier.Medium;
        var hasSelection = _selection.Count > 0 &&
            _mode is EditMode.Selected or EditMode.Carrying;
        switch (identity)
        {
            case "'": RotateStep(clockwise: true, tier, hasSelection); break;
            case ";": RotateStep(clockwise: false, tier, hasSelection); break;
            case "]": ScaleStep(increment: true, tier, hasSelection); break;
            case "[": ScaleStep(increment: false, tier, hasSelection); break;
        }
        InvalidateCanvas();
    }

    private void RotateStep(bool clockwise, TransformTier tier, bool hasSelection)
    {
        if (hasSelection)
        {
            // FM: rotateSelectedDrawablesBy(+5 / +15 / +1) for the
            // clockwise key, negative for counterclockwise.
            var degrees = tier switch
            {
                TransformTier.Upper => 15.0,
                TransformTier.Lower => 1.0,
                _ => 5.0,
            };
            ApplySelectionTransform(clockwise ? degrees : -degrees, null);
            return;
        }
        // No selection: the tip's azimuth turns. FM's code adds +10
        // for the counterclockwise key and -10 for clockwise (upper
        // 45, lower 5) to azimuthDegrees.
        var ms = MarkerSettings.Current;
        var delta = tier switch
        {
            TransformTier.Upper => 45.0,
            TransformTier.Lower => 5.0,
            _ => 10.0,
        };
        ms.AzimuthDegrees += clockwise ? -delta : delta;
        // FM's updateAzimuth also turns the live stroke's last point.
        if (_livePoints.Count > 0)
        {
            _livePoints[^1].AzimuthRad = ms.AzimuthDegrees * Math.PI / 180.0;
            _liveStrokeCache = null;
        }
    }

    private void ScaleStep(bool increment, TransformTier tier, bool hasSelection)
    {
        if (hasSelection)
        {
            // FM: scaleSelectedDrawablesBy(1.1 / 1.5 / 1.05) and
            // (0.9 / 0.5 / 0.97) for increment / decrement tiers.
            var factor = (increment, tier) switch
            {
                (true, TransformTier.Upper) => 1.5,
                (true, TransformTier.Lower) => 1.05,
                (true, _) => 1.1,
                (false, TransformTier.Upper) => 0.5,
                (false, TransformTier.Lower) => 0.97,
                (false, _) => 0.9,
            };
            ApplySelectionTransform(null, factor);
            return;
        }
        if (tier != TransformTier.Medium)
            return; // FM: the upper/lower scale tiers are inert
                    // without a selection.
        // No selection: the plain scale keys resize the brush tip
        // itself — FM grows the width by 1 + 20% of itself and
        // shrinks it by 1 + 15%.
        var ms = MarkerSettings.Current;
        var w = ms.BrushWidth;
        ms.BrushWidth = increment ? w + (1 + w * 0.20) : w - (1 + w * 0.15);
        if (_livePoints.Count > 0)
            _liveStrokeCache = null;
    }

    // The pivot for an increment transform: the anchor when one is
    // placed; otherwise a single stroke pivots on its centroid and a
    // multi-stroke selection on its bounds centre (FM's
    // rotateSelectedDrawablesBy). After a transform the pivot
    // latches as the anchor, as FM latches
    // anchorPointForIncrementTransform.
    private SKPoint SelectionPivot()
    {
        if (_anchor is { } anchor)
            return anchor;
        var members = SelectionInOrder()
            .Select(m => StrokeAt(m.Layer, m.Stroke))
            .Where(s => s is not null && s.Points.Count > 0)
            .Cast<DocStroke>()
            .ToList();
        if (members.Count == 0)
            return _cursor;
        if (members.Count == 1)
        {
            var pts = members[0].Points;
            return new SKPoint(
                (float)pts.Average(p => p.X), (float)pts.Average(p => p.Y));
        }
        var bounds = PointsBounds(members[0]);
        foreach (var member in members.Skip(1))
            bounds = SKRect.Union(bounds, PointsBounds(member));
        return new SKPoint(bounds.MidX, bounds.MidY);
    }

    private void ApplySelectionTransform(double? rotateDegrees, double? scaleFactor)
    {
        if (_selection.Count == 0)
            return;
        var pivot = SelectionPivot();
        // One undo step per contiguous run of transform keys.
        var tag = "transform:" + string.Join(",",
            SelectionInOrder().Select(m => $"{m.Layer}:{m.Stroke}"));
        PushEditUndo(tag);
        var pivotVec = new Vec2(pivot.X, pivot.Y);
        foreach (var (layer, strokeIndex) in _selection)
        {
            var s = StrokeAt(layer, strokeIndex);
            if (s is null)
                continue;
            foreach (var p in s.Points)
            {
                var v = new Vec2(p.X, p.Y);
                if (rotateDegrees is { } degrees)
                    v = SelectionTransform.Rotate(v, pivotVec, degrees);
                if (scaleFactor is { } factor)
                {
                    v = SelectionTransform.Scale(v, pivotVec, factor);
                    // A scaled stroke's tips scale with it (FM's
                    // drawable scale transforms the whole shape).
                    p.BrushWidth *= factor;
                    p.BrushHeight *= factor;
                }
                p.X = v.X;
                p.Y = v.Y;
                if (rotateDegrees is { } turned)
                    p.AzimuthRad = SelectionTransform.RotateAzimuth(p.AzimuthRad, turned);
            }
            s.Invalidate();
        }
        _anchor ??= pivot;
        _document.NotifyChanged();
    }

    // FM's Move Selection Anchor Point key (X, keycode 7): the
    // purple anchor goes where the cursor is.
    private void SetAnchorAtCursor()
    {
        _anchor = _cursor;
        _lastSetting = $"Anchor {_cursor.X:0}, {_cursor.Y:0}";
        InvalidateCanvas();
    }

    private static SKRect PointsBounds(DocStroke stroke)
    {
        var minX = stroke.Points.Min(p => p.X);
        var maxX = stroke.Points.Max(p => p.X);
        var minY = stroke.Points.Min(p => p.Y);
        var maxY = stroke.Points.Max(p => p.Y);
        var pad = stroke.Points.Max(p => Math.Max(p.BrushWidth, p.BrushHeight)) / 2;
        return new SKRect(
            (float)(minX - pad), (float)(minY - pad),
            (float)(maxX + pad), (float)(maxY + pad));
    }

    // ---------- rectangle select (sixth pass) ----------

    private void BeginRectSelect()
    {
        _selectionBeforeRect = SelectionInOrder();
        _rectA = _cursor;
        _rectB = _cursor;
        _rectActive = true;
        InvalidateCanvas();
        UpdateStatus();
    }

    private void EndRectSelect()
    {
        _rectActive = false;
        _selectionBeforeRect = null;
        if (_mouseDrag == MouseDrag.Rectangle)
            _mouseDrag = MouseDrag.None;
        InvalidateCanvas();
        UpdateStatus();
    }

    private void CancelRectSelect()
    {
        _rectActive = false;
        if (_mouseDrag == MouseDrag.Rectangle)
            _mouseDrag = MouseDrag.None;
        if (_selectionBeforeRect is not null)
        {
            var restore = _selectionBeforeRect;
            _selectionBeforeRect = null;
            SetSelection(restore);
            if (_selection.Count > 0)
                _mode = EditMode.Selected;
        }
        InvalidateCanvas();
        UpdateStatus();
    }

    private static SKRect NormalizedRect(SKPoint a, SKPoint b) => new(
        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
        Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    // FM's makeSelectedDrawablesFromRect (PaperLayer.swift:4125):
    // the selection becomes every drawable whose bounds intersect
    // the rectangle. FM runs it on the current layer; the port's
    // selection already spans visible layers (as its Tab does), so
    // the rectangle does too.
    private void UpdateRectSelection()
    {
        var rect = NormalizedRect(_rectA, _rectB);
        var hits = new List<(int Layer, int Stroke)>();
        for (var li = 0; li < _document.Layers.Count; li++)
        {
            var layer = _document.Layers[li];
            if (layer.IsHidden)
                continue;
            for (var si = 0; si < layer.Strokes.Count; si++)
            {
                var s = layer.Strokes[si];
                if (s.Points.Count == 0)
                    continue;
                if (PointsBounds(s).IntersectsWith(rect))
                    hits.Add((li, si));
            }
        }
        SetSelection(hits);
        if (hits.Count > 0)
            _mode = EditMode.Selected;
        UpdateStatus();
    }

    // ---------- mouse steering (sixth pass) ----------

    // The topmost stroke under a document point, using the same
    // reach rule as Tab selection — or null.
    private (int Layer, int Stroke)? HitTestStroke(SKPoint point)
    {
        for (var li = _document.Layers.Count - 1; li >= 0; li--)
        {
            var layer = _document.Layers[li];
            if (layer.IsHidden)
                continue;
            for (var si = layer.Strokes.Count - 1; si >= 0; si--)
            {
                var s = layer.Strokes[si];
                if (s.Points.Count == 0)
                    continue;
                var reach = Math.Max(12,
                    s.Points.Max(p => Math.Max(p.BrushWidth, p.BrushHeight)) * 0.75);
                if (DistanceToStroke(s, point) <= reach)
                    return (li, si);
            }
        }
        return null;
    }

    // The pointer position arrives in DIPs relative to the canvas;
    // the document point scales to surface pixels, divides out the
    // magnification and adds the view offset (batch 1: the canvas
    // is a viewport on an infinite document), clamped only by the
    // DocBound sanity bound, exactly as the keyboard cursor does.
    private SKPoint DocPointFromDip(double dipX, double dipY)
    {
        var scale = 1.0;
#if WINDOWS
        try
        {
            if (PaperCanvas.Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement native)
                scale = native.XamlRoot?.RasterizationScale ?? 1.0;
        }
        catch
        {
            scale = 1.0;
        }
#endif
        return new SKPoint(
            (float)Math.Clamp(dipX * scale / _magnification + _viewOffsetX,
                -DocBound, DocBound),
            (float)Math.Clamp(dipY * scale / _magnification + _viewOffsetY,
                -DocBound, DocBound));
    }

#if WINDOWS
    private CanvasBridgePointer? _bridgePointer;
    private IntPtr _topHwnd;

    // Seventh pass: the pointer poll (see the header note). One
    // press episode is shared by the poll and bridge channels:
    // whichever channel sees the button-down first owns the press,
    // and the release fires once.
    private Microsoft.Maui.Dispatching.IDispatcherTimer? _pointerPollTimer;
    private bool _pollPrevButtonDown;
    private bool _pressEpisode;
    private bool _pollSteerLogged;
    private int _cursorSampleTick;
    private IntPtr _lastSampledCursor;
    // The pointer position at the previous poll tick (bridge-
    // client px). The poll steers only when the pointer MOVED:
    // a parked mouse must not override the keyboard cursor on
    // every tick — last-moved input wins means the mouse wins
    // when it moves, not forever after. (First poll run without
    // this check snapped the drawing cursor back to the parked
    // mouse after every arrow-key step; the harness caught it.)
    private int _pollLastPx;
    private int _pollLastPy;
    private bool _pollHasLast;

    // Batch 1: middle-button pan state (see the header note for
    // the gesture choice). _panStart* is the grab: the bridge
    // pixel and the view offset when the drag began; the offset
    // is recomputed from the grab each tick, never accumulated.
    private bool _panning;
    private bool _panPrevMidDown;
    private int _panStartPx;
    private int _panStartPy;
    private double _panStartOffsetX;
    private double _panStartOffsetY;

    // Batch 1: the scrollwheel, read from a low-level mouse hook
    // (wheel input does not arrive as window messages in this
    // island). _wheelAccum carries sub-notch deltas from
    // high-resolution wheels; one full notch (120) is one step
    // on the magnification ladder.
    private WheelHook? _wheelHook;
    private int _wheelAccum;

    // The bridge pointer needs the window's bridge HWND, which may
    // not exist on the first attach attempt; retry on every call
    // until it installs.
    private void TryInstallBridgePointer()
    {
        if (_bridgePointer is not null)
            return;
        try
        {
            if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window nativeWindow)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(nativeWindow);
                _topHwnd = hwnd;
                _bridgePointer = CanvasBridgePointer.Install(hwnd);
                if (_bridgePointer is not null)
                {
                    _bridgePointer.Moved = OnBridgeMoved;
                    _bridgePointer.Pressed = OnBridgePressed;
                    _bridgePointer.Released = () =>
                    {
                        if (_pressEpisode)
                        {
                            _pressEpisode = false;
                            OnCanvasRelease();
                        }
                    };
                    _bridgePointer.Left = OnBridgeLeft;
                }
            }
        }
        catch
        {
            // Pointer steering must never take the page down; the
            // keyboard path remains fully functional without it.
        }
    }

    private void StartPointerPoll()
    {
        if (_pointerPollTimer is not null)
            return;
        try
        {
            var timer = Dispatcher.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(16);
            timer.Tick += (_, _) => PollPointer();
            timer.Start();
            _pointerPollTimer = timer;
            CanvasTipCursor.Log(
                $"pointer poll channel started (16 ms) thread={Environment.CurrentManagedThreadId}");
        }
        catch
        {
            // The bridge channel and the keyboard remain without it.
        }
    }

    // Batch 1: install the low-level wheel hook (once). It is
    // installed from the poll tick, i.e. on the UI thread whose
    // message loop the hook callback needs.
    private void TryInstallWheelHook()
    {
        if (_wheelHook is not null)
            return;
        try
        {
            _wheelHook = WheelHook.Install();
            if (_wheelHook is not null)
            {
                _wheelHook.Wheel += OnWheelHook;
                CanvasTipCursor.Log(
                    "wheel hook installed (WH_MOUSE_LL): " +
                    "wheel input read from the hook, gated like the poll");
            }
        }
        catch
        {
            // Wheel zoom is an addition; the magnification menu
            // still zooms without it.
        }
    }

    // The wheel handler (batch 1): gated exactly like the poll —
    // this app in the foreground, the pointer over this window,
    // and the canvas gate accepting the point. One notch (120)
    // steps the magnification ladder once, anchored at the
    // pointer: the document point under the pointer stays under
    // the pointer (ApplyMagnification recomputes the offset from
    // the anchor).
    private void OnWheelHook(int screenX, int screenY, int delta)
    {
        try
        {
            if (_bridgePointer?.BridgeHwnd is not { } bridge ||
                bridge == IntPtr.Zero)
                return;
            var foreground = PointerPoll.ForegroundWindow;
            if (foreground == IntPtr.Zero ||
                PointerPoll.ProcessIdOf(foreground) !=
                    PointerPoll.CurrentProcessId ||
                !PointerPoll.IsWithin(_topHwnd,
                    PointerPoll.WindowUnderCursor()))
                return;
            if (!PointerPoll.TryClientPointAt(bridge, screenX, screenY,
                    out var px, out var py))
                return;
            if (!BridgeDocPoint(px, py, out var anchorDoc))
                return;
            if (CanvasDipRect() is not { } dip)
                return;
            _wheelAccum += delta;
            var steps = _wheelAccum / 120;
            if (steps == 0)
                return;
            _wheelAccum -= steps * 120;
            var current = (int)Math.Round(_magnification * 100);
            var index = Array.IndexOf(MagnificationLadder, current);
            if (index < 0)
            {
                // Off the ladder (not reachable through the menu
                // or the wheel, but snap to the nearest rung
                // rather than stall).
                index = 0;
                var best = double.MaxValue;
                for (var i = 0; i < MagnificationLadder.Length; i++)
                {
                    var d = Math.Abs(MagnificationLadder[i] - current);
                    if (d < best) { best = d; index = i; }
                }
            }
            var next = Math.Clamp(index + steps, 0,
                MagnificationLadder.Length - 1);
            if (next == index)
                return;
            var dipX = px / dip.Scale - dip.X;
            var dipY = py / dip.Scale - dip.Y;
            CanvasTipCursor.Log(
                $"wheel zoom {current}% -> {MagnificationLadder[next]}% " +
                $"at doc {anchorDoc.X:0},{anchorDoc.Y:0}");
            ApplyMagnification(MagnificationLadder[next] / 100.0,
                anchorDoc, dipX, dipY, dip.Scale);
        }
        catch
        {
            // The wheel must never take the page down.
        }
    }

    // The poll: read the pointer's global state and feed the same
    // pipeline the bridge subclass feeds. Gates, all required
    // before anything is fed: (1) this app is the foreground
    // process, so steering never happens while the user works in
    // another app; (2) the window physically under the pointer is
    // this document window (its bridge or a descendant), so a
    // window covering the canvas — another app, or this app's own
    // settings windows — blocks steering at the covered point;
    // (3) BridgeDocPoint accepts the point (inside the canvas,
    // outside the drawer overlays).
    private int _pollHousekeepingTicks;

    private void PollPointer()
    {
        try
        {
#if WINDOWS
            TryInstallCursorManager();
            TryInstallWheelHook();
            // Housekeeping at ~480 ms: MAUI also drives the
            // non-client pointer source for its own titlebar and
            // can overwrite the chrome's regions when other
            // windows open or close (the exterior keyboard window
            // does exactly this), with no activation change to
            // trigger the chrome's own re-assert. Re-asserting on
            // the poll's cadence — the same pattern the cursor
            // manager uses for the island cursor — keeps the
            // caption regions and the exterior drawer's geometry
            // correct against any clobber source.
            if (++_pollHousekeepingTicks >= 30)
            {
                _pollHousekeepingTicks = 0;
                _windowChrome?.RefreshRegions();
                if (_keyboardExterior)
                    SyncExteriorKeyboard();
            }
#endif
            if (_bridgePointer?.BridgeHwnd is not { } bridge ||
                bridge == IntPtr.Zero)
                return;
            var buttonDown = PointerPoll.LeftButtonDown;
            var foreground = PointerPoll.ForegroundWindow;
            var gated = foreground != IntPtr.Zero &&
                        PointerPoll.ProcessIdOf(foreground) ==
                        PointerPoll.CurrentProcessId &&
                        PointerPoll.IsWithin(_topHwnd,
                            PointerPoll.WindowUnderCursor());
            var over = false;
            var doc = default(SKPoint);
            var px = 0;
            var py = 0;
            var hasPoint =
                PointerPoll.TryClientPoint(bridge, out px, out py);
            if (hasPoint && gated)
                over = BridgeDocPoint(px, py, out doc);
            var pointerMoved = hasPoint &&
                (!_pollHasLast || px != _pollLastPx || py != _pollLastPy);
            if (hasPoint)
            {
                _pollLastPx = px;
                _pollLastPy = py;
                _pollHasLast = true;
            }

            // Batch 1: middle-button pan (see the header note).
            // Runs before the left-button feed; while a pan is in
            // progress the left feed is suspended for the tick, so
            // the drag can never also select, carry or draw.
            var midDown = PointerPoll.MiddleButtonDown;
            if (_panning && (!midDown || !gated))
            {
                _panning = false;
                CanvasTipCursor.Log(
                    $"pan ended: view={_viewOffsetX:0},{_viewOffsetY:0}");
            }
            if (_panning)
            {
                if (hasPoint && CanvasDipRect() is { } panDip)
                {
                    var newOx = _panStartOffsetX -
                        (px - _panStartPx) / panDip.Scale / _magnification;
                    var newOy = _panStartOffsetY -
                        (py - _panStartPy) / panDip.Scale / _magnification;
                    if (newOx != _viewOffsetX || newOy != _viewOffsetY)
                    {
                        _viewOffsetX = newOx;
                        _viewOffsetY = newOy;
                        InvalidateCanvas();
                        UpdateStatus();
                    }
                }
                _pollPrevButtonDown = buttonDown;
                _panPrevMidDown = midDown;
                return;
            }
            if (midDown && !_panPrevMidDown && gated && over &&
                _mouseDrag == MouseDrag.None && !_pressEpisode)
            {
                _panning = true;
                _panStartPx = px;
                _panStartPy = py;
                _panStartOffsetX = _viewOffsetX;
                _panStartOffsetY = _viewOffsetY;
                CanvasTipCursor.Log(
                    $"pan started at bridge {px},{py}: " +
                    $"view={_viewOffsetX:0},{_viewOffsetY:0}");
                _pollPrevButtonDown = buttonDown;
                _panPrevMidDown = midDown;
                return;
            }
            _panPrevMidDown = midDown;

            if (over)
            {
                if (!_pointerOverCanvas)
                {
                    _pointerOverCanvas = true;
                    InvalidateCanvas();
                }
                // Cursor application (pass 9): the CursorManager
                // owns the island's cursor slot; the poll is its
                // selection rule. Over the canvas the managed
                // cursor is the CROSSHAIR resource when the "Tip
                // crosshair" setting is on (the OS renders it over
                // the drawn brush tip) and the BLANK resource when
                // it is off (hide-and-draw, pass 8). The island
                // cursor is window-wide, so this canvas gate is
                // what scopes it — drawers, rulers, the titlebar
                // band and other windows keep the arrow (restored
                // in the off-canvas branch). Set on transitions;
                // RE-ASSERTED every 30 ticks in the sampler below:
                // an island-level event (the Save picker closing /
                // the magnification flyout) was measured in pass 8
                // resetting the island cursor mid-session, and a
                // transition-only application never restored it.
                if (_cursorManager is not null)
                {
                    _cursorManager.Set(
                        MarkerSettings.Current.ShowCrosshair
                            ? FmCursor.Crosshair
                            : FmCursor.Blank);
                }
                // The no-double rule (pass 9), recomputed every
                // tick: the OS crosshair marks the acting point
                // when the manager's cursor is the Crosshair and
                // the document cursor sits on the pointer's point
                // (within 2 screen px). Keyboard steering moves
                // the document cursor off the pointer — the flag
                // drops and the canvas draws its crosshair at the
                // document cursor instead (see DrawCanvas).
                var onPoint =
                    _cursorManager?.Current == FmCursor.Crosshair &&
                    Math.Abs(doc.X - _cursor.X) * _magnification <= 2 &&
                    Math.Abs(doc.Y - _cursor.Y) * _magnification <= 2;
                if (onPoint != _osCrosshairOnPoint)
                {
                    _osCrosshairOnPoint = onPoint;
                    InvalidateCanvas();
                }
                // Verification sampler (throttled, logs on change):
                // the in-process current-cursor handle while over
                // the canvas — the hide-and-draw regime reads a
                // non-arrow handle here; the arrow reads its
                // shared handle (0x10003 on the rig).
                if (++_cursorSampleTick % 30 == 0)
                {
                    _cursorManager?.Reassert();
                    var current = CanvasTipCursor.CurrentCursorHandle();
                    if (current != _lastSampledCursor)
                    {
                        _lastSampledCursor = current;
                        CanvasTipCursor.Log(
                            $"cursor sample over canvas: managed={_cursorManager?.Current} " +
                            $"current=0x{current.ToInt64():X} " +
                            $"arrow=0x{CanvasTipCursor.ArrowCursorHandle().ToInt64():X} " +
                            $"isArrow={current == CanvasTipCursor.ArrowCursorHandle()}");
                    }
                }
                if (!_pollSteerLogged)
                {
                    _pollSteerLogged = true;
                    CanvasTipCursor.Log(
                        $"poll steering live: cursor at doc {doc.X:0},{doc.Y:0}");
                }
                if (buttonDown && !_pollPrevButtonDown)
                {
                    if (!_pressEpisode)
                    {
                        _pressEpisode = true;
                        OnCanvasPress(doc);
                    }
                }
                else if (buttonDown && _pressEpisode && pointerMoved)
                {
                    OnCanvasMove(doc, true);
                }
                else if (!buttonDown && _pressEpisode && _pollPrevButtonDown)
                {
                    _pressEpisode = false;
                    OnCanvasRelease();
                }
                else if (!buttonDown && pointerMoved)
                {
                    OnCanvasMove(doc, false);
                }
            }
            else
            {
                if (_pointerOverCanvas)
                {
                    _pointerOverCanvas = false;
                    InvalidateCanvas();
                }
                if (_osCrosshairOnPoint)
                {
                    _osCrosshairOnPoint = false;
                    InvalidateCanvas();
                }
                // Off the canvas (or this window no longer in
                // front): the manager applies the explicit Arrow
                // so the arrow is present over drawers, rulers,
                // the titlebar band and everywhere else in this
                // window. (Pass 9 measurement: restoring null —
                // FmCursor.None — left the current cursor reading
                // hidden (0) for seconds over the header band and
                // flickering through stale handles after movement;
                // the framework's default substitution is not
                // prompt on this island.) The sampler below also
                // re-asserts the Arrow periodically, clearing a
                // managed cursor an island-level event re-applied
                // while off the canvas.
                _cursorManager?.Set(FmCursor.Arrow);
                // Sampler, off-canvas context: logs on change, so
                // the harness can read the arrow's return from the
                // log after parking over the title band/drawers.
                if (++_cursorSampleTick % 30 == 0)
                {
                    _cursorManager?.Reassert();
                    var current = CanvasTipCursor.CurrentCursorHandle();
                    if (current != _lastSampledCursor)
                    {
                        _lastSampledCursor = current;
                        CanvasTipCursor.Log(
                            $"cursor sample off canvas: managed={_cursorManager?.Current} " +
                            $"current=0x{current.ToInt64():X} " +
                            $"arrow=0x{CanvasTipCursor.ArrowCursorHandle().ToInt64():X} " +
                            $"isArrow={current == CanvasTipCursor.ArrowCursorHandle()}");
                    }
                }
                if (!buttonDown && _pressEpisode && _pollPrevButtonDown)
                {
                    _pressEpisode = false;
                    OnCanvasRelease();
                }
                else if (buttonDown && _pressEpisode && pointerMoved &&
                         _mouseDrag != MouseDrag.None &&
                         hasPoint &&
                         BridgeDocPointClamped(px, py, out var clamped))
                {
                    // A drag in progress that strays off the canvas
                    // keeps tracking, clamped to the document, the
                    // way mouse capture kept the bridge drag alive.
                    OnCanvasMove(clamped, true);
                }
            }
            _pollPrevButtonDown = buttonDown;
        }
        catch
        {
            // The poll must never take the page down.
        }
    }

    // BridgeDocPoint without the bounds/drawer rejection: the
    // point is converted and clamped to the document (the same
    // clamping the keyboard cursor uses). For drags in progress.
    private bool BridgeDocPointClamped(int px, int py, out SKPoint doc)
    {
        doc = default;
        var dip = CanvasDipRect();
        if (dip is null)
            return false;
        var (canvasX, canvasY, _, _, scale) = dip.Value;
        var relX = px / scale - canvasX;
        var relY = py / scale - canvasY;
        doc = DocPointFromDip(relX, relY);
        return true;
    }
#endif

    // Convert bridge-client physical pixels to a document point.
    // False when the point is outside the canvas or inside one of
    // the drawer overlays (the drawers float over the canvas'
    // edges, and their hits belong to them, not the paper).
    private bool BridgeDocPoint(int px, int py, out SKPoint doc)
    {
        doc = default;
        if (_bridgePointer is null)
            return false;
        var dip = CanvasDipRect();
        if (dip is null)
            return false;
        var (canvasX, canvasY, canvasW, canvasH, scale) = dip.Value;
        // CanvasDipRect's origin comes from TransformToVisual(null):
        // coordinates relative to the XAML root, whose origin IS
        // the bridge's client top-left. The bridge px are therefore
        // already in the same frame — no window-frame offset is
        // added (an earlier version added it and every doc point
        // landed 8 px right of the pointer; the file diffs caught
        // it).
        var winX = px / scale;
        var winY = py / scale;
        foreach (var drawer in new VisualElement[]
                 { InkTrayDrawer, LayersDrawer, KeyboardDrawer, MagnificationMenu })
        {
            // A closed drawer is not hit territory. Its native
            // element can keep a stale full-size rect after the
            // close animation (the Keyboard Panel's 196 px band at
            // the canvas' bottom did exactly that, deadening real
            // canvas points for the mouse until this check).
            if (!drawer.IsVisible)
                continue;
            if (drawer.Handler?.PlatformView is not Microsoft.UI.Xaml.FrameworkElement native ||
                native.XamlRoot is null)
                continue;
            var origin = native.TransformToVisual(null)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            if (winX >= origin.X && winX <= origin.X + native.ActualWidth &&
                winY >= origin.Y && winY <= origin.Y + native.ActualHeight)
                return false;
        }
        var relX = winX - canvasX;
        var relY = winY - canvasY;
        if (relX < 0 || relY < 0 || relX > canvasW || relY > canvasH)
            return false;
        doc = DocPointFromDip(relX, relY);
        return true;
    }

    private void OnBridgeMoved(int px, int py, bool leftDown)
    {
        if (!BridgeDocPoint(px, py, out var doc))
        {
            if (_pointerOverCanvas)
            {
                _pointerOverCanvas = false;
                InvalidateCanvas();
            }
            return;
        }
        _pointerOverCanvas = true;
        OnCanvasMove(doc, leftDown);
    }

    private void OnBridgePressed(int px, int py)
    {
        if (!BridgeDocPoint(px, py, out var doc))
            return;
        _pointerOverCanvas = true;
        // Shared with the poll channel: a press already in its
        // episode (the poll saw this button-down first) is not
        // fired twice.
        if (_pressEpisode)
            return;
        _pressEpisode = true;
        OnCanvasPress(doc);
    }

    private void OnBridgeLeft()
    {
        // Leaving the bridge clears the hover state only. A drag in
        // progress is NOT ended here: the bridge holds mouse capture
        // from button-down, so the button-up still arrives and ends
        // the drag there (FM completes drags on mouseUp).
        if (_pointerOverCanvas)
        {
            _pointerOverCanvas = false;
            InvalidateCanvas();
        }
    }

#if WINDOWS
    // ---------- pointer self-test (diagnostic) ----------
    // External synthetic mouse input from the test harness'
    // scheduled-task context never reaches this WinUI island —
    // measured on the rig: the same SendInput drives Notepad
    // instantly, this app processes none of it within 240 s, and
    // physical mouse input works throughout. Launched with
    // --pointer-selftest, the app therefore injects the mouse
    // scenario from its OWN process: genuine SendInput /
    // keybd_event input through the OS input stream, which the
    // window receives as real WM_MOUSEMOVE / WM_LBUTTONDOWN /
    // key messages. Stages are logged (source=SelfTest) to the
    // diagnostic log and the scenario's saves land in %TEMP% for
    // the harness to diff.
    private static void SelfTestLog(string message)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(),
                "FloatingMarkerWindows-keylog.txt");
            File.AppendAllText(path,
                $"{DateTimeOffset.Now:O} source=SelfTest {message}\n");
        }
        catch
        {
            // Diagnostic only.
        }
    }

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SendInput")]
    private static extern uint StSendInput(uint n, StInput[] inputs, int size);

    [DllImport("user32.dll", EntryPoint = "GetSystemMetrics")]
    private static extern int StGetSystemMetrics(int index);

    [DllImport("user32.dll", EntryPoint = "keybd_event")]
    private static extern void StKeybdEvent(byte vk, byte scan, uint flags, UIntPtr extra);

    [DllImport("user32.dll", EntryPoint = "ClientToScreen")]
    private static extern bool StClientToScreen(IntPtr hwnd, ref StPoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct StPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StInput
    {
        public uint Type;
        public StMouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StMouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    private static Windows.UI.Input.Preview.Injection.InputInjector? _injector;
    private static bool _injectorTried;

    // Mouse injection goes through WinRT's InputInjector, the
    // supported injection channel for this input stack: SendInput
    // moves the cursor position on this rig but generates no mouse
    // messages for a WinUI island (measured from both the harness
    // and this process), while the injector's input is delivered
    // as pointer input. SendInput remains as the fallback if the
    // injector cannot be created.
    private static void StSendMouse(int screenX, int screenY, uint flags)
    {
        if (!_injectorTried)
        {
            _injectorTried = true;
            try
            {
                _injector = Windows.UI.Input.Preview.Injection.InputInjector.TryCreate();
                SelfTestLog($"InputInjector created: {_injector is not null}");
            }
            catch (Exception ex)
            {
                SelfTestLog($"InputInjector failed: {ex.GetType().Name}: {ex.Message}");
                _injector = null;
            }
        }
        var vx = StGetSystemMetrics(76);
        var vy = StGetSystemMetrics(77);
        var vw = StGetSystemMetrics(78);
        var vh = StGetSystemMetrics(79);
        var normX = (int)((screenX - vx) * 65535.0 / (vw - 1));
        var normY = (int)((screenY - vy) * 65535.0 / (vh - 1));
        if (_injector is not null)
        {
            var options = Windows.UI.Input.Preview.Injection.InjectedInputMouseOptions.None;
            if ((flags & 0x0001) != 0)
                options |= Windows.UI.Input.Preview.Injection.InjectedInputMouseOptions.Move;
            if ((flags & 0x0002) != 0)
                options |= Windows.UI.Input.Preview.Injection.InjectedInputMouseOptions.LeftDown;
            if ((flags & 0x0004) != 0)
                options |= Windows.UI.Input.Preview.Injection.InjectedInputMouseOptions.LeftUp;
            options |= Windows.UI.Input.Preview.Injection.InjectedInputMouseOptions.Absolute;
            var info = new Windows.UI.Input.Preview.Injection.InjectedInputMouseInfo
            {
                DeltaX = normX,
                DeltaY = normY,
                MouseOptions = options,
            };
            _injector.InjectMouseInput(new[]
            {
                info,
            });
            return;
        }
        var inputs = new[]
        {
            new StInput
            {
                Type = 0,
                Mouse = new StMouseInput
                {
                    Dx = normX,
                    Dy = normY,
                    Flags = flags | 0x8000 | 0x4000, // ABSOLUTE | VIRTUALDESK
                },
            },
        };
        StSendInput(1, inputs, Marshal.SizeOf<StInput>());
    }

    private (int X, int Y)? CanvasScreenOriginPx()
    {
        var dip = CanvasDipRect();
        if (dip is null || _bridgePointer?.BridgeHwnd is not { } bridge ||
            bridge == IntPtr.Zero)
            return null;
        var point = new StPoint
        {
            X = (int)Math.Round(dip.Value.X * dip.Value.Scale),
            Y = (int)Math.Round(dip.Value.Y * dip.Value.Scale),
        };
        return StClientToScreen(bridge, ref point) ? (point.X, point.Y) : null;
    }

    private async Task RunPointerSelfTest()
    {
        const byte vkA = 0x41, vkD = 0x44, vkF = 0x46, vkG = 0x47, vk6 = 0x36;
        const byte vkEnter = 0x0D, vkEsc = 0x1B;
        const byte vkSemi = 0xBA, vkLBracket = 0xDB, vkRBracket = 0xDD, vkQuote = 0xDE;
        const byte vkShift = 0x10, vkAlt = 0x12;
        try
        {
            // The harness needs time to find the window and position
            // it before the first injected move is measured against
            // the canvas' screen origin.
            await Task.Delay(12000);
            TryInstallBridgePointer();
            if (CanvasScreenOriginPx() is not { } origin)
            {
                SelfTestLog("ABORT: no canvas screen origin (bridge missing)");
                return;
            }
            var (ox, oy) = origin;
            SelfTestLog($"begin origin={ox},{oy} status={StatusLabel.Text}");

            (int X, int Y) ScreenFor(double docX, double docY) =>
                (ox + (int)Math.Round(docX * _magnification),
                 oy + (int)Math.Round(docY * _magnification));
            var cur = ScreenFor(300, 220);

            async Task MoveDoc(double docX, double docY, int steps = 8)
            {
                var target = ScreenFor(docX, docY);
                for (var i = 1; i <= steps; i++)
                {
                    var x = cur.X + (target.X - cur.X) * i / steps;
                    var y = cur.Y + (target.Y - cur.Y) * i / steps;
                    StSendMouse(x, y, 0x0001); // MOVE
                    await Task.Delay(55);
                }
                cur = target;
                await Task.Delay(220);
            }
            async Task Key(byte vk, byte modifier = 0)
            {
                if (modifier != 0)
                {
                    StKeybdEvent(modifier, 0, 0, UIntPtr.Zero);
                    await Task.Delay(80);
                }
                StKeybdEvent(vk, 0, 0, UIntPtr.Zero);
                await Task.Delay(90);
                StKeybdEvent(vk, 0, 0x0002, UIntPtr.Zero);
                if (modifier != 0)
                {
                    await Task.Delay(60);
                    StKeybdEvent(modifier, 0, 0x0002, UIntPtr.Zero);
                }
                await Task.Delay(300);
            }
            async Task Click()
            {
                StSendMouse(cur.X, cur.Y, 0x0002); // LEFTDOWN
                await Task.Delay(160);
                StSendMouse(cur.X, cur.Y, 0x0004); // LEFTUP
                await Task.Delay(500);
            }
            void Save(string name)
            {
                var path = Path.Combine(Path.GetTempPath(), name);
                FmkrFile.Save(_document, path,
                    DrawingSettings.Current.DocumentBackground);
                SelfTestLog($"saved {name} status={StatusLabel.Text}");
            }
            async Task Deposit(double docX, double docY, byte vk)
            {
                await MoveDoc(docX, docY);
                await Key(vk);
            }

            // Tip keys with no selection (azimuth/scale on the tip).
            for (var i = 0; i < 4; i++)
                await Key(vkRBracket);
            SelfTestLog($"after ]x4 status={StatusLabel.Text}");
            await Key(vkQuote);
            SelfTestLog($"after ' status={StatusLabel.Text}");
            await MoveDoc(500, 150);
            SelfTestLog($"stage: tipset status={StatusLabel.Text}");
            await Task.Delay(9000); // harness captures the live cursor
            await Key(vkSemi);
            SelfTestLog($"after ; status={StatusLabel.Text}");

            // Two strokes drawn by mouse steering + key deposits.
            await Deposit(200, 180, vkF);
            await Deposit(320, 180, vkF);
            await Deposit(320, 260, vkG);
            await Deposit(240, 260, vkD);
            await Key(vkA);
            SelfTestLog($"after stroke 1 status={StatusLabel.Text}");
            await Deposit(450, 180, vkF);
            await Deposit(560, 240, vkF);
            await Deposit(470, 300, vkG);
            await Key(vkA);
            SelfTestLog($"stage: drawn status={StatusLabel.Text}");
            await Task.Delay(9000); // harness screenshot

            // Click-select, then Return shows the control points.
            await MoveDoc(320, 180);
            await Click();
            SelfTestLog($"after click-select status={StatusLabel.Text}");
            await Key(vkEnter);
            SelfTestLog($"stage: points status={StatusLabel.Text}");
            await Task.Delay(9000); // harness screenshot
            await Key(vkEsc);
            await Key(vkEsc);
            SelfTestLog($"after escapes status={StatusLabel.Text}");

            // Rectangle-select drag across both strokes.
            await MoveDoc(150, 130);
            StSendMouse(cur.X, cur.Y, 0x0002);
            await Task.Delay(200);
            var dragSteps = 12;
            var dragFrom = cur;
            var dragTo = ScreenFor(620, 340);
            for (var i = 1; i <= dragSteps; i++)
            {
                var x = dragFrom.X + (dragTo.X - dragFrom.X) * i / dragSteps;
                var y = dragFrom.Y + (dragTo.Y - dragFrom.Y) * i / dragSteps;
                StSendMouse(x, y, 0x0001);
                await Task.Delay(70);
            }
            cur = dragTo;
            await Task.Delay(300);
            StSendMouse(cur.X, cur.Y, 0x0004);
            await Task.Delay(600);
            SelfTestLog($"stage: selection status={StatusLabel.Text}");
            await Task.Delay(9000); // harness screenshot

            // Transforms, proven by file diffs in the harness.
            Save("fm-selftest-1.fmkr");
            await Key(vkQuote);            // rotate +5
            Save("fm-selftest-2.fmkr");
            await Key(vkRBracket);         // scale x1.1
            Save("fm-selftest-3.fmkr");
            await Key(vkQuote, vkShift);   // rotate +15 (upper tier)
            Save("fm-selftest-4.fmkr");

            // Tip keys again (no selection), incl. the Alt tier.
            await Key(vkEsc);
            await Key(vkQuote);
            SelfTestLog($"tip ' status={StatusLabel.Text}");
            await Key(vkSemi);
            SelfTestLog($"tip ; status={StatusLabel.Text}");
            await Key(vkSemi, vkAlt);
            SelfTestLog($"tip Alt+; status={StatusLabel.Text}");
            await Key(vkRBracket);
            SelfTestLog($"tip ] status={StatusLabel.Text}");

            // Arc by three points, mouse-steered.
            await Deposit(150, 360, vk6);
            await Deposit(230, 320, vk6);
            await Deposit(310, 360, vk6);
            await Key(vkA);
            SelfTestLog($"after arc status={StatusLabel.Text}");
            Save("fm-selftest-arc.fmkr");
            SelfTestLog("done");
        }
        catch (Exception ex)
        {
            SelfTestLog($"EXCEPTION {ex.GetType().Name}: {ex.Message}");
        }
    }
#endif

    private void OnCanvasPress(SKPoint doc)
    {
        _cursor = doc;
        _mouseLastDoc = doc;
        _mouseDragMoved = false;
        _mouseDrag = MouseDrag.None;
        // A press concludes a rectangle left open by the C key.
        if (_rectActive)
            EndRectSelect();
        if (_livePoints.Count > 0)
        {
            // While drawing, FM's mouseDown goes nowhere: the keys
            // deposit and the mouse only steers.
            InvalidateCanvas();
            UpdateStatus();
            return;
        }
        if (_mode == EditMode.Carrying)
        {
            // FM: a mouseDown while carting sets the cart down.
            EndCarry();
            UpdateStatus();
            return;
        }
        if (_mode == EditMode.PointEditing)
        {
            // Point editing is keyboard work; a press leaves it (the
            // selection stays) and is otherwise inert.
            ExitPointEditing();
            UpdateStatus();
            return;
        }
        var hit = HitTestStroke(doc);
        if (_physicalShiftDown)
        {
            // Shift+click toggles membership (PaperLayer.mouseDown);
            // Tab fabricates exactly this gesture in FM. No drag
            // follows a toggle.
            if (hit is { } toggled)
            {
                var members = SelectionInOrder();
                if (_selection.Contains(toggled))
                    members.Remove(toggled);
                else
                    members.Add(toggled);
                SetSelection(members,
                    members.Contains(toggled) ? toggled : null);
                if (_selection.Count > 0)
                    _mode = EditMode.Selected;
            }
            InvalidateCanvas();
            UpdateStatus();
            return;
        }
        if (hit is { } hitStroke)
        {
            // Plain click: an unselected stroke becomes the
            // selection; a selected one keeps the set. Either way the
            // press arms a drag of the whole selection (FM drags the
            // selected objects from mouseDown).
            if (!_selection.Contains(hitStroke))
                SetSelection(new List<(int, int)> { hitStroke });
            _mode = EditMode.Selected;
            _mouseDrag = MouseDrag.MoveSelection;
        }
        else
        {
            // Empty canvas: arm the rectangle. The selection is not
            // cleared yet — a press released without a drag clears
            // it (FM clears on mouseDown; deferring the clear to the
            // release is what lets one press become a rectangle).
            _selectionBeforeRect = SelectionInOrder();
            _rectA = doc;
            _rectB = doc;
            _rectActive = true;
            _mouseDrag = MouseDrag.Rectangle;
        }
        InvalidateCanvas();
        UpdateStatus();
    }

    private void OnCanvasMove(SKPoint doc, bool inContact)
    {
        // Steering: the cursor is wherever the mouse last was (the
        // keyboard moves the same cursor; last-moved input wins).
        _cursor = doc;
        _pointerDoc = doc;
#if WINDOWS
        _osCrosshairOnPoint = _pointerOverCanvas &&
            _cursorManager?.Current == FmCursor.Crosshair;
#endif
        if (_mouseDrag == MouseDrag.MoveSelection && inContact)
        {
            var dx = doc.X - _mouseLastDoc.X;
            var dy = doc.Y - _mouseLastDoc.Y;
            if (dx != 0 || dy != 0)
            {
                if (!_mouseDragMoved)
                {
                    // One undo step for the whole drag (FM registers
                    // a single "Drag/Cart Objects" undo at mouseUp).
                    _document.PushUndoSnapshot();
                    _editUndoTag = null;
                    _mouseDragMoved = true;
                }
                TranslateSelection(dx, dy);
                InvalidateCanvas();
            }
        }
        else if (_rectActive)
        {
            _rectB = doc;
            if (Math.Abs(doc.X - _rectA.X) + Math.Abs(doc.Y - _rectA.Y) > 3)
                _mouseDragMoved = true;
            UpdateRectSelection();
        }
        _mouseLastDoc = doc;
        InvalidateCanvas();
        UpdateStatus();
    }

    private void OnCanvasRelease()
    {
        if (_mouseDrag == MouseDrag.MoveSelection)
        {
            if (_mouseDragMoved)
                _document.NotifyChanged();
        }
        else if (_mouseDrag == MouseDrag.Rectangle)
        {
            if (_mouseDragMoved)
                EndRectSelect();
            else
            {
                // A plain click on empty canvas clears the selection
                // (PaperLayer.mouseDown's empty-hit path).
                _rectActive = false;
                _selectionBeforeRect = null;
                ResetEditState();
            }
        }
        _mouseDrag = MouseDrag.None;
        _mouseDragMoved = false;
        InvalidateCanvas();
        UpdateStatus();
    }

    // ---------- drawing (fourth pass) ----------

    // ---------- sequence families (pass 12) ----------
    // The keyboard setup is organised as sequence FAMILIES over
    // one dispatch — the user's model (2026-11-30): FM is "a
    // drawing machine environment where there is no thinking
    // about the program's own workings for drawings", and the
    // FMStrokePath can be entered by any point type. The PATH
    // family is the FMStroke point keys (IsPathKey): every one
    // of them can start the one live path and every one
    // contributes to it, point types mixing freely — arc to
    // straight line and back inside a single stroke. The SHAPE
    // family is the multistate entities (U/Y/J): each has its
    // own individual sequence and they do not flow into each
    // other. A Shape key pressed during a Path sequence just
    // stops the Path and begins the Shape — FM's entity key
    // handlers call escapeCurrentActivityKeyPress() first, and
    // escape DISCARDS the in-progress path, never deposits it
    // (LineWorkInteractionEntity.swift: the entity handlers at
    // 2540ff, escapeCurrentActivityKeyPress at 1749). A Path key
    // pressed during a Shape sequence escapes the Shape and
    // deposits its point (FM's point-key handlers do the same,
    // e.g. bSplineKeyPress at 1387). In both families the End
    // key (A) finalizes and Q cancels. Future families (Nozzle,
    // vector-painting incl. Grid Paint Labs functionality,
    // Particle Systems) slot in as a new SequenceFamily case
    // with their own key set and sequence state; families draw
    // on the app's shared resources (grid, layers, ink,
    // snapping), never private copies.
    private enum SequenceFamily { None, Path, Shape }

    private SequenceFamily ActiveFamily =>
        _shapeKind != ShapeKind.None ? SequenceFamily.Shape :
        _livePoints.Count > 0 || _arcStage != ArcStage.None
            ? SequenceFamily.Path
            : SequenceFamily.None;

    // The KEYMAP: this table is the port's keyboardMappings —
    // the single place that says what a key MEANS. FM dispatches
    // through its keyboardMappingsDescriptions.plist (by Mac
    // keycode, InputInteractionManager.selectorFromKeyEventString)
    // and NibGlider through its keymap; here the drawing dispatch
    // and the family classification below consume this table and
    // nothing else, so a future selectable-layout feature (FM
    // will have several layouts for different purposes) swaps
    // this table — one layout = one table — instead of touching
    // the dispatch. PointKind/BowFacingA apply to PathPoint
    // bindings; Shape to Shape bindings; PaletteSegment to
    // Palette bindings.
    private enum KeyRole
    {
        PathPoint, Arc, Shape, End, Complete, Stamp, Cancel,
        ErasePoint, UndoOrErase, Redo, Palette,
        TipShape, WidthNudge, Compass,
    }

    private readonly record struct KeyBinding(
        KeyRole Role,
        DocPointKind PointKind = DocPointKind.BSpline,
        bool BowFacingA = true,
        ShapeKind Shape = ShapeKind.None,
        int PaletteSegment = -1,
        BrushTipKind Tip = BrushTipKind.Rectangle,
        double Amount = 0);

    private static readonly IReadOnlyDictionary<string, KeyBinding> KeyMap =
        new Dictionary<string, KeyBinding>
        {
            // Path family: FMStroke point deposits.
            ["F"] = new(KeyRole.PathPoint, DocPointKind.BSpline),
            ["S"] = new(KeyRole.PathPoint, DocPointKind.BSpline),
            ["D"] = new(KeyRole.PathPoint, DocPointKind.RoundedCorner),
            ["G"] = new(KeyRole.PathPoint, DocPointKind.HardCorner),
            ["E"] = new(KeyRole.PathPoint, DocPointKind.RoundedCornerBowedLine, BowFacingA: true),
            ["C"] = new(KeyRole.PathPoint, DocPointKind.RoundedCornerBowedLine, BowFacingA: false),
            ["T"] = new(KeyRole.PathPoint, DocPointKind.HardCornerBowedLine, BowFacingA: true),
            ["B"] = new(KeyRole.PathPoint, DocPointKind.HardCornerBowedLine, BowFacingA: false),
            ["6"] = new(KeyRole.Arc),
            // Shape family: the multistate entities.
            ["U"] = new(KeyRole.Shape, Shape: ShapeKind.RectByTwoLines),
            ["Y"] = new(KeyRole.Shape, Shape: ShapeKind.EllipseByTwoAxes),
            ["J"] = new(KeyRole.Shape, Shape: ShapeKind.ShapeInQuad),
            // The families' closing keys and Path auxiliaries.
            ["A"] = new(KeyRole.End),
            ["R"] = new(KeyRole.Complete),
            ["W"] = new(KeyRole.Stamp),
            ["Q"] = new(KeyRole.Cancel),
            ["Escape"] = new(KeyRole.Cancel),
            ["Backspace"] = new(KeyRole.ErasePoint),
            ["Z"] = new(KeyRole.UndoOrErase),
            ["X"] = new(KeyRole.Redo),
            // Number-row palette segments, by the palette's own
            // segment labels (~,1..9,0). Digit 6 is NOT here: it
            // is the Arc binding above (pass 12 — see the header
            // comment for the FM keycode archaeology and the
            // user's direction).
            ["`"] = new(KeyRole.Palette, PaletteSegment: 0),
            ["1"] = new(KeyRole.Palette, PaletteSegment: 1),
            ["2"] = new(KeyRole.Palette, PaletteSegment: 2),
            ["3"] = new(KeyRole.Palette, PaletteSegment: 3),
            ["4"] = new(KeyRole.Palette, PaletteSegment: 4),
            ["5"] = new(KeyRole.Palette, PaletteSegment: 5),
            ["7"] = new(KeyRole.Palette, PaletteSegment: 7),
            ["8"] = new(KeyRole.Palette, PaletteSegment: 8),
            ["9"] = new(KeyRole.Palette, PaletteSegment: 9),
            ["0"] = new(KeyRole.Palette, PaletteSegment: 10),
            // Brush tip keys (pass 12 item g; FM InputInteraction-
            // Manager.swift:1238-1262, plist keycodes 34/31/35).
            // Shift+P upgrades to UniformPath and Alt+P is FM's
            // thin-line-work variant; both are resolved in the
            // TipShape branch of HandleKeyClick.
            ["I"] = new(KeyRole.TipShape, Tip: BrushTipKind.Ellipse),
            ["O"] = new(KeyRole.TipShape, Tip: BrushTipKind.Rectangle),
            ["P"] = new(KeyRole.TipShape, Tip: BrushTipKind.Uniform),
            // Width nudge (FM keycodes 24/27): FM nudges
            // bezierPathStrokeWidth by 0.5 — NOT a palette step,
            // despite the plist entry names.
            ["="] = new(KeyRole.WidthNudge, Amount: 0.5),
            ["-"] = new(KeyRole.WidthNudge, Amount: -0.5),
            // Keypad compass (FM keycodes 83-92): absolute brush
            // angles on the keypad's spatial layout. NumPad5 and
            // NumPad0 are unbound in FM.
            ["NumPad7"] = new(KeyRole.Compass, Amount: 135),
            ["NumPad8"] = new(KeyRole.Compass, Amount: 90),
            ["NumPad9"] = new(KeyRole.Compass, Amount: 45),
            ["NumPad4"] = new(KeyRole.Compass, Amount: 180),
            ["NumPad6"] = new(KeyRole.Compass, Amount: 0),
            ["NumPad1"] = new(KeyRole.Compass, Amount: 225),
            ["NumPad2"] = new(KeyRole.Compass, Amount: 270),
            ["NumPad3"] = new(KeyRole.Compass, Amount: 315),
        };

    private static KeyBinding? BindingFor(string identity) =>
        KeyMap.TryGetValue(identity, out var binding) ? binding : null;

    // The Path family's keys: the point deposits and the arc.
    private static bool IsPathKey(string identity) =>
        BindingFor(identity)?.Role is KeyRole.PathPoint or KeyRole.Arc;

    private static bool IsShapeKey(string identity, out ShapeKind kind)
    {
        var binding = BindingFor(identity);
        kind = binding?.Shape ?? ShapeKind.None;
        return binding?.Role == KeyRole.Shape;
    }

    // FM's drawing keys, per the Keyboard Panel definitions. Returns
    // true when the key was a drawing key. See the mapping table at
    // the top of this file.
    private bool TryDrawingKey(string identity)
    {
        var binding = BindingFor(identity);
        // A Shape key stops whatever sequence is running — a
        // live Path (discarded, FM's escape) or another Shape
        // (reset) — and begins/advances its own sequence.
        // ShapeKeyPress owns those transitions.
        if (binding?.Role == KeyRole.Shape)
        {
            ShapeKeyPress(binding.Value.Shape);
            return true;
        }
        // Inside a Shape sequence: End finalizes (deposit from
        // the final state, escape before it — FM's
        // DrawingEntity.end()), Q/Escape cancels, and a Path key
        // escapes the Shape and deposits its point. Every other
        // key leaves the sequence untouched and falls through to
        // the caller's remaining branches (steering, drawers) —
        // a sequence is steered by the cursor, so movement keys
        // must never disturb it.
        if (ActiveFamily == SequenceFamily.Shape)
        {
            switch (binding?.Role)
            {
                case KeyRole.End: EndShape(); return true;
                case KeyRole.Cancel: CancelShape(); return true;
                case KeyRole.PathPoint: case KeyRole.Arc:
                    CancelShape();
                    break;
                default: return false;
            }
        }
        switch (binding?.Role)
        {
            case KeyRole.PathPoint:
                DepositPoint(binding!.Value.PointKind,
                    binding.Value.PointKind is DocPointKind.RoundedCornerBowedLine
                        or DocPointKind.HardCornerBowedLine
                        ? CurrentBow(binding.Value.BowFacingA)
                        : null);
                return true;
            case KeyRole.Arc: ArcKeyPress(); return true;
            case KeyRole.End: FinishStroke(closed: false); return true;
            case KeyRole.Complete: FinishStroke(closed: true); return true;
            case KeyRole.Stamp: StampStroke(); return true;
            case KeyRole.Cancel: CancelLiveStroke(); return true;
            case KeyRole.ErasePoint: EraseLastLivePoint(); return true;
            case KeyRole.UndoOrErase:
                // While drawing, Z erases the last live point (FM's
                // Erase Last Live Point); otherwise it is Undo, as the
                // Keyboard Panel's Z key is captioned.
                if (_livePoints.Count > 0) EraseLastLivePoint();
                else { _document.Undo(); ResetEditState(); }
                return true;
            case KeyRole.Redo: _document.Redo(); ResetEditState(); return true;
            default: return false;
        }
    }

    // ---------- shape tools (batch 2) ----------

    // One press of a shape tool's key (FM's entity keyPress
    // handlers): from idle it starts the entity with the cursor as
    // the first authored point; each further press fixes the
    // trailing point at the cursor; the press that would fix the
    // last point deposits instead. Pressing a DIFFERENT tool's key
    // escapes the current entity and starts the new one (FM's
    // rule — the entity handlers escape when the current entity
    // is a different one); starting a shape while a Path sequence
    // is live stops the Path: CancelLiveStroke discards ALL its
    // points including an open arc's (FM's escapeCurrentActivity
    // on entering multistate).
    private void ShapeKeyPress(ShapeKind kind)
    {
        if (_mode == EditMode.Selected)
            ResetEditState();
        if (_shapeKind != kind)
        {
            CancelShape();
            CancelLiveStroke();
            _shapeKind = kind;
            _shapePoints.Clear();
        }
        if (_shapePoints.Count >= ShapePressesNeeded(kind) - 1)
        {
            _shapePoints.Add(_cursor);
            DepositShape();
            return;
        }
        _shapePoints.Add(_cursor);
        InvalidateCanvas();
        UpdateStatus();
    }

    // FM's DrawingEntity.end() (the End key, A): at the workflow's
    // final state it deposits with the trailing point where the
    // cursor stands; before it, it escapes.
    private void EndShape()
    {
        if (_shapePoints.Count >= ShapePressesNeeded(_shapeKind) - 1)
        {
            _shapePoints.Add(_cursor);
            DepositShape();
        }
        else
        {
            CancelShape();
        }
    }

    private void CancelShape()
    {
        if (_shapeKind == ShapeKind.None)
            return;
        _shapeKind = ShapeKind.None;
        _shapePoints.Clear();
        InvalidateCanvas();
        UpdateStatus();
    }

    // Build the shape's geometry from the authored points (fixed
    // points + the cursor, already appended by the caller) and
    // commit it as an ordinary closed stroke with the current tip
    // settings, carrying the shape-key record. Degenerate
    // geometry (FM's quad solve divides by zero here) deposits
    // nothing.
    private void DepositShape()
    {
        var kind = _shapeKind;
        var authored = _shapePoints.Select(p => new Vec2(p.X, p.Y)).ToList();
        List<Vec2> geometry;
        string slotShape;
        switch (kind)
        {
            case ShapeKind.RectByTwoLines:
                geometry = Shapes.RectangleByTwoLines(authored[0], authored[1], authored[2]).ToList();
                slotShape = "rectangle";
                break;
            case ShapeKind.EllipseByTwoAxes:
                geometry = Shapes.EllipseByTwoAxes(authored[0], authored[1], authored[2]);
                slotShape = "ellipse";
                break;
            case ShapeKind.ShapeInQuad:
                geometry = Shapes.ShapeInQuadEllipse(authored[0], authored[1], authored[2], authored[3]);
                slotShape = "ellipse";
                break;
            default:
                CancelShape();
                return;
        }
        _shapeKind = ShapeKind.None;
        _shapePoints.Clear();
        if (geometry.Count < 2)
        {
            InvalidateCanvas();
            UpdateStatus();
            return;
        }
        var ms = MarkerSettings.Current;
        var ds = DrawingSettings.Current;
        var stroke = new DocStroke
        {
            Ink = ms.SnapshotInk(),
            Tip = ms.BrushTip,
            Closed = true,
            ShapeKeyName = slotShape,
            ShapeTool = kind switch
            {
                ShapeKind.RectByTwoLines => "rectByTwoLines",
                ShapeKind.EllipseByTwoAxes => "ellipseByTwoAxes",
                ShapeKind.ShapeInQuad => "shapeInQuad",
                _ => null,
            },
        };
        stroke.ShapeModePoints.AddRange(authored);
        foreach (var point in geometry)
        {
            stroke.Points.Add(new DocPoint
            {
                X = point.X,
                Y = point.Y,
                Kind = DocPointKind.HardCorner,
                AzimuthRad = ms.AzimuthDegrees * Math.PI / 180.0,
                BrushWidth = ms.BrushWidth,
                BrushHeight = ms.TipHeight,
                CornerRoundingType = ds.CornerRoundingType,
                RoundedCornerSegmentLength = ds.CornerLength,
            });
        }
        // CommitStroke fires Changed: redraw + status refresh.
        _document.CommitStroke(stroke);
        InvalidateCanvas();
        UpdateStatus();
    }

    // The shape in progress, for the preview and the status
    // readout: authored points with the cursor appended as the
    // trailing point, and the geometry they currently build (null
    // until enough points exist — FM previews the bare lines
    // until then too).
    private List<Vec2>? ShapeGeometrySoFar()
    {
        if (_shapeKind == ShapeKind.None)
            return null;
        var pts = _shapePoints.Select(p => new Vec2(p.X, p.Y)).ToList();
        pts.Add(new Vec2(_cursor.X, _cursor.Y));
        try
        {
            return _shapeKind switch
            {
                ShapeKind.RectByTwoLines when pts.Count >= 3 =>
                    Shapes.RectangleByTwoLines(pts[0], pts[1], pts[2]).ToList(),
                ShapeKind.EllipseByTwoAxes when pts.Count >= 3 =>
                    Shapes.EllipseByTwoAxes(pts[0], pts[1], pts[2]),
                ShapeKind.ShapeInQuad when pts.Count >= 4 =>
                    Shapes.ShapeInQuadEllipse(pts[0], pts[1], pts[2], pts[3]),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    private void DrawShapePreview(SKCanvas canvas)
    {
        // FM's underlay: the authored lines through the fixed
        // points and the trailing point at the cursor.
        using var underlay = new SKPaint
        {
            Color = new SKColor(90, 90, 90), IsStroke = true,
            StrokeWidth = 1.2f / (float)_magnification, IsAntialias = true,
        };
        using var underlayPath = new SKPath();
        var first = true;
        foreach (var p in _shapePoints)
        {
            if (first) { underlayPath.MoveTo(p); first = false; }
            else underlayPath.LineTo(p);
        }
        if (first) underlayPath.MoveTo(_cursor);
        else underlayPath.LineTo(_cursor);
        canvas.DrawPath(underlayPath, underlay);
        // The shape the current points build, in the ink colour.
        var geometry = ShapeGeometrySoFar();
        if (geometry is { Count: >= 2 })
        {
            var ms = MarkerSettings.Current;
            using var shapePaint = new SKPaint
            {
                Color = FmkrFile.ToSk(ms.InkColor), IsStroke = true,
                StrokeWidth = 1.6f / (float)_magnification, IsAntialias = true,
            };
            using var shapePath = new SKPath();
            for (var i = 0; i < geometry.Count; i++)
            {
                var p = new SKPoint((float)geometry[i].X, (float)geometry[i].Y);
                if (i == 0) shapePath.MoveTo(p);
                else shapePath.LineTo(p);
            }
            shapePath.Close();
            canvas.DrawPath(shapePath, shapePaint);
        }
    }

    // The bow record for a bowed point key, from the Drawing Settings
    // Line Bowing values (height % / fixed, peak location on its 1-9
    // slider scaled to the chord fraction, arc mode, cornered apex).
    private static DocBow CurrentBow(bool facingA)
    {
        var ds = DrawingSettings.Current;
        return new DocBow(
            facingA,
            ds.BowHeightIsPercentage ? ds.BowHeightPercent : ds.BowHeightFixed,
            ds.BowHeightIsPercentage,
            Math.Clamp(ds.BowPeakLocation / 9.0, 0, 1),
            1.0,
            ds.BowModeIsArc,
            ds.BowMakeCornered,
            ds.BowCorneredAsHard,
            0);
    }

    private void DepositPoint(DocPointKind kind, DocBow? bow = null)
    {
        // Depositing while a stroke is selected starts drawing and
        // drops the selection (the modes never mix).
        if (_mode == EditMode.Selected)
            ResetEditState();
        // NibGlider's arc rule (PathDrawingSession.commit): while an
        // arc's end is pending, any point key completes the arc — the
        // deposit becomes the arc's end point, whatever kind was
        // pressed.
        if (_arcStage == ArcStage.End)
        {
            AddLivePoint(DocPointKind.ArcByThreeP2);
            _arcStage = ArcStage.None;
            _arcOwnPoints = 0;
            return;
        }
        // A point key while the through point is pending abandons the
        // pending arc (its start stays as the plain point it already
        // is) and deposits normally.
        if (_arcStage == ArcStage.Through)
        {
            _arcStage = ArcStage.None;
            _arcOwnPoints = 0;
        }
        AddLivePoint(kind, bow);
    }

    private void AddLivePoint(DocPointKind kind, DocBow? bow = null)
    {
        var ms = MarkerSettings.Current;
        var ds = DrawingSettings.Current;
        _livePoints.Add(new DocPoint
        {
            X = _cursor.X,
            Y = _cursor.Y,
            Kind = kind,
            AzimuthRad = ms.AzimuthDegrees * Math.PI / 180.0,
            BrushWidth = ms.BrushWidth,
            BrushHeight = ms.TipHeight,
            CornerRoundingType = ds.CornerRoundingType,
            RoundedCornerSegmentLength = ds.CornerLength,
            Bow = bow,
        });
        InvalidateCanvas();
        UpdateStatus();
    }

    // FM's Arc By Three Points key (6), in this port's deposit model.
    // From an empty stroke: press 1 deposits the start as a hard
    // corner, press 2 the through point, press 3 the end. With points
    // already down, the last point is the start, so two presses
    // complete an arc — FM's own description of the key.
    private void ArcKeyPress()
    {
        if (_mode == EditMode.Selected)
            ResetEditState();
        switch (_arcStage)
        {
            case ArcStage.End:
                AddLivePoint(DocPointKind.ArcByThreeP2);
                _arcStage = ArcStage.None;
                _arcOwnPoints = 0;
                break;
            case ArcStage.Through:
                AddLivePoint(DocPointKind.ArcByThreeP1);
                _arcStage = ArcStage.End;
                _arcOwnPoints++;
                break;
            default:
                if (_livePoints.Count == 0)
                {
                    AddLivePoint(DocPointKind.HardCorner);
                    _arcOwnPoints = 1;
                    _arcStage = ArcStage.Through;
                }
                else
                {
                    AddLivePoint(DocPointKind.ArcByThreeP1);
                    _arcOwnPoints = 1;
                    _arcStage = ArcStage.End;
                }
                break;
        }
        InvalidateCanvas();
        UpdateStatus();
    }

    // Cancelling an arc sequence removes exactly the points the
    // sequence itself deposited — never the rest of the live stroke.
    private void CancelArcSequence()
    {
        if (_arcStage == ArcStage.None)
            return;
        var remove = Math.Min(_arcOwnPoints, _livePoints.Count);
        if (remove > 0)
            _livePoints.RemoveRange(_livePoints.Count - remove, remove);
        _arcStage = ArcStage.None;
        _arcOwnPoints = 0;
        _liveStrokeCache = null;
        InvalidateCanvas();
        UpdateStatus();
    }

    private DocStroke? FinishStroke(bool closed)
    {
        // An unfinished arc never commits: its own points are dropped
        // first (an unpaired arcByThreeP1 cannot be resolved).
        if (_arcStage != ArcStage.None)
            CancelArcSequence();
        if (_livePoints.Count == 0)
            return null;
        // FM's trailing point is a real point of the stroke
        // (LineWorkInteractionEntity.mouseMoved sets the current
        // point; deposit keys retype it). This port keeps it as a
        // preview-only point in LiveStroke(), so at End it must be
        // materialised: if the cursor sits anywhere other than the
        // last deposited point, the trailing B-spline point at the
        // cursor — the point the live preview has been drawing the
        // spline through — is deposited now, with the current
        // settings, exactly as the preview rendered it. Without
        // this, ending a stroke after steering to a final position
        // committed a spline one point short of what was on screen
        // (user bug report, 2026-11-29: "when you end drawing of a
        // stroke, it will omit the last point in the spline").
        if (Vec2Distance(_cursor, _livePoints[^1]) > 1e-9)
            AddLivePoint(DocPointKind.BSpline);
        var ms = MarkerSettings.Current;
        var stroke = new DocStroke
        {
            Ink = ms.SnapshotInk(),
            Tip = ms.BrushTip,
            Closed = closed,
        };
        stroke.Points.AddRange(_livePoints);
        _livePoints.Clear();
        _liveStrokeCache = null;
        // CommitStroke fires the document's Changed event, which
        // redraws the canvas and refreshes the status readout.
        _document.CommitStroke(stroke);
        return stroke;
    }

    private static double Vec2Distance(SKPoint a, DocPoint b) =>
        Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    private void StampStroke()
    {
        if (_livePoints.Count == 0)
            return;
        // The stamp continues from the committed stroke's last
        // point — which, after FinishStroke's trailing-point
        // materialisation, is the point at the cursor.
        var committed = FinishStroke(closed: false);
        if (committed is null || committed.Points.Count == 0)
            return;
        _livePoints.Add(committed.Points[^1].Clone());
        InvalidateCanvas();
        UpdateStatus();
    }

    private void CancelLiveStroke()
    {
        // FM's Escape Current Activity for a live path: the WHOLE
        // stroke is discarded in one press (escapeCurrentActivity
        // KeyPress removes every point of currentFMStroke,
        // LineWorkInteractionEntity.swift:1749). Pass 5's
        // two-stage cancel — first press removes only an open
        // arc's own points (NibGlider's PathDrawingSession rule)
        // — deviated from FM here and is reversed by pass 12:
        // Q/Escape cancels the activity, and the activity is the
        // stroke. (Cancelling an arc's own points still exists
        // where FM's model has a sub-activity: it is what End
        // does to an unfinished arc in FinishStroke.)
        if (_livePoints.Count == 0 && _arcStage == ArcStage.None)
            return;
        _livePoints.Clear();
        _arcStage = ArcStage.None;
        _arcOwnPoints = 0;
        _liveStrokeCache = null;
        InvalidateCanvas();
        UpdateStatus();
    }

    private void EraseLastLivePoint()
    {
        if (_livePoints.Count == 0)
            return;
        var removed = _livePoints[^1];
        _livePoints.RemoveAt(_livePoints.Count - 1);
        if (_arcStage != ArcStage.None)
        {
            // Erasing inside an open sequence removes one of its own
            // points; the sequence is abandoned (NibGlider's rule).
            _arcStage = ArcStage.None;
            _arcOwnPoints = 0;
        }
        else if (removed.Kind == DocPointKind.ArcByThreeP2 &&
                 _livePoints.Count > 0 &&
                 _livePoints[^1].Kind == DocPointKind.ArcByThreeP1)
        {
            // Never leave an unpaired through point behind.
            _livePoints[^1].Kind = DocPointKind.BSpline;
        }
        _liveStrokeCache = null;
        InvalidateCanvas();
        UpdateStatus();
    }

    // ---------- .fmkr save / open ----------

    // Save-path memory (pass 13 addition, at the user's direction):
    // on the Mac, NSDocument gave FM a remembered file URL for free —
    // Save wrote straight back to it and only a never-saved document
    // prompted. MAUI supplies no equivalent, so the shell supplies it
    // deliberately here: the path is set by Save-As and by Open, the
    // window title carries the file name once the document is named,
    // Ctrl+S / the Save chip write directly to the remembered path
    // (through the same atomic FmkrFile.Save), and Save-As
    // (Ctrl+Shift+S / the Save As chip) is the explicit rename route.
    private void SetCurrentFilePath(string? path)
    {
        _currentFilePath = path;
        var title = path is null
            ? "Untitled — Floating Marker"
            : $"{Path.GetFileName(path)} — Floating Marker";
        Title = title;
        if (Window is not null)
            Window.Title = title;
    }

    private Task SaveDocumentAsync()
    {
        if (_currentFilePath is null)
            return SaveDocumentAsAsync();
        try
        {
            FmkrFile.Save(_document, _currentFilePath,
                DrawingSettings.Current.DocumentBackground);
            _lastSetting = $"Saved {Path.GetFileName(_currentFilePath)}";
        }
        catch (Exception ex)
        {
            _lastSetting = $"Save failed: {ex.GetType().Name}";
        }
        UpdateStatus();
        return Task.CompletedTask;
    }

    private async Task SaveDocumentAsAsync()
    {
        try
        {
#if WINDOWS
            // The native WinUI save picker (the dialog MAUI's
            // FileSaver wraps; FileSaver itself is not available in
            // this MAUI band). The chosen path is then written through
            // FmkrFile.Save, which writes atomically.
            var name = _currentFilePath is null
                ? "Untitled"
                : Path.GetFileNameWithoutExtension(_currentFilePath);
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
                SuggestedFileName = name,
            };
            picker.FileTypeChoices.Add("Floating Marker document",
                new List<string> { ".fmkr" });
            if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window nativeWindow)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(nativeWindow);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            }
            var file = await picker.PickSaveFileAsync();
            if (file is not null)
            {
                FmkrFile.Save(_document, file.Path,
                    DrawingSettings.Current.DocumentBackground);
                SetCurrentFilePath(file.Path);
                _lastSetting = $"Saved {file.Name}";
            }
            else
            {
                _lastSetting = "Save cancelled";
            }
#else
            _lastSetting = "Save is Windows-only in this build";
#endif
        }
        catch (Exception ex)
        {
            _lastSetting = $"Save failed: {ex.GetType().Name}";
        }
        UpdateStatus();
    }

    private async Task OpenDocumentAsync()
    {
        try
        {
            var options = new PickOptions
            {
                PickerTitle = "Open .fmkr",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    { DevicePlatform.WinUI, new[] { ".fmkr" } },
                }),
            };
            var result = await FilePicker.Default.PickAsync(options);
            if (result is not null)
                LoadDocumentFromPath(result.FullPath);
            else
                _lastSetting = "Open cancelled";
        }
        catch (Exception ex)
        {
            _lastSetting = $"Open failed: {ex.GetType().Name}";
        }
        UpdateStatus();
    }

    private void LoadDocumentFromPath(string path)
    {
        try
        {
            var loaded = FmkrFile.Load(path);
            _livePoints.Clear();
            _liveStrokeCache = null;
            _arcStage = ArcStage.None;
            _arcOwnPoints = 0;
            ResetEditState();
            SetCurrentFilePath(path);
            _document.ReplaceAll(loaded.Layers, loaded.ActiveLayerIndex);
            _lastSetting = $"Opened {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            _lastSetting = $"Open failed: {ex.GetType().Name}";
        }
        UpdateStatus();
    }

    // Drawing Settings writes DrawingSettings.Current from its own
    // window; mirror every change into the status readout, and redraw
    // the canvas for the settings that already have a visible effect
    // (grid spacing / visibility / colour, document background).
    private void OnDrawingSettingsChanged(object? sender,
        System.ComponentModel.PropertyChangedEventArgs e)
    {
        var settings = DrawingSettings.Current;
        var value = e.PropertyName switch
        {
            nameof(DrawingSettings.GridSpacing) => $"{settings.GridSpacing:0} pt",
            nameof(DrawingSettings.ShowGrid) => settings.ShowGrid ? "show" : "hide",
            nameof(DrawingSettings.GridSnapping) => settings.GridSnapping ? "on" : "off",
            nameof(DrawingSettings.SnapAngle) => settings.SnapAngle ? "on" : "off",
            nameof(DrawingSettings.SnapLength) => settings.SnapLength ? "on" : "off",
            nameof(DrawingSettings.SnapPoints) => settings.SnapPoints ? "on" : "off",
            nameof(DrawingSettings.SnapPaths) => settings.SnapPaths ? "on" : "off",
            nameof(DrawingSettings.SnapAlignment) => settings.SnapAlignment ? "on" : "off",
            nameof(DrawingSettings.ConnectLivePath) => settings.ConnectLivePath ? "on" : "off",
            nameof(DrawingSettings.SnapAngleInterval) => $"{settings.SnapAngleInterval:0}°",
            nameof(DrawingSettings.CornerLength) => $"{settings.CornerLength:0} pt",
            nameof(DrawingSettings.CornerRoundingType) => settings.CornerRoundingType,
            nameof(DrawingSettings.VanishingPointCount) => $"{settings.VanishingPointCount}",
            nameof(DrawingSettings.ShowRulers) => settings.ShowRulers ? "show" : "hide",
            _ => "changed",
        };
        Dispatcher.Dispatch(() =>
        {
            _lastSetting = $"{e.PropertyName} {value}";
            if (e.PropertyName == nameof(DrawingSettings.ShowRulers))
                ApplyRulerVisibility();
            if (e.PropertyName is nameof(DrawingSettings.GridSpacing)
                or nameof(DrawingSettings.ShowGrid)
                or nameof(DrawingSettings.GridColor)
                or nameof(DrawingSettings.DocumentBackground))
            {
                InvalidateCanvas();
            }
            UpdateStatus();
        });
    }

    // Marker Settings writes MarkerSettings.Current from its own
    // window; mirror every change into the status readout, and redraw
    // the canvas for the values the cursor's tip outline shows (size,
    // height, shape, azimuth, ink colour).
    private void OnMarkerSettingsChanged(object? sender,
        System.ComponentModel.PropertyChangedEventArgs e)
    {
        var m = MarkerSettings.Current;
        var value = e.PropertyName switch
        {
            nameof(MarkerSettings.BrushWidth) => $"{m.BrushWidth:0} pt",
            nameof(MarkerSettings.PaletteIndex) => $"segment {m.PaletteIndex}",
            nameof(MarkerSettings.StartingWidth) => $"{m.StartingWidth:0} pt",
            nameof(MarkerSettings.Coefficient) => $"{m.Coefficient:0}",
            nameof(MarkerSettings.HeightPercent) => $"{m.HeightPercent:0}%",
            nameof(MarkerSettings.BrushTip) => m.BrushTipName,
            nameof(MarkerSettings.AzimuthDegrees) => $"{m.AzimuthDegrees:0}°",
            nameof(MarkerSettings.AltitudeDegrees) => $"{m.AltitudeDegrees:0}°",
            nameof(MarkerSettings.InkColor) => InkColorDisplayName(m.InkColor),
            nameof(MarkerSettings.AppliesToEntireStroke) =>
                m.AppliesToEntireStroke ? "entire stroke" : "current point",
            nameof(MarkerSettings.ShowCrosshair) =>
                m.ShowCrosshair ? "on" : "off",
            nameof(MarkerSettings.RepresentationMode) => m.RepresentationMode,
            nameof(MarkerSettings.FillColor) => InkColorDisplayName(m.FillColor),
            nameof(MarkerSettings.PaintFillMode) => PaintFillModeNames.Display(m.PaintFillMode),
            nameof(MarkerSettings.GradientEndColor) => InkColorDisplayName(m.GradientEndColor),
            nameof(MarkerSettings.GradientAngle) => $"{m.GradientAngle:0}°",
            nameof(MarkerSettings.NoiseAmount) => $"{m.NoiseAmount * 100:0}%",
            nameof(MarkerSettings.HatchingSpacing) => $"{m.HatchingSpacing:0.#} pt",
            nameof(MarkerSettings.HatchingRotation) => $"{m.HatchingRotation:0}°",
            nameof(MarkerSettings.HatchingLineWidth) => $"{m.HatchingLineWidth:0.##} pt",
            nameof(MarkerSettings.PatternKind) => m.PatternKind,
            nameof(MarkerSettings.PatternScale) => $"{m.PatternScale:0} pt",
            nameof(MarkerSettings.PaletteMode) => m.PaletteMode.ToString(),
            nameof(MarkerSettings.PushPaletteToSelected) => "palette → selected",
            nameof(MarkerSettings.PullSelectedToPalette) => "selected → palette",
            _ => "changed",
        };
        Dispatcher.Dispatch(() =>
        {
            _lastSetting = $"{e.PropertyName} {value}";
            if (e.PropertyName is nameof(MarkerSettings.BrushWidth)
                or nameof(MarkerSettings.HeightPercent)
                or nameof(MarkerSettings.BrushTip)
                or nameof(MarkerSettings.AzimuthDegrees)
                or nameof(MarkerSettings.ShowCrosshair)
                or nameof(MarkerSettings.InkColor))
            {
                // The live stroke's trailing point carries these
                // settings; its preview must be rebuilt. The OS
                // cursor's image is the tip itself, so it is
                // regenerated too.
                _liveStrokeCache = null;
                RegenerateTipCursor();
                InvalidateCanvas();
            }
            // Ink Tray (pass 13): an ink facet changed — FM's rule
            // applies it to the selection when one exists, and the
            // tray + canvas follow.
            if (IsInkFacet(e.PropertyName))
            {
                ApplyInkFacetToSelection(e.PropertyName!);
                RefreshTray();
                InvalidateCanvas();
            }
            if (e.PropertyName == nameof(MarkerSettings.PaletteMode))
                RefreshTray();
            if (e.PropertyName == nameof(MarkerSettings.PushPaletteToSelected))
                PushInkToSelection();
            if (e.PropertyName == nameof(MarkerSettings.PullSelectedToPalette))
                PullInkFromSelection();
            UpdateStatus();
        });
    }

    // The MarkerSettings properties that are facets of a stroke's
    // ink (pass 13). Brush size/shape/azimuth are NOT ink facets:
    // FM's selection application is about the ink record.
    private static bool IsInkFacet(string? name) => name is
        nameof(MarkerSettings.InkColor)
        or nameof(MarkerSettings.FillColor)
        or nameof(MarkerSettings.RepresentationMode)
        or nameof(MarkerSettings.PaintFillMode)
        or nameof(MarkerSettings.GradientEndColor)
        or nameof(MarkerSettings.GradientAngle)
        or nameof(MarkerSettings.NoiseAmount)
        or nameof(MarkerSettings.HatchingSpacing)
        or nameof(MarkerSettings.HatchingRotation)
        or nameof(MarkerSettings.HatchingLineWidth)
        or nameof(MarkerSettings.PatternKind)
        or nameof(MarkerSettings.PatternScale);

    // FM's selection-aware ink application: each tray/manager
    // setter, with a selection, rewrites that facet on every
    // selected drawable and redisplays; without a selection the
    // facet lives only in the current ink (and so on the next
    // stroke). One undo step per facet change.
    private void ApplyInkFacetToSelection(string facet)
    {
        if (_syncingInk || _selection.Count == 0 || _mode != EditMode.Selected)
            return;
        var m = MarkerSettings.Current;
        _document.PushUndoSnapshot();
        foreach (var (layer, strokeIndex) in _selection)
        {
            var stroke = StrokeAt(layer, strokeIndex);
            if (stroke is null) continue;
            var ink = stroke.Ink;
            switch (facet)
            {
                case nameof(MarkerSettings.InkColor):
                    ink.StrokeColor = FmkrFile.ToSk(m.InkColor); break;
                case nameof(MarkerSettings.FillColor):
                    ink.FillColor = FmkrFile.ToSk(m.FillColor); break;
                case nameof(MarkerSettings.RepresentationMode):
                    ink.RepresentationMode = m.RepresentationMode; break;
                case nameof(MarkerSettings.PaintFillMode):
                    ink.PaintFillMode = m.PaintFillMode; break;
                case nameof(MarkerSettings.GradientEndColor):
                    ink.GradientEndColor = FmkrFile.ToSk(m.GradientEndColor); break;
                case nameof(MarkerSettings.GradientAngle):
                    ink.GradientAngle = m.GradientAngle; break;
                case nameof(MarkerSettings.NoiseAmount):
                    ink.NoiseAmount = m.NoiseAmount; break;
                case nameof(MarkerSettings.HatchingSpacing):
                    ink.HatchingSpacing = m.HatchingSpacing; break;
                case nameof(MarkerSettings.HatchingRotation):
                    ink.HatchingRotation = m.HatchingRotation; break;
                case nameof(MarkerSettings.HatchingLineWidth):
                    ink.HatchingLineWidth = m.HatchingLineWidth; break;
                case nameof(MarkerSettings.PatternKind):
                    ink.PatternKind = m.PatternKind; break;
                case nameof(MarkerSettings.PatternScale):
                    ink.PatternScale = m.PatternScale; break;
            }
        }
        _document.NotifyChanged();
    }

    // Push (⌃O): the current ink, whole, onto the selection.
    // Pull (⌃P): the first selected stroke's ink becomes the
    // current ink. Both were status-only stubs before pass 13;
    // FM's actions are notifications in its manager, applied by
    // the document side — here.
    private void PushInkToSelection()
    {
        if (_selection.Count == 0 || _mode != EditMode.Selected)
            return;
        _document.PushUndoSnapshot();
        var snapshot = MarkerSettings.Current.SnapshotInk();
        foreach (var (layer, strokeIndex) in _selection)
        {
            var stroke = StrokeAt(layer, strokeIndex);
            if (stroke is not null)
                stroke.Ink = snapshot.Clone();
        }
        _document.NotifyChanged();
        InvalidateCanvas();
    }

    private void PullInkFromSelection()
    {
        if (_selection.Count == 0)
            return;
        var first = SelectionInOrder()[0];
        var stroke = StrokeAt(first.Layer, first.Stroke);
        if (stroke is null) return;
        _syncingInk = true;
        try { MarkerSettings.Current.ApplyInk(stroke.Ink.Clone()); }
        finally { _syncingInk = false; }
        RefreshTray();
        InvalidateCanvas();
    }

    private static string InkColorDisplayName(Color color)
    {
        foreach (var (name, known) in new (string, Color)[]
                 {
                     ("Black", Colors.Black), ("White", Colors.White),
                     ("Blue", Color.FromArgb("#246BFD")),
                     ("Red", Color.FromArgb("#D64541")),
                     ("Green", Color.FromArgb("#2E9E5B")),
                     ("Gold", Color.FromArgb("#C99700")),
                     ("Gray", Color.FromArgb("#808080")),
                     ("Dark gray", Color.FromArgb("#404040")),
                     ("Light gray", Color.FromArgb("#D3D3D3")),
                     ("Purple", Color.FromArgb("#7D4FC9")),
                 })
        {
            if (Math.Abs(color.Red - known.Red) < 0.02 &&
                Math.Abs(color.Green - known.Green) < 0.02 &&
                Math.Abs(color.Blue - known.Blue) < 0.02)
                return name;
        }
        return color.ToArgbHex();
    }

    private string SelectionText()
    {
        var stroke = SelectedStroke;
        if (stroke is null || _selection.Count == 0)
            return "none";
        var anchorNote = _anchor is not null ? " · Anchor" : "";
        if (_mode == EditMode.PointEditing &&
            _selPoint >= 0 && _selPoint < stroke.Points.Count)
        {
            return $"Stroke {_selStroke + 1} · {_document.Layers[_selLayer].Name} · " +
                   $"Point {_selPoint + 1}/{stroke.Points.Count} " +
                   $"{stroke.Points[_selPoint].TypeString}{anchorNote}";
        }
        if (_selection.Count > 1)
        {
            var total = SelectionInOrder()
                .Sum(m => StrokeAt(m.Layer, m.Stroke)?.Points.Count ?? 0);
            var multi = $"{_selection.Count} strokes · {total} points{anchorNote}";
            return _mode == EditMode.Carrying ? $"{multi} · Carrying" : multi;
        }
        var text = $"Stroke {_selStroke + 1} · {_document.Layers[_selLayer].Name} · " +
                   $"{stroke.Points.Count} points{anchorNote}";
        return _mode == EditMode.Carrying ? $"{text} · Carrying" : text;
    }

    private void UpdateStatus()
    {
        var settings = DrawingSettings.Current;
        StatusLabel.Text =
            $"Last key: {_lastKey} · Cursor: {_cursor.X:0}, {_cursor.Y:0} · " +
            $"Step: {CursorStep:0} · Zoom: {_magnification * 100:0}% · " +
            $"View: {_viewOffsetX:0}, {_viewOffsetY:0} · " +
            $"Grid: {settings.GridSpacing:0} pt · " +
            $"Points: {_livePoints.Count} · Strokes: {_document.StrokeCount} · " +
            $"Selection: {SelectionText()} · Layer: {_activeLayer}" +
            (_rectActive ? " · Rectangle select" : "") +
            (_arcStage == ArcStage.Through ? " · Arc: through point next" :
             _arcStage == ArcStage.End ? " · Arc: end point next" : "") +
            (_shapeKind != ShapeKind.None
                ? $" · Shape: {ShapeStatusName()} {_shapePoints.Count + 1}/{ShapePressesNeeded(_shapeKind)}"
                : "") +
            (string.IsNullOrEmpty(_lastSetting) ? "" : $" · Set: {_lastSetting}");
    }

    private static void WriteKeyLog(KeySource source, KeyStroke stroke, bool isRepeat)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "FloatingMarkerWindows-keylog.txt");
            File.AppendAllText(path,
                $"{DateTimeOffset.Now:O} source={source} key={stroke.Identity} " +
                $"control={stroke.Control} shift={stroke.Shift} alt={stroke.Alt} repeat={isRepeat}\n");
        }
        catch
        {
            // Diagnostic log only; never let it affect the document.
        }
    }

    // ---------- drawers (stage 2: Drawer component) ----------

    private ShellParts.Drawer? _inkDrawer;
    private ShellParts.Drawer? _layersDrawer;
    private ShellParts.Drawer? _keyboardDrawer;

    // ---------- Drawing Settings rail + section panel (stage 3) ----------

    // FM's panel order, matching DrawingSettingsSections' AddSection
    // calls (the layout assertions open every square and check the
    // panel holds the card whose AutomationId is Section{Key}).
    private static readonly (string Key, string Code, string Title)[] SectionCatalog =
    {
        ("Snapping", "SNAP", "SNAPPING:"),
        ("Grid", "GRID", "GRID:"),
        ("LineBowing", "BOW", "LINE BOWING:"),
        ("CornerRounding", "CORN", "CORNER ROUNDING:"),
        ("ShadingShapes", "SHAD", "SHADING SHAPES:"),
        ("ShapeKeys", "KEYS", "SHAPE KEYS:"),
        ("Perspective", "PRSP", "PERSPECTIVE:"),
        ("DrawingDocument", "DOC", "DRAWING DOCUMENT:"),
        ("NoisingOfLines", "NOIS", "NOISING OF LINES:"),
        ("AnchorPoints", "ANCH", "ANCHOR POINTS:"),
        ("LoadedObject", "LOAD", "LOADED OBJECT:"),
        ("LiveCombinatorics", "COMB", "LIVE COMBINATORICS:"),
        ("LiveReplication", "REPL", "LIVE REPLICATION:"),
        ("BSpline", "BSPL", "B-SPLINE:"),
        ("PaletteKeysExtra", "PAL", "PALETTE KEYS EXTRA:"),
        ("StatusMessages", "STAT", "STATUS MESSAGES"),
        ("Debug", "DBG", "DEBUG"),
    };

    private ShellParts.EdgeSquareRail? _rail;
    private ShellParts.Drawer? _sectionDrawer;
    private DrawingSettingsSections? _railSections;
    private string? _openSectionKey;

    private void OnRailSelect(string key)
    {
        if (_openSectionKey == key)
        {
            CloseSectionPanel();
            return;
        }
        _railSections ??= new DrawingSettingsSections();
        _railSections.RefreshAll();
        var card = _railSections.Sections
            .Select(s => s.View)
            .FirstOrDefault(v => v.AutomationId == $"Section{key}");
        if (card is null)
            return;
        if (card.Parent is Layout host)
            host.Children.Remove(card);
        SectionPanelHost.Children.Clear();
        SectionPanelHost.Children.Add(card);
        SectionPanelTitle.Text =
            SectionCatalog.First(c => c.Key == key).Title.TrimEnd(':');
        _openSectionKey = key;
        _rail?.SetSelected(key);
        _sectionDrawer?.SetOpen(true);
    }

    private void CloseSectionPanel()
    {
        _openSectionKey = null;
        _rail?.SetSelected(null);
        _sectionDrawer?.SetOpen(false);
    }

    private void ToggleInkDrawer()
    {
        _inkOpen = !_inkOpen;
        _inkDrawer?.SetOpen(_inkOpen);
        RefreshChipStates();
    }

    private void ToggleLayersDrawer()
    {
        _layersOpen = !_layersOpen;
        _layersDrawer?.SetOpen(_layersOpen);
        RefreshChipStates();
    }

    private void ToggleKeyboardDrawer()
    {
        _keyboardOpen = !_keyboardOpen;
        if (_keyboardExterior)
            SetExteriorKeyboardVisible(_keyboardOpen);
        else
            _keyboardDrawer?.SetOpen(_keyboardOpen);
        RefreshChipStates();
    }

    // ---------- keyboard placement: interior / exterior (stage 2) ----------

    private Border? _placementKey;
    private Label? _placementKeyLabel;
    private bool _keyboardExterior;
    private Window? _keyboardWindow;
    private Grid? _keyboardPageHost;
    private ShellParts.WindowChrome? _keyboardChrome;

    // The Keyboard Panel's content (KeyboardPanelHost) is one view
    // tree with two hosts: the interior drawer (default, the laptop
    // arrangement) and an exterior drawer — a borderless,
    // no-activate window hung flush under the document window,
    // following it. The panel's keys keep working in both hosts
    // because they are the same views wired to the same funnel;
    // only the parent changes. This is the app-phase proof of the
    // layout kit's host-agnostic subtree capability.
    private void ToggleKeyboardPlacement()
    {
#if WINDOWS
        _keyboardExterior = !_keyboardExterior;
        if (_placementKeyLabel is not null)
            _placementKeyLabel.Text = _keyboardExterior ? "EXT" : "INT";
        if (_keyboardExterior)
        {
            EnsureExteriorKeyboard();
            KeyboardDrawer.Content = null;
            _keyboardDrawer?.SetOpen(false, animate: false);
            if (_keyboardPageHost is not null && KeyboardPanelHost.Parent is null)
                _keyboardPageHost.Children.Add(KeyboardPanelHost);
            SyncExteriorKeyboard();
            SetExteriorKeyboardVisible(_keyboardOpen);
        }
        else
        {
            SetExteriorKeyboardVisible(false);
            if (KeyboardPanelHost.Parent is Layout host)
                host.Children.Remove(KeyboardPanelHost);
            KeyboardDrawer.Content = KeyboardPanelHost;
            _keyboardDrawer?.SetOpen(_keyboardOpen, animate: false);
        }
#endif
    }

#if WINDOWS
    private void EnsureExteriorKeyboard()
    {
        if (_keyboardWindow is not null)
            return;
        _keyboardPageHost = new Grid { BackgroundColor = Color.FromArgb("#262628") };
        var page = new ContentPage { Content = _keyboardPageHost };
        var window = new Window(page)
        {
            Title = "Keyboard Panel",
            Width = 900,
            Height = 210,
        };
        _keyboardWindow = window;
        window.HandlerChanged += (_, _) => OnExteriorKeyboardReady();
        Application.Current?.OpenWindow(window);
        // OpenWindow activates the window it opens. The document
        // window must keep activation: its key handlers are the
        // app's input funnel, and the exterior drawer is a
        // no-activate appendage. Hand activation straight back.
        if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window docNative3)
            docNative3.Activate();
        // Follow the document window, and do not outlive it.
        if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window docNative &&
            GetAppWindow(docNative) is { } docApp)
        {
            docApp.Changed += (_, _) => SyncExteriorKeyboard();
        }
        if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window docNativeWindow)
        {
            docNativeWindow.Closed += (_, _) =>
            {
                if (_keyboardWindow is not null)
                    Application.Current?.CloseWindow(_keyboardWindow);
            };
        }
    }

    private void OnExteriorKeyboardReady()
    {
        try
        {
            if (_keyboardWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native)
                return;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(native);
            // No-activate: clicking the panel's keys must never
            // take focus from the document window, whose key
            // handlers are the app's input funnel.
            const int GwlExStyle = -20;
            const long WsExNoActivate = 0x08000000;
            var exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
            SetWindowLongPtr(hwnd, GwlExStyle, (IntPtr)(exStyle | WsExNoActivate));
            // Borderless, like the document window: the drawer is
            // a frame-less appendage, not a titled window.
            _keyboardChrome ??= ShellParts.WindowChrome.Install(
                native, () => null, msg => CanvasTipCursor.Log(msg));
            SyncExteriorKeyboard();
            SetExteriorKeyboardVisible(_keyboardExterior && _keyboardOpen);
        }
        catch
        {
            // The exterior drawer is an addition; the interior
            // drawer remains fully functional without it.
        }
    }

    private void SyncExteriorKeyboard()
    {
        try
        {
            if (_keyboardWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window kbNative ||
                Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window docNative)
                return;
            if (GetAppWindow(kbNative) is not { } kb || GetAppWindow(docNative) is not { } doc)
                return;
            if (doc.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
            {
                ShowWindow(WinRT.Interop.WindowNative.GetWindowHandle(kbNative), 0);
                return;
            }
            kb.MoveAndResize(new Windows.Graphics.RectInt32(
                doc.Position.X, doc.Position.Y + doc.Size.Height,
                doc.Size.Width, 210));
            if (_keyboardExterior && _keyboardOpen)
                ShowWindow(WinRT.Interop.WindowNative.GetWindowHandle(kbNative), 4);
        }
        catch
        {
            // Geometry sync must never take the page down.
        }
    }

    private void SetExteriorKeyboardVisible(bool visible)
    {
        try
        {
            if (_keyboardWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native)
                return;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(native);
            ShowWindow(hwnd, visible ? 4 /* SW_SHOWNOACTIVATE */ : 0 /* SW_HIDE */);
            if (visible)
                SyncExteriorKeyboard();
        }
        catch
        {
            // See OnExteriorKeyboardReady.
        }
    }

    private static Microsoft.UI.Windowing.AppWindow? GetAppWindow(Microsoft.UI.Xaml.Window native)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(native);
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        return Microsoft.UI.Windowing.AppWindow.GetFromWindowId(id);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);
#endif

    private void SetKeyVisual(string identity, bool down)
    {
        if (_keyViews.TryGetValue(identity, out var key))
            key.BackgroundColor = down ? KeyDownBackground : KeyBackground;
    }

    // ---------- canvas ----------

    private void OnPaintSurface(object sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(new SKColor(232, 232, 232));
        var info = e.Info;
        canvas.Save();
        canvas.Scale((float)_magnification);
        // Batch 1: the view offset — the visible document region
        // starts at (_viewOffsetX, _viewOffsetY), not at the
        // document origin.
        canvas.Translate((float)-_viewOffsetX, (float)-_viewOffsetY);

        var docWidth = (float)(info.Width / _magnification);
        var docHeight = (float)(info.Height / _magnification);
        var viewX = (float)_viewOffsetX;
        var viewY = (float)_viewOffsetY;
        // Paper colour and grid come from Drawing Settings.
        var ds = DrawingSettings.Current;
        var bg = ds.DocumentBackground;
        using (var paper = new SKPaint
               {
                   Color = new SKColor(
                       (byte)(bg.Red * 255), (byte)(bg.Green * 255),
                       (byte)(bg.Blue * 255), (byte)(bg.Alpha * 255)),
               })
            canvas.DrawRect(viewX, viewY, docWidth, docHeight, paper);

        if (ds.ShowGrid)
        {
            var step = (float)Math.Max(2, ds.GridSpacing);
            var gc = ds.GridColor;
            using var grid = new SKPaint
            {
                Color = new SKColor(
                    (byte)(gc.Red * 255), (byte)(gc.Green * 255),
                    (byte)(gc.Blue * 255), (byte)(gc.Alpha * 255)),
                StrokeWidth = 1f / (float)_magnification,
                IsStroke = true,
            };
            // Grid lines sit on document multiples of the step,
            // wherever the view has panned to.
            var firstX = (float)(Math.Ceiling(_viewOffsetX / step) * step);
            for (var x = firstX; x < viewX + docWidth; x += step)
                canvas.DrawLine(x, viewY, x, viewY + docHeight, grid);
            var firstY = (float)(Math.Ceiling(_viewOffsetY / step) * step);
            for (var y = firstY; y < viewY + docHeight; y += step)
                canvas.DrawLine(viewX, y, viewX + docWidth, y, grid);
        }

        using var border = new SKPaint
        {
            Color = new SKColor(160, 160, 160), IsStroke = true,
            StrokeWidth = 1.5f / (float)_magnification,
        };
        canvas.DrawRect(viewX + 0.5f, viewY + 0.5f,
            docWidth - 1, docHeight - 1, border);

        // Committed strokes, layer by layer in file order; hidden
        // layers do not render. Then the live stroke being key-clicked.
        foreach (var layer in _document.Layers)
        {
            if (layer.IsHidden)
                continue;
            foreach (var stroke in layer.Strokes)
                DrawStroke(canvas, stroke, live: false);
        }
        if (_livePoints.Count > 0)
            DrawStroke(canvas, LiveStroke(), live: true);
        if (_shapeKind != ShapeKind.None)
            DrawShapePreview(canvas);

        // The selection, over the committed strokes: every selected
        // stroke is traced and washed so the set reads at a glance.
        // Control points are NOT part of a plain selection (sixth
        // pass, FM's rule): they appear only in point editing, which
        // Return activates. The transform anchor, when placed, is
        // FM's purple anchor point.
        if (_selection.Count > 0)
        {
            foreach (var (layer, strokeIndex) in _selection)
            {
                if (layer < 0 || layer >= _document.Layers.Count ||
                    _document.Layers[layer].IsHidden)
                    continue;
                var s = StrokeAt(layer, strokeIndex);
                if (s is not null)
                    DrawSelectionOverlay(canvas, s,
                        primary: layer == _selLayer && strokeIndex == _selStroke);
            }
            if (_anchor is { } anchor)
            {
                using var anchorFill = new SKPaint
                {
                    Color = new SKColor(175, 82, 222), IsAntialias = true,
                };
                using var anchorPath = new SKPath();
                var r = 6f / (float)_magnification;
                anchorPath.MoveTo(anchor.X, anchor.Y - r);
                anchorPath.LineTo(anchor.X + r, anchor.Y);
                anchorPath.LineTo(anchor.X, anchor.Y + r);
                anchorPath.LineTo(anchor.X - r, anchor.Y);
                anchorPath.Close();
                canvas.DrawPath(anchorPath, anchorFill);
            }
        }

        // The selection rectangle while it is open (FM draws the
        // rectangle on the active layer as it is steered).
        if (_rectActive)
        {
            var rect = NormalizedRect(_rectA, _rectB);
            using var rectFill = new SKPaint
            {
                Color = new SKColor(10, 132, 255, 24), IsAntialias = true,
            };
            canvas.DrawRect(rect, rectFill);
            using var rectEdge = new SKPaint
            {
                Color = new SKColor(10, 132, 255), IsStroke = true, IsAntialias = true,
                StrokeWidth = 1.2f / (float)_magnification,
                PathEffect = SKPathEffect.CreateDash(
                    new[] { 5f / (float)_magnification, 4f / (float)_magnification }, 0),
            };
            canvas.DrawRect(rect, rectEdge);
        }

        // Marker tip at the cursor (Marker Settings): the tip's
        // width, height (width x height %), shape and azimuth,
        // stroked in the current ink colour. Azimuth rotates the
        // tip clockwise from up, as on FM's circular slider.
        // Eighth pass (user decision, 2026-11-29): hide-and-draw —
        // FM's original technique. A runtime-rendered tip as the
        // OS cursor does not hold in this WinUI island (pass 7,
        // measured: the framework re-asserts the standard arrow
        // against SetCursor on every channel), so the arrow is
        // hidden over the canvas by the framework's own cursor
        // mechanism for this island (the ContentIsland's
        // InputPointerSource.Cursor, driven by the pointer poll
        // and owned by the CursorManager since pass 9; see
        // TryInstallCursorManager) and this drawn tip IS the
        // cursor body. It is therefore drawn ALWAYS — mouse- or
        // keyboard-steered — at true size (no system cursor-size
        // cap applies to a drawn tip). The pass 6/7 stand-down
        // (outline hidden while the tip was the OS cursor) is
        // gone: the OS cursor is never the tip now — since pass 9
        // it is the crosshair, drawn over this tip by the OS.
        var showTipOutline = true;
        var ms = MarkerSettings.Current;
        var ink = ms.InkColor;
        var inkColor = new SKColor(
            (byte)(ink.Red * 255), (byte)(ink.Green * 255),
            (byte)(ink.Blue * 255), (byte)(ink.Alpha * 255));
        if (showTipOutline)
        {
            canvas.Save();
            canvas.Translate(_cursor);
            canvas.RotateDegrees((float)ms.AzimuthDegrees);
            using var tipFill = new SKPaint
            {
                Color = inkColor.WithAlpha(36), IsAntialias = true,
            };
            using var tipStroke = new SKPaint
            {
                Color = inkColor.WithAlpha(210), IsStroke = true,
                IsAntialias = true,
                StrokeWidth = 1.4f / (float)_magnification,
            };
            var w = (float)ms.BrushWidth;
            var h = Math.Max(1f, (float)ms.TipHeight);
            switch (ms.BrushTip)
            {
                case BrushTipKind.Ellipse:
                    canvas.DrawOval(0, 0, w / 2, h / 2, tipFill);
                    canvas.DrawOval(0, 0, w / 2, h / 2, tipStroke);
                    break;
                case BrushTipKind.Rectangle:
                    canvas.DrawRect(-w / 2, -h / 2, w, h, tipFill);
                    canvas.DrawRect(-w / 2, -h / 2, w, h, tipStroke);
                    break;
                default: // Uniform / UniformPath: round tip of constant width
                    canvas.DrawCircle(0, 0, w / 2, tipFill);
                    canvas.DrawCircle(0, 0, w / 2, tipStroke);
                    break;
            }
            canvas.Restore();
        }

        canvas.Restore();

        // Crosshair (pass 8, user amendments + clarification): an
        // ABSOLUTE SCREEN reference — "the cursor we swap out if
        // the cursor had an icon". Ninth pass: the cursor DOES
        // carry an icon now — the crosshair is a cursor resource
        // (exe-embedded id 217 since pass 10; it was
        // CursorResources.dll id 102 in pass 9) that the OS renders at the
        // physical pointer, on top of the drawn brush tip, when
        // the CursorManager's selection is Crosshair. This
        // canvas-drawn crosshair is the SAME glyph (fixed 24 px
        // arm-to-arm, surface space, white halo under a mid-grey
        // line, centre on the document cursor) kept for exactly
        // one case: the acting point is NOT under the OS
        // crosshair — the document cursor keyboard-steered away
        // from the pointer, or the pointer off the canvas
        // entirely. The poll maintains _osCrosshairOnPoint;
        // while it holds, the OS crosshair already marks this
        // point and drawing here too would double it. Exactly
        // one crosshair marks the acting point at any time.
        // Hideable via the "Tip crosshair" switch in Marker
        // Settings (MarkerSettings.ShowCrosshair, default on) —
        // the switch now selects the OS cursor (Crosshair vs
        // Blank) as well as gating this drawn fallback.
        if (ms.ShowCrosshair && !_osCrosshairOnPoint)
        {
            const float arm = 12f; // fixed screen px; 24 px span
            var cx = (float)((_cursor.X - _viewOffsetX) * _magnification);
            var cy = (float)((_cursor.Y - _viewOffsetY) * _magnification);
            using var halo = new SKPaint
            {
                Color = new SKColor(255, 255, 255, 170), IsStroke = true,
                IsAntialias = true, StrokeWidth = 2.8f,
            };
            using var line = new SKPaint
            {
                Color = new SKColor(90, 90, 96, 235), IsStroke = true,
                IsAntialias = true, StrokeWidth = 1.2f,
            };
            canvas.DrawLine(cx - arm, cy, cx + arm, cy, halo);
            canvas.DrawLine(cx, cy - arm, cx, cy + arm, halo);
            canvas.DrawLine(cx - arm, cy, cx + arm, cy, line);
            canvas.DrawLine(cx, cy - arm, cx, cy + arm, line);
        }
    }

    private void DrawSelectionOverlay(SKCanvas canvas, DocStroke stroke, bool primary)
    {
        var accent = new SKColor(10, 132, 255);
        try
        {
            var outline = stroke.OutlinePath();
            if (!outline.IsEmpty)
            {
                // A translucent wash plus a firm trace: the selected
                // set must be unmistakable at a glance (the user did
                // not see the fifth pass's selection; this is the
                // fix).
                using var wash = new SKPaint
                {
                    Color = accent.WithAlpha(44), IsAntialias = true,
                };
                canvas.DrawPath(outline, wash);
                using var edge = new SKPaint
                {
                    Color = accent, IsStroke = true, IsAntialias = true,
                    StrokeWidth = 2.6f / (float)_magnification,
                };
                canvas.DrawPath(outline, edge);
                var b = outline.Bounds;
                using var box = new SKPaint
                {
                    Color = accent.WithAlpha(170), IsStroke = true, IsAntialias = true,
                    StrokeWidth = 1.2f / (float)_magnification,
                    PathEffect = SKPathEffect.CreateDash(
                        new[] { 6f / (float)_magnification, 4f / (float)_magnification }, 0),
                };
                canvas.DrawRect(b.Left - 4, b.Top - 4, b.Width + 8, b.Height + 8, box);
            }
        }
        catch
        {
            // A stroke that cannot resolve still gets highlighted by
            // its points when they are shown.
        }
        // Control points belong to point editing only (Return); a
        // plain selection shows none.
        if (!primary || _mode != EditMode.PointEditing)
            return;
        using var dotFill = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var dotEdge = new SKPaint
        {
            Color = accent, IsStroke = true, IsAntialias = true,
            StrokeWidth = 1.4f / (float)_magnification,
        };
        for (var i = 0; i < stroke.Points.Count; i++)
        {
            var p = stroke.Points[i];
            var current = _mode == EditMode.PointEditing && i == _selPoint;
            var r = current ? 6f : 3.5f;
            if (current)
            {
                using var curFill = new SKPaint
                {
                    Color = new SKColor(255, 149, 0), IsAntialias = true,
                };
                canvas.DrawCircle((float)p.X, (float)p.Y, r, curFill);
            }
            else
            {
                canvas.DrawCircle((float)p.X, (float)p.Y, r, dotFill);
            }
            canvas.DrawCircle((float)p.X, (float)p.Y, r, dotEdge);
        }
    }

    private SKPoint _liveCacheCursor;
    private int _liveCacheCount = -1;
    private ArcStage _liveCacheArc;

    private DocStroke LiveStroke()
    {
        // The live stroke's preview depends on the deposited points,
        // the arc stage, and the cursor (the trailing point and the
        // pending arc end both sit on it), so the cache keys on all
        // three.
        if (_liveStrokeCache is not null &&
            _liveCacheCount == _livePoints.Count &&
            _liveCacheCursor == _cursor &&
            _liveCacheArc == _arcStage)
            return _liveStrokeCache;
        var ms = MarkerSettings.Current;
        var stroke = new DocStroke
        {
            Ink = ms.SnapshotInk(),
            Tip = ms.BrushTip,
        };
        stroke.Points.AddRange(_livePoints.Select(p => p.Clone()));
        if (_arcStage == ArcStage.None && _livePoints.Count > 0)
        {
            // FM's trailing point (LineWorkInteractionEntity
            // .mouseMoved): the live stroke's last point follows the
            // cursor — mouse or keyboard steered — until the next
            // key-click fixes it with a deposit. Previewed here as a
            // B-spline point at the cursor carrying the current
            // settings, so the swept fill steers live.
            stroke.Points.Add(new DocPoint
            {
                X = _cursor.X,
                Y = _cursor.Y,
                Kind = DocPointKind.BSpline,
                AzimuthRad = ms.AzimuthDegrees * Math.PI / 180.0,
                BrushWidth = ms.BrushWidth,
                BrushHeight = ms.TipHeight,
                CornerRoundingType = DrawingSettings.Current.CornerRoundingType,
                RoundedCornerSegmentLength = DrawingSettings.Current.CornerLength,
            });
        }
        if (_arcStage == ArcStage.End)
        {
            // Live preview of the pending arc end at the cursor: the
            // arc and its sweep resolve through the cursor position
            // until the end point is deposited.
            stroke.Points.Add(new DocPoint
            {
                X = _cursor.X,
                Y = _cursor.Y,
                Kind = DocPointKind.ArcByThreeP2,
                AzimuthRad = ms.AzimuthDegrees * Math.PI / 180.0,
                BrushWidth = ms.BrushWidth,
                BrushHeight = ms.TipHeight,
            });
        }
        _liveStrokeCache = stroke;
        _liveCacheCount = _livePoints.Count;
        _liveCacheCursor = _cursor;
        _liveCacheArc = _arcStage;
        return stroke;
    }

    // Render one stroke (pass 13: by its ink's representation
    // mode). Shape tips: the tip-swept outline is the stroke body;
    // the fill region is the outline for an open stroke, and for a
    // closed stroke the union of the outline with the closed spine
    // region (the shape's interior) — the fill is drawn inside it,
    // per the paint-fill mode, and the body over it when the mode
    // includes the stroke. FM's display order is the same: fill
    // first (standardPaintFillDisplay), then the stroke. The
    // uniform-path tip renders as a stroked spine; its fill, when
    // the mode includes one, fills the spine path closed (FM fills
    // the bezier path, which closes it implicitly). If a stroke's
    // semantic record cannot be resolved (e.g. an unpaired arc in
    // a file from elsewhere), fall back to a plain polyline through
    // its points so the picture still shows.
    private void DrawStroke(SKCanvas canvas, DocStroke stroke, bool live)
    {
        var ink = stroke.InkColor;
        if (live)
            ink = ink.WithAlpha(190);
        try
        {
            if (stroke.Tip == BrushTipKind.UniformPath)
            {
                var spine = stroke.SpineSamples();
                if (spine.Count > 0)
                {
                    if (RepresentationModeNames.IncludesFill(stroke.RepresentationMode))
                    {
                        using var region = new SKPath();
                        region.MoveTo((float)spine[0].X, (float)spine[0].Y);
                        foreach (var p in spine.Skip(1))
                            region.LineTo((float)p.X, (float)p.Y);
                        region.Close();
                        DrawStrokeFill(canvas, stroke, region, live);
                    }
                    if (RepresentationModeNames.IncludesStroke(stroke.RepresentationMode))
                    {
                        using var paint = new SKPaint
                        {
                            Color = ink, IsStroke = true, IsAntialias = true,
                            StrokeWidth = (float)Math.Max(1, stroke.Points[0].BrushWidth),
                            StrokeCap = SKStrokeCap.Round,
                        };
                        using var path = new SKPath();
                        path.MoveTo((float)spine[0].X, (float)spine[0].Y);
                        foreach (var p in spine.Skip(1))
                            path.LineTo((float)p.X, (float)p.Y);
                        if (stroke.Closed)
                            path.Close();
                        canvas.DrawPath(path, paint);
                    }
                }
            }
            else
            {
                var outline = stroke.OutlinePath();
                if (!outline.IsEmpty)
                {
                    if (RepresentationModeNames.IncludesFill(stroke.RepresentationMode))
                    {
                        using var region = FillRegionPath(stroke, outline);
                        if (!region.IsEmpty)
                            DrawStrokeFill(canvas, stroke, region, live);
                    }
                    if (RepresentationModeNames.IncludesStroke(stroke.RepresentationMode))
                    {
                        using var fill = new SKPaint { Color = ink, IsAntialias = true };
                        canvas.DrawPath(outline, fill);
                        using var edge = new SKPaint
                        {
                            Color = ink.WithAlpha(255), IsStroke = true, IsAntialias = true,
                            StrokeWidth = 1f / (float)_magnification,
                        };
                        canvas.DrawPath(outline, edge);
                    }
                }
            }
        }
        catch (Exception)
        {
            using var fallback = new SKPaint
            {
                Color = ink, IsStroke = true, IsAntialias = true,
                StrokeWidth = 1.5f / (float)_magnification,
            };
            using var path = new SKPath();
            if (stroke.Points.Count > 0)
            {
                path.MoveTo((float)stroke.Points[0].X, (float)stroke.Points[0].Y);
                foreach (var p in stroke.Points.Skip(1))
                    path.LineTo((float)p.X, (float)p.Y);
                canvas.DrawPath(path, fallback);
            }
        }

        if (live)
        {
            // The live spine and its deposited points stay visible
            // over the swept fill while drawing.
            using var spinePaint = new SKPaint
            {
                Color = ink.WithAlpha(140), IsStroke = true, IsAntialias = true,
                StrokeWidth = 1.2f / (float)_magnification,
            };
            using var spinePath = new SKPath();
            spinePath.MoveTo((float)_livePoints[0].X, (float)_livePoints[0].Y);
            foreach (var p in _livePoints.Skip(1))
                spinePath.LineTo((float)p.X, (float)p.Y);
            // The trailing segment: from the last deposited point to
            // the cursor, where the trailing point rides (and where a
            // pending arc's through/end point will land).
            spinePath.LineTo(_cursor.X, _cursor.Y);
            canvas.DrawPath(spinePath, spinePaint);
            using var dotFill = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var dotEdge = new SKPaint
            {
                Color = ink, IsStroke = true, IsAntialias = true,
                StrokeWidth = 1.2f / (float)_magnification,
            };
            foreach (var p in _livePoints)
            {
                canvas.DrawCircle((float)p.X, (float)p.Y, 3.5f, dotFill);
                canvas.DrawCircle((float)p.X, (float)p.Y, 3.5f, dotEdge);
            }
        }
    }

    // The region a stroke's fill paints into. Open stroke: its
    // swept outline (the only closed region it has — FM fills the
    // drawable's path the same way). Closed stroke: the union of
    // the outline with the closed spine region, so the fill meets
    // the body with no paper hairline between them.
    private SKPath FillRegionPath(DocStroke stroke, SKPath outline)
    {
        if (!stroke.Closed)
            return new SKPath(outline);
        var spine = stroke.SpineSamples();
        if (spine.Count < 3)
            return new SKPath(outline);
        using var spinePath = new SKPath();
        spinePath.MoveTo((float)spine[0].X, (float)spine[0].Y);
        foreach (var p in spine.Skip(1))
            spinePath.LineTo((float)p.X, (float)p.Y);
        spinePath.Close();
        var region = new SKPath();
        if (spinePath.Op(outline, SKPathOp.Union, region))
            return region;
        region.Dispose();
        return new SKPath(outline);
    }

    // Paint one stroke's fill into the region, per its ink's
    // paint-fill mode. The base colour is FM's rule: the main
    // colour fills in fill-only and stroke+fill; the second colour
    // fills in separate-fill mode. FM's non-solid display is
    // unfinished on the Mac (gradient hardcoded black-to-white at
    // 90 degrees, noise commented out, pattern/hatching empty);
    // the renderings here are the port's completion, drawn over a
    // wash of the base colour (gradient excepted — it is opaque),
    // all clipped to the region. Geometry comes from
    // FillGeometry in document coordinates.
    private void DrawStrokeFill(SKCanvas canvas, DocStroke stroke, SKPath region, bool live)
    {
        var ink = stroke.Ink;
        var baseColor = ink.RepresentationMode == RepresentationModeNames.SeparateFill
            ? ink.FillColor
            : ink.StrokeColor;
        if (live)
            baseColor = baseColor.WithAlpha(190);
        var bounds = region.Bounds;
        switch (ink.PaintFillMode)
        {
            case PaintFillModeKind.Gradient:
            {
                var theta = ink.GradientAngle * Math.PI / 180.0;
                // FM's angle convention (NSGradient): 0 = left to
                // right, 90 = bottom to top. In y-down document
                // space the direction of travel is (cos, -sin).
                var dir = new Vec2(Math.Cos(theta), -Math.Sin(theta));
                var cx = (bounds.Left + bounds.Right) / 2.0;
                var cy = (bounds.Top + bounds.Bottom) / 2.0;
                var half = (Math.Abs(bounds.Width * dir.X) +
                            Math.Abs(bounds.Height * dir.Y)) / 2.0;
                if (half < 0.5) half = 0.5;
                var end = ink.GradientEndColor;
                if (live) end = end.WithAlpha(190);
                using var shader = SKShader.CreateLinearGradient(
                    new SKPoint((float)(cx - dir.X * half), (float)(cy - dir.Y * half)),
                    new SKPoint((float)(cx + dir.X * half), (float)(cy + dir.Y * half)),
                    new[] { baseColor, end }, null, SKShaderTileMode.Clamp);
                using var paint = new SKPaint { Shader = shader, IsAntialias = true };
                canvas.DrawPath(region, paint);
                break;
            }
            case PaintFillModeKind.Noise:
            {
                using (var wash = new SKPaint { Color = baseColor, IsAntialias = true })
                    canvas.DrawPath(region, wash);
                var save = canvas.Save();
                canvas.ClipPath(region);
                var speckles = FillGeometry.NoiseSpeckles(bounds,
                    ink.NoiseAmount, FillGeometry.StrokeSeed(stroke.SpineSamples()));
                foreach (var (rect, shade) in speckles)
                {
                    var color = shade < 0.5
                        ? AlternatePalettes.Blend(baseColor, (0.5 - shade) * 1.1, SKColors.Black)
                        : AlternatePalettes.Blend(baseColor, (shade - 0.5) * 1.1, SKColors.White);
                    if (live) color = color.WithAlpha(190);
                    using var paint = new SKPaint { Color = color, IsAntialias = false };
                    canvas.DrawRect(rect, paint);
                }
                canvas.RestoreToCount(save);
                break;
            }
            case PaintFillModeKind.Hatching:
            {
                using (var wash = new SKPaint
                       { Color = baseColor.WithAlpha(46), IsAntialias = true })
                    canvas.DrawPath(region, wash);
                var save = canvas.Save();
                canvas.ClipPath(region);
                using var paint = new SKPaint
                {
                    Color = baseColor, IsStroke = true, IsAntialias = true,
                    StrokeWidth = (float)ink.HatchingLineWidth,
                };
                using var lines = new SKPath();
                foreach (var (a, b) in FillGeometry.HatchLines(
                             bounds, ink.HatchingSpacing, ink.HatchingRotation))
                {
                    lines.MoveTo((float)a.X, (float)a.Y);
                    lines.LineTo((float)b.X, (float)b.Y);
                }
                canvas.DrawPath(lines, paint);
                canvas.RestoreToCount(save);
                break;
            }
            case PaintFillModeKind.Pattern:
            {
                using (var wash = new SKPaint
                       { Color = baseColor.WithAlpha(46), IsAntialias = true })
                    canvas.DrawPath(region, wash);
                var save = canvas.Save();
                canvas.ClipPath(region);
                var scale = ink.PatternScale;
                if (ink.PatternKind == "grid")
                {
                    using var paint = new SKPaint
                    {
                        Color = baseColor, IsStroke = true, IsAntialias = true,
                        StrokeWidth = 1f,
                    };
                    using var lines = new SKPath();
                    foreach (var (a, b) in FillGeometry.HatchLines(bounds, scale, 0))
                    {
                        lines.MoveTo((float)a.X, (float)a.Y);
                        lines.LineTo((float)b.X, (float)b.Y);
                    }
                    foreach (var (a, b) in FillGeometry.HatchLines(bounds, scale, 90))
                    {
                        lines.MoveTo((float)a.X, (float)a.Y);
                        lines.LineTo((float)b.X, (float)b.Y);
                    }
                    canvas.DrawPath(lines, paint);
                }
                else
                {
                    using var paint = new SKPaint { Color = baseColor, IsAntialias = true };
                    foreach (var centre in FillGeometry.PatternCentres(bounds, scale))
                    {
                        if (ink.PatternKind == "cross")
                        {
                            var arm = (float)(scale * 0.3);
                            using var plus = new SKPath();
                            plus.MoveTo((float)centre.X - arm, (float)centre.Y);
                            plus.LineTo((float)centre.X + arm, (float)centre.Y);
                            plus.MoveTo((float)centre.X, (float)centre.Y - arm);
                            plus.LineTo((float)centre.X, (float)centre.Y + arm);
                            using var strokePaint = new SKPaint
                            {
                                Color = baseColor, IsStroke = true, IsAntialias = true,
                                StrokeWidth = (float)Math.Max(1, scale * 0.08),
                            };
                            canvas.DrawPath(plus, strokePaint);
                        }
                        else // dots
                        {
                            canvas.DrawCircle((float)centre.X, (float)centre.Y,
                                (float)(scale * 0.18), paint);
                        }
                    }
                }
                canvas.RestoreToCount(save);
                break;
            }
            default: // Solid
                using (var paint = new SKPaint { Color = baseColor, IsAntialias = true })
                    canvas.DrawPath(region, paint);
                break;
        }
    }

    // ---------- rulers (fifth pass) ----------

    private void InvalidateCanvas()
    {
        PaperCanvas.InvalidateSurface();
        TopRulerCanvas?.InvalidateSurface();
        LeftRulerCanvas?.InvalidateSurface();
    }

    private void ApplyRulerVisibility()
    {
        if (RulerGrid is null)
            return;
        var show = DrawingSettings.Current.ShowRulers;
        RulerGrid.RowDefinitions[0].Height = show ? new GridLength(28) : new GridLength(0);
        RulerGrid.ColumnDefinitions[0].Width = show ? new GridLength(28) : new GridLength(0);
    }

    // The tick interval is the first step whose on-screen pitch is at
    // least 50 px, so the labels stay readable at every magnification
    // (50 pt at 100%, 25 pt at 400%, 200 pt at 25%).
    private static readonly double[] RulerSteps = { 10, 25, 50, 100, 200, 500, 1000 };

    private double RulerStep()
    {
        foreach (var step in RulerSteps)
            if (step * _magnification >= 50)
                return step;
        return 1000;
    }

    private void OnPaintTopRuler(object sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        var width = e.Info.Width;
        var height = e.Info.Height;
        canvas.Clear(new SKColor(44, 44, 46));
        var step = RulerStep();
        using var tick = new SKPaint
        {
            Color = new SKColor(150, 150, 155), StrokeWidth = 1, IsStroke = true,
        };
        using var font = new SKFont(SKTypeface.Default, 9);
        using var text = new SKPaint
        {
            Color = new SKColor(200, 200, 205), IsAntialias = true,
        };
        // Batch 1: the ruler reads document coordinates through
        // the view offset — ticks sit on document multiples of
        // the step, labelled with the document value.
        var firstV = Math.Floor(_viewOffsetX / step) * step;
        for (var v = firstV; ; v += step)
        {
            var x = (float)((v - _viewOffsetX) * _magnification);
            if (x > width)
                break;
            canvas.DrawLine(x, height - 7, x, height, tick);
            canvas.DrawText($"{v:0}", x + 2, 10, font, text);
            var minor = step / 5;
            for (var m = 1; m < 5; m++)
            {
                var mx = (float)((v + minor * m - _viewOffsetX) * _magnification);
                if (mx > width)
                    break;
                canvas.DrawLine(mx, height - 4, mx, height, tick);
            }
        }
        using var edge = new SKPaint { Color = new SKColor(90, 90, 95), StrokeWidth = 1 };
        canvas.DrawLine(0, height - 0.5f, width, height - 0.5f, edge);
        // The cursor's document position, marked on the ruler.
        var cx = (float)((_cursor.X - _viewOffsetX) * _magnification);
        if (cx >= 0 && cx <= width)
        {
            using var marker = new SKPaint
            {
                Color = new SKColor(10, 132, 255), IsAntialias = true,
            };
            using var path = new SKPath();
            path.MoveTo(cx - 4, height - 9);
            path.LineTo(cx + 4, height - 9);
            path.LineTo(cx, height - 1);
            path.Close();
            canvas.DrawPath(path, marker);
        }
    }

    private void OnPaintLeftRuler(object sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        var width = e.Info.Width;
        var height = e.Info.Height;
        canvas.Clear(new SKColor(44, 44, 46));
        var step = RulerStep();
        using var tick = new SKPaint
        {
            Color = new SKColor(150, 150, 155), StrokeWidth = 1, IsStroke = true,
        };
        using var font = new SKFont(SKTypeface.Default, 9);
        using var text = new SKPaint
        {
            Color = new SKColor(200, 200, 205), IsAntialias = true,
        };
        var firstV = Math.Floor(_viewOffsetY / step) * step;
        for (var v = firstV; ; v += step)
        {
            var y = (float)((v - _viewOffsetY) * _magnification);
            if (y > height)
                break;
            canvas.DrawLine(width - 7, y, width, y, tick);
            var label = $"{v:0}";
            var labelWidth = font.MeasureText(label, text);
            canvas.DrawText(label, width - 9 - labelWidth, y + 11, font, text);
            var minor = step / 5;
            for (var m = 1; m < 5; m++)
            {
                var my = (float)((v + minor * m - _viewOffsetY) * _magnification);
                if (my > height)
                    break;
                canvas.DrawLine(width - 4, my, width, my, tick);
            }
        }
        using var edge = new SKPaint { Color = new SKColor(90, 90, 95), StrokeWidth = 1 };
        canvas.DrawLine(width - 0.5f, 0, width - 0.5f, height, edge);
        var cy = (float)((_cursor.Y - _viewOffsetY) * _magnification);
        if (cy >= 0 && cy <= height)
        {
            using var marker = new SKPaint
            {
                Color = new SKColor(10, 132, 255), IsAntialias = true,
            };
            using var path = new SKPath();
            path.MoveTo(width - 9, cy - 4);
            path.LineTo(width - 9, cy + 4);
            path.LineTo(width - 1, cy);
            path.Close();
            canvas.DrawPath(path, marker);
        }
    }

    // ---------- physical keyboard (Windows) ----------
    //
    // Physical keys are taken from the native XAML root of this window so
    // they reach the one handler wherever focus sits inside the document
    // window. Every interactive element in the page is a Border with a tap
    // gesture (none is a focusable control), which is the Windows side of
    // FMPanel's becomesKeyOnlyIfNeeded discipline: clicking a chip, a
    // drawer control or an on-screen key cannot move keyboard focus away
    // from the window's key route.

#if WINDOWS
    private CanvasTipCursor? _tipCursor;
#endif
    // True while the pointer is over the paper canvas (touch
    // Entered/Exited): then the OS cursor shows the tip and the
    // in-canvas tip outline stands down.
    private bool _pointerOverCanvas;

    // The document point the physical pointer last steered to
    // (fed by both pointer channels through OnCanvasMove), and
    // whether the OS crosshair currently marks the acting point:
    // pointer over the canvas, the CursorManager's current
    // cursor is the Crosshair, and the document cursor sits on
    // the pointer's point. While that holds, the canvas does NOT
    // draw its own crosshair (pass 9's no-double rule); in every
    // other case the drawn crosshair marks the document cursor.
    private SKPoint _pointerDoc;
    private bool _osCrosshairOnPoint;

    // True when the tip is larger than the system cursor size:
    // the OS cursor is then blank (hide) and the canvas draws the
    // tip's true-size outline at the pointer (draw). See
    // RegenerateTipCursor.
    private bool _tipCursorOversize;

#if WINDOWS
    private bool _cursorManagerInstalled;
    private CursorManager? _cursorManager;

    [System.Runtime.InteropServices.DllImport("kernel32.dll",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string fileName);

    // Ninth pass — the cursor management system takes over the
    // island cursor. Pass 8's findings stand and are inherited
    // by CursorManager (CursorManager.cs), in short: (1)
    // InputSystemCursorShape has no None member, so custom
    // cursors are Win32 resources — in pass 9, a resource-only
    // CursorResources.dll holding fully transparent / crosshair
    // CURSOR resources (ids 101 / 102); since pass 10 they are
    // embedded in the exe itself at ids 218 / 217 (the [100, 118]
    // band loads as built-in cursors, and out-of-band ids in a
    // side DLL throw 0x80070716 — see CursorManager.cs), loaded
    // with InputDesktopResourceCursor.CreateFromModule, the
    // framework's own cursor type. (2) UIElement.ProtectedCursor
    // on the canvas view mirrors the manager's current cursor
    // (pass 11): the island's per-move processing consults the
    // element cursor during pointer movement, so the two slots
    // must agree. Pass 8 measured it unconsulted while parked;
    // passes 9-10 set it to the manager's Blank "for
    // completeness", and the black-square diagnostic (2026-11-30)
    // showed that during movement the Blank then beat the island
    // cursor for the whole motion — and rendered through that
    // path as a solid black square. Leaving it unset instead
    // lets the framework default (the standard arrow) win for
    // the whole motion (pass 11 completion measurement: arrow
    // for 6,893/6,893 streamed samples, no black). The manager
    // therefore mirrors: AttachElementCursor at install, and
    // every Set/Reassert re-applies the same cursor to both
    // slots. (3) The mechanism is the
    // ContentIsland's InputPointerSource.Cursor: a Cross set
    // there sampled as the cross handle over the canvas. That
    // cursor is window-wide, so this method only captures the
    // pointer source and hands it to the CursorManager; the
    // POLL applies the managed cursor exactly while its canvas
    // gate passes and the explicit Arrow when it stops passing.
    // That gate is what scopes the managed
    // cursor to the canvas: drawers, rulers, the titlebar band
    // and every other window keep the normal arrow.
    // Retried by callers until armed (the platform view /
    // XamlRoot may not exist on the first attempt).
    private void TryInstallCursorManager()
    {
        if (_cursorManagerInstalled)
            return;
        try
        {
            if (PaperCanvas.Handler?.PlatformView is not
                Microsoft.UI.Xaml.FrameworkElement nativeCanvas)
                return;
            var island = nativeCanvas.XamlRoot?.ContentIsland;
            if (island is null)
            {
                CanvasTipCursor.Log(
                    "cursor manager: XamlRoot/ContentIsland not ready, retrying");
                return;
            }
            var source = Microsoft.UI.Input.InputPointerSource
                .GetForIsland(island);
            _cursorManager = new CursorManager(source);
            // Pass 11: the canvas view's ProtectedCursor mirrors
            // the manager's current cursor (see note (2) above).
            // Set to a different cursor (the passes 9-10 Blank)
            // it displaces the managed cursor for the whole of a
            // movement; left unset, the framework's default arrow
            // does. Mirrored, the per-move assertion and the
            // parked slot present the same managed cursor.
            _cursorManager.AttachElementCursor(nativeCanvas);
            _cursorManagerInstalled = true;
            CanvasTipCursor.Log(
                "cursor management armed (pass 9): CursorManager owns " +
                $"the island InputPointerSource (island id {island.Id}); " +
                "element ProtectedCursor mirrors the managed cursor " +
                "(pass 11); poll applies Crosshair/Blank over canvas, " +
                "explicit Arrow off it");
        }
        catch (Exception ex)
        {
            CanvasTipCursor.Log(
                $"cursor manager install FAILED: {ex.GetType().Name} hr=0x{ex.HResult:X8}: {ex.Message}");
        }
    }
#endif

    // The tip cursor needs the canvas' platform view, which may
    // not exist on the first attach attempt; retry on every call
    // until it installs.
    private void TryInstallTipCursor()
    {
#if WINDOWS
        if (_tipCursor is not null)
            return;
        try
        {
            if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window nativeWindow)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(nativeWindow);
                _tipCursor = CanvasTipCursor.Install(hwnd, CanvasClientRectPx);
                if (_tipCursor is not null)
                {
                    _tipCursor.InstallOnTop(hwnd);
                    RegenerateTipCursor();
                }
            }
        }
        catch
        {
            // The custom cursor is the canvas' pointer presentation;
            // a failure here must never take the page down (and is
            // reported by the cursor's own diagnostic log).
        }
#endif
    }

    // Render the current brush tip (Marker Settings: shape, width x
    // height %, azimuth, ink colour) as the OS cursor's image. The
    // rotated tip is centred in the bitmap; the hotspot is the
    // centre — the tip's own centre, where deposits land.
    private void RegenerateTipCursor()
    {
#if WINDOWS
        if (_tipCursor is null)
            return;
        var ms = MarkerSettings.Current;
        // The cursor is a screen object: the tip's on-screen size
        // is its document size times the magnification.
        var w = Math.Max(2.0, ms.BrushWidth) * _magnification;
        var h = Math.Max(2.0, ms.TipHeight) * _magnification;
        var azimuth = ms.AzimuthDegrees * Math.PI / 180.0;
        var cos = Math.Abs(Math.Cos(azimuth));
        var sin = Math.Abs(Math.Sin(azimuth));
        var boxW = ms.BrushTip is BrushTipKind.Uniform or BrushTipKind.UniformPath
            ? w
            : w * cos + h * sin;
        var boxH = ms.BrushTip is BrushTipKind.Uniform or BrushTipKind.UniformPath
            ? w
            : w * sin + h * cos;
        // Platform cap: Windows presents cursors at the system
        // cursor size (SM_CXCURSOR, 32 px at 100% scaling on the
        // test rig). A tip larger than that would be scaled down
        // by the OS and misrepresent its true size, so past the cap
        // the port switches to hide-and-draw: a blank (transparent)
        // OS cursor plus the tip's true-size outline drawn on the
        // canvas at the pointer. The switch is logged, not silent.
        var cap = CanvasTipCursor.SystemCursorSize;
        if (Math.Max(boxW, boxH) > cap)
        {
            if (!_tipCursorOversize)
                CanvasTipCursor.Log(
                    $"tip oversize {boxW:0}x{boxH:0} px exceeds system cursor {cap} px: hide-and-draw fallback");
            _tipCursorOversize = true;
            _tipCursor.UpdateBlank();
            return;
        }
        _tipCursorOversize = false;
        const double pad = 4;
        var scale = Math.Min(1.0, 240.0 / Math.Max(boxW, boxH));
        var bitmapW = Math.Max(4, (int)Math.Ceiling((boxW + pad * 2) * scale));
        var bitmapH = Math.Max(4, (int)Math.Ceiling((boxH + pad * 2) * scale));
        using var bitmap = new SKBitmap(bitmapW, bitmapH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(bitmapW / 2f, bitmapH / 2f);
            canvas.Scale((float)scale);
            canvas.RotateDegrees((float)ms.AzimuthDegrees);
            var ink = ms.InkColor;
            var inkColor = new SKColor(
                (byte)(ink.Red * 255), (byte)(ink.Green * 255),
                (byte)(ink.Blue * 255), (byte)(ink.Alpha * 255));
            using var fill = new SKPaint
            {
                Color = inkColor.WithAlpha(90), IsAntialias = true,
            };
            using var edge = new SKPaint
            {
                Color = inkColor, IsStroke = true, IsAntialias = true,
                StrokeWidth = 2f / (float)scale,
            };
            var fw = (float)w;
            var fh = (float)h;
            switch (ms.BrushTip)
            {
                case BrushTipKind.Ellipse:
                    canvas.DrawOval(0, 0, fw / 2, fh / 2, fill);
                    canvas.DrawOval(0, 0, fw / 2, fh / 2, edge);
                    break;
                case BrushTipKind.Rectangle:
                    canvas.DrawRect(-fw / 2, -fh / 2, fw, fh, fill);
                    canvas.DrawRect(-fw / 2, -fh / 2, fw, fh, edge);
                    break;
                default:
                    canvas.DrawCircle(0, 0, fw / 2, fill);
                    canvas.DrawCircle(0, 0, fw / 2, edge);
                    break;
            }
            canvas.Flush();
        }
        _tipCursor.UpdateTip(bitmap, bitmapW / 2, bitmapH / 2);
#endif
    }

    // The paper canvas' bounds in window-client PHYSICAL pixels —
    // the rectangle CanvasTipCursor hit-tests the pointer against.
    private (double X, double Y, double Width, double Height)? CanvasClientRectPx()
    {
        var dip = CanvasDipRect();
        if (dip is null)
            return null;
        var (x, y, width, height, scale) = dip.Value;
        return (x * scale, y * scale, width * scale, height * scale);
    }

    // The paper canvas' bounds in window-client DIPs plus the
    // rasterization scale.
    private (double X, double Y, double Width, double Height, double Scale)? CanvasDipRect()
    {
#if WINDOWS
        try
        {
            if (PaperCanvas.Handler?.PlatformView is not Microsoft.UI.Xaml.FrameworkElement element ||
                element.XamlRoot is null)
                return null;
            var origin = element.TransformToVisual(null)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            return (origin.X, origin.Y, element.ActualWidth, element.ActualHeight,
                element.XamlRoot.RasterizationScale);
        }
        catch
        {
            return null;
        }
#else
        return null;
#endif
    }

    private void AttachNativeKeyHandlers()
    {
#if WINDOWS
        TryInstallTipCursor();
        TryInstallBridgePointer();
        TryInstallWindowChrome();
        StartPointerPoll();
        if (_nativeKeyHandlersAttached)
            return;
        // Preferred root: the native window's Content (the true XAML root
        // of this window). Fallback: climb from the page's platform view.
        Microsoft.UI.Xaml.FrameworkElement? root = null;
        if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window nativeWindow &&
            nativeWindow.Content is Microsoft.UI.Xaml.FrameworkElement contentRoot)
        {
            root = contentRoot;
        }
        else if (Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement element)
        {
            root = element;
            while (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(root) is Microsoft.UI.Xaml.FrameworkElement parent)
                root = parent;
        }
        if (root is null)
            return;
        root.AddHandler(Microsoft.UI.Xaml.UIElement.KeyDownEvent,
            new Microsoft.UI.Xaml.Input.KeyEventHandler(OnNativeKeyDown), true);
        root.AddHandler(Microsoft.UI.Xaml.UIElement.KeyUpEvent,
            new Microsoft.UI.Xaml.Input.KeyEventHandler(OnNativeKeyUp), true);
        _nativeKeyHandlersAttached = true;
#endif
    }

#if WINDOWS
    private void OnNativeKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        var identity = MapVirtualKey(args.Key);
        if (identity is null)
            return;
        // Resync modifiers from global key state: a keyup that
        // happened while another window (e.g. the Save picker)
        // held focus never reaches this handler, and a stale
        // "Control down" would silently turn later keys into
        // Ctrl+keys (it ate an arc deposit in the pass-7 harness:
        // plain 6 and A arrived as Ctrl+6 / Ctrl+A).
        _physicalControlDown = PointerPoll.KeyDown(0x11);
        _physicalShiftDown = PointerPoll.KeyDown(0x10);
        _physicalAltDown = PointerPoll.KeyDown(0x12);
        if (identity == "Control")
            _physicalControlDown = true;
        else if (identity == "Shift")
            _physicalShiftDown = true;
        else if (identity == "Alt")
            _physicalAltDown = true;
        _physicalDown.Add(identity);
        SetKeyVisual(identity, true);

        if (identity is not ("Control" or "Shift" or "Alt"))
        {
            HandleKeyClick(
                new KeyStroke(identity, _physicalControlDown, _physicalShiftDown,
                    _physicalAltDown),
                KeySource.Physical, args.KeyStatus.WasKeyDown);
        }
        args.Handled = true;
    }

    private void OnNativeKeyUp(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        var identity = MapVirtualKey(args.Key);
        if (identity is null)
            return;
        // Same resync as keydown, for the modifiers not being
        // released by this very event.
        if (identity != "Control")
            _physicalControlDown = PointerPoll.KeyDown(0x11);
        if (identity != "Shift")
            _physicalShiftDown = PointerPoll.KeyDown(0x10);
        if (identity != "Alt")
            _physicalAltDown = PointerPoll.KeyDown(0x12);
        if (identity == "Control")
            _physicalControlDown = false;
        else if (identity == "Shift")
            _physicalShiftDown = false;
        else if (identity == "Alt")
            _physicalAltDown = false;
        _physicalDown.Remove(identity);
        SetKeyVisual(identity, identity == "Control" && _onScreenControlLatch);
        args.Handled = true;
    }

    private static string? MapVirtualKey(VirtualKey key) => key switch
    {
        VirtualKey.Left => "Left",
        VirtualKey.Right => "Right",
        VirtualKey.Up => "Up",
        VirtualKey.Down => "Down",
        VirtualKey.Escape => "Escape",
        VirtualKey.Space => "Space",
        VirtualKey.Enter => "Enter",
        VirtualKey.Back => "Backspace",
        VirtualKey.Delete => "Delete",
        VirtualKey.Tab => "Tab",
        VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl => "Control",
        VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift => "Shift",
        VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu => "Alt",
        VirtualKey.Number0 => "0",
        VirtualKey.Number1 => "1",
        VirtualKey.Number2 => "2",
        VirtualKey.Number3 => "3",
        VirtualKey.Number4 => "4",
        VirtualKey.Number5 => "5",
        VirtualKey.Number6 => "6",
        VirtualKey.Number7 => "7",
        VirtualKey.Number8 => "8",
        VirtualKey.Number9 => "9",
        // Keypad digits keep their own identities (pass 12): FM
        // binds them to the brush-angle compass, NOT the palette.
        VirtualKey.NumberPad0 => "NumPad0",
        VirtualKey.NumberPad1 => "NumPad1",
        VirtualKey.NumberPad2 => "NumPad2",
        VirtualKey.NumberPad3 => "NumPad3",
        VirtualKey.NumberPad4 => "NumPad4",
        VirtualKey.NumberPad5 => "NumPad5",
        VirtualKey.NumberPad6 => "NumPad6",
        VirtualKey.NumberPad7 => "NumPad7",
        VirtualKey.NumberPad8 => "NumPad8",
        VirtualKey.NumberPad9 => "NumPad9",
        _ => MapVirtualKeyFallback(key),
    };

    private static string? MapVirtualKeyFallback(VirtualKey key)
    {
        var name = key.ToString();
        if (name.Length == 1 && name[0] is >= 'A' and <= 'Z')
            return name;
        return (int)key switch
        {
            186 => ";",
            187 => "=",
            188 => ",",
            189 => "-",
            190 => ".",
            191 => "/",
            192 => "`",
            219 => "[",
            220 => "\\",
            221 => "]",
            222 => "'",
            _ => null,
        };
    }
#endif
}
