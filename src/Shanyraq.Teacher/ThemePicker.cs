using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Shanyraq.Teacher;

/// <summary>Theme swatch cards for the settings dialog; clicking one previews it live.</summary>
public sealed class ThemePicker : StackPanel
{
    private readonly List<(string Id, Border Card)> _cards = [];

    public ThemePicker(string current)
    {
        Children.Add(new TextBlock { Text = "ТАҚЫРЫП", Style = Dialogs.StyleOf("Caps"), Margin = new Thickness(0, 2, 0, 8) });
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var t in ThemeManager.All)
        {
            var card = Card(t);
            card.MouseLeftButtonUp += (_, _) => { ThemeManager.Apply(t.Id); Mark(t.Id); };
            _cards.Add((t.Id, card));
            row.Children.Add(card);
        }
        Children.Add(row);
        Mark(current);
    }

    private void Mark(string id)
    {
        foreach (var (cid, card) in _cards)
            card.SetResourceReference(Border.BorderBrushProperty, cid == id ? "Accent" : "Line");
    }

    private static Border Card(ThemeManager.Theme t)
    {
        // "system" shows its two palettes side by side
        var palettes = t.File is null
            ? new[] { ThemeManager.Palette("shanyraq"), ThemeManager.Palette("kiiz") }
            : new[] { ThemeManager.Palette(t.Id) };
        var preview = new Grid { Height = 46, ClipToBounds = true };
        for (var i = 0; i < palettes.Length; i++)
        {
            preview.ColumnDefinitions.Add(new ColumnDefinition());
            var p = palettes[i];
            var cell = new Grid { Background = (Brush)p["Bg"] };
            cell.Children.Add(new Border { Background = (Brush)p["Surface"], BorderBrush = (Brush)p["Line"], BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(8, 8, 8, 14) });
            cell.Children.Add(new Border { Background = (Brush)p["AccentFill"], CornerRadius = new CornerRadius(3), Width = 22, Height = 6, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 5) });
            Grid.SetColumn(cell, i);
            preview.Children.Add(cell);
        }
        var stack = new StackPanel();
        stack.Children.Add(new Border { CornerRadius = new CornerRadius(6, 6, 0, 0), ClipToBounds = true, Child = preview });
        stack.Children.Add(new TextBlock { Text = t.Name, FontSize = 12, Margin = new Thickness(8, 5, 8, 6) });
        return new Border
        {
            Width = 78, Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1.5),
            Child = stack, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = t.Id == "system" ? "Windows баптауына қарай: қараңғы — Шаңырақ, ашық — Киіз" : null,
        };
    }
}
