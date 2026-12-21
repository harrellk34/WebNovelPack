using WebNovelPack.Core.Sources;

namespace WebNovelPack.App;

public partial class MainWindow
{
    private void AttachMenu(Control host, Button trigger, Novel novel, ChapterSelection? selection = null)
    {
        var menu = new ContextMenu();
        void Add(string label, Func<Task> action, bool enabled = true, bool destructive = false)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            if (destructive) item.Foreground = Danger;
            item.Click += async (_, _) => await Guard(action, label);
            menu.Items.Add(item);
        }

        var url = novel.Metadata.SourceUrl;
        bool web = url.Length > 0 && !novel.OfflineIndex;
        if (selection == null) Add("Open", () => { ShowDetails(novel); return Task.CompletedTask; });
        Add("Update", async () => ShowDetails(await Discover(url)), web);
        Add("Refresh metadata", () => RefreshMetadata(novel), web);
        if (url.Length > 0 && novel.Chapters.Any(c => c.Title.StartsWith("Ch. ", StringComparison.OrdinalIgnoreCase)))
            Add("Repair saved titles", () => { PreviewRepair(novel, selection); return Task.CompletedTask; });
        Add("Download", () => Enqueue(novel, selection?.Ids ??
            novel.Chapters.Where(c => !c.Missing && !c.Downloaded).Select(c => c.Id).ToHashSet()), web && novel.Chapters.Count > 0);
        Add("Reprocess Downloaded Chapters", () => Reprocess(novel, selection), novel.Chapters.Any(c => c.Downloaded));
        Add("Export EPUB", async () =>
        {
            var chosen = selection ?? new ChapterSelection(novel);
            if (selection == null) chosen.Replace(novel.Chapters.Where(c => c.Downloaded));
            await ExportSelection(novel, chosen);
        }, novel.Chapters.Any(c => c.Downloaded));
        Add("Edit metadata", () => { EditBook(novel, selection ?? new ChapterSelection(novel)); return Task.CompletedTask; });
        Add(novel.Favorite ? "Remove favorite" : "Add favorite", async () =>
        {
            novel.Favorite = !novel.Favorite;
            await Task.Run(() => store.Save(novel));
            if (selection == null) await Navigate(0);
            else ShowDetails(novel, selection);
        });
        Add(novel.Status == "Archived" ? "Unarchive" : "Archive", async () =>
        {
            novel.Status = novel.Status == "Archived" ? "Plan to Read" : "Archived";
            await Task.Run(() => store.Save(novel));
            await Navigate(0);
        });
        Add("Remove from library", () => ConfirmRemoval([novel]), destructive: true);
        host.ContextMenu = menu;
        trigger.Click += (_, _) => menu.Open(host);
    }

    private void PreviewRepair(Novel novel, ChapterSelection? selection)
    {
        var book = novel.Metadata;
        var fixes = novel.Chapters.Select(c => NovelSource.RepairSavedTitle(c.Url, c.Title)).OfType<ChapterLink>().ToList();
        if (fixes.Count == 0) throw new InvalidOperationException("No joined timestamps detected. Try refreshing metadata.");
        var preview = Input("", string.Join("\n", fixes.Select(c => $"{c.Title}   ·   {c.Published}")), 13);
        preview.IsReadOnly = true;
        var cleaned = NovelSource.CleanBookFields(new Uri(book.SourceUrl), book.Title, book.Author, book.Description);
        var branding = Check("Also remove site branding and promotional text", false);
        branding.IsVisible = cleaned != (book.Title, book.Author, book.Description);
        var proposed = Label($"{cleaned.Title}   /   {cleaned.Author}\n{cleaned.Description}", 14, Muted);
        proposed.IsVisible = branding.IsVisible;
        var apply = ActionButton("Apply corrections", async () =>
        {
            bool clean = branding.IsChecked == true;
            ShowDetails(await Task.Run(() => store.RepairTitles(novel.Id, fixes, clean)), selection);
        }, true);
        ShowPage(0, "Repair saved titles", Scroll(Card(Stack(12,
            Label($"Review {fixes.Count} proposed titles and dates. This replaces the matching labels and keeps your text and progress.", 14, Amber),
            branding, proposed, preview))), Row(8, Command("Cancel", () => ShowDetails(novel, selection)), apply));
    }

    private async Task ExportSelection(Novel novel, ChapterSelection selection)
    {
        var ids = selection.Ids.ToArray();
        if (ids.Length == 0) throw new InvalidOperationException("Select at least one saved chapter.");
        var project = await Task.Run(() => store.Project(novel.Id, ids));
        ShowExport(novel, project, selection);
    }

    private async Task RefreshMetadata(Novel novel)
    {
        var listing = await ReadIndex(novel.Metadata.SourceUrl);
        PreviewMetadata(novel, listing);
    }

    private void PreviewMetadata(Novel novel, Listing listing, bool offline = false)
    {
        var book = novel.Metadata;
        var current = novel.Chapters.ToDictionary(c => c.Url);
        var changed = listing.Chapters.Where(c => current.TryGetValue(c.Url, out var old) &&
            (old.Title != c.Title || old.Published != c.Published)).ToList();
        var replace = Check("Replace book metadata, including manual edits", false);
        var titles = Check($"Replace {changed.Count:N0} chapter titles or dates, including manual edits", false);
        titles.IsVisible = changed.Count > 0;
        string Summary(string title, string author, string translator, string tags, string status, string description) =>
            $"{title}\n{author}\nTranslator: {translator}\nTags: {tags}\nStatus: {status}\n\n{description}";
        var old = Summary(book.Title, book.Author, novel.Translator, novel.Tags, novel.PublicationStatus, book.Description);
        var proposed = Summary(listing.Title, listing.Author, listing.Translator, listing.Tags, listing.Status, listing.Description);
        var details = Stack(14, Label(listing.Warning, 14, Amber), Columns("*,*",
            Field("Current", Label(old)), Field("Proposed", Label(proposed))), replace, titles);
        if (changed.Count > 0)
        {
            var changes = Input("", string.Join("\n", changed.Select(c =>
                $"{current[c.Url].Title}  {current[c.Url].Published}   →   {c.Title}  {c.Published}")), 7);
            changes.IsReadOnly = true;
            details.Children.Add(changes);
        }
        details.Children.Add(Label("Applying updates the listing and keeps your cover, downloaded text and reading progress.", 13, Muted));
        var apply = ActionButton("Apply changes", async () =>
        {
            bool updateBook = replace.IsChecked == true;
            bool updateTitles = titles.IsChecked == true;
            ShowDetails(await Task.Run(() => store.Merge(listing, offline, updateBook, updateTitles)));
        }, true);
        ShowPage(0, "Refresh metadata", Scroll(Card(details)), Row(8, Command("Cancel", () => ShowDetails(novel)), apply));
    }

    private async Task ShowRemoved()
    {
        var books = await Task.Run(() => store.All(removed: true));
        var panel = Stack(12);
        foreach (var novel in books.OrderByDescending(n => n.RemovedAt))
        {
            var restore = ActionButton("Restore", async () =>
            {
                await Task.Run(() => store.RestoreNovel(novel.Id));
                await ShowRemoved();
                Notice.Text = $"Restored {novel.Metadata.Title}.";
            });
            var delete = ActionButton("Delete permanently", () => ConfirmRemoval([novel], true));
            delete.Foreground = Danger;
            panel.Children.Add(Card(Columns("*,Auto,Auto", Stack(5, Line(novel.Metadata.Title, 16, bold: true),
                Line($"Removed {novel.RemovedAt?.LocalDateTime:g}", 13, Muted)), restore, delete)));
        }
        if (books.Count == 0) panel.Children.Add(Label("No removed novels. Restorable books will appear here.", 15, Muted));
        ShowPage(0, "Recently Removed", Scroll(panel), ActionButton("Library", () => Navigate(0), icon: "Back"));
    }

    private async Task ConfirmRemoval(List<Novel> books, bool permanentOnly = false)
    {
        if (books.Count == 0) return;
        var dialog = new Window
        {
            Title = permanentOnly ? "Delete permanently" : "Remove from library",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = RequestedThemeVariant,
            Background = Background,
            Foreground = Foreground
        };
        var names = Scroll(Label(string.Join("\n", books.Select(n => n.Metadata.Title)), 16, bold: true));
        names.MaxHeight = 150;
        var permanent = Check("Permanently delete cached data", permanentOnly);
        permanent.IsVisible = !permanentOnly;
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var accept = new Button { Foreground = Danger };
        var explanation = Label("", 14, Muted);
        void Describe()
        {
            bool deleting = permanent.IsChecked == true;
            accept.Content = deleting ? "Delete permanently" : "Remove";
            explanation.Text = deleting
                ? "This cannot be undone. Deletes cached chapters, edits, images, metadata, progress and export history."
                : "Downloads will stop. You can restore these books from Recently Removed.";
        }
        permanent.IsCheckedChanged += (_, _) => Describe();
        Describe();
        cancel.Click += (_, _) => dialog.Close(false);
        accept.Click += (_, _) => dialog.Close(true);
        dialog.Content = new Border
        {
            Padding = new Thickness(24),
            Child = Stack(16, names, permanent,
            explanation, Label("Original files and exported EPUBs stay on disk.", 14, Muted), Row(10, cancel, accept))
        };
        if (!await dialog.ShowDialog<bool>(this)) return;

        bool resume = downloads != null;
        bool purge = permanent.IsChecked == true;
        await Pause();
        try
        {
            await Task.Run(() => store.Remove(books.Select(n => n.Id), purge));
            if (permanentOnly) await ShowRemoved();
            else await Navigate(0);
            foreach (var book in books) offsets.Remove(book.Id);
        }
        finally
        {
            if (resume)
            {
                novels = await Task.Run(() => store.All());
                if (Pending > 0) StartQueue();
            }
        }
    }
}
