namespace FloatingMarkerWindows;

// Drawing Settings, the floating window: a ScrollView stacking
// every section card from DrawingSettingsSections in FM's order,
// with FM's "Jump to Section..." popup as a native Picker over the
// same section list. The sections themselves live in
// DrawingSettingsSections so the document window's edge-square rail
// can host them too (stage 3); this page is only the window shell.
public partial class DrawingSettingsPage : ContentPage
{
    private readonly DrawingSettingsSections _set = new();

    public DrawingSettingsPage()
    {
        InitializeComponent();
        foreach (var section in _set.Sections)
            SectionStack.Add(section.View);
        JumpPicker.ItemsSource = _set.Sections.Select(s => s.Title).ToList();
        JumpPicker.SelectedIndex = 0;   // the dropdown shows the current section
        JumpPicker.SelectedIndexChanged += OnJumpSelected;
    }

    private void OnJumpSelected(object? sender, EventArgs e)
    {
        if (JumpPicker.SelectedIndex < 0 || JumpPicker.SelectedIndex >= _set.Sections.Count)
            return;
        var target = _set.Sections[JumpPicker.SelectedIndex].View;
        MainThread.BeginInvokeOnMainThread(async () =>
            await SectionScroll.ScrollToAsync(target, ScrollToPosition.Start, true));
    }
}
