using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using WebNovelPack.Core.Importing;
using WebNovelPack.Core.Sources;

namespace WebNovelPack.App;

public partial class MainWindow
{
    private string libraryQuery = "";
    private int libraryFilter;
    private int librarySort;

    private void ShowLibrary()
    {
        var input = search = Input("Search titles, authors, tags or collections", libraryQuery);
        var filter = Choice(["All shelves", "Favorites", "New chapters", .. Shelves], libraryFilter);
        var sort = Choice(["Title A–Z", "Author", "Last checked", "Chapter count"], librarySort);
        var results = Scroll(new Border());
        var selected = new HashSet<string>();
        bool selecting = false;
        var remove = ActionButton("Remove selected", () => ConfirmRemoval(novels.Where(n => selected.Contains(n.Id)).ToList()));
        remove.Foreground = Danger;
        remove.IsVisible = false;
        var toggle = new Button();
        var select = new Button { Content = "Select" };
        select.Click += (_, _) =>
        {
            selecting = !selecting;
            selected.Clear();
            remove.IsVisible = false;
            select.Content = selecting ? "Done" : "Select";
            Refresh();
        };
        toggle.Click += async (_, _) => await Guard(async () =>
        {
            preferences.List = !preferences.List;
            Refresh();
            await SavePreferences();
        }, "Change library view");

        void Refresh()
        {
            toggle.Content = Icon(preferences.List ? "Grid" : "List", Foreground!);
            ToolTip.SetTip(toggle, preferences.List ? "Show covers" : "Show list");
            string query = input.Value();
            libraryQuery = query;
            libraryFilter = Math.Max(0, filter.SelectedIndex);
            librarySort = Math.Max(0, sort.SelectedIndex);
            var matches = novels.Where(n =>
                $"{n.Metadata.Title} {n.Metadata.Author} {n.Tags} {n.Collection}".Contains(query, StringComparison.OrdinalIgnoreCase)
                && filter.SelectedIndex switch
                {
                    1 => n.Favorite,
                    2 => n.Chapters.Any(c => c.IsNew),
                    >= 3 => n.Status == filter.SelectedItem as string,
                    _ => true
                });
            var sorted = sort.SelectedIndex switch
            {
                1 => matches.OrderBy(n => n.Metadata.Author),
                2 => matches.OrderByDescending(n => n.Checked),
                3 => matches.OrderByDescending(n => n.Chapters.Count),
                _ => matches.OrderBy(n => n.Metadata.Title)
            };
            Panel target = preferences.List ? Stack(8) : new WrapPanel();
            foreach (var novel in sorted)
            {
                var book = BookButton(novel);
                if (selecting)
                {
                    var check = Check("", selected.Contains(novel.Id));
                    check.IsCheckedChanged += (_, _) =>
                    {
                        if (check.IsChecked == true) selected.Add(novel.Id);
                        else selected.Remove(novel.Id);
                        remove.Content = $"Remove ({selected.Count})";
                        remove.IsVisible = selected.Count > 0;
                    };
                    book.IsEnabled = false;
                    target.Children.Add(Columns("Auto,*", check, book));
                }
                else target.Children.Add(book);
            }
            results.Content = target.Children.Count == 0
                ? Label("No matches. Try a different shelf or clear your search.", 15, Muted) : target;
        }
        input.TextChanged += (_, _) => Refresh();
        filter.SelectionChanged += (_, _) => Refresh();
        sort.SelectionChanged += (_, _) => Refresh();
        Refresh();
        var add = ActionButton("Add novel", () => Navigate(1), true, "Add novel");
        Control content = novels.Count == 0
            ? Empty("Library", "Start your bookshelf", "Add an authorized web serial or import chapters saved on this computer.",
                Row(10, ActionButton("Add from URL", () => Navigate(1), true), ActionButton("Import folder", ImportFolder, icon: "Folder")))
            : Rows("Auto,*", Columns("*,154,156,Auto", search, filter, sort, toggle), results);
        var removed = ActionButton("Recently Removed", ShowRemoved);
        ShowPage(0, "Library", content, novels.Count == 0 ? removed : Row(8, remove, select, removed, add));
        RememberScroll("library", results);
    }

    private Control Empty(string symbol, string title, string text, Control? action = null)
    {
        var panel = Stack(15, Icon(symbol, Accent, 38), Label(title, 21, bold: true), Label(text, 14, Muted));
        if (action != null) panel.Children.Add(action);
        foreach (Control child in panel.Children)
        {
            child.HorizontalAlignment = HorizontalAlignment.Center;
            if (child is TextBlock label) label.TextAlignment = TextAlignment.Center;
        }
        panel.MaxWidth = 450;
        panel.VerticalAlignment = VerticalAlignment.Center;
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        return panel;
    }

