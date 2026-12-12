using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>
/// First run: "Бұл компьютер кім?" — two option cards (teacher / student), language, Continue. While it is open it
/// listens for teacher beacons; when one is heard "Оқушы" is preselected and its cabinet is passed to the student setup.
/// </summary>
public sealed class RoleWindow : AppWindow
{
    private readonly RadioButton _teacher, _student;
    private readonly Border _info;
    private readonly TextBlock _infoText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 12, 12, 12) };
    private readonly Button _continue;
    private readonly ComboBox _lang = new() { Width = 170, DisplayMemberPath = "Name", VerticalAlignment = VerticalAlignment.Center };
    private readonly List<TeacherSeen> _heard = [];
    private TeacherFinder? _finder;
    private bool _userPicked;

    /// <summary>"teacher", "student" or null (closed).</summary>
    public string? Role { get; private set; }
    public string LangId => L.Languages[Math.Max(0, _lang.SelectedIndex)].Id;
    public IReadOnlyList<TeacherSeen> Heard => _heard;
    /// <summary>Cabinet announced by the teacher(s) heard, to prefill the student setup.</summary>
    public string? SuggestedCabinet => TeacherFinder.SuggestCabinet(_heard);

    public RoleWindow(bool listen = true)
    {
        Title = "Shanyraq";
        Width = 680;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var body = new StackPanel { Margin = new Thickness(32, 16, 32, 24) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        head.Children.Add(new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/logo-32.png")), Width = 28, Height = 28, Margin = new Thickness(0, 0, 14, 0) });
        head.Children.Add(Tr(new TextBlock { Style = Dialogs.StyleOf("TitleText"), VerticalAlignment = VerticalAlignment.Center }, "RoleTitle"));
        body.Children.Add(head);
        body.Children.Add(Tr(new TextBlock { Style = Dialogs.StyleOf("Secondary"), FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) }, "RoleSub"));

        // InfoBar (success): a teacher was heard
        var icon = new TextBlock { Text = "", Style = Dialogs.StyleOf("Glyph"), Margin = new Thickness(0, 0, 14, 0) };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorSuccessBrush");
        var infoRow = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        infoRow.Children.Add(icon);
        infoRow.Children.Add(_infoText);
        _info = new Border { Style = Dialogs.StyleOf("InfoBar"), Child = infoRow, Margin = new Thickness(0, 0, 0, 16), Visibility = Visibility.Collapsed };
        _info.SetResourceReference(Border.BackgroundProperty, "SystemFillColorSuccessBackgroundBrush");
        body.Children.Add(_info);

        var cards = new UniformGrid2();
        _teacher = Option("", "Teacher", "RoleTeacherDesc");
        _student = Option("", "Student", "RoleStudentDesc");
        _student.Margin = new Thickness(12, 0, 0, 0);
        cards.Children.Add(_teacher);
        cards.Children.Add(_student);
        body.Children.Add(cards);

        // footer: language left, Continue right
        _lang.ItemsSource = L.Languages.Select(l => new { l.Id, l.Name }).ToList();
        _lang.SelectedIndex = Array.FindIndex(L.Languages, l => l.Id == L.Lang);
        _lang.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(() => L.Set(LangId));
        _continue = new Button { Style = Dialogs.StyleOf("Primary"), MinWidth = 140, IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Right };
        Tr(_continue, "Continue");
        _continue.Click += (_, _) => { Role = _teacher.IsChecked == true ? Roles.Teacher : Roles.Student; Close(); };
        var footer = new DockPanel { Margin = new Thickness(32, 20, 32, 22) };
        var langRow = new StackPanel { Orientation = Orientation.Horizontal };
        langRow.Children.Add(new TextBlock { Text = "", Style = Dialogs.StyleOf("Glyph"), Margin = new Thickness(0, 0, 10, 0) });
        langRow.Children.Add(_lang);
        DockPanel.SetDock(langRow, Dock.Left);
        footer.Children.Add(langRow);
        footer.Children.Add(_continue);
        var band = new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0) };
        band.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        band.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        DockPanel.SetDock(band, Dock.Bottom);
        Content = new DockPanel { Children = { band, body } };

        L.Changed += Relabel;
        Closed += (_, _) =>
        {
            L.Changed -= Relabel;
            _ = _finder?.DisposeAsync().AsTask();
        };
        if (listen)
            Loaded += (_, _) =>
            {
                try
                {
                    _finder = new TeacherFinder();
                    _finder.Found += t => Dispatcher.BeginInvoke(() => Heard_(t));
                    _finder.Start();
                }
                catch { _finder = null; } // no network: the user simply picks
            };
    }

    private sealed class UniformGrid2 : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGrid2() { Rows = 1; Columns = 2; }
    }

    private static T Tr<T>(T element, string key) where T : FrameworkElement
    {
        var prop = element is TextBlock ? TextBlock.TextProperty : ContentControl.ContentProperty;
        element.SetBinding(prop, new System.Windows.Data.Binding($"[{key}]") { Source = Strings.Instance });
        return element;
    }

    /// <summary>Big Windows 11 option card: glyph, title, description; accent border when chosen.</summary>
    private RadioButton Option(string glyph, string titleKey, string descKey)
    {
        var rb = new RadioButton { GroupName = "Role", Cursor = System.Windows.Input.Cursors.Hand, FocusVisualStyle = null };
        var g = new TextBlock { Text = glyph, Style = Dialogs.StyleOf("Glyph"), FontSize = 36, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
        g.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        var check = new TextBlock { Text = "", Style = Dialogs.StyleOf("Glyph"), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Hidden };
        check.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        var stack = new StackPanel();
        stack.Children.Add(new Grid { Children = { g, check } });
        stack.Children.Add(Tr(new TextBlock { Style = Dialogs.StyleOf("SubtitleText") }, titleKey));
        stack.Children.Add(Tr(new TextBlock { Style = Dialogs.StyleOf("Secondary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FontSize = 13, LineHeight = 19 }, descKey));
        var card = new Border { Style = Dialogs.StyleOf("Card"), Padding = new Thickness(22, 20, 22, 22), Child = stack, MinHeight = 190 };
        var template = new ControlTemplate(typeof(RadioButton)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        rb.Template = template;
        rb.Content = card;
        void Paint()
        {
            var on = rb.IsChecked == true;
            card.SetResourceReference(Border.BorderBrushProperty, on ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");
            card.BorderThickness = new Thickness(on ? 2 : 1);
            card.Padding = new Thickness(on ? 21 : 22, on ? 19 : 20, on ? 21 : 22, on ? 21 : 22);
            card.SetResourceReference(Border.BackgroundProperty, on || rb.IsMouseOver ? "CardBackgroundFillColorSecondaryBrush" : "CardBackgroundFillColorDefaultBrush");
            check.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        }
        rb.Checked += (_, _) => { Paint(); _continue.IsEnabled = true; };
        rb.Unchecked += (_, _) => Paint();
        rb.MouseEnter += (_, _) => Paint();
        rb.MouseLeave += (_, _) => Paint();
        rb.PreviewMouseLeftButtonDown += (_, _) => _userPicked = true;
        Paint();
        return rb;
    }

    /// <summary>A teacher beacon arrived: say so and preselect the student role (unless the user already picked).</summary>
    public void Heard_(TeacherSeen t)
    {
        _heard.Add(t);
        Relabel();
        _info.Visibility = Visibility.Visible;
        if (!_userPicked && TeacherFinder.SuggestRole(_heard) == Roles.Student) _student.IsChecked = true;
    }

    private void Relabel()
    {
        if (SuggestedCabinet is { } cab) _infoText.Text = L.F("TeacherFound", cab);
    }
}
