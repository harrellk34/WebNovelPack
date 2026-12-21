using WebNovelPack.Core.Exporting;
using WebNovelPack.Core.Library;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Tests;

public sealed class ContentTests
{
    private static string Page(string story) => $"""
        <section><h1>Book <span>Title</span><p>[ ... words ]</p></h1>
        <div data-reader-chapter-container><a id="restore-scroll-btn">Restore scroll position</a>
        <div id="content" data-chapter-id="1">{story}</div>
        <aside>Report</aside></div></section>
        """;

    [Fact]
    public void ReaderWrapperPreservesMixedBlocksAndInlineWhitespace()
    {
        var chapter = new Chapter
        {
            Title = "Chapter 10 — Storm",
            HtmlBody = Page("""
                <h3>Chapter 6: Storm</h3><p>Chapter 6: Storm</p>
                <div><div><p>End.</p>“Wait!” <em>Go</em> <b>now</b>.<p>Yes.<br><br>Again.</p></div></div>
                <blockquote>Wind &amp; rain</blockquote><hr><div class="system-message">XP +5</div>
                <ul><li>Skill</li></ul><p class="author-note">Thanks</p><p>Discord: https://dsc.gg/example</p><p>Support:&nbsp;https://www.buymeacoffee.com/example</p>
                """)
        };
        string html = ChapterFormatter.Xhtml(chapter, new());
        Assert.Contains("<p>End.</p><p>“Wait!” <em>Go</em> <b>now</b>.</p><p>Yes.", html);
        Assert.Contains("<blockquote><p>Wind &amp; rain</p></blockquote>", html);
        Assert.Contains("class=\"scene\"", html);
        Assert.Contains("class=\"system\"", html);
        Assert.Contains("<li>Skill</li>", html);
        Assert.Contains("Thanks", html);
        foreach (string noise in new[] { "Chapter", "Storm", "Book", "words", "Restore", "Report", "Discord", "Support" })
            Assert.DoesNotContain(noise, html);
        string plain = ChapterFormatter.Preview(chapter, new() { KeepNotes = false, RemovePromotions = false });
        Assert.Contains("End.\n“Wait!” Go now.\nYes.\n\nAgain.", plain);
        Assert.DoesNotContain("Thanks", plain);
        Assert.Contains("Discord", plain);
    }

    [Theory]
    [InlineData("Chapter 8 — Chapter 5: Rain (1)", "Chapter 8: Chapter 5: Rain (1)")]
    [InlineData("Chapter 8 — Rain (1)She ran into the hills.", "Chapter 5: Rain (1)")]
    public void DisplayTitlesLeaveLibraryAndStoryIntact(string title, string embedded)
    {
        var chapter = new Chapter { Title = title, HtmlBody = $"<p>{embedded}</p><p>She ran into the hills.</p>" };
        Assert.Equal("Chapter 8 — Rain (1)", ChapterFormatter.DisplayTitle(chapter));
        Assert.Equal("She ran into the hills.", ChapterFormatter.Preview(chapter, new()));
        Assert.Equal(title, chapter.Title);
    }

    [Fact]
    public void WarningsDoNotSplitText()
    {
        string text = "Done.Next " + new string('x', 2100);
        var book = new BookProject
        {
            Chapters = [
            new() { HtmlBody = text }, new() { HtmlBody = text }, new() { HtmlBody = "<script>empty</script>" },
            new() { HtmlBody = "<p>Restore scroll position &lt;div&gt;</p>" }
        ]
        };
        var report = ChapterFormatter.QualityReport(book);
        Assert.Contains("Long paragraph", report[0]);
        Assert.Contains("One paragraph", report[0]);
        Assert.Contains("boundaries", report[0]);
        Assert.Contains("Same text", report[1]);
        Assert.Contains("Empty", report[2]);
        Assert.Contains("Very short", report[3]);
        Assert.Contains("website", report[3]);
        Assert.Contains("HTML", report[3]);
        Assert.Equal(text, ChapterFormatter.Preview(book.Chapters[0], book.Style));
    }

    [Fact]
    public void RepairRollsBackOnCancellationAndSkipsManualEdits()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LibraryStore(Path.Combine(folder.FullName, "library.db"));
            var project = new BookProject();
            for (int i = 0; i < 3; i++)
                project.Chapters.Add(new Chapter { Title = $"Part {i}", HtmlBody = Page($"<p>Story {i}</p>"), Order = i });
            var novel = store.Import(project);
            var ids = novel.Chapters.Select(c => c.Id).ToList();
            var edited = store.Project(novel.Id, ids).Chapters.Last();
            edited.HtmlBody = "Manual";
            store.SaveChapter(novel.Id, edited);
            store.RecordExport(novel.Id, "test.epub", ids);
            novel.Read = 1;
            store.Save(novel);
            var progress = new Progress<int>();
            var changes = store.PreviewRepairs(novel.Id, progress, default);
            Assert.Equal(2, changes.Count);
            using var cancel = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() =>
                store.ApplyRepairs(novel.Id, changes, new Stop(cancel), cancel.Token));
            Assert.Equal(2, store.PreviewRepairs(novel.Id, progress, default).Count);
            string backup = store.ApplyRepairs(novel.Id, changes, progress, default);
            var saved = store.Project(novel.Id, ids);
            Assert.Equal("<p>Story 0</p>", saved.Chapters.First().HtmlBody);
            Assert.Equal("Manual", saved.Chapters.Last().HtmlBody);
            Assert.Single(store.Get(novel.Id).History);
            Assert.Equal(1, store.Get(novel.Id).Read);
            store.Restore(backup);
            Assert.Equal(2, store.PreviewRepairs(novel.Id, progress, default).Count);
        }
        finally { folder.Delete(true); }
    }

    private sealed class Stop(CancellationTokenSource source) : IProgress<int>
    {
        public void Report(int value) => source.Cancel();
    }
}
