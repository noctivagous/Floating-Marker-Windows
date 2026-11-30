#if WINDOWS
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace FloatingMarkerWindows;

// A WinUI 3 window's content lives in a child HWND of class
// Microsoft.UI.Content.DesktopChildSiteBridge: that child is the
// window the pointer is actually over (WindowFromPoint says so),
// it receives the mouse messages, and on this app neither the
// XAML routed pointer events nor MAUI's gesture layer deliver
// mouse movement at all (all three tried and verified on the rig;
// keys, by contrast, route fine). So the pointer and the cursor
// are both handled here, at the bridge, with plain Win32.
internal static class BridgeWindow
{
    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(
        IntPtr parent, EnumChildProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RectInt rect);

    [StructLayout(LayoutKind.Sequential)]
    internal struct RectInt
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // The DesktopChildSiteBridge child of a WinUI window, or zero.
    public static IntPtr Find(IntPtr topHwnd)
    {
        var found = IntPtr.Zero;
        EnumChildWindows(topHwnd, (child, _) =>
        {
            var name = new StringBuilder(128);
            GetClassName(child, name, name.Capacity);
            if (name.ToString().Contains("DesktopChildSiteBridge"))
            {
                found = child;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // The bridge's origin within the top window's client area, in
    // physical pixels (the window frame's inset, e.g. 8,0).
    public static (int X, int Y) OffsetWithin(IntPtr topHwnd, IntPtr bridgeHwnd)
    {
        if (bridgeHwnd == topHwnd || bridgeHwnd == IntPtr.Zero)
            return (0, 0);
        if (!GetWindowRect(topHwnd, out var top) ||
            !GetWindowRect(bridgeHwnd, out var bridge))
            return (0, 0);
        return (bridge.Left - top.Left, bridge.Top - top.Top);
    }
}

// The brush tip as a real OS cursor (sixth pass, user amendment:
// the cursor is SET to the actual tip — never hidden). FM renders
// the tip as the cursor image (ActivePenLayer's custom NSCursor);
// the Windows equivalent is a runtime-created HCURSOR:
// the tip is rendered with SkiaSharp from Marker Settings (shape,
// width x height %, azimuth, ink colour) into a BGRA bitmap, turned
// into a cursor with CreateIconIndirect (hotspot at the tip's
// centre), and applied by a WM_SETCURSOR subclass on the bridge
// HWND whenever the pointer is over the paper canvas. The image is
// regenerated whenever a setting that changes the tip's appearance
// changes.
//
// Platform note: Windows presents cursors at the system cursor
// size, so a very large tip is scaled by the OS for display; the
// rendered image itself is faithful (shape, proportions, rotation,
// colour) up to the render cap below.
internal sealed class CanvasTipCursor
{
    private const uint WmSetCursor = 0x0020;
    private const long HtClient = 1;
    private const int MaxRenderDimension = 256;

    private delegate IntPtr SubclassProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    // The size Windows presents cursors at (SM_CXCURSOR): a custom
    // cursor authored larger than this is scaled DOWN by the OS,
    // which would misrepresent the brush tip's true size.
    public static int SystemCursorSize
    {
        get
        {
            var size = GetSystemMetrics(13);
            return size > 0 ? size : 32;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyCursor(IntPtr cursor);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointInt point);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref PointInt point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconIndirect(ref IconInfo info);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BitmapInfo bmi, uint usage,
        out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateBitmap(
        int width, int height, uint planes, uint bitsPerPixel, IntPtr bits);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointInt
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public bool IsIcon; // false = cursor
        public int HotspotX;
        public int HotspotY;
        public IntPtr MaskBitmap;
        public IntPtr ColorBitmap;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ColorsUsed;
        public int ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
    }

    // The subclass callback must be rooted for the process lifetime.
    private static readonly SubclassProc Proc = OnMessage;
    private static readonly Dictionary<IntPtr, CanvasTipCursor> ByWindow = new();

    private readonly IntPtr _hwnd; // the bridge (or the top window)
    private readonly int _offsetX; // bridge origin in window-client px
    private readonly int _offsetY;
    // Canvas bounds in window-client PHYSICAL pixels.
    private readonly Func<(double X, double Y, double Width, double Height)?>
        _canvasClientRectPx;
    private IntPtr _cursor;
    private int _appliedCount;

    private CanvasTipCursor(IntPtr hwnd, int offsetX, int offsetY,
        Func<(double X, double Y, double Width, double Height)?> canvasClientRectPx)
    {
        _hwnd = hwnd;
        _offsetX = offsetX;
        _offsetY = offsetY;
        _canvasClientRectPx = canvasClientRectPx;
    }

    public bool HasCustomCursor => _cursor != IntPtr.Zero;

    // Seventh pass: the poll channel applies the tip directly.
    // WM_SETCURSOR is not reliably delivered to the bridge HWND
    // for physical mouse input in this WinUI island (see the
    // pass-7 notes in DocumentPage), so DocumentPage's pointer
    // poll calls this on every tick while the pointer is over
    // the canvas. SetCursor is the same call the WM_SETCURSOR
    // handler makes; doing it on a timer does not depend on any
    // message being delivered to any particular HWND.
    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CursorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Cursor;
        public PointInt ScreenPos;
    }

    // Whether the most recent ApplyNow left the tip as the
    // current cursor (sampled immediately after SetCursor). The
    // page uses it to decide whether the drawn tip outline stands
    // down (tip really is the cursor) or stays up (the framework
    // is showing the arrow, so the outline is the tip the user
    // gets — FM's draw half, with the hide half unavailable).
    public bool LastApplyMatched { get; private set; }

    public void ApplyNow()
    {
        if (_cursor == IntPtr.Zero)
            return;
        SetCursor(_cursor);
        _appliedCount++;
        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        var ok = GetCursorInfo(ref info);
        var matched = ok && info.Cursor == _cursor;
        if (matched != LastApplyMatched || _appliedCount is 1 or 100 or 1000)
            Log($"tip cursor applied x{_appliedCount} " +
                $"thread={Environment.CurrentManagedThreadId} " +
                $"current=0x{info.Cursor.ToInt64():X} tip=0x{_cursor.ToInt64():X} " +
                $"match={matched}");
        LastApplyMatched = matched;
    }

    // Restore the standard arrow once, when the poll finds the
    // pointer has left the canvas after applying the tip.
    public static void RestoreArrow()
    {
        SetCursor(LoadCursor(IntPtr.Zero, (IntPtr)32512)); // IDC_ARROW
    }

    // Pass 8 verification support: the current global cursor
    // handle, sampled IN-PROCESS. An external process's
    // GetCursorInfo read the standard arrow over the canvas even
    // in regimes where in-app sampling caught a different cursor
    // (pass 7), so the hide-and-draw proof samples here, in the
    // process that owns the window.
    public static IntPtr CurrentCursorHandle()
    {
        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        return GetCursorInfo(ref info) ? info.Cursor : IntPtr.Zero;
    }

    public static IntPtr ArrowCursorHandle() =>
        LoadCursor(IntPtr.Zero, (IntPtr)32512); // IDC_ARROW

    public static CanvasTipCursor? Install(IntPtr topHwnd,
        Func<(double X, double Y, double Width, double Height)?> canvasClientRectPx)
    {
        if (topHwnd == IntPtr.Zero)
            return null;
        var bridge = BridgeWindow.Find(topHwnd);
        var target = bridge != IntPtr.Zero ? bridge : topHwnd;
        if (ByWindow.TryGetValue(target, out var existing))
            return existing;
        var (offsetX, offsetY) = BridgeWindow.OffsetWithin(topHwnd, target);
        var tipCursor = new CanvasTipCursor(target, offsetX, offsetY, canvasClientRectPx);
        if (!SetWindowSubclass(target, Proc, UIntPtr.Zero, IntPtr.Zero))
            return null;
        ByWindow[target] = tipCursor;
        Log($"tip cursor subclass on {(bridge != IntPtr.Zero ? "bridge" : "top")} hwnd, offset {offsetX},{offsetY}");
        return tipCursor;
    }

    private static IntPtr OnMessage(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (msg == WmSetCursor && (lParam.ToInt64() & 0xFFFF) == HtClient &&
            ByWindow.TryGetValue(hWnd, out var self) &&
            self._cursor != IntPtr.Zero && self.PointerOverCanvas())
        {
            // Let the island's own handling run FIRST (it sets
            // the framework's cursor), then set the tip: in this
            // WinUI island the framework's cursor application
            // overrides a SetCursor made before it (measured in
            // pass 7: GetCursorInfo immediately after SetCursor
            // already showed the arrow). Last writer wins.
            DefSubclassProc(hWnd, msg, wParam, lParam);
            SetCursor(self._cursor);
            self._appliedCount++;
            if (self._appliedCount == 1)
                Log("tip cursor applied over canvas");
            return (IntPtr)1;
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    // The same post-framework application on the TOP window:
    // WM_SETCURSOR is also delivered there, and the framework's
    // cursor handling for the island hangs off that window.
    private static readonly Dictionary<IntPtr, CanvasTipCursor> ByTopWindow = new();
    private static readonly SubclassProc TopProc = OnTopMessage;

    public void InstallOnTop(IntPtr topHwnd)
    {
        if (topHwnd == IntPtr.Zero || ByTopWindow.ContainsKey(topHwnd))
            return;
        if (SetWindowSubclass(topHwnd, TopProc, (UIntPtr)3, IntPtr.Zero))
        {
            ByTopWindow[topHwnd] = this;
            Log("tip cursor subclass on top hwnd (post-framework)");
        }
    }

    private static IntPtr OnTopMessage(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        var result = DefSubclassProc(hWnd, msg, wParam, lParam);
        if (msg == WmSetCursor &&
            ByTopWindow.TryGetValue(hWnd, out var self) &&
            self._cursor != IntPtr.Zero && self.PointerOverCanvas())
        {
            SetCursor(self._cursor);
            self._appliedCount++;
            if (self._appliedCount == 1)
                Log("tip cursor applied over canvas (top)");
            return (IntPtr)1;
        }
        return result;
    }

    // Replace the cursor image with a newly rendered tip. The bitmap
    // is BGRA (SkiaSharp's surface format on Windows); the hotspot
    // is the tip's centre, which the renderer marks.
    public void UpdateTip(SKBitmap bitmap, int hotspotX, int hotspotY)
    {
        var created = CreateCursorFromBitmap(bitmap, hotspotX, hotspotY);
        if (created == IntPtr.Zero)
        {
            Log($"tip cursor creation FAILED (win32 {Marshal.GetLastWin32Error()}) " +
                $"for {bitmap.Width}x{bitmap.Height}");
            return;
        }
        var old = _cursor;
        _cursor = created;
        Log($"tip cursor created {bitmap.Width}x{bitmap.Height} hotspot {hotspotX},{hotspotY} handle=0x{created.ToInt64():X}");
        if (old != IntPtr.Zero)
            DestroyCursor(old);
    }

    // Install a fully transparent cursor: the "hide" half of the
    // hide-and-draw fallback used when the tip is larger than the
    // system cursor size (the OS would shrink a real tip cursor to
    // that size and misrepresent it). The page draws the tip's true
    // outline on the canvas instead. This is a deliberate, logged
    // fallback — never silent.
    public void UpdateBlank()
    {
        using var bitmap = new SKBitmap(32, 32,
            SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(SKColors.Transparent);
        var created = CreateCursorFromBitmap(bitmap, 16, 16);
        if (created == IntPtr.Zero)
        {
            Log($"blank cursor creation FAILED (win32 {Marshal.GetLastWin32Error()})");
            return;
        }
        var old = _cursor;
        _cursor = created;
        Log("blank cursor installed (hide-and-draw fallback)");
        if (old != IntPtr.Zero)
            DestroyCursor(old);
    }

    private static IntPtr CreateCursorFromBitmap(SKBitmap bitmap, int hotspotX, int hotspotY)
    {
        var width = Math.Min(bitmap.Width, MaxRenderDimension);
        var height = Math.Min(bitmap.Height, MaxRenderDimension);
        var pixels = new byte[width * height * 4];
        // Copy row by row (the source may be wider than the cap).
        for (var y = 0; y < height; y++)
        {
            var src = bitmap.GetPixelSpan().Slice(y * bitmap.RowBytes, width * 4);
            src.CopyTo(pixels.AsSpan(y * width * 4, width * 4));
        }

        var bmi = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = Marshal.SizeOf<BitmapInfoHeader>(),
                Width = width,
                Height = -height, // top-down
                Planes = 1,
                BitCount = 32,
            },
        };
        var color = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out var bits,
            IntPtr.Zero, 0);
        if (color == IntPtr.Zero || bits == IntPtr.Zero)
            return IntPtr.Zero;
        Marshal.Copy(pixels, 0, bits, pixels.Length);
        // Colour cursors still need a mask bitmap; an all-zero AND
        // mask lets the colour bitmap's alpha rule.
        var mask = CreateBitmap(width, height, 1, 1, IntPtr.Zero);
        if (mask == IntPtr.Zero)
        {
            DeleteObject(color);
            return IntPtr.Zero;
        }
        var info = new IconInfo
        {
            IsIcon = false,
            HotspotX = hotspotX,
            HotspotY = hotspotY,
            MaskBitmap = mask,
            ColorBitmap = color,
        };
        var cursor = CreateIconIndirect(ref info);
        DeleteObject(color);
        DeleteObject(mask);
        return cursor;
    }

    private bool PointerOverCanvas()
    {
        try
        {
            var rect = _canvasClientRectPx();
            if (rect is null)
                return false;
            var (x, y, width, height) = rect.Value;
            // The provider's rect is in bridge-client pixels (the
            // page measures from the XAML root, whose origin is the
            // bridge's client top-left) -> screen.
            var topLeft = new PointInt
            {
                X = (int)Math.Round(x),
                Y = (int)Math.Round(y),
            };
            if (!ClientToScreen(_hwnd, ref topLeft))
                return false;
            if (!GetCursorPos(out var pointer))
                return false;
            return pointer.X >= topLeft.X && pointer.X <= topLeft.X + width &&
                   pointer.Y >= topLeft.Y && pointer.Y <= topLeft.Y + height;
        }
        catch
        {
            return false;
        }
    }

    internal static void Log(string message)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(),
                "FloatingMarkerWindows-keylog.txt");
            File.AppendAllText(path,
                $"{DateTimeOffset.Now:O} source=Cursor {message}\n");
        }
        catch
        {
            // Diagnostic only.
        }
    }
}

