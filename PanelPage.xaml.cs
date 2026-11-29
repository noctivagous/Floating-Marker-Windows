namespace FloatingMarkerWindows;

// Placeholder content for one of Floating Marker's floating panels.
public partial class PanelPage : ContentPage
{
    public PanelPage(string name, string purpose)
    {
        InitializeComponent();
        Title = name;
        PanelName.Text = name;
        PanelPurpose.Text = purpose;
    }
}
