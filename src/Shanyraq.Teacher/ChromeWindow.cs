using System.Windows;
using System.Windows.Input;

namespace Shanyraq.Teacher;

/// <summary>Base window: themed custom title bar (style "ChromeWindow" in Theme.xaml) with working caption buttons.</summary>
public class ChromeWindow : Window
{
    public ChromeWindow()
    {
        Style = (Style)Application.Current.FindResource("ChromeWindow");
        SourceInitialized += (_, _) => ThemeManager.UpdateTitleBar(this);
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) =>
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        }));
    }
}
