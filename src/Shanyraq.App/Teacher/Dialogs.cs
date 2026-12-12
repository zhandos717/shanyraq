using Shanyraq.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Shanyraq.Teacher;

/// <summary>Small dialogs (confirm / info / text prompts) and helpers shared by all teacher windows.</summary>
public static class Dialogs
{
    public static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    /// <summary>Dark-neutral area behind screen images (follows the theme).</summary>
    public static Grid Thumb(params UIElement[] children)
    {
        var g = new Grid();
        g.SetResourceReference(Panel.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        foreach (var c in children) g.Children.Add(c);
        return g;
    }

    public static Button Button(string text, string? glyph, Action click, string? style = null)
    {
        var b = new Button { Content = text, Tag = glyph, Margin = new Thickness(0, 0, 8, 0) };
        if (style is not null) b.Style = StyleOf(style);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>ContentDialog-like window: title and content on the acrylic backdrop, buttons in an equal-width footer band.</summary>
    private static (AppWindow, StackPanel, Panel) Shell(Window? owner, string title, string text, double width = 460)
    {
        var w = new AppWindow
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Owner = owner, IsDialog = true,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = owner is null,
        };
        var body = new StackPanel { Margin = new Thickness(24, 12, 24, 24) };
        body.Children.Add(new TextBlock { Text = title, Style = StyleOf("SubtitleText"), Margin = new Thickness(0, 0, 0, 12) });
        if (text.Length > 0)
            body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 20, Margin = new Thickness(0, 0, 0, 16) });
        var buttons = new UniformGrid { Rows = 1, Margin = new Thickness(24, 24, 20, 24) };
        var footer = new Border { Child = buttons, BorderThickness = new Thickness(0, 1, 0, 0) };
        footer.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        DockPanel.SetDock(footer, Dock.Bottom);
        w.Content = new DockPanel { Children = { footer, body } };
        return (w, body, buttons);
    }
    private static Button Action(string text, Action click, string? style = null)
    {
        var b = Button(text, null, click, style);
        b.Margin = new Thickness(0, 0, 4, 0);
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        return b;
    }

    public static bool Confirm(Window? owner, string text, string? title = null)
    {
        var ok = false;
        var (w, body, buttons) = Shell(owner, title ?? L.T("Confirm"), text);
        buttons.Children.Add(Action(L.T("Yes"), () => { ok = true; w.Close(); }, "Primary"));
        buttons.Children.Add(Action(L.T("No"), w.Close));
        w.ShowDialog();
        return ok;
    }

    public static void Info(Window owner, string text, string title = "Shanyraq")
    {
        var (w, body, buttons) = Shell(owner, title, text, 520);
        buttons.Children.Add(Action(L.T("Ok"), w.Close, "Primary"));
        w.ShowDialog();
    }

    /// <summary>Asks for one or more text values; returns null if cancelled. A field label starting with '*' is a password.</summary>
    public static string[]? Prompt(Window? owner, string title, string text, params (string Label, string Value)[] fields) =>
        Prompt(owner, title, text, null, fields);

    /// <summary>Like <see cref="Prompt(Window?, string, string, ValueTuple{string, string}[])"/> with an extra element below the fields.</summary>
    public static string[]? Prompt(Window? owner, string title, string text, UIElement? extra, params (string Label, string Value)[] fields)
    {
        string[]? result = null;
        var (w, body, buttons) = Shell(owner, title, text, 480);
        var getters = new List<Func<string>>();
        Control? first = null;
        foreach (var (label, value) in fields)
        {
            var pw = label.StartsWith('*');
            body.Children.Add(new TextBlock { Text = (pw ? label[1..] : label).TrimEnd(':'), Margin = new Thickness(0, 2, 0, 6) });
            Control box;
            if (pw) { var p = new PasswordBox { Password = value }; getters.Add(() => p.Password); box = p; }
            else { var t = new TextBox { Text = value, TextWrapping = TextWrapping.Wrap }; getters.Add(() => t.Text); box = t; }
            box.Margin = new Thickness(0, 0, 0, 14);
            first ??= box;
            body.Children.Add(box);
        }
        if (extra is not null) body.Children.Add(extra);
        void Ok() { result = getters.Select(g => g()).ToArray(); w.Close(); }
        buttons.Children.Add(Action(L.T("Save"), Ok, "Primary"));
        buttons.Children.Add(Action(L.T("Cancel"), w.Close));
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
