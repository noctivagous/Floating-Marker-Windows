using Microsoft.Maui.Storage;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using FloatingMarkerWindows.Engine;
#if WINDOWS
using Windows.System;
#endif

namespace FloatingMarkerWindows;

// Floating Marker's document window: an in-window titlebar band, a paper
// canvas, and the Ink Tray / Layers / Keyboard interior drawers. The
// drawers are overlays in this window, following FMInteriorPanel's role in
// the Mac app; Marker Settings and Drawing Settings remain free windows.
//
// Key-click mapping used here (FM titlebar hints -> Windows):
//   Ink Tray:  K     (FM chip: "Ink Tray · K")
//   Layers:    L     (FM chip: "Layers · L")
//   Shading:   Ctrl+H (FM chip: "Shading · ^H")
//   Keyboard:  Ctrl+K (FM uses Command+K; Windows uses Ctrl+K)
// K and L keep those FM drawer bindings, so cursor movement is the arrow
// keys plus H (left) and J (down); K/L are not also HJKL movement keys.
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
//   Ctrl+S  Save .fmkr    Ctrl+O  Open .fmkr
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
// Arc by three points (fifth pass): FM's key is 6 ("Arc By Three
// Points": pressed at three locations — start, through, end;
// LineWorkInteractionEntity.arcByThreePointsKeyPress). In this port's
// deposit model: with points already down, the last point is the
// start and two 6-presses deposit the through (arcByThreeP1) and end
// (arcByThreeP2) points; from an empty stroke the first 6 deposits
// the start as a hard corner. Sequencing follows NibGlider's
// PathDrawingSession: any other point key while the end is pending
// completes the arc as its end, and Escape/Q cancels only the arc's
// own points, never the rest of the live stroke.
public partial class DocumentPage : ContentPage
{
    private enum KeySource { Physical, OnScreen, Control }

    private readonly record struct KeyStroke(string Identity, bool Control, bool Shift);

    private sealed record FmKey(string Identity, string Caption);

    private const double CursorStep = 10;
    private const double InkTrayHeight = 104;
    private const double LayersWidth = 292;
    private const double KeyboardHeight = 196;

