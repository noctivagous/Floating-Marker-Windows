#if WINDOWS
using Microsoft.UI.Input;

namespace FloatingMarkerWindows;

// Cursor management (ninth pass, user direction, 2026-11-29):
// "if it accepts a transparent image for the cursor then we can
// give it our own custom crosshair and it would be that which sits
// on top of the drawn brush tip" — "so then we would have a cursor
// management system in case we want to customize the cursor."
//
// This class is the single owner of the one cursor slot this
// WinUI island actually obeys: the ContentIsland's
// InputPointerSource.Cursor (measured in pass 8 — UIElement
// .ProtectedCursor, set on the canvas view, is NOT consulted by
// this island; application SetCursor is re-asserted over by the
// framework, pass 7). That slot is window-wide, so the manager
// knows nothing about canvases or regions: the document page's
// pointer poll decides WHICH named cursor should be current
// (its canvas gate is the region rule) and the manager applies
// it and re-asserts it periodically.
//
// HOW TO ADD A CURSOR (the whole point of the system):
//   1. Give it pixels: extend Cursors/build_cursor_resources.py
//      (pixels are generated, never hand-drawn, so spans and
//      hotspots are exact), run Cursors/build-cursors.ps1 on the
//      rig to rebuild CursorResources.dll, and check the DLL in.
//      The new cursor gets the next RT_GROUP_CURSOR id in
//      Cursors/cursors.rc (101 and 102 are taken).
//   2. Add ONE entry to the Registry below: a name, and either a
//      resource id or a system shape.
//   3. Select it: wherever the selection rule lives (today: the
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
    private const string ResourceModule = "CursorResources.dll";

    // The registry. A resource id is an RT_GROUP_CURSOR id in
    // CursorResources.dll (see Cursors/cursors.rc); a null id
    // with a non-null shape is a framework system cursor.
    private static readonly (FmCursor Name, int? ResourceId,
        InputSystemCursorShape? Shape)[] Registry =
    {
        (FmCursor.Blank, 101, null),
        (FmCursor.Crosshair, 102, null),
        (FmCursor.Arrow, null, InputSystemCursorShape.Arrow),
    };

    private readonly InputPointerSource _source;
    private readonly Dictionary<FmCursor, InputCursor> _loaded = new();

    // What the manager has applied (or last tried to apply) to
    // the island slot. FmCursor.None = framework default.
    public FmCursor Current { get; private set; } = FmCursor.None;

    public CursorManager(InputPointerSource source)
    {
        _source = source;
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
                    var path = Path.Combine(
                        AppContext.BaseDirectory, ResourceModule);
                    created = InputDesktopResourceCursor
                        .CreateFromModule(path, (uint)id);
                }
                else
                {
                    created = InputSystemCursor.Create(shape!.Value);
                }
                _loaded[name] = created;
                CanvasTipCursor.Log(
                    $"cursor manager: '{name}' loaded " +
                    (resourceId is { } rid
                        ? $"from {ResourceModule} id {rid}"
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
    }
}
#endif
