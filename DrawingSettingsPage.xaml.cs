using System.Globalization;

namespace FloatingMarkerWindows;

// Drawing Settings, rebuilt in Windows form from Floating Marker's
// panel: MainMenu.xib holds 18 NCTPanelBox1 sections inside the panel's
// scroll view; InkAndLineSettingsManager.compileListOfPanelBoxes()
// collects the isInUse ones (all but VECTOR ACCURACY:), stacks them
// vertically and builds a "Jump to Section..." popup from their labels.
// Here the stack is a ScrollView of section cards in the same order,
// the jump bar is a native Picker, and each FM control becomes the
// native MAUI control with matching behaviour (segmented controls ->
// radio groups, sliders -> Slider + value, text fields -> Entry,
// popups -> Picker, colour wells -> swatch rows: MAUI has no colour
// picker control). Every control writes DrawingSettings.Current.
public partial class DrawingSettingsPage : ContentPage
{
    private readonly DrawingSettings _s = DrawingSettings.Current;
    private readonly List<(string Title, View View)> _sections = new();
    private readonly List<Action> _refreshers = new();
    private bool _updating;
    private int _changeCount;
    private Label? _debugChangesLabel;

    private static readonly Color SectionBackground = Color.FromArgb("#2C2C2E");
    private static readonly Color SectionStroke = Color.FromArgb("#5A5A5E");
    private static readonly Color FieldBackground = Color.FromArgb("#3A3A3C");
    private static readonly Color TextMain = Color.FromArgb("#F2F2F2");
    private static readonly Color TextDim = Color.FromArgb("#C9C9CC");

    public DrawingSettingsPage()
    {
        InitializeComponent();
        BuildSections();
        JumpPicker.ItemsSource = _sections.Select(s => s.Title).ToList();
        JumpPicker.SelectedIndexChanged += OnJumpSelected;
        _s.PropertyChanged += (_, e) =>
        {
            _changeCount++;
            if (_debugChangesLabel != null)
                _debugChangesLabel.Text = _changeCount.ToString(CultureInfo.InvariantCulture);
        };
    }

    private void OnJumpSelected(object? sender, EventArgs e)
    {
        if (JumpPicker.SelectedIndex < 0 || JumpPicker.SelectedIndex >= _sections.Count)
            return;
        var target = _sections[JumpPicker.SelectedIndex].View;
        MainThread.BeginInvokeOnMainThread(async () =>
            await SectionScroll.ScrollToAsync(target, ScrollToPosition.Start, true));
    }

    private void RefreshAll()
    {
        _updating = true;
        foreach (var refresh in _refreshers) refresh();
        _updating = false;
    }

    // ---------- section + control builders ----------

