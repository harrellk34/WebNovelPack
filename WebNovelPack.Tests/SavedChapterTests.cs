using WebNovelPack.Core.Importing;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Tests;

public sealed class SavedChapterTests
{
    [Fact]
    public void SavedRoyalRoadChapterKeepsNotesAndOmitsPageFurniture()
    {
        var result = Import("""
            <h2>Series title</h2>
            <h1 class="chapter-title">Snow &amp; Sand</h1>
            <div class="author-note-portlet"><p>Before.</p></div>
            <div class="chapter-content">
                <p style="text-align:center;color:red">Story.</p>
                <a href="java&#x09;script:evil()">A link</a>
                <img src="data:text/html,evil">
            </div>
            <div class="author-note-portlet">After.</div>
            <div>Comments go here</div>
            """);

        var chapter = Assert.Single(result.Project.Chapters);
        Assert.Equal("Snow & Sand", chapter.Title);
        Assert.Contains("author-note", chapter.HtmlBody);
        Assert.Contains("align=\"center\"", chapter.HtmlBody);
        Assert.DoesNotContain("evil", chapter.HtmlBody);
        Assert.DoesNotContain("Comments", chapter.HtmlBody);
        Assert.True(chapter.HtmlBody.IndexOf("Before.") < chapter.HtmlBody.IndexOf("Story."));
        Assert.True(chapter.HtmlBody.IndexOf("Story.") < chapter.HtmlBody.IndexOf("After."));
    }

    [Fact]
    public void SavedScribbleHubChapterPreservesInlineNotes()
    {
        var result = Import("""
            <div class="wi_fic_title">Crossings</div>
            <div id="chp_raw"><p>Morning.</p>
            <div class="wi_authornotes">Note.</div></div>
            <div>Recommendations</div>
            """);
        var chapter = Assert.Single(result.Project.Chapters);
        Assert.Equal("Crossings", chapter.Title);
        Assert.Contains("Morning.", chapter.HtmlBody);
        Assert.Contains("author-note", chapter.HtmlBody);
        Assert.DoesNotContain("Recommendations", chapter.HtmlBody);
    }

    [Theory]
    [InlineData("<table id='chapter-table'></table>")]
    [InlineData("<div class='fic_title'>My title</div>")]
    [InlineData("<div class='chapter-content'></div>")]
    [InlineData("<form id='challenge-form'></form>")]
    public void SkipsPagesWithoutChapters(string html)
    {
        Assert.Single(Import(html).Report.SkippedFiles);
    }

    [Fact]
    public void RejectsExcessiveNestingAndOversizedFiles()
    {
        Assert.Single(Import(string.Concat(Enumerable.Repeat("<div>", 200)) + "story").Report.SkippedFiles);
        Assert.Single(Import(new string('a', 8 * 1024 * 1024 + 1)).Report.SkippedFiles);
    }

    private static ImportResult Import(string html)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.html");
        try
        {
            File.WriteAllText(path, html);
            return new ChapterImportService().ImportFilesWithResult([path]);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
