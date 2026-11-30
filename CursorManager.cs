#if WINDOWS
using Microsoft.UI.Input;

namespace FloatingMarkerWindows;

// Cursor management (ninth pass, user direction, 2026-11-29):
// "if it accepts a transparent image for the cursor then we can
// give it our own custom crosshair and it would be that which sits
// on top of the drawn brush tip" — "so then we would have a cursor
// management system in case we want to customize the cursor."
//
// This class is the single owner of the cursor over the
// canvas. It applies the managed cursor to TWO slots, which
// must always agree: (1) the ContentIsland's
// InputPointerSource.Cursor — the slot that governs while the
// pointer is parked (application SetCursor is re-asserted
// over by the framework, pass 7); and (2) the canvas view's
// UIElement.ProtectedCursor, which the island's per-move
// processing consults DURING pointer movement (black-square
// diagnostic, 2026-11-30). Pass 8 measured slot (2) unconsulted
// while parked, and passes 9-10 set it to the manager's Blank
// "for completeness": during movement it displaced the managed
// cursor for the whole motion, and the Blank through that path
// rendered as a solid black square. Leaving it unset is no
// better (pass 11 completion measurement): the framework
// default — the standard arrow — then wins for the whole
// motion instead. So the manager mirrors its current cursor
// onto the element (AttachElementCursor): whichever slot a
// given moment consults, it finds the managed cursor.
// The island slot is window-wide, so the manager knows
// nothing about canvases or regions: the document page's
// pointer poll decides WHICH named cursor should be current
// (its canvas gate is the region rule) and the manager applies
// it and re-asserts it periodically.
//
// HOW TO ADD A CURSOR (the whole point of the system):
//   1. Give it pixels: extend Cursors/build_cursor_resources.py
//      (pixels are generated, never hand-drawn, so spans and
//      hotspots are exact) and run it; it regenerates the .cur
//      files and Cursors/app.rc.
//   2. Give the new cursor the next RT_GROUP_CURSOR id in
//      app.rc — with two hard rules, both measured in the
//      framework spike (2026-11-29/30; see research/
//      custom-cursor-issue.md in the repo):
//        * NEVER an id in [100, 118]: the WinRT cursor loader
//          (InputDesktopResourceCursor.CreateFromModule) returns
//          a BUILT-IN cursor for ids in that band instead of the
//          resource — pass 9's ids 101/102 loaded successfully
//          and displayed as an I-beam and an hourglass.
//        * The resource must live in the app EXE itself: the
//          same out-of-band ids in a side DLL throw 0x80070716
//          (resource name not found) on this route, even though
//          plain Win32 LoadCursor reads that DLL fine. Pass 10
//          therefore embeds the cursors in the exe: app.rc is
//          compiled at build time (the FmEmbedExeResources
//          targets in the csproj) into the one merged Win32
//          resource csc embeds, alongside MAUI's icon, the App
//          SDK's merged manifest and the version info. The
//          pass 8/9 side DLL (CursorResources.dll) is retired.
//   3. Add ONE entry to the Registry below: a name, and either a
//      resource id or a system shape.
//   4. Select it: wherever the selection rule lives (today: the
//      document page's poll — crosshair when the "Tip crosshair"
//      setting is on, blank when it is off, the explicit Arrow
//      off the canvas), return the new name. Nothing else changes.
//
// Failure honesty: a resource cursor that fails to load is
// logged with its HRESULT and is NOT silently swapped for
// another cursor; applying it applies null (the framework
// default) and the next re-assert retries the load.
internal enum FmCursor
{
    // The framework default (the standard arrow). The manager
    // applies null to the island slot for this name.
    None,

    // Fully transparent: the arrow hidden, nothing in its place.
    // The "hide" half of FM's hide-and-draw, for when the tip
    // crosshair setting is off (the drawn tip still shows).
    Blank,

    // The standard arrow, applied explicitly. The document page
    // selects this off the canvas: leaving the slot null there
    // was measured (pass 9) to leave the Win32 current cursor
    // reading hidden (0) for seconds at a time over the window's
    // own header band, flickering through stale handles after
    // movement — the framework does not promptly substitute its
    // default on this island. An explicit arrow is the manager
    // holding the off-canvas state, not hoping for it.
    Arrow,

    // The custom crosshair resource: a fixed 24 px arm-to-arm
    // crosshair, hotspot at its centre, rendered by the OS on
    // top of the canvas-drawn brush tip. An absolute screen
    // reference — as a hardware cursor it cannot scale with
    // document magnification or tip size, by construction.
    Crosshair,
}

internal sealed class CursorManager
{
    // Pass 10: resource cursors load from the app EXE itself —
    // the only module the WinRT loader reads out-of-band ids
    // from (see the header comment). 
    private static string ResourceModule =>
        Environment.ProcessPath ??
        Path.Combine(AppContext.BaseDirectory,
            "FloatingMarkerWindows.exe");

