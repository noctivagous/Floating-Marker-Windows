using System.Globalization;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;

namespace FloatingMarkerWindows;

// Marker Settings: FM's inkSettingsPanel ("Marker Settings ⌃U"), the
// FMPanel that AppDelegate.arrangeApplicationPanels stretches across
// the top of the screen. Its content is two boxes side by side in
// MainMenu.xib: the Brush Tip Width Palette (an 11-segment palette
// whose segment widths are computed from a starting width and a
// coefficient, an "Apply to:" pair) and the tip box (Width, Height %,
// the Paint colour well, the Marker Tip Angle circular slider, the
// brush-tip segmented control). The panel's titlebar accessories in FM
// (representation mode, push/pull relative to palette) form the last
// group here. Controls are native MAUI where behaviour matches
// (Entry, Stepper, Slider, Picker); exclusive choices are segmented
// strips (FM's NCTSegmentedControl form); the palette segments
// and ink swatches are tap borders, as in the other panels; the
// azimuth circular slider is a small Skia dial. Every control writes
// MarkerSettings.Current, mirroring InkAndLineSettingsManager's
// properties one for one.
public partial class MarkerSettingsPage : ContentPage
{
    private readonly MarkerSettings _m = MarkerSettings.Current;
    private readonly List<Action> _refreshers = new();
    private bool _updating;

    private static readonly Color GroupBackground = Color.FromArgb("#2C2C2E");
    private static readonly Color GroupStroke = Color.FromArgb("#5A5A5E");
    private static readonly Color FieldBackground = Color.FromArgb("#3A3A3C");
    private static readonly Color TextMain = Color.FromArgb("#F2F2F2");
    private static readonly Color TextDim = Color.FromArgb("#C9C9CC");
    private static readonly Color Accent = Color.FromArgb("#0A84FF");

    private SKCanvasView? _dial;

