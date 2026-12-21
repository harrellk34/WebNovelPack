using System.Diagnostics;
using System.Net;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using WebNovelPack.Core.Exporting;
using WebNovelPack.Core.Importing;
using WebNovelPack.Core.Library;
using WebNovelPack.Core.Models;
using WebNovelPack.Core.Sources;

namespace WebNovelPack.Tests;

public sealed class LibraryTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private string Database => Path.Combine(folder.FullName, "library.db");

    public void Dispose() => folder.Delete(true);

    [Fact]
    public void FolderImport_CachesRelativeImagesAndAddsChaptersOnReimport()
    {
        var library = new LibraryStore(Database);
        string path = folder.CreateSubdirectory("Harbor").FullName;
        string image = Path.Combine(path, "map.png");
        using var bitmap = new SKBitmap(12, 8);
        bitmap.Erase(SKColors.Navy);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(image, encoded.ToArray());
        File.WriteAllText(Path.Combine(path, "1.html"),
            "<article><h1>Harbor</h1><p>A ship appeared.</p><img src='map.png'></article>");
        var importer = new ChapterImportService();
        var book = library.Import(importer.ImportFolder(path));
        book.Cover = [1, 2, 3];
        Assert.Throws<InvalidDataException>(() => library.Save(book));
        book.Cover = encoded.ToArray();
        library.Save(book);
        File.Delete(image);
        File.WriteAllText(Path.Combine(path, "2.md"), "# Deck\n\nWe took the helm.");
        var updated = library.Import(importer.ImportFolder(path));
        Assert.Equal(book.Id, updated.Id);
        Assert.True(updated.Chapters[1].IsNew);
        var project = library.Project(book.Id, updated.Chapters.Select(c => c.Id));
        Assert.Equal(book.Cover, project.Cover);
        Assert.Equal(encoded.ToArray(), project.Images["map.png"]);
        project.Metadata = new BookMetadata { Author = "Kai", Title = "Harbor" };
        var result = new EpubExportService().Export(project, folder.FullName, "Harbor");
        Assert.True(result.IsSuccess, result.Message);
    }

    [Fact]
    public void BatchExport_ChecksAllPathsBeforeWritingAndPersistsVolumeProgress()
    {
        var library = new LibraryStore(Database);
        var book = library.Import(new BookProject
        {
            Metadata = new() { Author = "Mira", Title = "Voyage" },
            Chapters = [
                new() { Order = 1, Title = "Departure", HtmlBody = "<p>The tide rose.</p>" },
                new() { Order = 2, Title = "Arrival", HtmlBody = "<p>The tide fell.</p>" }
            ]
        });
        var project = library.Project(book.Id, book.Chapters.Select(c => c.Id));
        var options = new ExportOptions { Mode = 2, Limit = 1, Number = 7, Template = "{title}" };
        Assert.Throws<IOException>(() => library.ExportBooks(book, project, options, folder.FullName));
        Assert.Empty(folder.GetFiles("*.epub"));
        options.Template = "{title} {volume}";
        var paths = library.ExportBooks(book, project, options, folder.FullName);
        Assert.Equal(["Voyage 07.epub", "Voyage 08.epub"], paths.Select(Path.GetFileName));
        var saved = library.Get(book.Id);
        Assert.Equal(2, saved.History.Count);
        Assert.Equal(0, saved.Read);
        Assert.Equal(9, System.Text.Json.JsonSerializer.Deserialize<ExportOptions>(saved.Settings)!.Number);
    }

    [Fact]
    public void LocalImport_RetriesPreviouslyEmptyChapter()
    {
        var library = new LibraryStore(Database);
        string file = Path.Combine(folder.FullName, "1.html");
        File.WriteAllText(file, "<article><p>  </p></article>");
        var importer = new ChapterImportService();
        var first = library.Import(importer.ImportFolder(folder.FullName));
        Assert.False(first.Chapters.Single().Downloaded);
        File.WriteAllText(file, "<article><h1>Start</h1><p>A bell rang.</p></article>");
        var retry = library.Import(importer.ImportFolder(folder.FullName));
        Assert.True(retry.Chapters.Single().Downloaded);
        Assert.Equal(first.Id, retry.Id);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(5000)]
    public void SyntheticLibrary_ExportsEverySelectedChapter(int count)
    {
        var watch = Stopwatch.StartNew();
        long start = GC.GetTotalAllocatedBytes();
        var library = new LibraryStore(Database);
        var source = new BookProject { Metadata = new() { Title = "Logbook", Author = "Kai" } };
        for (int i = 1; i <= count; i++)
        {
            source.Chapters.Add(new Chapter
            {
                Title = $"Day {i}",
                Order = i,
                SourcePath = Path.Combine(folder.FullName, $"{i}.html"),
                HtmlBody = $"<p>On day {i} the sky was clear. We turned toward the lighthouse and rowed until sunset.</p>"
            });
        }
        var book = library.Import(source);
        var ids = book.Chapters.Select(c => c.Id).ToArray();
        var project = library.Project(book.Id, ids);
        var result = new EpubExportService().Export(project, folder.FullName, "Logbook");
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(count, result.ExportedChapterCount);
        library.RecordExport(book.Id, result.OutputPath!, ids);
        Assert.All(library.Get(book.Id).Chapters, c => Assert.True(c.Exported));
        using var process = Process.GetCurrentProcess();
        output.WriteLine($"{count} chapters, {watch.Elapsed.TotalSeconds:F2}s, " +
            $"{(GC.GetTotalAllocatedBytes() - start) / 1048576} MiB allocated, " +
            $"{process.PeakWorkingSet64 / 1048576} MiB process peak.");
    }

    [Fact]
    public void Import_RetainsChangesAndHistoryThroughBackup()
    {
        var library = new LibraryStore(Database);
        var source = new BookProject
        {
            Metadata = new BookMetadata { Title = "Stone", Author = "Kai" },
            Chapters = [
                new Chapter { SourcePath = "1.txt", HtmlBody = "<p>Above the cliffs.</p>" },
                new Chapter { SourcePath = "2.txt", HtmlBody = "<p>Above the cliffs.</p>" }
            ]
        };
        var book = library.Import(source);
        Assert.Contains("Duplicate", book.Chapters[1].Warning);
        string first = book.Chapters[0].Id;
        book.Read = 1;
        book.Favorite = true;
        library.Save(book);
        var edited = library.Project(book.Id, [first]).Chapters.Single();
        edited.BreakBefore = true;
        edited.HtmlBody = "Below the cliffs.";
        library.SaveChapter(book.Id, edited);
        library.RecordExport(book.Id, "stone.epub", [first]);

        string backup = Database + ".bak";
        library.Backup(backup);
        library.RecordExport(book.Id, "second.epub", [book.Chapters[1].Id]);
        Assert.Throws<IOException>(() => library.Backup(backup));
        library.Restore(backup);

        library = new LibraryStore(Database);
        var restored = library.All().Single();
        Assert.True(restored.Favorite);
        Assert.Equal(1, restored.Read);
        Assert.True(restored.Chapters[0].Exported);
        Assert.False(restored.Chapters[1].Exported);
        Assert.True(restored.Chapters[0].BreakBefore);
        Assert.Equal("Below the cliffs.", library.Project(book.Id, [first]).Chapters.Single().HtmlBody);
        Assert.Equal("stone.epub", restored.History.Single().Path);
        Assert.Equal(1, restored.History.Single().Count);
    }

    [Fact]
    public void Restore_RejectsUnrelatedDatabaseAndNewerVersions()
    {
        var library = new LibraryStore(Database);
        library.Merge(Feed("one"));
        string wrong = Database + ".wrong";
        using (var db = new SqliteConnection($"Data Source={wrong};Pooling=false"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA user_version=99";
            command.ExecuteNonQuery();
        }
        Assert.Throws<InvalidDataException>(() => library.Restore(wrong));
        Assert.Throws<InvalidDataException>(() => new LibraryStore(wrong));
        Assert.Single(library.All());
    }

    [Fact]
    public void Merge_PreservesOldEntriesAndFlagsAdditions()
    {
        var library = new LibraryStore(Database);
        var original = library.Merge(Feed("prologue", "one"));
        Assert.DoesNotContain(original.Chapters, c => c.IsNew);
        var update = library.Merge(Feed("one", "one", "one-and-half", "bonus"));
        Assert.Equal(original.Id, update.Id);
        Assert.Equal(["prologue", "one", "one-and-half", "bonus"], update.Chapters.Select(c => c.Title));
        Assert.Contains("Missing", update.Chapters[0].Warning);
        Assert.Equal(2, update.Chapters.Count(c => c.IsNew));
        Assert.Throws<InvalidOperationException>(() => library.Project(original.Id, [original.Chapters[1].Id]));
    }

    [Fact]
    public async Task Queue_PauseRestartRetryAndCancel()
    {
        var library = new LibraryStore(Database);
        using var pause = new CancellationTokenSource();
        int firstRequests = 0;
        int secondRequests = 0;
        using var http = new HttpClient(new Handler(path =>
        {
            if (path == "/robots.txt")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path == "/index")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        <head><meta name="author" content="Kai"><title>Stone</title></head>
                        <ol id="chapters"><li><a href="/first">One</a></li>
                        <li><a href="/second">Two</a></li><li><a href="/third">Three</a></li></ol>
                        """)
                };
            if (path == "/first")
                firstRequests++;
            if (path == "/second")
            {
                secondRequests++;
                if (secondRequests == 1)
                    pause.Cancel();
                if (secondRequests == 2)
                    return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"<article><p>On the shore {path}.</p></article>")
            };
        }));
        var source = new NovelSource(http, 0);
        var book = library.Merge(await source.DiscoverAsync("https://library.example/index", default));
        var ids = book.Chapters.Select(c => c.Id).ToArray();
        library.Queue(book.Id, ids);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.RunAsync(source, pause.Token));
        library = new LibraryStore(Database);
        Assert.Equal(2, library.Get(book.Id).Chapters.Count(c => c.Queued));
        await library.RunAsync(source, default);
        var chapters = library.Get(book.Id).Chapters;
        Assert.Contains("403", chapters[1].Error);
        Assert.True(chapters[2].Downloaded);
        library.Queue(book.Id, ids);
        library.Cancel(book.Id);
        Assert.DoesNotContain(library.Get(book.Id).Chapters, c => c.Queued);
        library.Queue(book.Id, ids);
        await library.RunAsync(source, default);
        Assert.Equal(1, firstRequests);
        var project = library.Project(book.Id, ids);
        Assert.Equal(3, project.Chapters.Count);
        var result = new EpubExportService().Export(project, folder.FullName, "Stone");
        Assert.True(result.IsSuccess, result.Message);
        library.RecordExport(book.Id, result.OutputPath!, ids);
        var saved = new LibraryStore(Database).Get(book.Id);
        Assert.Equal(3, saved.History.Single().Count);
        Assert.All(saved.Chapters, c => Assert.True(c.Exported));
        Assert.Equal(0, saved.Read);
    }

    [Fact]
    public void LegacyCategoryRowsStayOutOfUpdatesAndReimports()
    {
        const string origin = "https://novelphoenix.com/novel/orchard";
        var store = new LibraryStore(Database);
        var book = store.Merge(Feed("old") with
        {
            Url = origin,
            Chapters = [new("Fantasy", "https://novelphoenix.com/genre-fantasy/all-novel"),
                new("Trees", "https://novelphoenix.com/tags/trees/order-popular")]
        });
        Assert.Empty(book.Chapters);
        Assert.Contains("category", book.Warning);
        var update = Feed("new") with { Url = origin, Chapters = [new("One", origin + "/chapter-1")] };
        var first = store.Merge(update, offline: true);
        first.Read = 1;
        first.Settings = "preserved";
        store.Save(first);
        var again = new LibraryStore(Database).Merge(update);
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(first.Chapters.Single().Id, Assert.Single(again.Chapters).Id);
        Assert.Equal(1, again.Read);
        Assert.Equal(first.Settings, again.Settings);
        Assert.False(again.OfflineIndex);
    }

    [Fact]
    public void RemovedBooksCanBeRestoredOrReimportedAndPurgingLeavesSourceAndEpub()
    {
        var db = new LibraryStore(Database);
        var file = Path.Combine(folder.FullName, "1.txt");
        File.WriteAllText(file, "A chapter on the sea.");
        var project = new ChapterImportService().ImportFolder(folder.FullName);
        project.Metadata.Title = "Voyage";
        project.Metadata.Author = "Mira";
        var local = db.Import(project);
        local.Read = 1;
        db.Save(local);
        var epub = db.ExportBooks(local, project, new(), folder.FullName).Single();
        var web = db.Merge(Feed("One"));
        db.Queue(web.Id, [web.Chapters[0].Id]);
        db.Remove([web.Id, local.Id]);
        db = new LibraryStore(Database);
        Assert.Empty(db.All());
        Assert.Equal(2, db.All(removed: true).Count);
        Assert.False(db.Get(web.Id).Chapters[0].Queued);
        db.RestoreNovel(local.Id);
        Assert.Equal(1, db.All().Single().Read);
        Assert.Equal(web.Id, db.Merge(Feed("One")).Id);
        db.Remove([local.Id], permanent: true);
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(epub));
        Assert.Single(db.All());
        Assert.Empty(db.All(true));
        Assert.NotEqual(local.Id, db.Import(project).Id);
    }

    [Fact]
    public void MetadataChangesRequireConfirmationAndKeepCachedBodies()
    {
        var store = new LibraryStore(Database);
        var listing = Feed("one");
        var book = store.Merge(listing);
        book.Read = 1;
        book.Metadata.Title = "Custom title";
        store.Save(book);
        var id = book.Chapters.Single().Id;
        using (var db = new SqliteConnection($"Data Source={Database};Pooling=false"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE chapters SET hash='saved'; INSERT INTO bodies VALUES ($id,'<p>Original</p>','<p>Edited</p>')";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        var proposal = listing with { Chapters = [listing.Chapters[0] with { Title = "Chapter 1 — Opening", Published = "Yesterday" }] };
        var update = store.Merge(proposal);
        Assert.Equal("Custom title", update.Metadata.Title);
        Assert.Equal("one", update.Chapters.Single().Title);
        var refreshed = store.Merge(proposal, refreshBook: true, refreshChapters: true);
        Assert.Equal(1, refreshed.Read);
        Assert.Equal("Stone", refreshed.Metadata.Title);
        Assert.Equal("Yesterday", refreshed.Chapters.Single().Published);
        var chapter = store.Project(book.Id, [id]).Chapters.Single();
        Assert.Equal("<p>Edited</p>", chapter.HtmlBody);
        Assert.Equal("Chapter 1 — Opening", chapter.Title);
    }

    private static Listing Feed(params string[] titles) =>
        new("Stone", "Kai", "", "https://library.example/feed", "", "", "", "", "RSS",
            titles.Select(t => new ChapterLink(t, "https://library.example/" + t)).ToList());

    private sealed class Handler(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request.RequestUri!.AbsolutePath));
    }
}
