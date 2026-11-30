#if WINDOWS
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace FloatingMarkerWindows.ShellParts;

// WindowChrome (app phase, 2026-11-30): the document window's own
// frame. The window goes borderless (OverlappedPresenter with border
// and titlebar off), the app's titlebar band becomes the titlebar,
// and this class answers the questions the OS used to answer from
// the frame: what is under the pointer (WM_NCHITTEST), how large the
// client area is when maximised (WM_NCCALCSIZE), and the
// minimise/maximise/close commands themselves.
//
// The regions come from the page as laid-out rectangles in DIP
// coordinates with the client area's top-left as origin — the same
// boxes the layout produced (caption.min / caption.max /
// caption.close / drag.titlebar in the layout kit's naming), so the
// drawn chrome and the hit chrome cannot drift apart.
//
// Two input paths, because the client area is a ContentIsland:
// inside the island, InputNonClientPointerSource takes the
// caption / minimise / maximise / close regions and the system
// supplies dragging, double-click maximise, the snap-layout
// flyout on the maximise region, and the SC_* commands (classic
// WM_NCHITTEST answers on the bridge HWND were measured to be
// ignored for these behaviours — island input travels its own
// route). The sizing-border ring around the island belongs to
// the top window, whose subclass answers WM_NCHITTEST there with
// the resize codes, and WM_GETMINMAXINFO everywhere so a
// maximise fills the work area instead of covering the taskbar.
//
// The component is window-agnostic: any window can install it with
// its own region provider. It was written for the document window
// first and is destined for the layout kit's general package once it
// has been proven here.

/// <summary>The chrome's regions, in DIPs from the client area's
/// top-left. <see cref="Excluded"/> rects (live controls inside the
/// drag band, e.g. the chip bar) are carved out of the drag region:
/// points inside them answer HTCLIENT so the controls keep their
/// clicks.</summary>
public sealed record ChromeRegions(
    Rect Drag,
    Rect Minimize,
    Rect Maximize,
    Rect Close,
    IReadOnlyList<Rect> Excluded,
    double ResizeDip = 8,
    double CornerDip = 18);

public sealed class WindowChrome
{
    private const uint WmNcHitTest = 0x0084;
    private const uint WmSize = 0x0005;
    private const uint WmWindowPosChanged = 0x0047;

    private const int HtClient = 1;
    private const int HtCaption = 2;
    private const int HtMinButton = 8;
    private const int HtMaxButton = 9;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;
    private const int HtClose = 20;