    private readonly Dictionary<string, Border> _keyViews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _chipViews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _swatchViews = new(StringComparer.Ordinal);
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
    private string? _currentFilePath;
    private string _inkColorName = "Black";
    private bool _inkOpen = true;
    private bool _layersOpen = true;
    private bool _keyboardOpen = true;
    private bool _shadingOn;
    private bool _magnificationMenuOpen;
    private double _magnification = 1.0;
    private bool _physicalControlDown;
    private bool _physicalShiftDown;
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
        BuildTitlebarControls();
        BuildInkTray();
        BuildLayers();
        BuildMagnificationOptions();
        BuildKeyboardPanel();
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
        };
        Appearing += (_, _) => AttachNativeKeyHandlers();
        HandlerChanged += (_, _) => AttachNativeKeyHandlers();
    }

    // ---------- titlebar band and controls ----------

    private void BuildTitlebarControls()
    {
        AddChip("Open", "OpenChip", () => _ = OpenDocumentAsync());
        AddChip("Save", "SaveChip", () => _ = SaveDocumentAsync());
        AddChip("Ink Tray · K", "InkTrayChip",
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
        SetChipState("LayersChip", _layersOpen);
        SetChipState("ShadingChip", _shadingOn);
    }

    private void SetChipState(string automationId, bool selected)
    {
        if (_chipViews.TryGetValue(automationId, out var chip))
            chip.BackgroundColor = selected ? ChipSelectedBackground : ChipBackground;
    }

    // ---------- interior drawer content ----------

    private void BuildInkTray()
    {
        foreach (var (name, color) in new[]
                 {
                     ("Black", "#202020"), ("Blue", "#246BFD"), ("Red", "#D64541"),
                     ("Green", "#2E9E5B"), ("Gold", "#C99700"),
                 })
        {
            var swatch = new Border
            {
                AutomationId = $"InkSwatch{name}",
                WidthRequest = 28,
                HeightRequest = 28,
                BackgroundColor = Color.FromArgb(color),
                Stroke = Colors.Transparent,
                StrokeThickness = 2,
            };
            SemanticProperties.SetDescription(swatch, $"Ink {name}");
            var capturedName = name;
            var capturedColor = color;
            swatch.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    _inkColorName = capturedName;
                    InkTrayDetail.Text = $"{capturedName} ink · Rectangle marker";
                    RefreshSwatches();
                    UpdateStatus();
                }),
            });
            _swatchViews[capturedName] = swatch;
            InkSwatches.Add(swatch);
            _ = capturedColor;
        }
        RefreshSwatches();
    }

    private void RefreshSwatches()
    {
        foreach (var (name, swatch) in _swatchViews)
            swatch.Stroke = name == _inkColorName ? Colors.White : Colors.Transparent;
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
        foreach (var percent in new[] { 25, 50, 100, 150, 200, 250, 300, 400 })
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
                    _magnification = captured / 100.0;
                    _magnificationMenuOpen = false;
                    MagnificationMenu.IsVisible = false;
                    RefreshMagnificationOptions();
                    OnPropertyChanged(nameof(MagnificationLabelText));
                    InvalidateCanvas();
                    UpdateStatus();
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
                new FmKey("J", "Shape in Quad"), new FmKey("K", "Grid Color Picker Toggle"),
                new FmKey("L", "Grid Color Picker Toggle"),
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
        else if (stroke.Control && identity == "D" && SelectedStroke is not null)
        {
            DuplicateSelected();
        }
        else if (stroke.Control && identity == "S")
        {
            _ = SaveDocumentAsync();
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
        else if (!stroke.Control && identity == "Tab" && _livePoints.Count == 0)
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
        else if (!stroke.Control && TryDrawingKey(identity))
        {
            // Handled by the drawing dispatch (deposit / finish /
            // cancel / erase / undo / redo).
        }
        else if (!stroke.Control && identity == "K")
        {
            ToggleInkDrawer();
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
        "Down" or "J" => (0, CursorStep),
        _ => (0, 0),
    };

    // Cursor movement: arrows plus H (left) and J (down); K and L are
    // FM's drawer keys, not movement keys. While carting, the carried
    // stroke is translated by the cursor's actual (clamped) delta.
    private void MoveCursor(string identity, bool carry)
    {
        var (dx, dy) = MovementDelta(identity);
        if (dx == 0 && dy == 0)
            return;
        _cursor = new SKPoint(
            (float)Math.Clamp(_cursor.X + dx, 0, 1200),
            (float)Math.Clamp(_cursor.Y + dy, 0, 900));
        if (carry && SelectedStroke is { } carried)
        {
            var ddx = _cursor.X - _carryLast.X;
            var ddy = _cursor.Y - _carryLast.Y;
            if (ddx != 0 || ddy != 0)
            {
                foreach (var p in carried.Points)
                {
                    p.X += ddx;
                    p.Y += ddy;
                }
                carried.Invalidate();
                _document.NotifyChanged();
            }
            _carryLast = _cursor;
        }
        InvalidateCanvas();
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
        _editUndoTag = null;
        InvalidateCanvas();
    }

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
        _selLayer = hit.Layer;
        _selStroke = hit.Stroke;
        _selPoint = -1;
        _mode = EditMode.Selected;
        _editUndoTag = null;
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
        if (SelectedStroke is null)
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
        if (SelectedStroke is null)
            return;
        _document.PushUndoSnapshot();
        _document.RemoveStrokeAt(_selLayer, _selStroke);
        ResetEditState();
    }

    private void DuplicateSelected()
    {
        var source = SelectedStroke;
        if (source is null)
            return;
        _document.PushUndoSnapshot();
        var copy = source.Clone();
        foreach (var p in copy.Points)
        {
            p.X += 20;
            p.Y += 20;
        }
        _document.InsertStrokeAt(_selLayer, _selStroke + 1, copy);
        _selStroke += 1;
        _mode = EditMode.Selected;
        _selPoint = -1;
        _editUndoTag = null;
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
        p.X = Math.Clamp(p.X + dx, 0, 1200);
        p.Y = Math.Clamp(p.Y + dy, 0, 900);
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

    // ---------- drawing (fourth pass) ----------

    // FM's drawing keys, per the Keyboard Panel definitions. Returns
    // true when the key was a drawing key. See the mapping table at
    // the top of this file.
    private bool TryDrawingKey(string identity)
    {
        switch (identity)
        {
            case "F": DepositPoint(DocPointKind.BSpline); return true;
            case "S": DepositPoint(DocPointKind.BSpline); return true;
            case "D": DepositPoint(DocPointKind.RoundedCorner); return true;
            case "G": DepositPoint(DocPointKind.HardCorner); return true;
            case "E": DepositPoint(DocPointKind.RoundedCornerBowedLine, CurrentBow(facingA: true)); return true;
            case "C": DepositPoint(DocPointKind.RoundedCornerBowedLine, CurrentBow(facingA: false)); return true;
            case "T": DepositPoint(DocPointKind.HardCornerBowedLine, CurrentBow(facingA: true)); return true;
            case "B": DepositPoint(DocPointKind.HardCornerBowedLine, CurrentBow(facingA: false)); return true;
            case "A": FinishStroke(closed: false); return true;
            case "R": FinishStroke(closed: true); return true;
            case "W": StampStroke(); return true;
            case "6": ArcKeyPress(); return true;
            case "Q": CancelLiveStroke(); return true;
            case "Escape": CancelLiveStroke(); return true;
            case "Backspace": EraseLastLivePoint(); return true;
            case "Z":
                // While drawing, Z erases the last live point (FM's
                // Erase Last Live Point); otherwise it is Undo, as the
                // Keyboard Panel's Z key is captioned.
                if (_livePoints.Count > 0) EraseLastLivePoint();
                else { _document.Undo(); ResetEditState(); }
                return true;
            case "X": _document.Redo(); ResetEditState(); return true;
            default: return false;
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

    private void FinishStroke(bool closed)
    {
        // An unfinished arc never commits: its own points are dropped
        // first (an unpaired arcByThreeP1 cannot be resolved).
        if (_arcStage != ArcStage.None)
            CancelArcSequence();
        if (_livePoints.Count == 0)
            return;
        var ms = MarkerSettings.Current;
        var stroke = new DocStroke
        {
            InkColor = FmkrFile.ToSk(ms.InkColor),
            Tip = ms.BrushTip,
            Closed = closed,
            RepresentationMode = ms.RepresentationMode,
        };
        stroke.Points.AddRange(_livePoints);
        _livePoints.Clear();
        _liveStrokeCache = null;
        // CommitStroke fires the document's Changed event, which
        // redraws the canvas and refreshes the status readout.
        _document.CommitStroke(stroke);
    }

    private void StampStroke()
    {
        if (_livePoints.Count == 0)
            return;
        var last = _livePoints[^1].Clone();
        FinishStroke(closed: false);
        _livePoints.Add(last);
        InvalidateCanvas();
        UpdateStatus();
    }

    private void CancelLiveStroke()
    {
        // With an arc sequence open, Q/Escape cancels only the arc's
        // own points; a second press quits the stroke itself.
        if (_arcStage != ArcStage.None)
        {
            CancelArcSequence();
            return;
        }
        if (_livePoints.Count == 0)
            return;
        _livePoints.Clear();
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

    private async Task SaveDocumentAsync()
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
                _currentFilePath = file.Path;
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
            _currentFilePath = path;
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
            nameof(MarkerSettings.RepresentationMode) => m.RepresentationMode,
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
                or nameof(MarkerSettings.InkColor))
            {
                InvalidateCanvas();
            }
            UpdateStatus();
        });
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
        if (stroke is null)
            return "none";
        var text = $"Stroke {_selStroke + 1} · {_document.Layers[_selLayer].Name} · " +
                   $"{stroke.Points.Count} points";
        return _mode switch
        {
            EditMode.PointEditing when _selPoint >= 0 && _selPoint < stroke.Points.Count =>
                $"{text} · Point {_selPoint + 1}/{stroke.Points.Count} " +
                $"{stroke.Points[_selPoint].TypeString}",
            EditMode.Carrying => $"{text} · Carrying",
            _ => text,
        };
    }

    private void UpdateStatus()
    {
        var settings = DrawingSettings.Current;
        StatusLabel.Text =
            $"Last key: {_lastKey} · Cursor: {_cursor.X:0}, {_cursor.Y:0} · " +
            $"Step: {CursorStep:0} · Zoom: {_magnification * 100:0}% · " +
            $"Grid: {settings.GridSpacing:0} pt · " +
            $"Points: {_livePoints.Count} · Strokes: {_document.StrokeCount} · " +
            $"Selection: {SelectionText()} · Layer: {_activeLayer}" +
            (_arcStage == ArcStage.Through ? " · Arc: through point next" :
             _arcStage == ArcStage.End ? " · Arc: end point next" : "") +
            (string.IsNullOrEmpty(_lastSetting) ? "" : $" · Set: {_lastSetting}");
    }

    private static void WriteKeyLog(KeySource source, KeyStroke stroke, bool isRepeat)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "FloatingMarkerWindows-keylog.txt");
            File.AppendAllText(path,
                $"{DateTimeOffset.Now:O} source={source} key={stroke.Identity} " +
                $"control={stroke.Control} shift={stroke.Shift} repeat={isRepeat}\n");
        }
        catch
        {
            // Diagnostic log only; never let it affect the document.
        }
    }

    // ---------- drawer animation ----------

    private void ToggleInkDrawer()
    {
        _inkOpen = !_inkOpen;
        AnimateDrawer(InkTrayDrawer, _inkOpen, InkTrayHeight, horizontal: false);
        RefreshChipStates();
    }

    private void ToggleLayersDrawer()
    {
        _layersOpen = !_layersOpen;
        AnimateDrawer(LayersDrawer, _layersOpen, LayersWidth, horizontal: true);
        RefreshChipStates();
    }

    private void ToggleKeyboardDrawer()
    {
        _keyboardOpen = !_keyboardOpen;
        AnimateDrawer(KeyboardDrawer, _keyboardOpen, KeyboardHeight, horizontal: false);
        RefreshChipStates();
    }

    private void AnimateDrawer(Border drawer, bool opening, double target, bool horizontal)
    {
        if (opening)
            drawer.IsVisible = true;
        var start = horizontal ? drawer.WidthRequest : drawer.HeightRequest;
        if (start < 0)
            start = opening ? 0 : target;
        var animation = new Animation(v =>
        {
            if (horizontal)
                drawer.WidthRequest = v;
            else
                drawer.HeightRequest = v;
        }, start, opening ? target : 0);
        animation.Commit(this, $"drawer-{drawer.AutomationId}-{Guid.NewGuid():N}",
            16, 110, Easing.CubicOut, (_, _) =>
            {
                if (!opening)
                    drawer.IsVisible = false;
            });
    }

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

        var docWidth = (float)(info.Width / _magnification);
        var docHeight = (float)(info.Height / _magnification);
        // Paper colour and grid come from Drawing Settings.
        var ds = DrawingSettings.Current;
        var bg = ds.DocumentBackground;
        using (var paper = new SKPaint
               {
                   Color = new SKColor(
                       (byte)(bg.Red * 255), (byte)(bg.Green * 255),
                       (byte)(bg.Blue * 255), (byte)(bg.Alpha * 255)),
               })
            canvas.DrawRect(0, 0, docWidth, docHeight, paper);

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
            for (var x = step; x < docWidth; x += step)
                canvas.DrawLine(x, 0, x, docHeight, grid);
            for (var y = step; y < docHeight; y += step)
                canvas.DrawLine(0, y, docWidth, y, grid);
        }

        using var border = new SKPaint
        {
            Color = new SKColor(160, 160, 160), IsStroke = true,
            StrokeWidth = 1.5f / (float)_magnification,
        };
        canvas.DrawRect(0.5f, 0.5f, docWidth - 1, docHeight - 1, border);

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

        // The selection, over the committed strokes: outline traced,
        // bounding box dashed, points marked (fifth pass).
        if (SelectedStroke is { } selectedStroke &&
            _selLayer >= 0 && _selLayer < _document.Layers.Count &&
            !_document.Layers[_selLayer].IsHidden)
        {
            DrawSelectionOverlay(canvas, selectedStroke);
        }

        // Marker tip outline at the cursor (Marker Settings): the
        // tip's width, height (width x height %), shape and azimuth,
        // stroked in the current ink colour. Azimuth rotates the tip
        // clockwise from up, as on FM's circular slider.
        var ms = MarkerSettings.Current;
        var ink = ms.InkColor;
        var inkColor = new SKColor(
            (byte)(ink.Red * 255), (byte)(ink.Green * 255),
            (byte)(ink.Blue * 255), (byte)(ink.Alpha * 255));
        canvas.Save();
        canvas.Translate(_cursor);
        canvas.RotateDegrees((float)ms.AzimuthDegrees);
        using (var tipFill = new SKPaint
               {
                   Color = inkColor.WithAlpha(36), IsAntialias = true,
               })
        using (var tipStroke = new SKPaint
               {
                   Color = inkColor.WithAlpha(210), IsStroke = true,
                   IsAntialias = true,
                   StrokeWidth = 1.4f / (float)_magnification,
               })
        {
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
        }
        canvas.Restore();

        // Key-click crosshair cursor, in document coordinates.
        using var hair = new SKPaint
        {
            Color = new SKColor(30, 100, 220), IsStroke = true, IsAntialias = true,
            StrokeWidth = 1.6f / (float)_magnification,
        };
        canvas.DrawLine(_cursor.X - 13, _cursor.Y, _cursor.X + 13, _cursor.Y, hair);
        canvas.DrawLine(_cursor.X, _cursor.Y - 13, _cursor.X, _cursor.Y + 13, hair);
        canvas.DrawCircle(_cursor.X, _cursor.Y, 3.5f, hair);
        canvas.Restore();
    }

    private void DrawSelectionOverlay(SKCanvas canvas, DocStroke stroke)
    {
        var accent = new SKColor(10, 132, 255);
        try
        {
            var outline = stroke.OutlinePath();
            if (!outline.IsEmpty)
            {
                using var edge = new SKPaint
                {
                    Color = accent, IsStroke = true, IsAntialias = true,
                    StrokeWidth = 2f / (float)_magnification,
                };
                canvas.DrawPath(outline, edge);
                var b = outline.Bounds;
                using var box = new SKPaint
                {
                    Color = accent.WithAlpha(140), IsStroke = true, IsAntialias = true,
                    StrokeWidth = 1f / (float)_magnification,
                    PathEffect = SKPathEffect.CreateDash(
                        new[] { 6f / (float)_magnification, 4f / (float)_magnification }, 0),
                };
                canvas.DrawRect(b.Left - 4, b.Top - 4, b.Width + 8, b.Height + 8, box);
            }
        }
        catch
        {
            // A stroke that cannot resolve still gets its point markers.
        }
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

    private DocStroke LiveStroke()
    {
        if (_liveStrokeCache is not null &&
            _liveStrokeCache.Points.Count == _livePoints.Count &&
            _arcStage != ArcStage.End)
            return _liveStrokeCache;
        var ms = MarkerSettings.Current;
        var stroke = new DocStroke
        {
            InkColor = FmkrFile.ToSk(ms.InkColor),
            Tip = ms.BrushTip,
            RepresentationMode = ms.RepresentationMode,
        };
        stroke.Points.AddRange(_livePoints.Select(p => p.Clone()));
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
        return stroke;
    }

    // Render one stroke: the tip-swept outline filled with the ink
    // colour for shape tips; a stroked spine for the uniform-path tip
    // (FM renders that tip as a plain bezier path, not a shape). If a
    // stroke's semantic record cannot be resolved (e.g. an unpaired
    // arc in a file from elsewhere), fall back to a plain polyline
    // through its points so the picture still shows.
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
                using var paint = new SKPaint
                {
                    Color = ink, IsStroke = true, IsAntialias = true,
                    StrokeWidth = (float)Math.Max(1, stroke.Points[0].BrushWidth),
                    StrokeCap = SKStrokeCap.Round,
                };
                using var path = new SKPath();
                if (spine.Count > 0)
                {
                    path.MoveTo((float)spine[0].X, (float)spine[0].Y);
                    foreach (var p in spine.Skip(1))
                        path.LineTo((float)p.X, (float)p.Y);
                    if (stroke.Closed)
                        path.Close();
                    canvas.DrawPath(path, paint);
                }
            }
            else
            {
                var outline = stroke.OutlinePath();
                if (!outline.IsEmpty)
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
            if (_arcStage == ArcStage.Through)
            {
                // The arc's through point is still pending: a guide
                // segment runs from the arc's start to the cursor.
                spinePath.LineTo(_cursor.X, _cursor.Y);
            }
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
        for (var v = 0.0; ; v += step)
        {
            var x = (float)(v * _magnification);
            if (x > width)
                break;
            canvas.DrawLine(x, height - 7, x, height, tick);
            canvas.DrawText($"{v:0}", x + 2, 10, font, text);
            var minor = step / 5;
            for (var m = 1; m < 5; m++)
            {
                var mx = (float)((v + minor * m) * _magnification);
                if (mx > width)
                    break;
                canvas.DrawLine(mx, height - 4, mx, height, tick);
            }
        }
        using var edge = new SKPaint { Color = new SKColor(90, 90, 95), StrokeWidth = 1 };
        canvas.DrawLine(0, height - 0.5f, width, height - 0.5f, edge);
        // The cursor's document position, marked on the ruler.
        var cx = (float)(_cursor.X * _magnification);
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
        for (var v = 0.0; ; v += step)
        {
            var y = (float)(v * _magnification);
            if (y > height)
                break;
            canvas.DrawLine(width - 7, y, width, y, tick);
            var label = $"{v:0}";
            var labelWidth = font.MeasureText(label, text);
            canvas.DrawText(label, width - 9 - labelWidth, y + 11, font, text);
            var minor = step / 5;
            for (var m = 1; m < 5; m++)
            {
                var my = (float)((v + minor * m) * _magnification);
                if (my > height)
                    break;
                canvas.DrawLine(width - 4, my, width, my, tick);
            }
        }
        using var edge = new SKPaint { Color = new SKColor(90, 90, 95), StrokeWidth = 1 };
        canvas.DrawLine(width - 0.5f, 0, width - 0.5f, height, edge);
        var cy = (float)(_cursor.Y * _magnification);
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

    private void AttachNativeKeyHandlers()
    {
#if WINDOWS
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
        if (identity == "Control")
            _physicalControlDown = true;
        else if (identity == "Shift")
            _physicalShiftDown = true;
        _physicalDown.Add(identity);
        SetKeyVisual(identity, true);

        if (identity is not ("Control" or "Shift"))
        {
            HandleKeyClick(
                new KeyStroke(identity, _physicalControlDown, _physicalShiftDown),
                KeySource.Physical, args.KeyStatus.WasKeyDown);
        }
        args.Handled = true;
    }

    private void OnNativeKeyUp(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        var identity = MapVirtualKey(args.Key);
        if (identity is null)
            return;
        if (identity == "Control")
            _physicalControlDown = false;
        else if (identity == "Shift")
            _physicalShiftDown = false;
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
