using Avalonia.Platform.Storage;
using WebNovelPack.Core.Sources;

namespace WebNovelPack.App;

public partial class MainWindow
{
    private CancellationTokenSource? downloads;
    private int Pending => novels.Sum(n => n.Chapters.Count(c => c.Queued));
    private int queueSize;
    private DateTime started;
    private Task runner = Task.CompletedTask;

    private CancellationTokenSource? checkCancellation;

    private async Task<Listing> ReadIndex(string url)
    {
        using var cancellation = new CancellationTokenSource();
        checkCancellation = cancellation;
        StopCheck.IsVisible = true;
        var progress = new Progress<DiscoveryProgress>(p =>
        {
            if (checkCancellation == cancellation) Notice.Text = $"Discovering chapters…   {p}";
        });
        try
        {
            Notice.Text = "Discovering chapters…";
            var listing = await Task.Run(() => source.DiscoverAsync(url, cancellation.Token, progress));
            cancellation.Token.ThrowIfCancellationRequested();
            return listing;
        }
        finally
        {
            Notice.Text = "";
            StopCheck.IsVisible = false;
            checkCancellation = null;
        }
    }

    private async Task<Novel> Discover(string url)
    {
        var listing = await ReadIndex(url);
        return await Task.Run(() => SaveListing(listing));
    }

    private async Task<Novel> SaveListing(Listing listing)
    {
        var novel = store.Merge(listing);
        if (novel.Cover == null && listing.CoverUrl.Length > 0)
        {
            try
            {
                novel.Cover = await source.ImageAsync(listing.CoverUrl, CancellationToken.None);
                store.Save(novel);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or HttpRequestException)
            {
                novel.Cover = null;
                novel.Warning += $" Cover unavailable. {error.Message}";
            }
        }
        return novel;
    }

    private async Task Enqueue(Novel novel, IEnumerable<string> ids)
    {
        if (novel.OfflineIndex) throw new InvalidOperationException("Confirm permission using Find chapters before downloading.");
        var selected = ids.ToHashSet();
        if (!novel.Chapters.Any(c => selected.Contains(c.Id) && !c.Downloaded))
            throw new InvalidOperationException("Select chapters that haven’t been saved yet.");
        await Task.Run(() => store.Queue(novel.Id, selected));
        await Navigate(2);
        StartQueue();
        ShowDownloads();
    }

    private void StartQueue()
    {
        queueSize = Pending;
        started = DateTime.UtcNow;
        if (downloads != null) return;
        downloads = new CancellationTokenSource();
        runner = RunQueue(downloads.Token);
    }