    private delegate IntPtr SubclassProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref PointInt point);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public BridgeWindow.RectInt Monitor;
        public BridgeWindow.RectInt Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out BridgeWindow.RectInt rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter,
        int x, int y, int cx, int cy, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hWnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref Margins margins);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointInt { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left; public int Right; public int Top; public int Bottom; }

    private static readonly SubclassProc Proc = OnMessage;
    private static readonly Dictionary<IntPtr, (WindowChrome Chrome, int OffsetX, int OffsetY)> ByWindow = new();

    private readonly IntPtr _topHwnd;
    private readonly AppWindow _appWindow;
    private readonly Microsoft.UI.Xaml.Window _window;
    private readonly Func<ChromeRegions?> _regions;
    private readonly Action<string> _log;
    private bool _applyingFrame;
    private Microsoft.UI.Input.InputNonClientPointerSource? _pointerSource;

    /// <summary>Raised (on the UI thread) when the window's
    /// maximised state may have changed, so the page can swap the
    /// maximise/restore glyph.</summary>
    public event Action? StateChanged;

    public bool IsMaximized => IsZoomed(_topHwnd);

    // The borderless presenter's maximise covers the whole
    // display including the taskbar (measured: window
    // -7,-7..1927,1087 on a 1920x1080 screen whose work area is
    // 1920x1032), because a captionless window's default
    // maximised size is the monitor, not the work area. The
    // standard answer is WM_GETMINMAXINFO: report the work area
    // as the maximised size/position and let the OS and the
    // presenter run the maximise themselves, so the zoom state,
    // the frame metrics and the region refreshes all stay
    // consistent. (An earlier build intercepted SC_MAXIMIZE and
    // moved the window by hand; the frame controller latched
    // maximised metrics and the restored client came back inset
    // 15 px on three sides. Measured, rejected.)
    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public PointInt Reserved;
        public PointInt MaxSize;
        public PointInt MaxPosition;
        public PointInt MinTrackSize;
        public PointInt MaxTrackSize;
    }

    private void HandleMinMax(IntPtr lParam)
    {
        try
        {
            var monitor = MonitorFromWindow(_topHwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info))
                return;
            var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            mmi.MaxSize = new PointInt
            {
                X = info.Work.Right - info.Work.Left,
                Y = info.Work.Bottom - info.Work.Top,
            };
            mmi.MaxPosition = new PointInt
            {
                X = info.Work.Left - info.Monitor.Left,
                Y = info.Work.Top - info.Monitor.Top,
            };
            Marshal.StructureToPtr(mmi, lParam, false);
        }
        catch
        {
            // Leave the defaults: a taskbar-covering maximise,
            // never a broken one.
        }
    }

    private WindowChrome(IntPtr topHwnd, AppWindow appWindow,
        Microsoft.UI.Xaml.Window window,
        Func<ChromeRegions?> regions, Action<string> log)
    {
        _topHwnd = topHwnd;
        _appWindow = appWindow;
        _window = window;
        _regions = regions;
        _log = log;
    }

    public static WindowChrome? Install(Microsoft.UI.Xaml.Window window,
        Func<ChromeRegions?> regions, Action<string>? log = null)
    {
        log ??= _ => { };
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            if (hwnd == IntPtr.Zero)
                return null;
            var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
            var appWindow = AppWindow.GetFromWindowId(id);
            if (appWindow.Presenter is not OverlappedPresenter presenter)
            {
                log("window chrome: presenter is not OverlappedPresenter; native frame kept");
                return null;
            }
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
            log($"window chrome: presenter after SetBorderAndTitleBar: " +
                $"HasBorder={presenter.HasBorder} HasTitleBar={presenter.HasTitleBar}");

            // Rounded corners (Windows 11) and a DWM shadow: a
            // borderless window loses the shadow the frame used to
            // draw; extending the frame one pixel into the client
            // area at the top brings the DWM shadow back without a
            // visible border.
            var corner = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref corner, sizeof(int));
            var margins = new Margins { Left = 0, Right = 0, Top = 1, Bottom = 0 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            var chrome = new WindowChrome(hwnd, appWindow, window, regions, log);
            if (!SetWindowSubclass(hwnd, Proc, (UIntPtr)7, IntPtr.Zero))
            {
                log("window chrome: SetWindowSubclass on the top window failed");
                return null;
            }
            ByWindow[hwnd] = (chrome, 0, 0);
            // The client area is a ContentIsland (the
            // DesktopChildSiteBridge covers it), and classic
            // WM_NCHITTEST answers on the bridge do NOT drive the
            // non-client behaviours: measured on the rig, the
            // bridge answered HTCAPTION correctly and the window
            // never moved, because button input in the island
            // travels the island's input route, not classic
            // WM_NCLBUTTONDOWN. The island-aware API is
            // InputNonClientPointerSource: it takes the caption /
            // minimise / maximise / close regions (DIPs from the
            // client origin — the same boxes the layout produced)
            // and the system supplies dragging, double-click
            // maximise, the snap-layout flyout on the maximise
            // region, and the caption commands. The top window's
            // subclass above still answers WM_NCHITTEST for the
            // sizing-border ring the island does not cover.
            try
            {
                chrome._pointerSource =
                    Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(appWindow.Id);
                chrome.RefreshRegions();
                log("window chrome: InputNonClientPointerSource regions set");
            }
            catch (Exception ex)
            {
                log($"window chrome: InputNonClientPointerSource failed: {ex.Message}");
            }
            log("window chrome installed (borderless, NCHITTEST regions live)");
            // Frame alignment is not a one-shot (see ApplyFrame):
            // run it now, again on activation, and whenever the
            // presenter or visibility changes under us.
            chrome.ApplyFrame();
            window.Activated += (_, _) => chrome.ApplyFrame();
            appWindow.Changed += (_, args) =>
            {
                if (args.DidPresenterChange || args.DidVisibilityChange)
                    chrome.ApplyFrame();
            };
            return chrome;
        }
        catch (Exception ex)
        {
            log($"window chrome install failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    // Align the HWND and the visual tree with the borderless
    // presenter. The presenter reports borderless from the start,
    // but measured on the rig: at install time (page Loaded) the
    // HWND still carries WS_THICKFRAME | WS_DLGFRAME (style
    // 0x144F0000, client inset 8 px on every side), MAUI's titlebar
    // strip is not in the visual tree yet, and the frame bits come
    // back when the window is shown (style 0x140F0000 measured
    // seconds after a clean install). So this runs at install, on
    // activation, on presenter/visibility changes, and on demand
    // (ReassertFrame). Idempotent; logs only what it changed.
    // Dropping the frame bits is safe because WM_NCHITTEST above
    // supplies the resize zones the thick frame provided;
    // WS_SYSMENU and the min/max box bits stay, so the system menu
    // and taskbar behaviour are unchanged.
    public void ReassertFrame() => ApplyFrame();

    private void ApplyFrame()
    {
        if (_applyingFrame)
            return;
        _applyingFrame = true;
        try
        {
            const int GwlStyle = -16;
            const long WsThickFrame = 0x00040000, WsDlgFrame = 0x00400000, WsBorder = 0x00800000;
            var styleBefore = GetWindowLongPtr(_topHwnd, GwlStyle).ToInt64();
            var styleAfter = styleBefore & ~(WsThickFrame | WsDlgFrame | WsBorder);
            if (styleAfter != styleBefore)
            {
                SetWindowLongPtr(_topHwnd, GwlStyle, (IntPtr)styleAfter);
                const uint SwpFrameChanged = 0x0020, SwpNoMove = 0x0002,
                    SwpNoSize = 0x0001, SwpNoZOrder = 0x0004;
                SetWindowPos(_topHwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder);
                _log($"window chrome: style 0x{styleBefore:X} -> 0x{styleAfter:X}");
            }
            CollapseTitleBarStrip();
            // MAUI also drives this pointer source for its own
            // titlebar; re-assert our regions alongside the frame.
            RefreshRegions();
        }
        catch (Exception ex)
        {
            _log($"window chrome: ApplyFrame failed: {ex.Message}");
        }
        finally
        {
            _applyingFrame = false;
        }
    }

    // MAUI places a titlebar strip (a TitleBar-typed element
    // carrying the AppTitle text) at the top of the window's client
    // area. With our own band as the titlebar the strip is dead
    // height: collapse the element. (AppWindow has no SetTitleBar
    // in WinAppSDK 1.8, so the visual tree is the way in.) The walk
    // is shallow (the strip sits at the window root, outside the
    // page's subtree) and the element types seen at the top levels
    // are logged when nothing matches, so a framework change shows
    // up in the log instead of silently failing.
    private void CollapseTitleBarStrip()
    {
        try
        {
            if (_window.Content is not Microsoft.UI.Xaml.FrameworkElement root)
                return;
            var queue = new Queue<(Microsoft.UI.Xaml.DependencyObject Node, int Depth)>();
            queue.Enqueue((root, 0));
            var seen = new List<string>();
            while (queue.Count > 0)
            {
                var (node, depth) = queue.Dequeue();
                var type = node.GetType();
                if (depth <= 2)
                    seen.Add($"{depth}:{type.Name}");
                if (depth > 0 && type.FullName?.Contains("TitleBar") == true &&
                    node is Microsoft.UI.Xaml.UIElement element)
                {
                    if (element.Visibility != Microsoft.UI.Xaml.Visibility.Collapsed)
                    {
                        element.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                        _log($"window chrome: collapsed titlebar strip element {type.FullName}");
                    }
                    return;
                }
                if (depth >= 4)
                    continue;
                var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                    queue.Enqueue((Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i), depth + 1));
            }
            if (seen.Count > 1)
                _log($"window chrome: no TitleBar element found; top tree: {string.Join(", ", seen)}");
        }
        catch (Exception ex)
        {
            _log($"window chrome: titlebar strip collapse failed: {ex.Message}");
        }
    }

    // Push the current regions (from the page's laid-out boxes)
    // into the non-client pointer source. The drag region is the
    // band minus the excluded live controls (the chip bar) minus
    // the caption buttons, expressed as up to two rects: left of
    // the exclusion and between the exclusion and the buttons.
    // Called at install and whenever the page's layout changes.
    public void RefreshRegions()
    {
        if (_pointerSource is null)
            return;
        try
        {
            var regions = _regions();
            if (regions is null)
                return;
            static RectInt32 R(Rect r) => new(
                (int)Math.Round(r.X), (int)Math.Round(r.Y),
                (int)Math.Round(r.Width), (int)Math.Round(r.Height));
            _pointerSource.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Minimize, new[] { R(regions.Minimize) });
            _pointerSource.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Maximize, new[] { R(regions.Maximize) });
            _pointerSource.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Close, new[] { R(regions.Close) });
            var drag = new List<RectInt32>();
            var band = regions.Drag;
            Rect? cut = regions.Excluded.Count > 0 ? regions.Excluded[0] : null;
            var buttonsLeft = regions.Minimize.X;
            if (cut is { } cutRect)
            {
                if (cutRect.X > band.X)
                    drag.Add(R(new Rect(band.X, band.Y, cutRect.X - band.X, band.Height)));
                var midX = cutRect.X + cutRect.Width;
                if (buttonsLeft > midX)
                    drag.Add(R(new Rect(midX, band.Y, buttonsLeft - midX, band.Height)));
            }
            else if (buttonsLeft > band.X)
            {
                drag.Add(R(new Rect(band.X, band.Y, buttonsLeft - band.X, band.Height)));
            }
            _pointerSource.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Caption, drag.ToArray());
            var summary = $"drag=[{string.Join(" ", drag)}] min={regions.Minimize} max={regions.Maximize} close={regions.Close}";
            if (summary != _lastRegionsSummary)
            {
                _lastRegionsSummary = summary;
                _log($"window chrome: regions now {summary}");
            }
        }
        catch (Exception ex)
        {
            _log($"window chrome: RefreshRegions failed: {ex.Message}");
        }
    }

    private string? _lastRegionsSummary;

    public void Minimize()
    {
        if (_appWindow.Presenter is OverlappedPresenter p)
            p.Minimize();
    }

    public void ToggleMaximize()
    {
        if (_appWindow.Presenter is not OverlappedPresenter p)
            return;
        if (IsMaximized) p.Restore();
        else p.Maximize();
    }

    public void Close() => _appWindow.Destroy();

    private static IntPtr OnMessage(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (ByWindow.TryGetValue(hWnd, out var entry))
        {
            if (msg == 0x0024 /* WM_GETMINMAXINFO */)
            {
                var result = DefSubclassProc(hWnd, msg, wParam, lParam);
                entry.Chrome.HandleMinMax(lParam);
                return result;
            }
            if (msg == WmNcHitTest)
                return entry.Chrome.HitTest(hWnd, lParam, entry.OffsetX, entry.OffsetY);
            if (msg is WmSize or WmWindowPosChanged)
                entry.Chrome.StateChanged?.Invoke();
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private IntPtr HitTest(IntPtr hWnd, IntPtr lParam, int offsetX, int offsetY)
    {
        var point = new PointInt
        {
            X = (short)(lParam.ToInt64() & 0xFFFF),
            Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF),
        };
        if (!ScreenToClient(hWnd, ref point))
            return (IntPtr)HtClient;
        var px = point.X + offsetX;
        var py = point.Y + offsetY;
        var scale = Math.Max(96, GetDpiForWindow(_topHwnd)) / 96.0;
        var regions = _regions();
        if (regions is null)
            return (IntPtr)HtClient;
        double X(double dip) => dip * scale;
        bool In(Rect r, double x, double y) =>
            x >= X(r.X) && x < X(r.X + r.Width) && y >= X(r.Y) && y < X(r.Y + r.Height);

        if (!IsMaximized && GetClientRect(_topHwnd, out var client))
        {
            var w = client.Right - client.Left;
            var h = client.Bottom - client.Top;
            var edge = X(regions.ResizeDip);
            var corner = X(regions.CornerDip);
            var left = px < edge;
            var right = px >= w - edge;
            var top = py < edge;
            var bottom = py >= h - edge;
            if (left && py < corner) return (IntPtr)HtTopLeft;
            if (right && py < corner) return (IntPtr)HtTopRight;
            if (left && py >= h - corner) return (IntPtr)HtBottomLeft;
            if (right && py >= h - corner) return (IntPtr)HtBottomRight;
            if (left) return (IntPtr)HtLeft;
            if (right) return (IntPtr)HtRight;
            if (top) return (IntPtr)HtTop;
            if (bottom) return (IntPtr)HtBottom;
        }
        if (In(regions.Close, px, py)) return (IntPtr)HtClose;
        if (In(regions.Maximize, px, py)) return (IntPtr)HtMaxButton;
        if (In(regions.Minimize, px, py)) return (IntPtr)HtMinButton;
        if (In(regions.Drag, px, py))
        {
            foreach (var excluded in regions.Excluded)
                if (In(excluded, px, py))
                    return (IntPtr)HtClient;
            return (IntPtr)HtCaption;
        }
        return (IntPtr)HtClient;
    }
}
#endif