    public MarkerSettingsPage()
    {
        InitializeComponent();
        BuildStrip();
        _m.PropertyChanged += (_, _) => _dial?.InvalidateSurface();
        // Batch 3: the palette keys in the document window change
        // the model from outside this page. RefreshAll was only
        // called from this page's own controls, so the palette
        // strip kept showing the old selection after a digit key
        // had already applied the new segment's width (measured
        // by pixel sample: the accent stayed on segment 1 after
        // '3'). Refresh when the palette state changes.
        _m.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MarkerSettings.PaletteIndex)
                or nameof(MarkerSettings.BrushWidth)
                or nameof(MarkerSettings.StartingWidth)
                or nameof(MarkerSettings.Coefficient)
                // Pass 13: the Ink Tray and selection sync also set
                // the representation mode from outside this page.
                or nameof(MarkerSettings.RepresentationMode))
                Dispatcher.Dispatch(RefreshAll);
        };
    }

    private void RefreshAll()
    {
        _updating = true;
        foreach (var refresh in _refreshers) refresh();
        _updating = false;
    }

    // ---------- shared builders ----------

    private static Label DimLabel(string text) => new()
    {
        Text = text, TextColor = TextDim, FontSize = 11,
        VerticalOptions = LayoutOptions.Center,
    };

    private static Label GroupTitle(string text) => new()
    {
        Text = text, TextColor = TextMain, FontSize = 11,
        FontAttributes = FontAttributes.Bold,
    };

    private Border AddGroup(string title, View content)
    {
        var group = new Border
        {
            BackgroundColor = GroupBackground,
            Stroke = GroupStroke,
            StrokeThickness = 1,
            Padding = new Thickness(8, 5),
            VerticalOptions = LayoutOptions.Fill,
            Content = new VerticalStackLayout
            {
                Spacing = 4,
                Children = { GroupTitle(title), content },
            },
        };
        return group;
    }

    private Entry NumEntry(string id, double width, Func<double> get, Action<double> set,
        string format = "0.##", double fontSize = 13)
    {
        var entry = new Entry
        {
            AutomationId = id,
            Text = get().ToString(format, CultureInfo.InvariantCulture),
            Keyboard = Keyboard.Numeric,
            TextColor = TextMain, FontSize = fontSize,
            BackgroundColor = FieldBackground,
            WidthRequest = width,
            HorizontalTextAlignment = TextAlignment.End,
            VerticalOptions = LayoutOptions.Center,
        };
        void Commit()
        {
            if (double.TryParse(entry.Text, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var v))
                set(v);
            entry.Text = get().ToString(format, CultureInfo.InvariantCulture);
        }
        entry.Completed += (_, _) => { if (!_updating) Commit(); };
        entry.Unfocused += (_, _) => { if (!_updating) Commit(); };
        _refreshers.Add(() =>
            entry.Text = get().ToString(format, CultureInfo.InvariantCulture));
        return entry;
    }

    // Exclusive choice as one segmented strip (FM's NCTSegmentedControl
    // form), on the same line as whatever precedes it.
    private View SegmentedStrip(string id, IReadOnlyList<string> options,
        Func<int> getIndex, Action<int> setIndex)
    {
        var segments = new List<Border>();
        void PaintSelection()
        {
            var idx = getIndex();
            for (var i = 0; i < segments.Count; i++)
                segments[i].BackgroundColor = i == idx ? Accent : FieldBackground;
        }
        var strip = new HorizontalStackLayout { Spacing = 0 };
        for (var i = 0; i < options.Count; i++)
        {
            var captured = i;
            var seg = new Border
            {
                AutomationId = $"{id}{i}",
                Padding = new Thickness(8, 4),
                BackgroundColor = FieldBackground,
                Stroke = GroupStroke,
                StrokeThickness = 1,
                Content = new Label
                {
                    Text = options[i],
                    TextColor = TextMain,
                    FontSize = 11,
                    HorizontalTextAlignment = TextAlignment.Center,
                    VerticalOptions = LayoutOptions.Center,
                },
            };
            SemanticProperties.SetDescription(seg, options[i]);
            seg.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    if (_updating) return;
                    setIndex(captured);
                    PaintSelection();
                }),
            });
            segments.Add(seg);
            strip.Add(seg);
        }
        _refreshers.Add(PaintSelection);
        PaintSelection();
        return strip;
    }

    // ---------- the strip ----------

    private void BuildStrip()
    {
        var strip = new HorizontalStackLayout { Spacing = 8 };

        // ----- Brush Tip Width Palette -----
        var paletteContent = new VerticalStackLayout { Spacing = 4 };
        var header = new HorizontalStackLayout { Spacing = 5 };
        header.Add(DimLabel("Starting Width:"));
        header.Add(NumEntry("MarkerStartingWidth", 46,
            () => _m.StartingWidth, v => { _m.StartingWidth = v; RefreshAll(); }));
        var startStepper = new Stepper
        {
            AutomationId = "MarkerStartingWidthStepper",
            Minimum = 1, Maximum = 50, Increment = 1, Value = _m.StartingWidth,
            VerticalOptions = LayoutOptions.Center,
        };
        startStepper.ValueChanged += (_, e) =>
        {
            if (!_updating) { _m.StartingWidth = e.NewValue; RefreshAll(); }
        };
        _refreshers.Add(() => startStepper.Value = _m.StartingWidth);
        header.Add(startStepper);
        header.Add(DimLabel("Coefficient:"));
        header.Add(NumEntry("MarkerCoefficient", 46,
            () => _m.Coefficient, v => { _m.Coefficient = v; RefreshAll(); }));
        var coeffStepper = new Stepper
        {
            AutomationId = "MarkerCoefficientStepper",
            Minimum = 1, Maximum = 50, Increment = 1, Value = _m.Coefficient,
            VerticalOptions = LayoutOptions.Center,
        };
        coeffStepper.ValueChanged += (_, e) =>
        {
            if (!_updating) { _m.Coefficient = e.NewValue; RefreshAll(); }
        };
        _refreshers.Add(() => coeffStepper.Value = _m.Coefficient);
        header.Add(coeffStepper);
        header.Add(DimLabel("Apply to:"));
        header.Add(SegmentedStrip("AppliesTo",
            new[] { "current point", "entire stroke" },
            () => _m.AppliesToEntireStroke ? 1 : 0,
            i => _m.AppliesToEntireStroke = i == 1));
        paletteContent.Add(header);
        paletteContent.Add(BuildPaletteRow());
        strip.Add(AddGroup("Brush Tip Width Palette:", paletteContent));

        // ----- Tip: width / height / angle -----
        var tipContent = new HorizontalStackLayout { Spacing = 12 };
        // Width (FM's big Width field, with the ←/→ step labels)
        var widthCol = new VerticalStackLayout { Spacing = 3 };
        widthCol.Add(DimLabel("Width"));
        var widthRow = new HorizontalStackLayout { Spacing = 3 };
        var widthDown = StepButton("MarkerWidthDown", "−",
            () => { _m.BrushWidth -= 1; RefreshAll(); });
        var widthUp = StepButton("MarkerWidthUp", "+",
            () => { _m.BrushWidth += 1; RefreshAll(); });
        widthRow.Add(widthDown);
        widthRow.Add(NumEntry("MarkerWidth", 58,
            () => _m.BrushWidth, v => { _m.BrushWidth = v; RefreshAll(); },
            fontSize: 16));
        widthRow.Add(widthUp);
        widthCol.Add(widthRow);
        tipContent.Add(widthCol);
        // Height % (FM's vertical slider + field, horizontal here)
        var heightCol = new VerticalStackLayout { Spacing = 3 };
        heightCol.Add(DimLabel("Height %"));
        var heightRow = new HorizontalStackLayout { Spacing = 5 };
        var heightSlider = new Slider
        {
            AutomationId = "MarkerHeightSlider",
            Minimum = 0, Maximum = 100, Value = _m.HeightPercent,
            WidthRequest = 96,
            MinimumTrackColor = Accent,
            MaximumTrackColor = GroupStroke,
            ThumbColor = Colors.White,
            VerticalOptions = LayoutOptions.Center,
        };
        heightSlider.ValueChanged += (_, e) =>
        {
            if (!_updating) _m.HeightPercent = e.NewValue;
        };
        _refreshers.Add(() => heightSlider.Value = _m.HeightPercent);
        heightRow.Add(heightSlider);
        heightRow.Add(NumEntry("MarkerHeight", 46,
            () => _m.HeightPercent, v => _m.HeightPercent = v, "0"));
        tipContent.Add(heightCol);
        heightCol.Add(heightRow);
        // Marker Tip Angle: Skia dial + field; Altitude field beside it
        var angleCol = new VerticalStackLayout { Spacing = 3 };
        angleCol.Add(DimLabel("Marker Tip Angle"));
        var angleRow = new HorizontalStackLayout { Spacing = 5 };
        _dial = new SKCanvasView
        {
            AutomationId = "MarkerAzimuthDial",
            WidthRequest = 40, HeightRequest = 40,
            VerticalOptions = LayoutOptions.Center,
        };
        _dial.PaintSurface += OnDialPaint;
        _dial.EnableTouchEvents = true;
        _dial.Touch += OnDialTouch;
        angleRow.Add(_dial);
        var angleFields = new VerticalStackLayout { Spacing = 3 };
        var azRow = new HorizontalStackLayout { Spacing = 4 };
        azRow.Add(NumEntry("MarkerAzimuth", 44,
            () => _m.AzimuthDegrees, v => _m.AzimuthDegrees = v, "0"));
        azRow.Add(DimLabel("° az"));
        angleFields.Add(azRow);
        var altRow = new HorizontalStackLayout { Spacing = 4 };
        altRow.Add(NumEntry("MarkerAltitude", 44,
            () => _m.AltitudeDegrees, v => _m.AltitudeDegrees = v, "0"));
        altRow.Add(DimLabel("° alt"));
        angleFields.Add(altRow);
        angleRow.Add(angleFields);
        angleCol.Add(angleRow);
        tipContent.Add(angleCol);
        // Tip crosshair toggle (pass 8): the crosshair overlaid on
        // the drawn tip cursor can be hidden from here. Switch on
        // the same line as its label, per the control-form rules.
        var crosshairCol = new VerticalStackLayout { Spacing = 3 };
        crosshairCol.Add(DimLabel("Cursor"));
        var crosshairRow = new HorizontalStackLayout
        {
            Spacing = 5, VerticalOptions = LayoutOptions.Center,
        };
        var crosshairLabel = DimLabel("Tip crosshair");
        crosshairLabel.AutomationId = "TipCrosshairLabel";
        crosshairLabel.VerticalOptions = LayoutOptions.Center;
        crosshairRow.Add(crosshairLabel);
        var crosshairSwitch = new Switch
        {
            AutomationId = "TipCrosshairSwitch",
            IsToggled = _m.ShowCrosshair,
            VerticalOptions = LayoutOptions.Center,
        };
        crosshairSwitch.Toggled += (_, e) =>
        {
            if (!_updating) _m.ShowCrosshair = e.Value;
        };
        _refreshers.Add(() => crosshairSwitch.IsToggled = _m.ShowCrosshair);
        crosshairRow.Add(crosshairSwitch);
        crosshairCol.Add(crosshairRow);
        tipContent.Add(crosshairCol);
        strip.Add(AddGroup("Marker Tip", tipContent));

        // ----- Paint -----
        strip.Add(AddGroup("Paint", BuildSwatchRow()));

        // ----- Brush tip shape (FM's 4-segment control, one strip) -----
        var tipStrip = SegmentedStrip("BrushTip",
            new[] { "OVAL", "CHISEL", "UNIFORM", "UNIFORM PATH" },
            () => (int)_m.BrushTip,
            i => _m.BrushTip = (BrushTipKind)i);
        var tipGroup = new VerticalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Center,
            Children = { tipStrip },
        };
        strip.Add(AddGroup("Brush Tip", tipGroup));

        // ----- Representation (FM panel titlebar accessories) -----
        var repContent = new VerticalStackLayout { Spacing = 4 };
        var repPicker = new Picker
        {
            AutomationId = "MarkerRepresentation",
            TextColor = TextMain, FontSize = 12,
            BackgroundColor = FieldBackground,
            WidthRequest = 168,
        };
        foreach (var mode in new[]
                 { "stroke only", "fill only", "fill & stroke", "stroke + separate fill" })
            repPicker.Items.Add(mode);
        repPicker.SelectedItem = _m.RepresentationMode;
        repPicker.SelectedIndexChanged += (_, _) =>
        {
            if (!_updating && repPicker.SelectedItem is string s)
                _m.RepresentationMode = s;
        };
        _refreshers.Add(() => repPicker.SelectedItem = _m.RepresentationMode);
        repContent.Add(repPicker);
        var pushPull = new HorizontalStackLayout { Spacing = 4 };
        pushPull.Add(StepButton("PushPaletteButton", "push ⌃O",
            () => _m.PushPaletteToSelected(), wide: true));
        pushPull.Add(StepButton("PullPaletteButton", "pull ⌃P",
            () => _m.PullSelectedToPalette(), wide: true));
        repContent.Add(pushPull);
        strip.Add(AddGroup("Representation", repContent));

        StripRoot.Add(strip);
    }

    private Button StepButton(string id, string text, Action action, bool wide = false)
    {
        var button = new Button
        {
            AutomationId = id,
            Text = text,
            FontSize = wide ? 11 : 13,
            TextColor = TextMain,
            BackgroundColor = FieldBackground,
            Padding = new Thickness(wide ? 8 : 6, 3),
            VerticalOptions = LayoutOptions.Center,
        };
        button.Clicked += (_, _) => { if (!_updating) action(); };
        return button;
    }

    // The 11 palette segments (~,1..0). Each shows its key and the
    // width it selects; widths recompute live from the starting width
    // and coefficient, exactly as FM redraws the palette.
    private View BuildPaletteRow()
    {
        var row = new HorizontalStackLayout { Spacing = 4 };
        var keys = new[] { "~", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" };
        var cells = new List<(Border Cell, Label Width)>();
        for (var i = 0; i < keys.Length; i++)
        {
            var captured = i;
            var widthLabel = new Label
            {
                TextColor = Colors.White, FontSize = 12,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.Center,
            };
            var cell = new Border
            {
                AutomationId = $"PaletteButton{i}",
                WidthRequest = 55, HeightRequest = 42,
                BackgroundColor = FieldBackground,
                Stroke = GroupStroke, StrokeThickness = 1,
                Padding = new Thickness(2, 3),
                Content = new VerticalStackLayout
                {
                    Spacing = 0,
                    Children =
                    {
                        new Label
                        {
                            Text = keys[i], TextColor = TextDim, FontSize = 9,
                            HorizontalTextAlignment = TextAlignment.Center,
                        },
                        widthLabel,
                    },
                },
            };
            SemanticProperties.SetDescription(cell, $"Palette segment {keys[i]}");
            cell.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    if (_updating) return;
                    _m.PaletteIndex = captured;
                    RefreshAll();
                }),
            });
            cells.Add((cell, widthLabel));
            row.Add(cell);
        }
        void RefreshPalette()
        {
            for (var i = 0; i < cells.Count; i++)
            {
                cells[i].Width.Text = _m.PaletteWidth(i)
                    .ToString("0", CultureInfo.InvariantCulture);
                cells[i].Cell.BackgroundColor =
                    i == _m.PaletteIndex ? Accent : FieldBackground;
            }
        }
        _refreshers.Add(RefreshPalette);
        RefreshPalette();
        return row;
    }

    // FM's Paint colour well, as a preset swatch row (the pass-2
    // precedent: MAUI has no colour-picker control; the state holds a
    // full Color, so a real picker can replace this later).
    private View BuildSwatchRow()
    {
        var grid = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto),
            },
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
            },
            RowSpacing = 4, ColumnSpacing = 4,
        };
        var palette = new (string Name, string Hex)[]
        {
            ("Black", "#000000"), ("Dark gray", "#404040"), ("Gray", "#808080"),
            ("Light gray", "#D3D3D3"), ("White", "#FFFFFF"), ("Blue", "#246BFD"),
            ("Red", "#D64541"), ("Green", "#2E9E5B"), ("Gold", "#C99700"),
            ("Purple", "#7D4FC9"),
        };
        var swatches = new List<Border>();
        for (var i = 0; i < palette.Length; i++)
        {
            var (name, hex) = palette[i];
            var color = Color.FromArgb(hex);
            var swatch = new Border
            {
                AutomationId = $"MarkerInkSwatch{name.Replace(" ", "")}",
                WidthRequest = 24, HeightRequest = 24,
                BackgroundColor = color,
                Stroke = Colors.Transparent, StrokeThickness = 2,
            };
            SemanticProperties.SetDescription(swatch, $"Ink {name}");
            swatch.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() => { if (!_updating) _m.InkColor = color; }),
            });
            swatches.Add(swatch);
            grid.Add(swatch, i % 5, i / 5);
        }
        void MarkSelected()
        {
            foreach (var sw in swatches)
                sw.Stroke = ColorsAreClose(sw.BackgroundColor, _m.InkColor)
                    ? Colors.White : Colors.Transparent;
        }
        _refreshers.Add(MarkSelected);
        MarkSelected();
        return grid;
    }

    private static bool ColorsAreClose(Color a, Color b) =>
        Math.Abs(a.Red - b.Red) < 0.02 && Math.Abs(a.Green - b.Green) < 0.02 &&
        Math.Abs(a.Blue - b.Blue) < 0.02;

    // ---------- azimuth dial ----------

    private void OnDialPaint(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var w = e.Info.Width;
        var h = e.Info.Height;
        var cx = w / 2f;
        var cy = h / 2f;
        var r = Math.Min(cx, cy) - 3;
        using var ring = new SKPaint
        {
            Color = new SKColor(0x8A, 0x8A, 0x8E), IsStroke = true,
            StrokeWidth = 1.5f, IsAntialias = true,
        };
        canvas.DrawCircle(cx, cy, r, ring);
        canvas.DrawLine(cx, cy - r, cx, cy - r + 5, ring); // 0° tick (up)
        var rad = (float)(_m.AzimuthDegrees * Math.PI / 180.0);
        // Azimuth is measured clockwise from up, in screen coordinates.
        var dx = MathF.Sin(rad);
        var dy = -MathF.Cos(rad);
        using var needle = new SKPaint
        {
            Color = new SKColor(0x0A, 0x84, 0xFF), IsStroke = true,
            StrokeWidth = 2.5f, IsAntialias = true, StrokeCap = SKStrokeCap.Round,
        };
        canvas.DrawLine(cx, cy, cx + dx * (r - 2), cy + dy * (r - 2), needle);
        canvas.DrawCircle(cx, cy, 2.5f, needle);
    }

    private void OnDialTouch(object? sender, SKTouchEventArgs e)
    {
        if (e.ActionType is not (SKTouchAction.Pressed or SKTouchAction.Moved))
            return;
        if (sender is not SKCanvasView view) return;
        var size = view.CanvasSize;
        var cx = size.Width / 2.0;
        var cy = size.Height / 2.0;
        var dx = e.Location.X - cx;
        var dy = e.Location.Y - cy;
        if (Math.Abs(dx) < 0.001 && Math.Abs(dy) < 0.001) return;
        var degrees = Math.Atan2(dx, -dy) * 180.0 / Math.PI;
        _m.AzimuthDegrees = degrees;   // the setter snaps to 5° steps
        RefreshAll();
        e.Handled = true;
    }
}
