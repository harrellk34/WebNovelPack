using System.IO.Compression;
using System.Xml.Linq;
using SkiaSharp;
using WebNovelPack.Core.Exporting;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Tests;

public sealed class BookFormattingTests
{
    [Fact]
    public void FormattingPreservesStoryAndFootnotesWithoutActiveContent()
    {
        var chapter = new Chapter
        {
            Title = "Interlude",
            HtmlBody = """
                <h1>Interlude</h1>
                <script>alert()</script><nav>Home</nav><div class="promo">Subscribe</div>
                <p onclick="alert()">π &amp; <em>tea</em><a href="java&#x73;cript:test">link</a></p>
                <p class="author-note">Note</p><a href="#note">1</a><aside id="note">Footnote</aside>
                <hr><div class="system-message">Level 2</div>
                """
        };
        var style = new BookStyle { KeepNotes = false, SceneBreak = "◆" };
        string html = ChapterFormatter.Xhtml(chapter, style);
        Assert.DoesNotContain("Interlude", html);
        Assert.DoesNotContain("script", html);
        Assert.DoesNotContain("alert", html);
        Assert.DoesNotContain("Home", html);
        Assert.DoesNotContain("Subscribe", html);
        Assert.DoesNotContain("Note", html);
        Assert.Contains("π &amp; <em>tea</em>", html);
        Assert.Contains("href=\"#note\"", html);
        Assert.Contains("id=\"note\"", html);
        Assert.Contains("class=\"system\"", html);
        Assert.Contains("◆", html);
        Assert.Contains("Note", ChapterFormatter.Preview(chapter, new()));
    }

    [Fact]
    public void StackedStatsRetainLabelsAndMarkup()
    {
        var chapter = new Chapter
        {
            HtmlBody = "<table><tr><th>Mana</th><th>HP</th></tr><tr><td>12</td><td><i>3</i></td></tr></table>"
        };
        string html = ChapterFormatter.Xhtml(chapter, BookStyle.Preset(3));
        Assert.Contains("<strong>Mana: </strong>12", html);
        Assert.Contains("<strong>HP: </strong><i>3</i>", html);
        Assert.DoesNotContain("table", html);
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(1, 0, 2)]
    [InlineData(2, 3, 4)]
    [InlineData(3, 220, 5)]
    [InlineData(4, 1, 5)]
    [InlineData(5, 1, 1)]
    [InlineData(6, 0, 3)]
    public void SplitPreservesOrderAcrossBoundaries(int mode, int limit, int parts)
    {
        var project = new BookProject();
        for (int i = 1; i <= 10; i++)
            project.Chapters.Add(new Chapter
            {
                Order = i,
                Volume = i <= 4 ? "Winter" : "Spring",
                BreakBefore = i is 4 or 9,
                HtmlBody = string.Concat(Enumerable.Repeat("ice ", 110))
            });

        var result = VolumePlanner.Split(project, mode, limit);
        Assert.Equal(parts, result.Count);
        Assert.Equal(project.Chapters, result.SelectMany(p => p));
        Assert.Equal(5, VolumePlanner.Estimate(project).Minutes);
    }

    [Fact]
    public void ExportEmbedsValidatedImagesAndCleansFailedWrites()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var bitmap = new SKBitmap(40, 60);
            bitmap.Erase(SKColors.Teal);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 90);
            var book = new BookProject
            {
                Metadata = new() { Title = "North", Author = "Example", Series = "Compass", VolumeNumber = 2 },
                Cover = encoded.ToArray(),
                Chapters = [new Chapter { Volume = "Winter", HtmlBody = "<p>Snow</p><img src='map.png'>" }]
            };
            var service = new EpubExportService();
            Assert.False(service.Export(book, folder.FullName, "North").IsSuccess);
            book.Images.Add("map.png", [1, 2, 3]);
            Assert.False(service.Export(book, folder.FullName, "North").IsSuccess);
            Assert.Empty(folder.GetFiles());
            book.Images["map.png"] = book.Cover;
            var result = service.Export(book, folder.FullName, "North");
            Assert.True(result.IsSuccess, result.Message);
            using var zip = ZipFile.OpenRead(result.OutputPath!);
            using var stream = zip.GetEntry("EPUB/content.opf")!.Open();
            var package = XDocument.Load(stream);
            Assert.Contains("Compass", package.Root!.Value);
            Assert.Contains(package.Descendants(), e => (string?)e.Attribute("properties") == "cover-image");
            Assert.Equal(2, zip.Entries.Count(e => e.Name.EndsWith(".png") || e.Name.EndsWith(".jpg")));
            Assert.False(service.Export(book, folder.FullName, "North").IsSuccess);
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
