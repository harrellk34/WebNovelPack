using WebNovelPack.Core.Exporting;

namespace WebNovelPack.App;

public partial class MainWindow
{
    private Window ReviewWindow(string title, Control content) => new()
    {
        Title = title,
        Width = 920,
        Height = 640,
        MinWidth = 520,
        MinHeight = 360,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        RequestedThemeVariant = RequestedThemeVariant,
        Content = Card(content)
    };

    private async Task Reprocess(Novel novel, ChapterSelection? selection)
    {
        using var cancellation = new CancellationTokenSource();
        var status = Label("Checking cached chapters…");
        var panel = new ContentControl();
        var apply = new Button { Content = "Apply changes", IsEnabled = false };
        var cancel = new Button { Content = "Cancel" };
        var dialog = ReviewWindow("Reprocess Downloaded Chapters",
            Rows("Auto,*,Auto", status, panel, Row(10, apply, cancel)));
        bool working = true;
        dialog.Closing += (_, args) =>
        {
            if (!working) return;
            args.Cancel = true;
            cancellation.Cancel();
            status.Text = "Cancelling…";
        };
        cancel.Click += (_, _) => dialog.Close();
        var closed = dialog.ShowDialog(this);
        try
        {
            var scan = new Progress<int>(i => status.Text = $"Checked {i} chapters");
            var changes = await Task.Run(() => store.PreviewRepairs(novel.Id, scan, cancellation.Token));
            cancellation.Token.ThrowIfCancellationRequested();
            status.Text = $"{changes.Count} affected. Manual edits and unchanged chapters are skipped. Originals and history are retained.";
            working = false;
            if (changes.Count == 0)
            {
                await closed;
                return;
            }
            var chapters = Choice(changes.Select(c => c.Title));
            var original = Input("", "", 14);
            var clean = Input("", "", 14);
            original.IsReadOnly = clean.IsReadOnly = true;
            void Compare()
            {
                if (chapters.SelectedIndex < 0) return;
                var change = changes[chapters.SelectedIndex];
                original.Text = change.Original;
                clean.Text = ChapterFormatter.Xhtml(new Chapter
                {
                    Title = change.Title,
                    HtmlBody = change.Extracted,
                    SourcePath = change.Url
                }, new());
                original.CaretIndex = clean.CaretIndex = 0;
            }
            Compare();
            chapters.SelectionChanged += (_, _) => Compare();
            panel.Content = Scroll(Stack(14, chapters, Columns("*,*", Field("Cached HTML", original),
                Field("Web Novel preview · XHTML", clean)),
                Label("Apply saves the extracted story. Export settings still control notes and formatting. A full library backup is created before applying.")));
            apply.IsEnabled = true;
            var confirmed = new TaskCompletionSource();
            apply.Click += (_, _) => confirmed.TrySetResult();
            if (await Task.WhenAny(closed, confirmed.Task) == closed) return;

            working = true;
            apply.IsEnabled = panel.IsEnabled = false;
            var progress = new Progress<int>(i => status.Text = $"Reprocessing {i} of {changes.Count}");
            string backup = await Task.Run(() => store.ApplyRepairs(novel.Id, changes, progress, cancellation.Token));
            working = false;
            dialog.Close();
            ShowDetails(await Task.Run(() => store.Get(novel.Id)), selection);
            Notice.Text = $"Reprocessed {changes.Count} chapters. Restore backup from {backup}";
        }
        finally
        {
            working = false;
            if (dialog.IsVisible) dialog.Close();
        }
    }

    private async Task<bool> CheckQuality(BookProject book, ReaderPreview preview, bool exporting)
    {
        var issues = await Task.Run(() => ChapterFormatter.QualityReport(book));
        if (issues.Count == 0)
        {
            Notice.Text = $"No quality warnings in {book.Chapters.Count} chapters.";
            return true;
        }
        var list = new ListBox
        {
            ItemsSource = issues.Select(pair => $"{book.Chapters[pair.Key].Title}  ·  {pair.Value}").ToArray(),
            SelectedIndex = 0
        };
        var inspect = new Button { Content = "Inspect in preview" };
        var proceed = new Button { Content = "Continue export", IsVisible = exporting };
        var dialog = ReviewWindow("Chapter quality",
            Rows("Auto,*,Auto", Label($"{issues.Count} of {book.Chapters.Count} chapters flagged. No changes made."),
                list, Row(10, inspect, proceed)));
        inspect.Click += (_, _) =>
        {
            if (list.SelectedIndex >= 0) preview.Select(issues.Keys.ElementAt(list.SelectedIndex));
            dialog.Close(false);
        };
        proceed.Click += (_, _) => dialog.Close(true);
        return await dialog.ShowDialog<bool>(this);
    }
}
