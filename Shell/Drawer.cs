namespace FloatingMarkerWindows.ShellParts;

/// <summary>Which edge of its host a drawer parks beyond.</summary>
public enum DrawerEdge { Top, Bottom, Left, Right }

// Drawer (app phase, 2026-11-30): a view that slides between its
// laid-out position (open) and a parked position beyond one edge
// of its host (closed). The slide is a translation, not a resize:
// the content keeps its size and simply moves, the way the design
// study's drawers do. The host clips (Layout.IsClippedToBounds),
// so a parked drawer sits inside the host's clip region — present
// in the tree, invisible on screen — and at the end of a slide-out
// it is removed from view entirely (IsVisible = false), which is
// what the layout assertions measure as "closed = no box".
//
// The fraction (1 = open, 0 = parked) is the single state; the
// translation is derived from it, so an interrupted slide reverses
// from wherever it had reached. Committing with a fixed animation
// name per drawer makes a new slide abort the one it replaces.
public sealed class Drawer
{
    private readonly View _view;
    private readonly DrawerEdge _edge;
    private readonly double _extent;
    private double _fraction;

    public bool IsOpen { get; private set; }

    public Drawer(View view, DrawerEdge edge, double extent, bool open = true)
    {
        _view = view;
        _edge = edge;
        _extent = extent;
        IsOpen = open;
        _fraction = open ? 1 : 0;
        Apply();
        _view.IsVisible = open;
    }

    private (double X, double Y) ParkedOffset => _edge switch
    {
        DrawerEdge.Top => (0, -_extent),
        DrawerEdge.Bottom => (0, _extent),
        DrawerEdge.Left => (-_extent, 0),
        _ => (_extent, 0),
    };

    private void Apply()
    {
        var (x, y) = ParkedOffset;
        _view.TranslationX = x * (1 - _fraction);
        _view.TranslationY = y * (1 - _fraction);
    }

    public void SetOpen(bool open, bool animate = true)
    {
        IsOpen = open;
        var target = open ? 1.0 : 0.0;
        if (open)
            _view.IsVisible = true;
        if (!animate)
        {
            _view.AbortAnimation($"drawer-{_view.AutomationId}");
            _fraction = target;
            Apply();
            _view.IsVisible = open;
            return;
        }
        var start = _fraction;
        var animation = new Animation(v =>
        {
            _fraction = v;
            Apply();
        }, start, target);
        animation.Commit(_view, $"drawer-{_view.AutomationId}",
            16, 160, Easing.CubicOut, (_, cancelled) =>
            {
                if (!IsOpen && !cancelled)
                    _view.IsVisible = false;
            });
    }
}
