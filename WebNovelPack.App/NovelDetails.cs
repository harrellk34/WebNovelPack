using Avalonia.Controls.Templates;
using Avalonia.Platform.Storage;
using WebNovelPack.Core.Importing;

namespace WebNovelPack.App;

public partial class MainWindow
{
    private void ShowDetails(Novel novel, ChapterSelection? selected = null)
    {
        var chapters = novel.Chapters;
        var selection = selected ?? new ChapterSelection(novel);
        var book = novel.Metadata;
        var summary = Label($"{chapters.Count(c => !c.Missing):N0} discovered    ·    {chapters.Count(c => c.Downloaded):N0} downloaded    ·    " +
            $"{chapters.Count(c => c.Missing):N0} unavailable    ·    {chapters.Count(c => c.Error.Length > 0):N0} failed    ·    " +
            $"{chapters.Count(c => c.Exported):N0} exported    ·    {novel.Read:N0} read", 13, Accent);
        ToolTip.SetTip(summary, $"Last saved: {chapters.LastOrDefault(c => c.Downloaded)?.Title ?? "None"}\n" +
            $"Last exported: {chapters.LastOrDefault(c => c.Exported)?.Title ?? "None"}\n" +
            $"Latest listed: {chapters.LastOrDefault()?.Title ?? "None"}");
        var description = Label(book.Description, 13, Muted);
        description.MaxLines = 2;
        description.TextTrimming = TextTrimming.CharacterEllipsis;
        description.IsVisible = book.Description.Length > 0;
        var warning = Label((novel.OfflineIndex ? "Offline index. Use Find chapters to enable permitted downloads. " : "") + novel.Warning, 13, Amber);
        warning.MaxLines = 2;
        warning.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(warning, warning.Text);
        warning.IsVisible = novel.OfflineIndex || novel.Warning.Length > 0;
        var info = Stack(6, Line(string.Join("    /    ", new[] { book.Author, novel.Translator == "" ? "" : "Translated by " + novel.Translator, novel.Source, novel.PublicationStatus, novel.Tags }
            .Where(s => !string.IsNullOrEmpty(s))), 14, bold: true), description, summary, warning);
        var manage = new Button { Content = "Manage  •••" };
        AttachMenu(manage, manage, novel, selection);
        var utilities = Row(5, ActionButton("Library", () => Navigate(0), icon: "Back"), manage,
            Command("History", () => ShowHistory([novel])));
        if (book.SourceUrl.Length > 0 && !novel.OfflineIndex)
            utilities.Children.Add(ActionButton(novel.Warning.StartsWith("Incomplete") ? "Retry index" : "Update",
                async () => ShowDetails(await Discover(book.SourceUrl))));
        if (novel.DiscoveryDetails.Length > 0)
            utilities.Children.Add(Command("Report", () =>
            {
                var report = Input("", novel.DiscoveryDetails, 12);
                report.IsReadOnly = true;
                ShowPage(0, "Discovery report", Scroll(Stack(14, Label(novel.Warning, 14, Amber), report)),
                    Command("Back", () => ShowDetails(novel, selection), icon: "Back"));
            }));
        foreach (var button in utilities.Children.OfType<Button>()) button.Padding = new Thickness(9, 6);
        info.Children.Add(utilities);
        var top = Columns("115,*", Cover(novel, 102), info);

        var count = Label("", 13, Accent, true);
        int displayed = 0;
        void Count() => count.Text = $"{displayed:N0} shown · {selection.Ids.Count:N0} selected";
        var query = search = Input("Search chapters");
        var volumes = Choice(["All volumes", .. chapters.Select(c => c.Volume).Where(v => v.Length > 0).Distinct()]);
        var filter = Choice(["All chapters", "New", "Unexported", "Saved", "Not saved", "Review", "Selected", "Unavailable", "Failed"]);
        IEnumerable<ChapterInfo> Matches()
        {
            string term = query.Value();
            int index = filter.SelectedIndex;
            string? volume = volumes.SelectedIndex > 0 ? volumes.SelectedItem as string : null;
            return chapters.Where(c =>
                (volume == null || c.Volume == volume)
                && c.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                && index switch
                {
                    1 => c.IsNew,
                    2 => !c.Exported,
                    3 => c.Downloaded,
                    4 => !c.Downloaded,
                    5 => c.Error.Length > 0 || c.Warning.Length > 0,
                    6 => selection.Ids.Contains(c.Id),
                    7 => c.Missing,
                    8 => c.Error.Length > 0,
                    _ => true
                });
        }

        var list = new ListBox
        {
            Background = Surface,
            CornerRadius = new CornerRadius(8)
        };
        // Avalonia clears the content while recycling a virtualized row.
        list.ItemTemplate = new FuncDataTemplate<ChapterInfo>((item, _) => item is null ? null : ChapterRow(item));

        Control ChapterRow(ChapterInfo item)
        {
            var check = Check($"{item.Order}", selection.Ids.Contains(item.Id));
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) selection.Ids.Add(item.Id);
                else selection.Ids.Remove(item.Id);
                if (filter.SelectedIndex == 6) Refresh();
                else Count();
            };
            string status = item.Missing && !item.Downloaded ? "Unavailable" : item.Error.Length > 0 ? "Failed" : item.Queued ? "Queued" :
                item.Exported ? "Exported" : item.Downloaded ? "Saved" : "Not saved";
            if (item.IsNew) status = "New · " + status;
            var edit = ActionButton("Edit", async () =>
            {
                var project = await Task.Run(() => store.Project(novel.Id, [item.Id]));
                EditChapter(novel, project.Chapters.Single(), selection);
            });
            edit.IsVisible = item.Downloaded;
            var parts = item.Title.Split(" — ", 2);
            string name = parts.Length == 2 && parts[0] == $"Chapter {item.Order}" ? parts[1] : item.Title;
            var title = Stack(3, Line((item.BreakBefore ? "◆ " : "") + name, 15, bold: true));
            string detail = string.Join("   ·   ", new[] { item.Volume, preferences.Dates ? item.Published : "", item.Error, item.Warning }.Where(s => s.Length > 0));
            if (detail.Length > 0) title.Children.Add(Line(detail, 12, item.Error.Length > 0 ? Danger : item.Warning.Length > 0 ? Amber : Muted));
            title.VerticalAlignment = VerticalAlignment.Center;
            var color = item.Error.Length > 0 ? Danger : item.Missing ? Amber : item.Downloaded ? Accent : Muted;
            var row = Columns("86,*,130,Auto", check, title, Line(status, 13, color), edit);
            ToolTip.SetTip(check, $"Select position {item.Order} · {item.Title}");
            row.Height = 44;
            return row;
        }

        void Refresh()
        {
            var rows = Matches().ToArray();
            displayed = rows.Length;
            list.ItemsSource = rows;
            Count();
        }
        query.TextChanged += (_, _) => Refresh();
        volumes.SelectionChanged += (_, _) => Refresh();
        filter.SelectionChanged += (_, _) => Refresh();
        Refresh();
        var range = Input("1-10,15,20-");
        ToolTip.SetTip(range, "Use positions in the full list. For example, 21- selects everything after chapter 20.");
        var actions = Columns("Auto,Auto,*,Auto",
            Command("Select shown", () => { selection.Replace(Matches()); Refresh(); }),
            Command("Clear", () => { selection.Replace([]); Refresh(); }),
            range, Command("Set range", () => { selection.SelectRanges(range.Value()); Refresh(); }));
        var export = ActionButton("Export EPUB", () => ExportSelection(novel, selection), true, "Exports");
        export.IsEnabled = chapters.Any(c => c.Downloaded);
        ToolTip.SetTip(export, "Export the checked chapters after downloading them.");
        var download = ActionButton("Download", () => Enqueue(novel, selection.Ids), icon: "Downloads");
        download.IsVisible = book.SourceUrl.Length > 0 && !novel.OfflineIndex;
        var header = Row(10, download, export);
        ShowPage(0, book.Title, Rows("Auto,Auto,Auto,*", top,
            Columns("*,130,132,Auto", query, volumes, filter, count), actions, list), header);
        RememberScroll(novel.Id, list);
        CrashLog.Screen = $"Chapters {novel.Id} ({chapters.Count})";
    }

    private void EditChapter(Novel novel, Chapter chapter, ChapterSelection selection)
    {
        var title = Input("Chapter title", chapter.Title);
        var volume = Input("Volume", chapter.Volume);
        var boundary = Check("Start a new book here when splitting manually", chapter.BreakBefore);
        var html = Input("HTML or plain text", chapter.HtmlBody, 10);
        html.Height = double.NaN;
        var save = ActionButton("Save changes", async () =>
        {
            if (title.Value() == "") throw new InvalidOperationException("Enter a title.");
            chapter.Title = title.Value();
            chapter.Volume = volume.Value();
            chapter.BreakBefore = boundary.IsChecked == true;
            string content = html.Value();
            await Task.Run(() =>
            {
                if (content != chapter.HtmlBody)
                    chapter.HtmlBody = new ChapterImportService().NormalizeEditedChapterContent(content);
                store.SaveChapter(novel.Id, chapter);
            });
            ShowDetails(await Task.Run(() => store.Get(novel.Id)), selection);
        }, true);
        ShowPage(0, $"Edit chapter {chapter.Order}", Rows("Auto,Auto,Auto,*",
            Columns("2*,*", Field("Title", title), Field("Volume", volume)), boundary,
            Label("Chapter content   /   HTML or plain text", 13, Muted), html),
            Row(8, Command("Cancel", () => ShowDetails(novel, selection)), save));
    }

    private void EditBook(Novel novel, ChapterSelection selection)
    {
        var book = novel.Metadata;
        var title = Input("Title", book.Title);
        var author = Input("Author", book.Author);
        var shelf = Choice(Shelves, Math.Max(0, Array.IndexOf(Shelves, novel.Status)));
        var read = Input("0", novel.Read.ToString());
        var favorite = Check("Favorite", novel.Favorite);
        var translator = Input("Translator", novel.Translator);
        var status = Input("Publication status", novel.PublicationStatus);
        var language = Input("Language", book.Language);
        var series = Input("Series", book.Series);
        var identifier = Input("Identifier", book.Identifier);
        var tags = Input("Tags", novel.Tags);
        var collection = Input("Collection", novel.Collection);
        var description = Input("Description", book.Description, 4);
        var cover = novel.Cover;
        var image = Label("", 13, Accent);
        var change = ActionButton("Choose cover", async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "Choose a PNG or JPEG" });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            cover = await Task.Run(() =>
            {
                if (new FileInfo(path).Length > 12_000_000) throw new InvalidDataException("Choose an image under 12 MB.");
                byte[] bytes = File.ReadAllBytes(path);
                using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(bytes));
                if (codec == null || codec.EncodedFormat is not (SkiaSharp.SKEncodedImageFormat.Png or SkiaSharp.SKEncodedImageFormat.Jpeg)
                    || (long)codec.Info.Width * codec.Info.Height > 25000000)
                    throw new InvalidDataException("Choose a PNG or JPEG under 25 megapixels.");
                return bytes;
            });
            image.Text = Path.GetFileName(path);
        });
        var save = ActionButton("Save changes", async () =>
        {
            if (!int.TryParse(read.Value(), out int progress) || progress < 0 || progress > novel.Chapters.Count)
                throw new InvalidOperationException("Enter the number of chapters read, from 0 to " + novel.Chapters.Count);
            if (title.Value() == "" || author.Value() == "") throw new InvalidOperationException("Enter a title and author.");
            novel.Read = progress;
            novel.Status = Shelves[shelf.SelectedIndex];
            novel.Favorite = favorite.IsChecked == true;
            novel.Translator = translator.Value();
            novel.PublicationStatus = status.Value();
            book.Language = language.Value();
            book.Series = series.Value();
            book.Identifier = identifier.Value();
            novel.Tags = tags.Value();
            novel.Collection = collection.Value();
            novel.Cover = cover;
            book.Title = title.Value();
            book.Author = author.Value();
            book.Description = description.Value();
            await Task.Run(() => store.Save(novel));
            ShowDetails(novel, selection);
        }, true);
        ShowPage(0, "Book details", Scroll(Card(Stack(16,
            Columns("*,*", Field("Title", title), Field("Author", author)),
            Columns("*,*,Auto", Field("Shelf", shelf), Field("Chapters read", read), favorite),
            Columns("*,*", Field("Translator", translator), Field("Publication status", status)),
            Columns("*,*,*", Field("Language", language), Field("Series", series), Field("Identifier", identifier)),
            Columns("*,*", Field("Tags", tags), Field("Collection", collection)),
            Field("Description", description), Columns("Auto,*", change, image),
            Label(book.SourceUrl, 13, Muted)))), Row(8, Command("Cancel", () => ShowDetails(novel, selection)), save));
    }
}