    private async Task RunQueue(CancellationToken token)
    {
        try
        {
            var task = Task.Run(() => store.RunAsync(source, token));
            while (!task.IsCompleted)
            {
                await Task.WhenAny(task, Task.Delay(1800));
                if (page == 2 && !Busy.IsVisible && !task.IsCompleted)
                    await RefreshQueue();
            }
            await task;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { CrashLog.Write(error, "Download queue"); Notice.Text = error.Message; }
        finally
        {
            downloads?.Dispose();
            downloads = null;
            if (page == 2 && !Busy.IsVisible)
            {
                try { await RefreshQueue(); }
                catch (Exception error) { CrashLog.Write(error, "Download queue"); Notice.Text = error.Message; }
            }
        }
    }

    private async Task RefreshQueue()
    {
        var current = await Task.Run(() => store.All());
        if (page != 2 || Busy.IsVisible) return;
        var offset = (Body.Content as ScrollViewer)?.Offset;
        novels = current;
        ShowDownloads();
        if (offset.HasValue && Body.Content is ScrollViewer viewer)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => viewer.Offset = offset.Value, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private async Task Pause()
    {
        downloads?.Cancel();
        await runner;
    }

    private void ShowDownloads()
    {
        var panel = Stack(12);
        bool active = downloads != null;
        if (Pending > 0)
        {
            int done = Math.Max(0, queueSize - Pending);
            double seconds = done == 0 ? preferences.Delay : (DateTime.UtcNow - started).TotalSeconds / done;
            string state = active ? $"About {Math.Ceiling(seconds * Pending / 60)} min left" : "Paused";
            panel.Children.Add(Stack(10, Label($"{done:N0} of {Math.Max(queueSize, Pending):N0} processed    ·    {Pending:N0} remaining    ·    {state}", 15, Accent),
                new ProgressBar { Maximum = Math.Max(queueSize, Pending), Value = done, Foreground = Accent }));
        }
        foreach (var novel in novels)
        {
            var waiting = novel.Chapters.Where(c => c.Queued).ToList();
            var failed = novel.Chapters.Where(c => c.Error.Length > 0).ToList();
            int saved = novel.Chapters.Count(c => c.Downloaded);
            if (waiting.Count + failed.Count == 0 && novel.Metadata.SourceUrl.Length == 0) continue;
            var info = Stack(6, Line(novel.Metadata.Title, 17, bold: true),
                Label($"{saved} / {novel.Chapters.Count} saved    ·    {waiting.Count} queued    ·    {failed.Count} failed", 13, Muted));
            if (waiting.Count > 0) info.Children.Add(Line(waiting[0].Title, 13, Accent));
            if (failed.Count > 0) info.Children.Add(Label(failed[0].Error, 13, Danger));
            var buttons = Row(8, Command("Review", () => ShowDetails(novel)));
            if (failed.Count > 0 && !novel.OfflineIndex && novel.Metadata.SourceUrl.Length > 0) buttons.Children.Add(ActionButton("Retry", () => Enqueue(novel, failed.Select(c => c.Id))));
            if (waiting.Count > 0) buttons.Children.Add(ActionButton("Cancel", async () =>
            {
                await Pause();
                await Task.Run(() => store.Cancel(novel.Id));
                await Navigate(2);
                if (active && Pending > 0) StartQueue();
                ShowDownloads();
            }));
            panel.Children.Add(Card(Columns("*,Auto", info, buttons)));
        }
        var toggle = ActionButton(active ? "Pause all" : "Resume all", async () =>
        {
            if (active) await Pause();
            else StartQueue();
            await Navigate(2);
        });
        ShowPage(2, "Downloads", panel.Children.Count == 0
            ? Empty("Downloads", "No downloads yet", "Select chapters in a web novel and choose Download.",
                ActionButton("Add novel", () => Navigate(1), true)) : Scroll(panel), Pending > 0 ? toggle : null);
    }

    private void ShowUpdates()
    {
        var books = novels.Where(n => n.Metadata.SourceUrl.Length > 0 && !n.OfflineIndex).ToList();
        var panel = Stack(12);
        foreach (var novel in books)
        {
            var summary = Stack(7, Line(novel.Metadata.Title, 17, bold: true),
                Label($"{novel.Chapters.Count(c => c.IsNew)} new    ·    {novel.Chapters.Count(c => !c.Exported)} unexported    ·    Checked {novel.Checked.LocalDateTime:g}", 13, Muted));
            panel.Children.Add(Card(Columns("*,Auto,Auto", summary,
                Command("Chapters", () => ShowDetails(novel)),
                ActionButton("Check", async () => ShowDetails(await Discover(novel.Metadata.SourceUrl))))));
        }
        var update = ActionButton("Update all", async () =>
        {
            var errors = new List<string>();
            foreach (var book in books)
            {
                Notice.Text = "Checking " + book.Metadata.Title;
                try { await Discover(book.Metadata.SourceUrl); }
                catch (Exception error) when (error is not OperationCanceledException) { CrashLog.Write(error, "Update"); errors.Add($"{book.Metadata.Title} — {error.Message}"); }
            }
            await Navigate(3);
            Notice.Text = errors.Count > 0 ? string.Join("\n", errors) : $"Checked {books.Count} novels.";
        }, true, "Updates");
        ShowPage(3, "Updates", books.Count == 0
            ? Empty("Updates", "No web sources yet", "Add a web novel to check for new chapters. For local books, import the same folder again.",
                ActionButton("Import folder", ImportFolder)) : Scroll(panel), books.Count == 0 ? null : update);
    }

    private void ShowSettings()
    {
        var theme = Choice(["Dark", "Light"], preferences.Light ? 1 : 0);
        var delay = Input("Seconds", preferences.Delay.ToString());
        var size = Choice(["Small", "Medium", "Large"], preferences.CoverWidth switch { 136 => 0, 200 => 2, _ => 1 });
        var dates = Check("Show publication dates", preferences.Dates);
        var save = ActionButton("Save settings", async () =>
        {
            if (!int.TryParse(delay.Value(), out int seconds) || seconds is < 3 or > 60)
                throw new ArgumentException("Use a delay of 3 to 60 seconds.");
            preferences.CoverWidth = size.SelectedIndex switch { 0 => 136, 2 => 200, _ => 166 };
            preferences.Dates = dates.IsChecked == true;
            preferences.Delay = seconds;
            preferences.Light = theme.SelectedIndex == 1;
            await SavePreferences();
            source = new NovelSource(seconds);
            ApplyTheme();
            await Navigate(5);
            Notice.Text = "Settings saved. Active downloads keep their current delay until paused.";
        }, true);
        var backup = ActionButton("Back up library", async () =>
        {
            if (await PickFolder("Save library backup") is not { } path) return;
            string file = Path.Combine(path, $"WebNovelPack-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            await Task.Run(() => store.Backup(file));
            Notice.Text = $"Saved {file}";
        });
        var restore = ActionButton("Restore backup", async () =>
        {
            if (downloads != null) throw new InvalidOperationException("Pause downloads before restoring.");
            var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "Choose a trusted WebNovelPack backup" });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } file) return;
            var confirm = ActionButton("Replace library", async () =>
            {
                string backupPath = Path.Combine(DataFolder, $"Before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.db");
                await Task.Run(() => { store.Backup(backupPath); store.Restore(file); });
                await Navigate(0);
                Notice.Text = $"Restored. Previous library saved to {backupPath}";
            }, true);
            ShowPage(5, "Restore library", Stack(16, Label(file),
                Label("Only restore trusted backups. This replaces your library, including queued downloads, which resume on restart. A copy of the current library will be kept."),
                Row(10, Command("Cancel", ShowSettings), confirm)));
        });
        ShowPage(5, "Settings", Scroll(Stack(18, Card(Stack(16, Label("Appearance and downloads", 17, bold: true),
            Columns("*,*", Field("Theme", theme), Field("Seconds between requests per host", delay)),
            Columns("*,*", Field("Cover size", size), dates), save)),
            Card(Stack(14, Label("Local library", 17, bold: true), Label(DataFolder, 13, Muted),
                Label("Backups include chapters, images, formatting and history. Exported EPUB files stay in their original folders.", 14, Muted),
                Row(10, backup, restore))),
            Label("Ctrl+L   Library       Ctrl+N   Add novel       Ctrl+F   Search library or chapters", 13, Muted))));
    }
}