// Mouse input read straight off the bridge HWND (see BridgeWindow):
// WM_MOUSEMOVE / WM_LBUTTONDOWN / WM_LBUTTONUP / WM_MOUSELEAVE,
// positions in bridge-client physical pixels. The document page
// converts them to document points and applies FM's semantics.
internal sealed class CanvasBridgePointer
{
    private const uint WmMouseMove = 0x0200;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmMouseLeave = 0x02A3;
    private const int MkLButton = 0x0001;
    private const uint TmeLeave = 0x00000002;

    private delegate IntPtr SubclassProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TrackMouseEventParams parameters);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouseEventParams
    {
        public int Size;
        public uint Flags;
        public IntPtr HwndTrack;
        public uint HoverTime;
    }

    private static readonly SubclassProc Proc = OnMessage;
    private static readonly SubclassProc CensusProc = OnCensusMessage;
    private static readonly HashSet<uint> TopSeenMessages = new();
    private static readonly Dictionary<IntPtr, CanvasBridgePointer> ByWindow = new();

    // Census-only subclass on the TOP window: which messages does
    // the top HWND receive? (The bridge census showed paint
    // messages only — input must enter somewhere else.)
    private static IntPtr OnCensusMessage(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (TopSeenMessages.Add(msg))
            CanvasTipCursor.Log($"top census: first msg 0x{msg:X4}");
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    public Action<int, int, bool>? Moved;   // bridge-client px, left button down
    public Action<int, int>? Pressed;
    public Action? Released;
    public Action? Left;

    // The bridge's origin within the top window's client area (px).
    public int OffsetX { get; private set; }
    public int OffsetY { get; private set; }

    // The bridge HWND itself (the page's self-test needs it for
    // ClientToScreen when it injects pointer input).
    public IntPtr BridgeHwnd { get; private set; }

    private int _moveCount;
    private static readonly HashSet<uint> SeenMessages = new();

    private CanvasBridgePointer()
    {
    }

    public static CanvasBridgePointer? Install(IntPtr topHwnd)
    {
        if (topHwnd == IntPtr.Zero)
            return null;
        var bridge = BridgeWindow.Find(topHwnd);
        if (bridge == IntPtr.Zero)
            return null; // no bridge yet; the caller retries
        if (ByWindow.TryGetValue(bridge, out var existing))
            return existing;
        var pointer = new CanvasBridgePointer();
        var (offsetX, offsetY) = BridgeWindow.OffsetWithin(topHwnd, bridge);
        pointer.OffsetX = offsetX;
        pointer.OffsetY = offsetY;
        pointer.BridgeHwnd = bridge;
        // Subclass id 1: the tip cursor owns id 0 on the same HWND.
        if (!SetWindowSubclass(bridge, Proc, (UIntPtr)1, IntPtr.Zero))
            return null;
        ByWindow[bridge] = pointer;
        SetWindowSubclass(topHwnd, CensusProc, (UIntPtr)2, IntPtr.Zero);
        CanvasTipCursor.Log($"bridge pointer subclass installed, offset {offsetX},{offsetY}");
        return pointer;
    }

    private static IntPtr OnMessage(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        // Message census (diagnostic): name the first occurrence of
        // every distinct message this HWND receives, so the input
        // channel the bridge actually speaks is on record.
        if (SeenMessages.Add(msg))
            CanvasTipCursor.Log($"bridge census: first msg 0x{msg:X4}");
        if (ByWindow.TryGetValue(hWnd, out var self))
        {
            var lp = lParam.ToInt64();
            var x = (short)(lp & 0xFFFF);
            var y = (short)((lp >> 16) & 0xFFFF);
            switch (msg)
            {
                case WmMouseMove:
                    var tracking = new TrackMouseEventParams
                    {
                        Size = Marshal.SizeOf<TrackMouseEventParams>(),
                        Flags = TmeLeave,
                        HwndTrack = hWnd,
                    };
                    TrackMouseEvent(ref tracking);
                    self._moveCount++;
                    if (self._moveCount is 1 or 2 or 50)
                        CanvasTipCursor.Log(
                            $"bridge moved #{self._moveCount} at px {x},{y}");
                    self.Moved?.Invoke(x, y, (wParam.ToInt64() & MkLButton) != 0);
                    break;
                case WmLButtonDown:
                    CanvasTipCursor.Log($"bridge pressed at px {x},{y}");
                    // Capture the mouse for the drag's duration: the
                    // button-up then reaches this HWND even if the
                    // pointer strays outside it, and a WM_MOUSELEAVE
                    // mid-drag cannot end the drag early (it did —
                    // the leave is generated from the pointer's real
                    // position, which message-level steering does not
                    // move; a flesh-and-blood drag out of the window
                    // hit the same path).
                    SetCapture(hWnd);
                    self.Pressed?.Invoke(x, y);
                    break;
                case WmLButtonUp:
                    self.Released?.Invoke();
                    ReleaseCapture();
                    break;
                case WmMouseLeave:
                    self.Left?.Invoke();
                    break;
            }
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }
}

// Seventh pass: polling access to the REAL pointer state. The
// bridge subclass (above) only sees mouse messages that Windows
// delivers to the bridge HWND; with a physical mouse those
// messages do not arrive in practice (the diagnostic log for the
// user's 2026-11-29 session shows exactly two bridge moves, both
// at startup, and no presses, across minutes of physical use
// while physical keys logged throughout). These calls read the
// pointer's global state instead — position, button, foreground
// window, window under the pointer — which is true for a
// physical mouse by construction, and which a test harness can
// also drive honestly (SetCursorPos moves the real position;
// mouse_event/SendInput set the real button state).
internal static class PointerPoll
{
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointInt point);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref PointInt point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(PointInt point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr child);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointInt
    {
        public int X;
        public int Y;
    }

    private const int VkLButton = 0x01;
    private const int VkMButton = 0x04;

    public static IntPtr ForegroundWindow => GetForegroundWindow();

    public static uint ProcessIdOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return 0;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    public static uint CurrentProcessId => (uint)Environment.ProcessId;

    public static bool LeftButtonDown =>
        (GetAsyncKeyState(VkLButton) & 0x8000) != 0;

    // Batch 1: the middle button — the pan drag's button, read
    // from the same global state as the left button.
    public static bool MiddleButtonDown =>
        (GetAsyncKeyState(VkMButton) & 0x8000) != 0;

    // A key's global state right now (used to resync the page's
    // modifier tracking, whose keyup can be missed when focus
    // moves to another window mid-chord).
    public static bool KeyDown(int virtualKey) =>
        (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    // The pointer position in the given HWND's client coordinates
    // (physical pixels), from the global cursor position.
    public static bool TryClientPoint(IntPtr hwnd, out int px, out int py)
    {
        px = 0;
        py = 0;
        if (hwnd == IntPtr.Zero)
            return false;
        if (!GetCursorPos(out var point))
            return false;
        if (!ScreenToClient(hwnd, ref point))
            return false;
        px = point.X;
        py = point.Y;
        return true;
    }

    // A specific screen point in the given HWND's client
    // coordinates (physical pixels). The wheel hook reports the
    // pointer position that came WITH the wheel event, which is
    // not necessarily where GetCursorPos reads by the time the
    // handler runs.
    public static bool TryClientPointAt(IntPtr hwnd, int screenX,
        int screenY, out int px, out int py)
    {
        px = 0;
        py = 0;
        if (hwnd == IntPtr.Zero)
            return false;
        var point = new PointInt { X = screenX, Y = screenY };
        if (!ScreenToClient(hwnd, ref point))
            return false;
        px = point.X;
        py = point.Y;
        return true;
    }

    // The HWND the pointer is physically over right now.
    public static IntPtr WindowUnderCursor()
    {
        if (!GetCursorPos(out var point))
            return IntPtr.Zero;
        return WindowFromPoint(point);
    }

    public static bool IsWithin(IntPtr ancestor, IntPtr hwnd) =>
        hwnd != IntPtr.Zero && ancestor != IntPtr.Zero &&
        (hwnd == ancestor || IsChild(ancestor, hwnd));
}

// Batch 1: the scrollwheel. Wheel input does not arrive as window
// messages in usable quantity in this WinUI island (the pass-7
// finding for mouse messages generally — the bridge subclass sees
// essentially none of the physical stream), and the poll cannot
// read it: GetAsyncKeyState has no wheel channel, the wheel is an
// event, not a state. A low-level mouse hook (WH_MOUSE_LL) sees
// every wheel event system-wide with its screen position and
// delta, independent of message delivery to any window. The hook
// itself decides nothing: it forwards (screenX, screenY, delta)
// to the subscriber and always passes the event on; the document
// page gates it exactly like the pointer poll (foreground
// process, pointer over this window, canvas gate) before acting.
// The callback runs on the installing thread, which must pump
// messages — installation happens on the UI thread, from the
// poll tick. Keep the callback fast: it only reads the event
// struct and raises the event.
internal sealed class WheelHook
{
    private const int WhMouseLl = 14;
    private const int WmMouseWheel = 0x020A;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook,
        HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook,
        int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointInt
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct
    {
        public PointInt Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    private readonly HookProc _proc;
    private IntPtr _hook;

    // (screenX, screenY, delta): delta is signed, 120 per notch,
    // positive = wheel up (away from the user) = zoom in.
    public event Action<int, int, int>? Wheel;

    private WheelHook()
    {
        _proc = Callback;
    }

    public static WheelHook? Install()
    {
        var hook = new WheelHook();
        hook._hook = SetWindowsHookEx(WhMouseLl, hook._proc,
            GetModuleHandle(null), 0);
        return hook._hook != IntPtr.Zero ? hook : null;
    }

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && wParam == (IntPtr)WmMouseWheel)
        {
            var data = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
            var delta = (short)(data.MouseData >> 16);
            Wheel?.Invoke(data.Point.X, data.Point.Y, delta);
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }
}
#endif
