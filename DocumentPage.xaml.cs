using SkiaSharp;
using SkiaSharp.Views.Maui;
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
        Loaded += (_, _) => AttachNativeKeyHandlers();
        Appearing += (_, _) => AttachNativeKeyHandlers();
        HandlerChanged += (_, _) => AttachNativeKeyHandlers();
    }

    // ---------- titlebar band and controls ----------

    private void BuildTitlebarControls()
    {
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

    private void BuildLayers()
    {
        foreach (var layer in new[] { "Layer 3", "Layer 2", "Layer 1" })
        {
            var row = new Border
            {
                AutomationId = $"LayerRow{layer.Replace(" ", "")}",
                HeightRequest = 40,
                Padding = new Thickness(9, 6),
                BackgroundColor = ControlBackground,
                Stroke = Color.FromArgb("#5A5A5E"),
                StrokeThickness = 1,
                Content = new Label
                {
                    Text = layer,
                    TextColor = Colors.White,
                    FontSize = 13,
                    VerticalOptions = LayoutOptions.Center,
                },
            };
            SemanticProperties.SetDescription(row, layer);
            var captured = layer;
            row.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    _activeLayer = captured;
                    RefreshLayerRows();
                    UpdateStatus();
                }),
            });
            _layerViews[layer] = row;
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
                    PaperCanvas.InvalidateSurface();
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

        if (stroke.Control && identity == "K")
        {
            ToggleKeyboardDrawer();
        }
        else if (stroke.Control && identity == "H")
        {
            _shadingOn = !_shadingOn;
            RefreshChipStates();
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
            var dx = 0.0;
            var dy = 0.0;
            switch (identity)
            {
                case "Left":
                case "H":
                    dx = -CursorStep;
                    break;
                case "Right":
                    dx = CursorStep;
                    break;
                case "Up":
                    dy = -CursorStep;
                    break;
                case "Down":
                case "J":
                    dy = CursorStep;
                    break;
            }
            if (dx != 0 || dy != 0)
            {
                _cursor = new SKPoint(
                    (float)Math.Clamp(_cursor.X + dx, 0, 1200),
                    (float)Math.Clamp(_cursor.Y + dy, 0, 900));
                PaperCanvas.InvalidateSurface();
            }
        }

        UpdateStatus();
        WriteKeyLog(source, stroke, isRepeat);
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
            _ => "changed",
        };
        Dispatcher.Dispatch(() =>
        {
            _lastSetting = $"{e.PropertyName} {value}";
            if (e.PropertyName is nameof(DrawingSettings.GridSpacing)
                or nameof(DrawingSettings.ShowGrid)
                or nameof(DrawingSettings.GridColor)
                or nameof(DrawingSettings.DocumentBackground))
            {
                PaperCanvas.InvalidateSurface();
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
                PaperCanvas.InvalidateSurface();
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

    private void UpdateStatus()
    {
        var settings = DrawingSettings.Current;
        StatusLabel.Text =
            $"Last key: {_lastKey} · Cursor: {_cursor.X:0}, {_cursor.Y:0} · " +
            $"Step: {CursorStep:0} · Zoom: {_magnification * 100:0}% · " +
            $"Grid: {settings.GridSpacing:0} pt · " +
            $"Selection: none · Layer: {_activeLayer}" +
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
