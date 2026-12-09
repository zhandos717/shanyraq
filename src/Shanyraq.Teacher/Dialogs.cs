using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Shanyraq.Teacher;

/// <summary>Small dialogs (confirm / info / text prompts) and helpers shared by all teacher windows.</summary>
public static class Dialogs
{
    public static Brush Res(string key) => (Brush)Application.Current.Resources[key];
    public static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    public static TextBlock Label(string text, string brush = "Text2", double margin = 0) =>
        new() { Text = text, Foreground = Res(brush), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(margin, 0, 8, 0) };

    public static Button Button(string text, string? glyph, Action click, string? style = null)
    {
        var b = new Button { Content = text, Tag = glyph, Margin = new Thickness(0, 0, 8, 0) };
        if (style is not null) b.Style = StyleOf(style);
        b.Click += (_, _) => click();
        return b;
    }

    private static (ChromeWindow, StackPanel, StackPanel) Shell(Window? owner, string title, string text, double width = 460)
    {
        var w = new ChromeWindow
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        var body = new StackPanel { Margin = new Thickness(26, 6, 26, 22) };
        if (text.Length > 0)
            body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = Res("Text"), LineHeight = 21, Margin = new Thickness(0, 0, 0, 16) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, -8, 0) };
        w.Content = body;
        return (w, body, buttons);
    }

    private static Button Action(string text, Action click, string? style = null)
    {
        var b = Button(text, null, click, style);
        b.MinWidth = 104;
        return b;
    }

    public static bool Confirm(Window owner, string text, string title = "Растау")
    {
        var ok = false;
        var (w, body, buttons) = Shell(owner, title, text);
        buttons.Children.Add(Action("Иә", () => { ok = true; w.Close(); }, "Primary"));
        buttons.Children.Add(Action("Жоқ", w.Close));
        body.Children.Add(buttons);
        w.ShowDialog();
        return ok;
    }

    public static void Info(Window owner, string text, string title = "Shanyraq")
    {
        var (w, body, buttons) = Shell(owner, title, text, 520);
        buttons.Children.Add(Action("Жарайды", w.Close, "Primary"));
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
            body.Children.Add(new TextBlock { Text = (pw ? label[1..] : label).TrimEnd(':').ToUpperInvariant(), Style = StyleOf("Caps"), Margin = new Thickness(0, 2, 0, 6) });
            Control box;
            if (pw) { var p = new PasswordBox { Password = value }; getters.Add(() => p.Password); box = p; }
            else { var t = new TextBox { Text = value, TextWrapping = TextWrapping.Wrap }; getters.Add(() => t.Text); box = t; }
            box.Margin = new Thickness(0, 0, 0, 14);
            first ??= box;
            body.Children.Add(box);
        }
        void Ok() { result = getters.Select(g => g()).ToArray(); w.Close(); }
        buttons.Children.Add(Action("Сақтау", Ok, "Primary"));
        buttons.Children.Add(Action("Болдырмау", w.Close));
        body.Children.Add(buttons);
        w.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Ok(); }
            if (e.Key == Key.Escape) w.Close();
        };
        w.Loaded += (_, _) => first?.Focus();
        w.ShowDialog();
        return result;
    }
}
