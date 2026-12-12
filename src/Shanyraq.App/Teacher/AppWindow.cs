using System.Windows;

namespace Shanyraq.Teacher;

/// <summary>Base for all teacher windows: standard Windows 11 frame from the Fluent theme, Segoe UI Variable, Mica (or acrylic for dialogs).</summary>
public class AppWindow : Window
{
    /// <summary>Dialogs get an acrylic backdrop instead of Mica.</summary>
    public bool IsDialog { get; init; }

    public AppWindow()
    {
        FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("Ui");
        SourceInitialized += (_, _) => ThemeManager.SetBackdrop(this, IsDialog);
    }
}
