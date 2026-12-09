using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;
using PasswordBox = Wpf.Ui.Controls.PasswordBox;

namespace Synyp.Teacher;

/// <summary>Small dark dialogs (confirm / info / text prompts) shared by all teacher windows.</summary>
public static class Dialogs
{
    public static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    public static FluentWindow Window(string title, double width, double height, Window? owner = null)
    {
        var w = new FluentWindow
        {
            Title = title, Width = width, Height = height,
            WindowBackdropType = WindowBackdropType.None, ExtendsContentIntoTitleBar = true, Background = Res("Bg"),
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = owner, FontFamily = new FontFamily("Segoe UI"),
        };
        return w;
    }

    /// <summary>Window content with a title bar on top.</summary>
    public static DockPanel Frame(FluentWindow w)
    {
        var root = new DockPanel { Background = w.Background }; // the theme may later replace the window background
        var bar = new TitleBar { Title = w.Title, ShowMaximize = false, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        w.Content = root;
        return root;
    }

    private static (FluentWindow, StackPanel, StackPanel) Shell(Window? owner, string title, string text, double width = 460)
    {
        var w = Window(title, width, 240, owner);
        w.SizeToContent = SizeToContent.Height;
        w.ResizeMode = ResizeMode.NoResize;
        var root = Frame(w);
        var body = new StackPanel { Margin = new Thickness(24, 8, 24, 20) };
        if (text.Length > 0) body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 0, 0, 14) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(body);
        return (w, body, buttons);
    }

    private static Button Btn(string text, ControlAppearance a, Action click)
    {
        var b = new Button { Content = text, Appearance = a, MinWidth = 110, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 7, 14, 7) };
        b.Click += (_, _) => click();
        return b;
    }

    public static bool Confirm(Window owner, string text, string title = "Растау")
    {
        var ok = false;
        var (w, body, buttons) = Shell(owner, title, text);
        buttons.Children.Add(Btn("Иә", ControlAppearance.Primary, () => { ok = true; w.Close(); }));
        buttons.Children.Add(Btn("Жоқ", ControlAppearance.Secondary, w.Close));
        body.Children.Add(buttons);
        w.ShowDialog();
        return ok;
    }

    public static void Info(Window owner, string text, string title = "Сынып желісі")
    {
        var (w, body, buttons) = Shell(owner, title, text, 520);
        buttons.Children.Add(Btn("OK", ControlAppearance.Primary, w.Close));
        body.Children.Add(buttons);
        w.ShowDialog();
    }

    /// <summary>Asks for one or more text values; returns null if cancelled. A field label starting with '*' is a password.</summary>
    public static string[]? Prompt(Window? owner, string title, string text, params (string Label, string Value)[] fields)
    {
        string[]? result = null;
        var (w, body, buttons) = Shell(owner, title, text, 480);
        var getters = new List<Func<string>>();
        Control? first = null;
        foreach (var (label, value) in fields)
        {
            var pw = label.StartsWith('*');
            body.Children.Add(new TextBlock { Text = pw ? label[1..] : label, Foreground = Res("Muted"), Margin = new Thickness(0, 4, 0, 6) });
            Control box;
            if (pw) { var p = new PasswordBox { Password = value }; getters.Add(() => p.Password); box = p; }
            else { var t = new TextBox { Text = value, TextWrapping = TextWrapping.Wrap }; getters.Add(() => t.Text); box = t; }
            box.Margin = new Thickness(0, 0, 0, 10);
            first ??= box;
            body.Children.Add(box);
        }
        void Ok() { result = getters.Select(g => g()).ToArray(); w.Close(); }
        buttons.Children.Add(Btn("OK", ControlAppearance.Primary, Ok));
        buttons.Children.Add(Btn("Болдырмау", ControlAppearance.Secondary, w.Close));
        body.Children.Add(buttons);
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && fields.Length > 0) { e.Handled = true; Ok(); } if (e.Key == Key.Escape) w.Close(); };
        w.Loaded += (_, _) => first?.Focus();
        w.ShowDialog();
        return result;
    }
}
