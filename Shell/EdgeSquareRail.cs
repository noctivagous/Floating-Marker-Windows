namespace FloatingMarkerWindows.ShellParts;

// EdgeSquareRail (app phase, 2026-11-30): the Drawing Settings
// access the UI design study settled — a column of squares on the
// window's right edge, one square per settings section, each
// square opening its section. Under the laptop defaults the rail
// sits on the interior edge and its panels open into the interior;
// the squares carry short codes (the full section title is the
// accessibility description), FM's panel order top to bottom.
// Selecting a square reports through the callback; the host owns
// the panel the sections appear in. The selected square is filled
// with the same accent the titlebar chips use.
public sealed class EdgeSquareRail
{
    private static readonly Color IdleBackground = Color.FromArgb("#2C2C2E");
    private static readonly Color IdleStroke = Color.FromArgb("#5A5A5E");
    private static readonly Color IdleText = Color.FromArgb("#C9C9CC");
    private static readonly Color SelectedBackground = Color.FromArgb("#0A84FF");
    private static readonly Color SelectedText = Color.FromArgb("#FFFFFF");

    private readonly Dictionary<string, Border> _squares = new();
    private string? _selectedKey;

    public View Root { get; }

    public EdgeSquareRail(
        IReadOnlyList<(string Key, string Code, string Title)> items,
        Action<string> onSelect)
    {
        var stack = new VerticalStackLayout { Spacing = 3 };
        foreach (var (key, code, title) in items)
        {
            var label = new Label
            {
                Text = code,
                TextColor = IdleText,
                FontSize = 9,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center,
            };
            var square = new Border
            {
                AutomationId = $"RailSquare{key}",
                BackgroundColor = IdleBackground,
                Stroke = IdleStroke,
                StrokeThickness = 1,
                WidthRequest = 38,
                HeightRequest = 30,
                Content = label,
            };
            SemanticProperties.SetDescription(square, title);
            var captured = key;
            square.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() => onSelect(captured)),
            });
            _squares[key] = square;
            stack.Children.Add(square);
        }
        Root = stack;
    }

    public void SetSelected(string? key)
    {
        if (_selectedKey is not null && _squares.TryGetValue(_selectedKey, out var old))
        {
            old.BackgroundColor = IdleBackground;
            if (old.Content is Label oldLabel)
                oldLabel.TextColor = IdleText;
        }
        _selectedKey = key;
        if (key is not null && _squares.TryGetValue(key, out var square))
        {
            square.BackgroundColor = SelectedBackground;
            if (square.Content is Label label)
                label.TextColor = SelectedText;
        }
    }
}
