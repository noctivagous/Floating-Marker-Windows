using Microsoft.Maui.Platform;
#if WINDOWS
using Microsoft.UI.Windowing;
using Windows.Graphics;
#endif

namespace FloatingMarkerWindows;

// Floating Marker's window arrangement, mirrored from the Mac app:
// one document window (pure canvas) with single-purpose panels around it
// (AppDelegate.arrangeApplicationPanels / FMDocument.xib / MainMenu.xib).
public partial class App : Application
{
    private bool _panelsOpened;

    public App()
    {
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var doc = new Window(new DocumentPage())
        {
            Title = "Untitled — Floating Marker",
            Width = 1150,
            Height = 690,
        };
        Place(doc, 8, 170, 1150, 690);
        doc.Created += (_, _) => OpenPanels();
        return doc;
    }

    private void OpenPanels()
    {
        if (_panelsOpened) return;
        _panelsOpened = true;

        // Only FM's Marker Settings strip is opened as a free
        // floater. Layers and the Keyboard Panel are interior
        // drawers in the document window, and since stage 3 the
        // Drawing Settings live in the document window too, behind
        // the edge-square rail — the shipped defaults are the
        // laptop (single-window) arrangement. The Drawing Settings
        // window still exists in the catalog for the multi-window
        // arrangement; it just no longer opens by default. SVG XML
        // Output and Debug likewise stay unopened.
        foreach (var p in PanelCatalog.All.Where(p =>
                     p.Name is "Marker Settings"))
        {
            ContentPage page = p.Name switch
            {
                "Drawing Settings" => new DrawingSettingsPage(),
                "Marker Settings" => new MarkerSettingsPage(),
                _ => new PanelPage(p.Name, p.Purpose),
            };
            var w = new Window(page)
            {
                Title = p.Name,
                Width = p.W,
                Height = p.H,
            };
            Place(w, p.X, p.Y, p.W, p.H);
            OpenWindow(w);
        }
    }

    // Position a MAUI window on the Windows desktop via its AppWindow.
    private static void Place(Window window, int x, int y, int width, int height)
    {
#if WINDOWS
        void Apply()
        {
            if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window native)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(native);
                var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
                var appWindow = AppWindow.GetFromWindowId(id);
                appWindow.MoveAndResize(new RectInt32(x, y, width, height));
            }
        }
        window.HandlerChanged += (_, _) => Apply();
        if (window.Handler != null) Apply();
#endif
    }
}

public record PanelSpec(string Name, string Purpose, int X, int Y, int W, int H);

public static class PanelCatalog
{
    // Positions/sizes approximate FM's layout on a 1920x1080 screen:
    // Marker Settings spans the top; the document sits below-left;
    // Drawing Settings runs down the right; Layers, SVG output and the
    // tray/keyboard panels attach around the document window.
    public static readonly PanelSpec[] All =
    {
        new("Marker Settings", "Ink and line settings: brush tip, size, azimuth, altitude, ink and shading.", 8, 8, 1904, 162),
        new("Drawing Settings", "Line-work and drawing settings for the active drawing entity.", 1592, 170, 320, 690),
        new("Layers Panel", "Pages and layers of the document: ordering, visibility, active layer.", 1170, 112, 300, 300),
        new("SVG XML Output", "The document's SVG XML, as written to the .fmkr file.", 1170, 424, 412, 300),
        new("Debug Window", "Debug output.", 1170, 736, 412, 124),
        new("Keyboard Panel", "On-screen keyboard: key-click drawing controls for the canvas.", 8, 872, 660, 196),
        new("Grid Color Picker Panel", "Paint/fill mode tray and grid colour picker.", 680, 872, 912, 196),
    };
}
