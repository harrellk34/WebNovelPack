global using Avalonia;
global using Avalonia.Controls;
global using Avalonia.Layout;
global using Avalonia.Media;
global using WebNovelPack.Core.Library;
global using WebNovelPack.Core.Models;
global using static WebNovelPack.App.Layout;



namespace WebNovelPack.App;

internal static class Layout
{
    public static SolidColorBrush Ink(string color) => new(Color.Parse(color));

    public static TextBlock Label(string value, double size = 14, IBrush? color = null, bool bold = false)
    {
        var label = new TextBlock
        {
            Text = value,
            FontSize = size,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (color != null) label.Foreground = color;
        return label;
    }

    public static TextBlock Line(string value, double size = 14, IBrush? color = null, bool bold = false)
    {
        var line = Label(value, size, color, bold);
        line.TextWrapping = TextWrapping.NoWrap;
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(line, value);
        return line;
    }

    public static StackPanel Stack(double gap, params Control[] items)
    {
        var panel = new StackPanel { Spacing = gap };
        panel.Children.AddRange(items);
        return panel;
    }

    public static StackPanel Row(double gap, params Control[] items)
    {
        var panel = Stack(gap, items);
        panel.Orientation = Orientation.Horizontal;
        panel.VerticalAlignment = VerticalAlignment.Center;
        return panel;
    }

    public static Grid Columns(string widths, params Control[] items)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(widths), ColumnSpacing = 10 };
        for (int i = 0; i < items.Length; i++)
        {
            Grid.SetColumn(items[i], i);
            grid.Children.Add(items[i]);
        }
        return grid;
    }

    public static Grid Rows(string heights, params Control[] items)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(heights), RowSpacing = 12 };
        for (int i = 0; i < items.Length; i++)
        {
            Grid.SetRow(items[i], i);
            grid.Children.Add(items[i]);
        }
        return grid;
    }

    public static ScrollViewer Scroll(Control content) => new() { Content = content, Padding = new Thickness(0, 0, 10, 0) };

    public static ComboBox Choice(IEnumerable<string> items, int index = 0) =>
        new() { ItemsSource = items.ToArray(), SelectedIndex = index };

    public static TextBox Input(string hint, string? text = null, int lines = 1) => new()
    {
        PlaceholderText = hint,
        Text = text,
        AcceptsReturn = lines > 1,
        TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
        Height = lines > 1 ? lines * 22 + 16 : 36
    };

    public static string Value(this TextBox box) => box.Text?.Trim() ?? "";

    public static CheckBox Check(string title, bool value) => new() { Content = title, IsChecked = value };

    public static Control Icon(string name, IBrush brush, int size = 18)
    {
        string path = name switch
        {
            "Library" => "M3,3 V21 H7 V3 Z M10,3 V21 H14 V3 Z M16,4 L20,3 24,20 20,21Z",
            "Add novel" => "M12,3 V21 M3,12 H21",
            "Downloads" => "M12,2 V16 M6,10 L12,16 18,10 M3,16 V21 H21 V16",
            "Updates" => "M21,10 A9,9 0 0 0 4,7 L3,9 M3,3 V9 H9 M3,14 A9,9 0 0 0 20,17 L21,15 M21,21 V15 H15",
            "Exports" => "M12,16 V2 M6,8 L12,2 18,8 M3,12 V21 H21 V12",
            "Settings" => "M3,6 H7 M11,6 H21 M3,18 H13 M17,18 H21 M7,3 H11 V9 H7 Z M13,15 H17 V21 H13Z",
            "Folder" => "M2,5 H10 L13,8 H22 V20 H2Z",
            "Grid" => "M3,3 H10 V10 H3Z M14,3 H21 V10 H14Z M3,14 H10 V21 H3Z M14,14 H21 V21 H14Z",
            "List" => "M2,5 H5 M8,5 H22 M2,12 H5 M8,12 H22 M2,19 H5 M8,19 H22",
            "Back" => "M3,12 H21 M11,4 L3,12 11,20",
            _ => throw new ArgumentException(name)
        };
        return new Viewbox
        {
            Width = size,
            Height = size,
            Child = new Canvas
            {
                Width = 26,
                Height = 26,
                Children = { new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(path), Stroke = brush, StrokeThickness = 2,
                    StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round
                } }
            }
        };
    }
}