    private VerticalStackLayout AddSection(string key, string title)
    {
        var body = new VerticalStackLayout { Spacing = 7 };
        var card = new Border
        {
            AutomationId = $"Section{key}",
            BackgroundColor = SectionBackground,
            Stroke = SectionStroke,
            StrokeThickness = 1,
            Padding = new Thickness(12, 10),
            Content = new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    new Label
                    {
                        Text = title, TextColor = TextMain, FontSize = 14,
                        FontAttributes = FontAttributes.Bold,
                    },
                    body,
                },
            },
        };
        SemanticProperties.SetDescription(card, title);
        SectionStack.Add(card);
        _sections.Add((title, card));
        return body;
    }

    private static Label DimLabel(string text) => new()
    {
        Text = text, TextColor = TextDim, FontSize = 12,
        VerticalOptions = LayoutOptions.Center,
    };

    private View CheckRow(string id, string label, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { AutomationId = id, Color = Color.FromArgb("#0A84FF") };
        box.IsChecked = get();
        box.CheckedChanged += (_, e) => { if (!_updating) set(e.Value); };
        _refreshers.Add(() => box.IsChecked = get());
        return new HorizontalStackLayout
        {
            Spacing = 4,
            Children = { box, DimLabel(label) },
        };
    }

    // FM's NCTSegmentedControl: a row of mutually exclusive choices.
    private View RadioRow(string id, string? label, IReadOnlyList<string> options,
        Func<int> getIndex, Action<int> setIndex)
    {
        var stack = new VerticalStackLayout { Spacing = 2 };
        if (label != null) stack.Add(DimLabel(label));
        var row = new HorizontalStackLayout { Spacing = 2 };
        var buttons = new List<RadioButton>();
        for (var i = 0; i < options.Count; i++)
        {
            var captured = i;
            var rb = new RadioButton
            {
                AutomationId = $"{id}{i}",
                Content = options[i],
                GroupName = id,
                TextColor = TextMain,
                FontSize = 12,
            };
            rb.IsChecked = getIndex() == i;
            rb.CheckedChanged += (_, e) =>
            {
                if (!_updating && e.Value) setIndex(captured);
            };
            buttons.Add(rb);
            row.Add(rb);
        }
        _refreshers.Add(() =>
        {
            var idx = getIndex();
            for (var i = 0; i < buttons.Count; i++) buttons[i].IsChecked = idx == i;
        });
        stack.Add(row);
        return stack;
    }

    private View SliderRow(string id, string label, double min, double max,
        Func<double> get, Action<double> set, string format = "0")
    {
        var valueLabel = new Label
        {
            TextColor = TextMain, FontSize = 12, WidthRequest = 44,
            HorizontalTextAlignment = TextAlignment.End,
            VerticalOptions = LayoutOptions.Center,
        };
        var slider = new Slider
        {
            AutomationId = id, Minimum = min, Maximum = max, Value = get(),
            MinimumTrackColor = Color.FromArgb("#0A84FF"),
            MaximumTrackColor = Color.FromArgb("#5A5A5E"),
            ThumbColor = Colors.White,
        };
        valueLabel.Text = get().ToString(format, CultureInfo.InvariantCulture);
        slider.ValueChanged += (_, e) =>
        {
            valueLabel.Text = e.NewValue.ToString(format, CultureInfo.InvariantCulture);
            if (!_updating) set(e.NewValue);
        };
        _refreshers.Add(() =>
        {
            slider.Value = get();
            valueLabel.Text = get().ToString(format, CultureInfo.InvariantCulture);
        });
        return new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                DimLabel(label),
                new HorizontalStackLayout
                {
                    Spacing = 6,
                    Children =
                    {
                        new Grid { HorizontalOptions = LayoutOptions.Fill, Children = { slider } },
                        valueLabel,
                    },
                },
            },
        };
    }

    private View EntryRow(string id, string label, Func<double> get, Action<double> set,
        string suffix = "")
    {
        var entry = new Entry
        {
            AutomationId = id,
            Text = get().ToString("0.##", CultureInfo.InvariantCulture),
            Keyboard = Keyboard.Numeric,
            TextColor = TextMain, FontSize = 13,
            BackgroundColor = FieldBackground,
            WidthRequest = 76,
            HorizontalTextAlignment = TextAlignment.End,
        };
        void Commit()
        {
            if (double.TryParse(entry.Text, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var v))
                set(v);
            entry.Text = get().ToString("0.##", CultureInfo.InvariantCulture);
        }
        entry.Completed += (_, _) => { if (!_updating) Commit(); };
        entry.Unfocused += (_, _) => { if (!_updating) Commit(); };
        _refreshers.Add(() =>
            entry.Text = get().ToString("0.##", CultureInfo.InvariantCulture));
        return new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                DimLabel(label),
                entry,
                DimLabel(suffix),
            },
        };
    }

    private View PickerRow(string id, string label, IReadOnlyList<string> items,
        Func<string> get, Action<string> set)
    {
        var picker = new Picker
        {
            AutomationId = id,
            Title = label,
            TextColor = TextMain, FontSize = 13,
            BackgroundColor = FieldBackground,
            HorizontalOptions = LayoutOptions.Fill,
        };
        foreach (var item in items) picker.Items.Add(item);
        picker.SelectedItem = get();
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (!_updating && picker.SelectedItem is string s) set(s);
        };
        _refreshers.Add(() => picker.SelectedItem = get());
        return new VerticalStackLayout
        {
            Spacing = 2,
            Children = { DimLabel(label), picker },
        };
    }

    // FM's NCTColorWell opens the system colour panel; MAUI has no
    // colour-picker control, so the well becomes a row of preset
    // swatches plus a custom hex entry.
    private View ColorRow(string id, string label, Func<Color> get, Action<Color> set)
    {
        var row = new HorizontalStackLayout { Spacing = 5 };
        var swatches = new List<Border>();
        var palette = new (string Name, string Hex)[]
        {
            ("White", "#FFFFFF"), ("Light gray", "#D3D3D3"), ("Gray", "#808080"),
            ("Dark gray", "#404040"), ("Black", "#000000"), ("Blue", "#246BFD"),
            ("Red", "#D64541"), ("Green", "#2E9E5B"), ("Gold", "#C99700"),
        };
        foreach (var (name, hex) in palette)
        {
            var color = Color.FromArgb(hex);
            var swatch = new Border
            {
                AutomationId = $"{id}Swatch{name.Replace(" ", "")}",
                WidthRequest = 22, HeightRequest = 22,
                BackgroundColor = color,
                Stroke = Colors.Transparent, StrokeThickness = 2,
            };
            SemanticProperties.SetDescription(swatch, $"{label}: {name}");
            swatch.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() => { if (!_updating) set(color); }),
            });
            swatches.Add(swatch);
            row.Add(swatch);
        }
        void MarkSelected()
        {
            foreach (var sw in swatches)
                sw.Stroke = ColorsAreClose(sw.BackgroundColor, get())
                    ? Colors.White : Colors.Transparent;
        }
        _refreshers.Add(MarkSelected);
        MarkSelected();
        return new VerticalStackLayout
        {
            Spacing = 3,
            Children = { DimLabel(label), row },
        };
    }

    private static bool ColorsAreClose(Color a, Color b) =>
        Math.Abs(a.Red - b.Red) < 0.02 && Math.Abs(a.Green - b.Green) < 0.02 &&
        Math.Abs(a.Blue - b.Blue) < 0.02;

    private View ButtonRow(string id, string text, Action? action, bool enabled = true)
    {
        var button = new Button
        {
            AutomationId = id,
            Text = text,
            FontSize = 12,
            TextColor = TextMain,
            BackgroundColor = FieldBackground,
            IsEnabled = enabled,
            HorizontalOptions = LayoutOptions.Start,
            Padding = new Thickness(10, 5),
        };
        if (action != null) button.Clicked += (_, _) => action();
        return button;
    }

    private static View NoteLabel(string text) => new Label
    {
        Text = text, TextColor = TextDim, FontSize = 12,
        LineBreakMode = LineBreakMode.WordWrap,
    };

    private static View PlaceholderBox(string id, string text, double height = 60) => new Border
    {
        AutomationId = id,
        HeightRequest = height,
        BackgroundColor = Color.FromArgb("#1E1E20"),
        Stroke = SectionStroke, StrokeThickness = 1,
        Content = new Label
        {
            Text = text, TextColor = TextDim, FontSize = 12,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        },
    };

    // ---------- the sections, in FM's stacking order ----------

    private void BuildSections()
    {
        // SNAPPING:
        var snapping = AddSection("Snapping", "SNAPPING:");
        snapping.Add(CheckRow("SnapAngle", "angle: (⌃ A)", () => _s.SnapAngle, v => _s.SnapAngle = v));
        snapping.Add(EntryRow("SnapAngleInterval", "angle interval", () => _s.SnapAngleInterval, v => _s.SnapAngleInterval = v, "°"));
        snapping.Add(CheckRow("SnapLength", "length: (⌃ L)", () => _s.SnapLength, v => _s.SnapLength = v));
        snapping.Add(EntryRow("SnapLengthInterval", "length interval", () => _s.SnapLengthInterval, v => _s.SnapLengthInterval = v, "pt"));
        snapping.Add(CheckRow("SnapPoints", "points (⌃ P)", () => _s.SnapPoints, v => _s.SnapPoints = v));
        snapping.Add(CheckRow("SnapPaths", "paths (⌃ O)", () => _s.SnapPaths, v => _s.SnapPaths = v));
        snapping.Add(CheckRow("SnapAlignment", "alignment (⌃ K)", () => _s.SnapAlignment, v => _s.SnapAlignment = v));
        snapping.Add(CheckRow("ConnectLivePath", "connect the live path to existing paths (if overlap of end points).",
            () => _s.ConnectLivePath, v => _s.ConnectLivePath = v));
        snapping.Add(ButtonRow("ResetSnapping", "turn all snapping off",
            () => { _s.ResetSnapping(); RefreshAll(); }));

        // GRID:
        var grid = AddSection("Grid", "GRID:");
        grid.Add(RadioRow("GridShow", null, new[] { "show", "hide" },
            () => _s.ShowGrid ? 0 : 1, i => _s.ShowGrid = i == 0));
        grid.Add(ColorRow("GridColor", "grid color:", () => _s.GridColor, v => _s.GridColor = v));
        grid.Add(PickerRow("GridType", "grid type:", new[]
            {
                "□ square (dots)", "□ square (edges)", "◇ square 45 (edges)",
                "◇ square 45 & XY (edges)", "▷ triangle horizontal",
                "▵ triangle vertical", "⬣ hexagon horizontal", "⬢ hexagon vertical",
            },
            () => _s.GridType, v => _s.GridType = v));
        grid.Add(RadioRow("GridSpacingPreset", "side length presets:",
            new[] { "10", "20", "40", "60", "80" },
            () => Array.IndexOf(new[] { 10.0, 20.0, 40.0, 60.0, 80.0 }, _s.GridSpacing),
            i => _s.GridSpacing = new[] { 10.0, 20.0, 40.0, 60.0, 80.0 }[i]));
        grid.Add(EntryRow("GridSpacing", "side length:", () => _s.GridSpacing, v => _s.GridSpacing = v, "pt"));
        grid.Add(CheckRow("GridSnapping", "grid snapping (⌃ G) — suspends angle snapping",
            () => _s.GridSnapping, v => _s.GridSnapping = v));

        // LINE BOWING:
        var bowing = AddSection("LineBowing", "LINE BOWING:");
        bowing.Add(SliderRow("BowPeakLocation", "b-spline peak location: (L … R)", 1, 9,
            () => _s.BowPeakLocation, v => _s.BowPeakLocation = (int)Math.Round(v)));
        bowing.Add(SliderRow("BowPeakFlatness", "b-spline peak flatness:", 0, 10,
            () => _s.BowPeakFlatness, v => _s.BowPeakFlatness = (int)Math.Round(v)));
        bowing.Add(SliderRow("BowMultiplyOffset", "multiply offset: (1x … 2x)", 0, 10,
            () => _s.BowMultiplyOffset, v => _s.BowMultiplyOffset = (int)Math.Round(v)));
        bowing.Add(RadioRow("BowCornered", "cornered as:", new[] { "round", "hard" },
            () => _s.BowCorneredAsHard ? 1 : 0, i => _s.BowCorneredAsHard = i == 1));
        bowing.Add(CheckRow("BowMakeCornered", "make cornered:", () => _s.BowMakeCornered, v => _s.BowMakeCornered = v));
        bowing.Add(RadioRow("BowMode", "bow mode:", new[] { "b-spline", "arc" },
            () => _s.BowModeIsArc ? 1 : 0, i => _s.BowModeIsArc = i == 1));
        bowing.Add(RadioRow("BowHeightMode", "vertical span measured as:",
            new[] { "% of line length", "fixed distance" },
            () => _s.BowHeightIsPercentage ? 0 : 1, i => _s.BowHeightIsPercentage = i == 0));
        bowing.Add(SliderRow("BowHeightPercent", "vertical span:", 1, 100,
            () => _s.BowHeightPercent, v => _s.BowHeightPercent = v, "0.0"));
        bowing.Add(EntryRow("BowHeightFixed", "fixed distance:", () => _s.BowHeightFixed, v => _s.BowHeightFixed = v, "pt"));
        bowing.Add(ButtonRow("ResetBowing", "reset settings",
            () => { _s.ResetBowing(); RefreshAll(); }));

        // CORNER ROUNDING:
        var corner = AddSection("CornerRounding", "CORNER ROUNDING:");
        corner.Add(RadioRow("CornerRoundingType", null, new[] { "arc", "b-spline", "bevel" },
            () => Array.IndexOf(new[] { "arc", "b-spline", "bevel" }, _s.CornerRoundingType),
            i => _s.CornerRoundingType = new[] { "arc", "b-spline", "bevel" }[i]));
        corner.Add(EntryRow("CornerLength", "corner length:", () => _s.CornerLength, v => _s.CornerLength = v, "pt"));
        corner.Add(RadioRow("CornerLengthPreset", "corner length presets:",
            new[] { "5", "10", "20", "30", "40" },
            () => Array.IndexOf(new[] { 5.0, 10.0, 20.0, 30.0, 40.0 }, _s.CornerLength),
            i => _s.CornerLength = new[] { 5.0, 10.0, 20.0, 30.0, 40.0 }[i]));
        var stepRow = new HorizontalStackLayout { Spacing = 6 };
        stepRow.Add(ButtonRow("CornerLengthStepDown", "⇧↓ step down",
            () => { _s.CornerLength = Math.Max(0, _s.CornerLength - 1); RefreshAll(); }));
        stepRow.Add(ButtonRow("CornerLengthStepUp", "⇧↑ step up",
            () => { _s.CornerLength += 1; RefreshAll(); }));
        corner.Add(stepRow);
        corner.Add(NoteLabel("Cycle across with: ⇧D"));

        // SHADING SHAPES:
        var shading = AddSection("ShadingShapes", "SHADING SHAPES:");
        shading.Add(RadioRow("ShadingShapesOn", null, new[] { "on", "off" },
            () => _s.ShadingShapesOn ? 0 : 1, i => _s.ShadingShapesOn = i == 0));
        shading.Add(RadioRow("StrokesBuildUpShading", "strokes build up shading:", new[] { "on", "off" },
            () => _s.StrokesBuildUpShading ? 0 : 1, i => _s.StrokesBuildUpShading = i == 0));
        shading.Add(NoteLabel("A stroke is not a shape, but instead adds shade."));

        // SHAPE KEYS:
        var shapeKeys = AddSection("ShapeKeys", "SHAPE KEYS:");
        shapeKeys.Add(PickerRow("ShapeKeyEllipse", "ellipse:", new[] { "ellipse" },
            () => _s.EllipseSlot, v => _s.EllipseSlot = v));
        shapeKeys.Add(CheckRow("EllipseRadiusOnly", "radius only",
            () => _s.EllipseRadiusOnly, v => _s.EllipseRadiusOnly = v));
        shapeKeys.Add(PickerRow("ShapeKeyRectangle", "rectangle:", new[] { "rounded rectangle" },
            () => _s.RectangleSlot, v => _s.RectangleSlot = v));
        shapeKeys.Add(PickerRow("ShapeKeyInQuad", "shape in quad:", new[] { "grid of lines" },
            () => _s.ShapeInQuadSlot, v => _s.ShapeInQuadSlot = v));
        shapeKeys.Add(ButtonRow("ShapeKeysConfigure", "configure...", null, enabled: false));

        // PERSPECTIVE:
        var persp = AddSection("Perspective", "PERSPECTIVE:");
        persp.Add(RadioRow("VanishingPointCount", "number of vanishing points:", new[] { "1", "2", "3" },
            () => _s.VanishingPointCount - 1, i => _s.VanishingPointCount = i + 1));
        persp.Add(RadioRow("VanishingPointGuides", null, new[] { "on", "off" },
            () => _s.VanishingPointGuides ? 0 : 1, i => _s.VanishingPointGuides = i == 0));
        persp.Add(CheckRow("VpSnapping", "v.p. snapping (⌥ V)", () => _s.VpSnapping, v => _s.VpSnapping = v));
        persp.Add(ButtonRow("ClearStampedLines", "Clear Stamped Lines - ⌥ K", null));
        persp.Add(CheckRow("VpRotate", "rotate:", () => _s.VpRotate, v => _s.VpRotate = v));
        persp.Add(EntryRow("VpRotateAngle", "rotate angle:", () => _s.VpRotateAngle, v => _s.VpRotateAngle = v, "°"));
        persp.Add(EntryRow("VpSpacing", "spacing:", () => _s.VpSpacing, v => _s.VpSpacing = v, "pt"));
        persp.Add(ColorRow("VpGridColor", "vanishing point grid:", () => _s.VpGridColor, v => _s.VpGridColor = v));
        persp.Add(CheckRow("VpSinglePoint", "for single-point", () => _s.VpSinglePoint, v => _s.VpSinglePoint = v));
        persp.Add(CheckRow("VpTwoPoint", "for two-point", () => _s.VpTwoPoint, v => _s.VpTwoPoint = v));

        // DRAWING DOCUMENT:
        var doc = AddSection("DrawingDocument", "DRAWING DOCUMENT:");
        doc.Add(ColorRow("DocumentBackground", "background color:",
            () => _s.DocumentBackground, v => _s.DocumentBackground = v));

        // NOISING OF LINES:
        var noise = AddSection("NoisingOfLines", "NOISING OF LINES:");
        noise.Add(RadioRow("NoisingOn", null, new[] { "on", "off" },
            () => _s.NoisingOn ? 0 : 1, i => _s.NoisingOn = i == 0));
        noise.Add(ButtonRow("NoiseConfigure", "configure...", null, enabled: false));
        noise.Add(PlaceholderBox("NoisePreview", "Noised path preview", 67));
        noise.Add(RadioRow("NoiseTarget", "part of stroke to noise:", new[] { "exterior", "spline" },
            () => _s.NoiseTarget == "spline" ? 1 : 0,
            i => _s.NoiseTarget = i == 1 ? "spline" : "exterior"));

        // ANCHOR POINTS:
        var anchor = AddSection("AnchorPoints", "ANCHOR POINTS:");
        anchor.Add(RadioRow("PermanentAnchorShown", "permanent anchor point:", new[] { "show", "hide" },
            () => _s.PermanentAnchorShown ? 0 : 1, i => _s.PermanentAnchorShown = i == 0));
        anchor.Add(ButtonRow("AnchorResetCenter", "reset to center", null));
        anchor.Add(RadioRow("UsePermanentAnchor",
            "use permanent anchor point in place of regular selection anchor point:",
            new[] { "on", "off" },
            () => _s.UsePermanentAnchor ? 0 : 1, i => _s.UsePermanentAnchor = i == 0));

        // LOADED OBJECT:
        var loaded = AddSection("LoadedObject", "LOADED OBJECT:");
        loaded.Add(PlaceholderBox("LoadedObjectPreview", "Loaded object", 73));
        loaded.Add(RadioRow("LoadedObjectShown", null, new[] { "show", "hide" },
            () => _s.LoadedObjectShown ? 0 : 1, i => _s.LoadedObjectShown = i == 0));
        loaded.Add(RadioRow("DabShowsLoadedObject",
            "Show loaded object on cursor for dab key:", new[] { "on", "off" },
            () => _s.DabShowsLoadedObject ? 0 : 1, i => _s.DabShowsLoadedObject = i == 0));

        // LIVE COMBINATORICS:
        var comb = AddSection("LiveCombinatorics", "LIVE COMBINATORICS:");
        comb.Add(RadioRow("CombinatoricsOn", null, new[] { "on", "off" },
            () => _s.CombinatoricsOn ? 0 : 1, i => _s.CombinatoricsOn = i == 0));
        comb.Add(RadioRow("CombineMode", "combine mode ( , . / ):",
            new[] { "subtraction", "intersection", "union" },
            () => Array.IndexOf(new[] { "subtraction", "intersection", "union" }, _s.CombineMode),
            i => _s.CombineMode = new[] { "subtraction", "intersection", "union" }[i]));
        comb.Add(CheckRow("ReceiverDeterminesStyle", "receiver determines style.",
            () => _s.ReceiverDeterminesStyle, v => _s.ReceiverDeterminesStyle = v));
        comb.Add(CheckRow("DepositIfNoOverlap", "deposit if no overlap",
            () => _s.DepositIfNoOverlap, v => _s.DepositIfNoOverlap = v));
        comb.Add(CheckRow("SeparateSubtractionPieces", "separate subtraction pieces",
            () => _s.SeparateSubtractionPieces, v => _s.SeparateSubtractionPieces = v));
        comb.Add(NoteLabel("union with the last drawn shape if there is overlap (while drawing):"));
        comb.Add(RadioRow("LiveUnionWithLast", null, new[] { "on", "off" },
            () => _s.LiveUnionWithLast ? 0 : 1, i => _s.LiveUnionWithLast = i == 0));
        comb.Add(NoteLabel("(overrides all other settings shown above)."));

        // LIVE REPLICATION:
        var repl = AddSection("LiveReplication", "LIVE REPLICATION:");
        repl.Add(RadioRow("ReplicationOn", null, new[] { "on", "off" },
            () => _s.ReplicationOn ? 0 : 1, i => _s.ReplicationOn = i == 0));
        repl.Add(PickerRow("ReplicationMode", "mode:", new[]
            { "radial", "mirror", "2D", "1D", "along brush stroke", "whorl" },
            () => _s.ReplicationMode, v => _s.ReplicationMode = v));
        repl.Add(ButtonRow("ReplicationConfigure", "configure...", null, enabled: false));
        repl.Add(EntryRow("ReplicationFrameWidth", "replication frame width:",
            () => _s.ReplicationFrameWidth, v => _s.ReplicationFrameWidth = v, "pt"));
        repl.Add(EntryRow("ReplicationFrameHeight", "replication frame height:",
            () => _s.ReplicationFrameHeight, v => _s.ReplicationFrameHeight = v, "pt"));
        repl.Add(CheckRow("ReplicationGuidelines", "draw guidelines",
            () => _s.ReplicationGuidelines, v => _s.ReplicationGuidelines = v));
        repl.Add(RadioRow("ReplicationOutput", "replication output is:",
            new[] { "single shape", "multiple" },
            () => _s.ReplicationOutput == "multiple" ? 1 : 0,
            i => _s.ReplicationOutput = i == 1 ? "multiple" : "single shape"));

        // B-SPLINE:
        var bspline = AddSection("BSpline", "B-SPLINE:");
        bspline.Add(CheckRow("ShowLiveControlPoints", "show live control points",
            () => _s.ShowLiveControlPoints, v => _s.ShowLiveControlPoints = v));
        bspline.Add(CheckRow("ShowFinishedControlPoints", "show finished control points",
            () => _s.ShowFinishedControlPoints, v => _s.ShowFinishedControlPoints = v));
        bspline.Add(CheckRow("ShowShapeGuidelines", "show shape guidelines",
            () => _s.ShowShapeGuidelines, v => _s.ShowShapeGuidelines = v));

        // PALETTE KEYS EXTRA:
        var palette = AddSection("PaletteKeysExtra", "PALETTE KEYS EXTRA:");
        palette.Add(NoteLabel("This enables more functionality for the number keys row:"));
        palette.Add(RadioRow("ColorArraysOn", "color arrays:", new[] { "on", "off" },
            () => _s.ColorArraysOn ? 0 : 1, i => _s.ColorArraysOn = i == 0));
        palette.Add(RadioRow("PushPullOn", "push/pull:", new[] { "on", "off" },
            () => _s.PushPullOn ? 0 : 1, i => _s.PushPullOn = i == 0));

        // STATUS MESSAGES
        var status = AddSection("StatusMessages", "STATUS MESSAGES");
        status.Add(RadioRow("StatusMessagesOn", null, new[] { "on", "off" },
            () => _s.StatusMessagesOn ? 0 : 1, i => _s.StatusMessagesOn = i == 0));
        status.Add(SliderRow("MessageImportance", "message importance: (lowest … highest only)", 1, 3,
            () => _s.MessageImportance, v => _s.MessageImportance = (int)Math.Round(v)));
        status.Add(RadioRow("JumpToSectionOnCommand",
            "jump to panel box on relevant command:", new[] { "on", "off" },
            () => _s.JumpToSectionOnCommand ? 0 : 1, i => _s.JumpToSectionOnCommand = i == 0));

        // DEBUG
        var debug = AddSection("Debug", "DEBUG");
        debug.Add(new HorizontalStackLayout
        {
            Spacing = 6,
            Children = { DimLabel("Current Input Doc:"), DimLabel("Untitled — Floating Marker") },
        });
        debug.Add(new HorizontalStackLayout
        {
            Spacing = 6,
            Children = { DimLabel("Key Window:"), DimLabel("Drawing Settings") },
        });
        _debugChangesLabel = new Label
        {
            Text = "0", TextColor = TextMain, FontSize = 12,
            VerticalOptions = LayoutOptions.Center,
            AutomationId = "DebugChangeCount",
        };
        debug.Add(new HorizontalStackLayout
        {
            Spacing = 6,
            Children = { DimLabel("Settings changes:"), _debugChangesLabel },
        });
    }
}