    private Control BookButton(Novel novel)
    {
        var chapters = novel.Chapters;
        int count = chapters.Count(c => c.Downloaded);
        int fresh = chapters.Count(c => c.IsNew);
        var progress = new ProgressBar
        {
            Value = count,
            Maximum = Math.Max(chapters.Count, 1),
            Height = 3,
            Foreground = Accent
        };
        string status = fresh > 0 ? $"{fresh} new" : chapters.Any(c => c.Queued) ? "Queued" :
            chapters.Any(c => c.Error.Length > 0) ? "Review" : novel.Status;
        var title = Line((novel.Favorite ? "★ " : "") + novel.Metadata.Title, 15, bold: true);
        var author = Line(novel.Metadata.Author, 13, Muted);
        var summary = Line($"{count:N0} / {chapters.Count:N0} saved", 12, Muted);
        if (novel.Warning.StartsWith("Incomplete")) status = "Partial";
        var state = Line(status, 12, status is "Partial" or "Review" ? Amber : Accent);
        state.MaxWidth = preferences.List ? 95 : 72;
        var button = Command("", () => ShowDetails(novel));
        button.Classes.Add("flat");
        button.Padding = new Thickness(9);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        int width = Math.Clamp(preferences.CoverWidth, 136, 200);
        button.Content = preferences.List
            ? Columns("52,*,130,95", Cover(novel, 48), Stack(5, title, author), Stack(7, summary, progress), state)
            : Stack(7, Cover(novel, width), title, author, progress, Columns("*,Auto", summary, state));
        var more = new Button { Content = "•••", Padding = new Thickness(9, 3), Background = Surface };
        ToolTip.SetTip(more, "Manage " + novel.Metadata.Title);
        Panel card;
        if (preferences.List)
        {
            card = Columns("*,Auto", button, more);
            card.Background = Surface;
        }
        else
        {
            more.VerticalAlignment = VerticalAlignment.Top;
            more.HorizontalAlignment = HorizontalAlignment.Right;
            more.Margin = new Thickness(0, width * 1.43 - 32, 12, 0);
            card = new Grid { Width = width + 18, Margin = new Thickness(0, 0, 12, 16), Children = { button, more } };
        }
        AttachMenu(card, more, novel);
        return card;
    }

