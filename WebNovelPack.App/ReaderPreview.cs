using Avalonia.Controls.Documents;
using System.Xml.Linq;
using WebNovelPack.Core.Exporting;

namespace WebNovelPack.App;

internal sealed class ReaderPreview : ContentControl
{
    private readonly BookProject book;
    private readonly ComboBox chapter;
    private readonly ComboBox size = Choice(["6 inch", "7 inch", "10 inch"]);
    private readonly ComboBox font = Choice(["14 pt", "17 pt", "20 pt"], 1);
    private readonly CheckBox dark = Check("Dark", false);
    private readonly Border paper = new() { Padding = new Thickness(25), CornerRadius = new CornerRadius(5) };
    private int revision;

    public ReaderPreview(BookProject project)
    {
        book = project;
        chapter = Choice(book.Chapters.Select(ChapterFormatter.DisplayTitle));
        Content = Rows("Auto,Auto,*", Columns("*,*,Auto", size, font, dark), chapter, paper);
        foreach (var menu in new[] { size, font, chapter }) menu.SelectionChanged += (_, _) => Refresh();
        dark.IsCheckedChanged += (_, _) => Refresh();
    }

    public async void Refresh()
    {
        int version = ++revision;
        if (chapter.SelectedIndex < 0) return;
        var item = book.Chapters[chapter.SelectedIndex];
        var style = book.Style;
        try
        {
            await Task.Delay(90);
            if (version != revision) return;
            var body = await Task.Run(() => ChapterFormatter.Format(item, style));
            if (version != revision) return;
            paper.MaxWidth = size.SelectedIndex switch { 0 => 365, 1 => 445, _ => 650 };
            paper.Background = dark.IsChecked == true ? Ink("#191919") : Ink("#F4F0E8");
            var ink = dark.IsChecked == true ? Ink("#F5F1E9") : Ink("#292622");
            double points = 14 + font.SelectedIndex * 3;
            var heading = Label((string)chapter.SelectedItem!, points * 1.35, ink, true);
            heading.FontFamily = new FontFamily("Georgia");
            heading.TextAlignment = style.CenterHeading ? TextAlignment.Center : TextAlignment.Left;
            heading.Margin = new Thickness(0, 16, 0, 20);
            var content = Stack(points * style.Spacing, heading);
            if (item.Published.Length > 0) content.Children.Add(Label(item.Published, points * .9, ink));
            Render(body, content, style, points, ink, heading.FontFamily);
            paper.Child = Scroll(content);
        }
        catch (Exception error) { paper.Child = Label(error.Message, 14, Brushes.IndianRed); }
    }

    public void Select(int index) => chapter.SelectedIndex = index;

    private static void Render(XElement root, StackPanel content, BookStyle style, double points,
        IBrush ink, FontFamily family)
    {
        foreach (var block in root.Elements())
        {
            string tag = block.Name.LocalName;
            string kind = (string?)block.Attribute("class") ?? "";
            Control child;
            if (tag is "div" or "section" or "aside" or "blockquote" or "ol" or "ul" or "dl"
                or "table" or "thead" or "tbody" or "tfoot" or "figure")
            {
                var group = Stack(content.Spacing);
                Render(block, group, style, points, ink, family);
                if (group.Children.Count == 0) continue;
                if (tag == "blockquote") group.Margin = new Thickness(points);
                child = group;
            }
            else
            {
                bool heading = tag is "h2" or "h3" or "h4" or "h5" or "h6";
                var line = Label("", heading ? points * 1.15 : points, ink, heading);
                line.FontFamily = family;
                line.LineHeight = line.FontSize * style.LineHeight;
                var alignment = (string?)block.AncestorsAndSelf().Attributes("class")
                    .FirstOrDefault(a => a.Value is "scene" or "center" or "right");
                if (alignment != null)
                    line.TextAlignment = alignment == "right" ? TextAlignment.Right : TextAlignment.Center;
                else if (tag == "p" && block.ElementsBeforeSelf().LastOrDefault() is { } previous &&
                         (string?)previous.Attribute("class") != "scene" && style.Indent > 0)
                    line.Inlines!.Add(new InlineUIContainer(new Border { Width = style.Indent * points }));
                if (kind == "scene") line.Margin = new Thickness(0, points, 0, points);
                if (tag == "li")
                    line.Inlines!.Add(new Run(root.Name == "ol" ? $"{block.ElementsBeforeSelf().Count() + 1}. " : "\u2022 "));
                foreach (var node in block.DescendantNodes())
                {
                    if (node is XElement element)
                    {
                        if (element.Name == "br") line.Inlines!.Add(new LineBreak());
                        if (element.Name == "img") line.Inlines!.Add(new Run($"[{element.Attribute("alt")?.Value ?? "Image"}]"));
                        if (element.Name.LocalName is "td" or "th" && element.ElementsBeforeSelf().Any())
                            line.Inlines!.Add(new Run("   |   "));
                    }
                    if (node is not XText text) continue;
                    var run = new Run(text.Value);
                    if (text.Ancestors().Any(e => e.Name.LocalName is "em" or "i")) run.FontStyle = FontStyle.Italic;
                    if (text.Ancestors().Any(e => e.Name.LocalName is "strong" or "b" or "th")) run.FontWeight = FontWeight.Bold;
                    line.Inlines!.Add(run);
                }
                child = line;
            }
            if (kind == "system" && style.SystemStyle != 2)
                child = new Border
                {
                    BorderBrush = ink,
                    BorderThickness = style.SystemStyle == 0 ? new Thickness(1) : new Thickness(2, 0, 0, 0),
                    Padding = new Thickness(9),
                    Child = child
                };
            content.Children.Add(child);
        }
    }
}
