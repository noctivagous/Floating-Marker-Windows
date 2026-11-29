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
            SetCursor(self._cursor);
            self._appliedCount++;
            if (self._appliedCount == 1)
                Log("tip cursor applied over canvas");
            return (IntPtr)1;
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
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
        Log($"tip cursor created {bitmap.Width}x{bitmap.Height} hotspot {hotspotX},{hotspotY}");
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
#endif
