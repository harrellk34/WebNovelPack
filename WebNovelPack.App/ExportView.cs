using System.Text.Json;
using WebNovelPack.Core.Exporting;

namespace WebNovelPack.App;

public partial class MainWindow
{
    private void ShowExport(Novel novel, BookProject project, ChapterSelection selection)
    {
        var options = string.IsNullOrEmpty(novel.Settings) ? new ExportOptions()
            : JsonSerializer.Deserialize<ExportOptions>(novel.Settings) ?? new();
        var metadata = project.Metadata;
        var title = Input("Title", metadata.Title);
        var author = Input("Author", metadata.Author);
        var language = Input("en", metadata.Language);
        var series = Input("Optional", metadata.Series);
        var identifier = Input("Generated automatically", metadata.Identifier);
        var number = Input("1", options.Number.ToString());
        var template = Input("File name", options.Template);
        var mode = Choice(["Automatic", "Author volumes", "Chapters", "Words", "Minutes", "MB", "Manual breaks"], options.Mode);
        var limit = Input("Limit", options.Limit.ToString());
        limit.IsEnabled = options.Mode is >= 2 and <= 5;
        mode.SelectionChanged += (_, _) => limit.IsEnabled = mode.SelectedIndex is >= 2 and <= 5;

        var preset = Choice(["Kindle Classic", "Kindle Compact", "Modern Fantasy", "LitRPG", "Minimal", "Web Novel"], options.Preset);
        var preview = new ReaderPreview(project);
        var styleControls = new ContentControl();
        void RenderStyle(BookStyle style)
        {
            project.Style = options.Style = style;
            var system = Choice(["Bordered", "Monochrome", "Plain text"], style.SystemStyle);
            system.SelectionChanged += (_, _) => { style.SystemStyle = system.SelectedIndex; preview.Refresh(); };
            var scene = Input("Scene break", style.SceneBreak);
            scene.TextChanged += (_, _) => { style.SceneBreak = scene.Value(); preview.Refresh(); };
            CheckBox Switch(string caption, bool value, Action<bool> set)
            {
                var check = Check(caption, value);
                check.IsCheckedChanged += (_, _) => { set(check.IsChecked == true); preview.Refresh(); };
                return check;
            }
            NumericUpDown Setting(double value, decimal min, decimal max, Action<double> set, decimal step = .1m)
            {
                var control = new NumericUpDown { Minimum = min, Maximum = max, Increment = step, Value = (decimal)value };
                control.ValueChanged += (_, _) =>
                {
                    if (control.Value is not { } current) return;
                    set((double)current);
                    preview.Refresh();
                };
                return control;
            }
            styleControls.Content = Stack(12,
                Columns("*,*", Field("System messages", system), Field("Scene break", scene)),
                Columns("*,*", Field("Paragraph gap (em)", Setting(style.Spacing, 0, 4, v => style.Spacing = v)),
                    Field("Indent (em)", Setting(style.Indent, 0, 5, v => style.Indent = v))),
                Columns("*,*", Field("Line height", Setting(style.LineHeight, 1, 3, v => style.LineHeight = v)),
                    Field("Image width (%)", Setting(style.ImagePercent, 10, 100, v => style.ImagePercent = (int)v, 5))),
                Stack(2, Switch("Center chapter titles", style.CenterHeading, v => style.CenterHeading = v),
                    Switch("Stack stat tables", style.StackTables, v => style.StackTables = v),
                    Switch("Keep author notes", style.KeepNotes, v => style.KeepNotes = v),
                    Switch("Keep announcements", style.KeepAnnouncements, v => style.KeepAnnouncements = v),
                    Switch("Keep illustrations", style.KeepImages, v => style.KeepImages = v),
                    Switch("Remove promotions", style.RemovePromotions, v => style.RemovePromotions = v)));
            preview.Refresh();
        }
        RenderStyle(options.Style);
        preset.SelectionChanged += (_, _) => RenderStyle(BookStyle.Preset(preset.SelectedIndex));
        var estimate = Label("Estimating length…", 13, Accent);
        _ = Estimate(project, estimate);
        var settings = Stack(14, estimate,
            ActionButton("Quality report", () => CheckQuality(project, preview, false)),
            Field("Title", title), Columns("2*,*", Field("Author", author), Field("Language", language)),
            Columns("2*,*", Field("Series", series), Field("Start volume", number)),
            Columns("2*,*", Field("Split by", mode), Field("Limit", limit)),
            Field("Formatting", preset), styleControls, Field("Identifier", identifier),
            Field("Filename template", template), Label("Use {title}, {volume}, {first} and {last}. Automatic splitting starts near 190 MB.", 12, Muted));
        var save = ActionButton("Create EPUB", async () =>
        {
            if (!int.TryParse(number.Value(), out int first) || first is < 1 or > 999999)
                throw new ArgumentException("Enter a starting volume between 1 and 999999.");
            if (limit.IsEnabled && (!int.TryParse(limit.Value(), out int size) || size < 1))
                throw new ArgumentException("Enter a positive volume limit.");
            options.Number = first;
            options.Mode = mode.SelectedIndex;
            options.Preset = preset.SelectedIndex;
            if (limit.IsEnabled) options.Limit = int.Parse(limit.Value());
            options.Template = template.Value();
            metadata.Title = title.Value();
            metadata.Author = author.Value();
            metadata.Language = language.Value();
            metadata.Identifier = identifier.Value();
            metadata.Series = series.Value();
            var validation = metadata.Validate();
            if (!validation.IsValid) throw new ArgumentException(validation.Message);
            if (!await CheckQuality(project, preview, true)) return;
            if (await PickFolder("Save EPUB files") is not { } folder) return;
            var files = await Task.Run(() => store.ExportBooks(novel, project, options, folder));
            var updated = await Task.Run(() => store.Get(novel.Id));
            ShowHistory([updated], files);
        }, true, "Exports");
        ShowPage(4, "Export EPUB", Columns("5*,6*", Scroll(Card(settings, 16)), preview),
            Row(10, Command("Chapters", () => ShowDetails(novel, selection), icon: "Back"), save));
    }

    private static async Task Estimate(BookProject book, TextBlock label)
    {
        try
        {
            var size = await Task.Run(() => VolumePlanner.Estimate(book));
            label.Text = $"{book.Chapters.Count:N0} chapters   ·   ~{size.Words:N0} words   ·   {size.Minutes:N0} min   ·   ~{size.Bytes / 1e6:0.00} MB";
        }
        catch (Exception e) { label.Text = e.Message; }
    }
}
