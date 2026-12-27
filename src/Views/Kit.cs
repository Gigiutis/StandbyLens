using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace StandbyLens;

internal static class Kit
{
    public const string Ink = "#172D40", Muted = "#516679", Teal = "#086A5B", Line = "#D6E0E6",
        Pale = "#E8F6F0", Blue = "#28579F", Amber = "#875200", Grey = "#F5F8FA", White = "#FFFFFF";

    public static SolidColorBrush Paint(string color) => new(Color.Parse(color));
    public static T Named<T>(T c, string label, string? id = null) where T : Control
    {
        AutomationProperties.SetName(c, label);
        if (id != null) AutomationProperties.SetAutomationId(c, id);
        return c;
    }

    public static TextBlock Text(string value, double size = 14, string color = Ink, FontWeight weight = FontWeight.Normal)
        => new()
        {
            Text = value, FontSize = size, Foreground = Paint(color), FontWeight = weight,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            LineHeight = Math.Ceiling(size * 1.4)
        };

    public static TextBlock Heading(string value, double size = 18, string color = Ink) =>
        Text(value, size, color, FontWeight.SemiBold);

    public static TextBlock Label(string value, string color = Muted)
    {
        var t = Text(value.ToUpperInvariant(), 11.5, color, FontWeight.SemiBold);
        t.LetterSpacing = 0.95;
        return t;
    }

    public static StackPanel Stack(double spacing, params Control[] children)
    {
        var p = new StackPanel { Spacing = spacing };
        foreach (var control in children) p.Children.Add(control);
        return p;
    }

    public static StackPanel Row(double spacing, params Control[] children)
    {
        var p = Stack(spacing, children);
        p.Orientation = Orientation.Horizontal;
        p.VerticalAlignment = VerticalAlignment.Center;
        return p;
    }

    public static Grid Columns(string sizes, double spacing, params Control[] children)
    {
        var grid = new Grid { ColumnDefinitions = new(sizes), ColumnSpacing = spacing };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetColumn(children[i], i);
            grid.Children.Add(children[i]);
        }
        return grid;
    }

    public static Border Surface(Control content, double padding = 20, string background = White, string border = Line,
        double radius = 12) => new()
    {
        Child = content, Background = Paint(background), BorderBrush = Paint(border),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(radius), Padding = new Thickness(padding),
        VerticalAlignment = VerticalAlignment.Top
    };
    public static Border Rule() => new() { Background = Paint(Line), Height = 1 };

    public static Button ActionButton(string title, string id, Action run, bool primary = false)
    {
        var button = Named(new Button { Content = title }, title, id);
        if (primary) button.Classes.Add("primary");
        button.Click += (_, _) => run();
        return button;
    }

    public static ComboBox Choices(string label, string id, string[] choices, int selected) => Named(
        new ComboBox { ItemsSource = choices, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch },
        label, id);

    public static Control Symbol(string data, string color, int size = 22)
    {
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data), Stroke = Paint(color), StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round, Width = 24, Height = 24
        };
        return new Viewbox { Child = icon, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
    }

    public static Control Token(string text, string color = Teal, string background = Pale)
    {
        var label = Text(text, 12, color, FontWeight.SemiBold);
        return new Border { Child = label, Background = Paint(background), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 4), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
    }

    public static string Status(ReadState state) => state switch
    {
        ReadState.Denied => "Access denied", ReadState.Ready => "Read", ReadState.Timeout => "Timed out",
        ReadState.Failed => "Unavailable", _ => state.ToString()
    };
    public static Control StateToken(ReadState state) => state == ReadState.Ready ?
        Token(Status(state)) : Token(Status(state), Amber, "#FFF0D6");

    public static Control Note(string title, string explanation) =>
        Surface(Stack(6, Heading(title, 16), Text(explanation, 14, Muted)), 18);

    public static Control CapacityBar(double percent, string color)
    {
        var track = new Border { Height = 9, CornerRadius = new CornerRadius(3), Background = Paint("#DBE5EB") };
        var fill = new Border { Height = 9, CornerRadius = new CornerRadius(3), Background = Paint(color) };
        var chart = new Grid { Height = 9 };
        double n = Math.Clamp(percent, 0, 100);
        chart.ColumnDefinitions.Add(new ColumnDefinition(n, GridUnitType.Star));
        chart.ColumnDefinitions.Add(new ColumnDefinition(100 - n, GridUnitType.Star));
        Grid.SetColumnSpan(track, 2);
        chart.Children.Add(track);
        chart.Children.Add(fill);
        return chart;
    }
}