    private static Control Cover(Novel novel, int width)
    {
        Control? artwork = null;
        if (novel.Cover is { Length: > 0 } bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                artwork = new Image { Source = Bitmap.DecodeToWidth(stream, width * 2), Stretch = Stretch.UniformToFill };
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException)
            {
                CrashLog.Write(error, "Cover preview");
            }
        }
        return new Border
        {
            Width = width,
            Height = width * 1.43,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = artwork ?? new Panel
            {
                Children =
                {
                    new Landscape(novel.Metadata.Title),
                    new TextBlock
                    {
                        Text = novel.Metadata.Title.ToUpperInvariant(), FontFamily = new FontFamily("Georgia"),
                        FontSize = width * .11, FontWeight = FontWeight.Bold, Foreground = Brushes.White,
                        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                        MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(width*.07, width*.13, width*.07, 0)
                    }
                }
            }
        };
    }

    private sealed class Landscape(string title) : Control
    {
        private static readonly string[][] Palettes =
        [
            ["#224552","#428583","#225662","#102D40","#F4DFAD"],
            ["#55354C","#AD6057","#643451","#301F3C","#FFD19E"],
            ["#303665","#7778BC","#404781","#22284E","#D3DFFF"],
            ["#423452","#88607E","#62435A","#311E39","#FFE5B3"],
            ["#573832","#B27C4B","#805145","#392D35","#FFF4CD"],
            ["#20403B","#778955","#345743","#142D30","#F8E9B2"]
        ];

        public override void Render(DrawingContext context)
        {
            var random = new Random(title.Aggregate(17, (a, c) => unchecked(a * 31 + c)));
            var colors = Palettes[title.Sum(c => (long)c) % Palettes.Length].Select(Ink).ToArray();
            double w = Bounds.Width, h = Bounds.Height;
            context.FillRectangle(colors[0], new Rect(Bounds.Size));
            for (int i = 0; i < 40; i++)
                context.DrawEllipse(colors[4], null, new Point(random.NextDouble() * w, random.NextDouble() * h * .65), .65, .65);
            context.DrawEllipse(colors[4], null, new Point(w * (.28 + random.NextDouble() * .44), h * .54), w * .17, w * .17);
            for (int layer = 1; layer <= 3; layer++)
            {
                var shape = new StreamGeometry();
                using (var path = shape.Open())
                {
                    path.BeginFigure(new Point(0, h), true);
                    for (int i = 0; i <= 8; i++)
                        path.LineTo(new Point(w * i / 8, h * (.36 + layer * .11 + random.NextDouble() * .25)));
                    path.LineTo(new Point(w, h));
                    path.EndFigure(true);
                }
                context.DrawGeometry(colors[layer], null, shape);
            }
        }
    }

    private void ShowAdd()
    {
        var url = Input("https://…");
        var allowed = Check("The site permits automated downloads of these chapters.", false);
        var hint = Label("Use an HTTPS chapter index, a single post, or an RSS or Atom feed.", 14, Muted);
        url.TextChanged += (_, _) =>
        {
            allowed.IsChecked = false;
            hint.Text = Uri.TryCreate(url.Value(), UriKind.Absolute, out var uri)
                ? $"Source   /   {uri.Host}" : "Use an HTTPS chapter index, a single post, or an RSS or Atom feed.";
            if (uri?.Host is { } host && (host.EndsWith("royalroad.com") || host.EndsWith("scribblehub.com")))
                hint.Text = "Automatic access is restricted or unconfirmed here. Import permitted HTML files below.";
        };
        var fetch = ActionButton("Find chapters", async () =>
        {
            if (allowed.IsChecked != true) throw new InvalidOperationException("Check the site’s permission before continuing.");
            var novel = await Discover(url.Value());
            ShowDetails(novel);
        }, true);
        var web = Card(Stack(14, Label("From the web", 18, bold: true), hint, Columns("*,Auto", url, fetch), allowed));
        var index = ActionButton("Import saved index", async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "Select saved chapter listings in numbered files",
                AllowMultiple = true
            });
            if (files.Count == 0) return;
            var paths = files.Select(file => file.TryGetLocalPath() ?? throw new IOException("Choose local files.")).ToArray();
            var address = url.Value();
            var progress = new Progress<DiscoveryProgress>(p =>
            {
                if (Busy.IsVisible && page == 1) Notice.Text = $"Reading saved index…   {p}";
            });
            var listing = await Task.Run(() => NovelSource.ImportIndexAsync(address, paths, CancellationToken.None, progress));
            var existing = await Task.Run(() => store.All().FirstOrDefault(n => n.Metadata.SourceUrl == listing.Url));
            Notice.Text = "";
            if (existing == null) ShowDetails(await Task.Run(() => store.Merge(listing, offline: true)));
            else PreviewMetadata(existing, listing, offline: true);
        });
        var folder = Card(Stack(14, Label("From this computer", 18, bold: true),
            Label("Choose a folder of HTML, Markdown or text files. Number filenames in reading order. Import the same folder again to add chapters.", 14, Muted),
            ActionButton("Import folder", ImportFolder, icon: "Folder"),
            Label("For saved listings, enter the first page’s original HTTPS URL above. Select numbered HTML pages together. This reads links offline.", 14, Muted), index));
        ShowPage(1, "Add novel", Scroll(Stack(18, web, folder,
            Label("Royal Road and Scribble Hub require local import. Use only files you have permission to save.", 13, Muted))));
    }

    private async Task<string?> PickFolder(string title)
    {
        var selection = await StorageProvider.OpenFolderPickerAsync(new() { Title = title });
        return selection.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task ImportFolder()
    {
        if (await PickFolder("Import chapters") is not { } path) return;
        var result = await Task.Run(() => new ChapterImportService().ImportFolderWithResult(path));
        if (result.Project.Chapters.Count == 0)
            throw new InvalidDataException(result.Warnings.Last().Message);
        result.Project.Metadata.Title = new DirectoryInfo(path).Name;
        result.Project.Metadata.Author = "Unknown author";
        var novel = await Task.Run(() => store.Import(result.Project));
        ShowDetails(novel);
        if (result.Warnings.Count > 0)
        {
            var report = string.Join("\n", result.Warnings.Select(w => $"{Path.GetFileName(w.SourcePath)}   {w.Message}"));
            var notes = Input("", report, 12);
            notes.IsReadOnly = true;
            ShowPage(0, "Import review", Stack(14,
                Label($"{result.Project.Chapters.Count} imported   /   {result.SkippedFileCount} skipped", 16, Accent),
                notes, Command("View chapters", () => ShowDetails(novel), true)));
        }
    }
}