    // The registry. A resource id is an RT_GROUP_CURSOR id in
    // the exe (see Cursors/app.rc); a null id with a non-null
    // shape is a framework system cursor. Ids 217/218 are
    // outside the [100, 118] built-in band.
    private static readonly (FmCursor Name, int? ResourceId,
        InputSystemCursorShape? Shape)[] Registry =
    {
        (FmCursor.Blank, 218, null),
        (FmCursor.Crosshair, 217, null),
        (FmCursor.Arrow, null, InputSystemCursorShape.Arrow),
    };

    private readonly InputPointerSource _source;
    private readonly Dictionary<FmCursor, InputCursor> _loaded = new();

    // The canvas view whose ProtectedCursor mirrors Current
    // (see the header comment), and the protected property
    // itself, resolved once by reflection — the pass 8/9 route.
    private Microsoft.UI.Xaml.FrameworkElement? _element;
    private System.Reflection.PropertyInfo? _elementCursorProp;

    // What the manager has applied (or last tried to apply) to
    // the island slot. FmCursor.None = framework default.
    public FmCursor Current { get; private set; } = FmCursor.None;

    public CursorManager(InputPointerSource source)
    {
        _source = source;
    }

    // Attach the canvas view: from now on its ProtectedCursor
    // mirrors the manager's current cursor, so the island's
    // per-move processing asserts the managed cursor too
    // (pass 11 — see the header comment for the two ways a
    // disagreeing or unset element cursor takes over during
    // movement). Called once, at install.
    public void AttachElementCursor(
        Microsoft.UI.Xaml.FrameworkElement element)
    {
        _element = element;
        _elementCursorProp = typeof(Microsoft.UI.Xaml.UIElement)
            .GetProperty("ProtectedCursor",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance);
        if (_elementCursorProp is null)
        {
            CanvasTipCursor.Log(
                "cursor manager: ProtectedCursor property not " +
                "found; element mirror unavailable");
            return;
        }
        MirrorElementCursor();
        CanvasTipCursor.Log(
            "cursor manager: canvas view ProtectedCursor " +
            "attached as mirror of the managed cursor");
    }

    // Apply the current cursor to the attached element, if any.
    // Called on every Set transition and every Reassert, so the
    // two slots cannot drift apart.
    private void MirrorElementCursor()
    {
        if (_element is null || _elementCursorProp is null)
            return;
        try
        {
            _elementCursorProp.SetValue(_element,
                GetFrameworkCursor(Current));
        }
        catch (Exception ex)
        {
            CanvasTipCursor.Log(
                "cursor manager: element mirror FAILED: " +
                $"{ex.GetType().Name} hr=0x{ex.HResult:X8}");
        }
    }

    // The framework cursor object for a name, loaded lazily and
    // cached on success only (a failure is retried on the next
    // call). Null for FmCursor.None, and null on load failure —
    // the failure is in the diagnostic log either way.
    public InputCursor? GetFrameworkCursor(FmCursor name)
    {
        if (name == FmCursor.None)
            return null;
        if (_loaded.TryGetValue(name, out var cached))
            return cached;
        foreach (var (entryName, resourceId, shape) in Registry)
        {
            if (entryName != name)
                continue;
            try
            {
                InputCursor created;
                if (resourceId is { } id)
                {
                    created = InputDesktopResourceCursor
                        .CreateFromModule(ResourceModule, (uint)id);
                }
                else
                {
                    created = InputSystemCursor.Create(shape!.Value);
                }
                _loaded[name] = created;
                CanvasTipCursor.Log(
                    $"cursor manager: '{name}' loaded " +
                    (resourceId is { } rid
                        ? $"from {Path.GetFileName(ResourceModule)} id {rid}"
                        : $"as system shape {shape}"));
                return created;
            }
            catch (Exception ex)
            {
                CanvasTipCursor.Log(
                    $"cursor manager: '{name}' load FAILED: " +
                    $"{ex.GetType().Name} hr=0x{ex.HResult:X8} — " +
                    "applying framework default instead, no substitute");
                return null;
            }
        }
        CanvasTipCursor.Log(
            $"cursor manager: '{name}' has no registry entry");
        return null;
    }

    // Apply a named cursor to the island slot. Setting the name
    // that is already current is a no-op (Reassert is the tool
    // for re-applying); transitions are logged.
    public void Set(FmCursor name)
    {
        if (Current == name)
            return;
        _source.Cursor = GetFrameworkCursor(name);
        Current = name;
        MirrorElementCursor();
        CanvasTipCursor.Log(
            $"cursor manager -> {name} (island cursor applied)");
    }

    // Re-apply the current name unconditionally. Island-level
    // events (a picker closing, a flyout) were measured in pass 8
    // resetting the island cursor mid-session, and a
    // transition-only application never restored it; the poll
    // therefore calls this periodically in both regions (for
    // FmCursor.None it re-applies null, clearing a managed
    // cursor an island event re-applied off-region).
    public void Reassert()
    {
        _source.Cursor = GetFrameworkCursor(Current);
        MirrorElementCursor();
    }
}
#endif
