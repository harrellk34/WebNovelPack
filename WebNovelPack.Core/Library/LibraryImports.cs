using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using WebNovelPack.Core.Exporting;
using WebNovelPack.Core.Models;
using WebNovelPack.Core.Sources;

namespace WebNovelPack.Core.Library;

public sealed partial class LibraryStore
{
    public Novel Import(BookProject project)
    {
        if (project.Chapters.Count == 0)
            throw new InvalidDataException("No readable chapters were found.");
        var first = project.Chapters[0];
        string folder = Path.GetDirectoryName(first.SourcePath) ?? "";
        string origin = folder.Length == 0 ? first.Id : Path.GetFullPath(folder);
        if (OperatingSystem.IsWindows())
            origin = origin.ToUpperInvariant();
        var chapters = project.Chapters.OrderBy(c => c.Order).ToList();
        foreach (var chapter in chapters)
        {
            if (chapter.SourcePath.Length == 0)
                chapter.SourcePath = chapter.Id;
        }
        return Merge(new Novel { Metadata = project.Metadata, Cover = project.Cover }, origin, chapters, true);
    }

    public Novel RepairTitles(string id, IEnumerable<ChapterLink> corrections, bool cleanBranding = false)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        if (cleanBranding)
        {
            var novel = Read(db, id).Single();
            var book = novel.Metadata;
            (book.Title, book.Author, book.Description) = NovelSource.CleanBookFields(
                new Uri(book.SourceUrl), book.Title, book.Author, book.Description);
            Execute(db, "UPDATE novels SET details=@p1 WHERE id=@p0", id, JsonSerializer.Serialize(novel));
        }
        foreach (var chapter in corrections)
            Execute(db, "UPDATE chapters SET title=@p2,published=@p3 WHERE novel=@p0 AND url=@p1",
                id, chapter.Url, chapter.Title, chapter.Published);
        transaction.Commit();
        return Read(db, id).Single();
    }

    public Novel Merge(Listing listing, bool offline = false, bool refreshBook = false, bool refreshChapters = false)
    {
        var novel = new Novel
        {
            Metadata = new BookMetadata
            {
                Title = listing.Title,
                Author = listing.Author,
                Description = listing.Description,
                SourceUrl = listing.Url
            },
            Translator = listing.Translator,
            DiscoveryDetails = listing.Diagnostics,
            OfflineIndex = offline,
            Source = listing.Source,
            Tags = listing.Tags,
            PublicationStatus = listing.Status,
            Warning = listing.Warning,
            Checked = DateTimeOffset.UtcNow
        };
        return Merge(novel, listing.Url, listing.Chapters.Select(c => new Chapter
        {
            SourcePath = c.Url,
            Title = c.Title,
            Volume = c.Volume,
            Published = c.Published
        }).ToList(), false, refreshBook, refreshChapters);
    }

    private Novel Merge(Novel incoming, string origin, List<Chapter> chapters, bool local,
        bool refreshBook = false, bool refreshChapters = false)
    {
        CheckCover(incoming);
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var id = Scalar(db, "SELECT id FROM novels WHERE origin=@p0", origin) as string;
        var novel = id == null ? incoming : Read(db, id).Single();
        novel.RemovedAt = null;
        novel.DiscoveryDetails = incoming.DiscoveryDetails;
        if (refreshBook)
        {
            novel.Metadata.Title = incoming.Metadata.Title;
            novel.Metadata.Author = incoming.Metadata.Author;
            novel.Metadata.Description = incoming.Metadata.Description;
            novel.Tags = incoming.Tags;
            novel.Translator = incoming.Translator;
        }
        novel.OfflineIndex = incoming.OfflineIndex;
        novel.Checked = incoming.Checked;
        if (id == null || refreshBook) novel.PublicationStatus = incoming.PublicationStatus;
        novel.Warning = incoming.Warning;
        var existing = novel.Chapters.ToDictionary(c => c.Url);
        var ordered = chapters.DistinctBy(c => c.SourcePath).ToList();
        if (ordered.Count != chapters.Count)
            novel.Warning += " Duplicate chapter addresses were combined.";

        // Short feeds roll older entries out. Retain their cache and relative reading positions.
        var listed = ordered.Select(c => c.SourcePath).ToHashSet();
        var missing = existing.Values.Where(c => !listed.Contains(c.Url)).ToList();
        foreach (var old in missing)
            ordered.Insert(Math.Min(old.Order - 1, ordered.Count), new Chapter { SourcePath = old.Url });
        if (missing.Count > 0)
            novel.Warning += $" {missing.Count} older entries were absent from this listing. Review before export.";

        Execute(db, """
            INSERT INTO novels VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(id) DO UPDATE SET details=excluded.details
            """, novel.Id, origin, JsonSerializer.Serialize(novel), novel.Cover);

        int order = 0;
        foreach (var chapter in ordered)
        {
            order++;
            if (existing.TryGetValue(chapter.SourcePath, out var previous))
            {
                Execute(db, "UPDATE chapters SET position=@p1,missing=@p2 WHERE id=@p0",
                    previous.Id, order, !listed.Contains(previous.Url));
                if (refreshChapters && listed.Contains(previous.Url))
                    Execute(db, "UPDATE chapters SET title=@p1,published=@p2 WHERE id=@p0",
                        previous.Id, chapter.Title, chapter.Published);
                if (!local || previous.Downloaded || !listed.Contains(previous.Url))
                    continue;
                chapter.Id = previous.Id;
            }
            else
            {
                Execute(db, """
                    INSERT INTO chapters(id,novel,url,title,volume,published,position,boundary,fresh)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8)
                    """, chapter.Id, novel.Id, chapter.SourcePath, chapter.Title, chapter.Volume, chapter.Published,
                    order, chapter.BreakBefore, id != null);
            }
            if (local) ImportBody(db, novel.Id, chapter);
        }
        transaction.Commit();
        return Read(db, novel.Id).Single();
    }

    private static void ImportBody(SqliteConnection db, string id, Chapter chapter)
    {
        try
        {
            StoreBody(db, id, chapter, false, CacheLocalImages(db, id, chapter));
        }
        catch (InvalidDataException ex)
        {
            Execute(db, "UPDATE chapters SET error=@p1 WHERE id=@p0", chapter.Id, ex.Message);
        }
    }

    private static string CacheLocalImages(SqliteConnection db, string id, Chapter chapter)
    {
        if (!chapter.HtmlBody.Contains("<img", StringComparison.OrdinalIgnoreCase))
            return "";
        bool skipped = false;
        foreach (string url in ChapterFormatter.ImageUrls(chapter))
        {
            if (HasImage(db, id, url))
                continue;
            string? folder = Path.GetDirectoryName(chapter.SourcePath);
            if (string.IsNullOrEmpty(folder) || url.Contains(':') || url.Contains('\\') || url.StartsWith('/') ||
                url.Split('/').Any(part => part.TrimEnd() is ".." or "." or "") ||
                Path.GetExtension(url).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".gif"))
            {
                skipped = true;
                continue;
            }
            try
            {
                string path = folder;
                foreach (var segment in url.Split('/'))
                {
                    path = Path.Combine(path, segment);
                    if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Linked image path.");
                }
                using var file = File.OpenRead(path);
                if (file.Length is <= 0 or > 8_000_000)
                    throw new IOException("Invalid image size.");
                var data = new byte[file.Length];
                file.ReadExactly(data);
                AddImage(db, id, url, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                skipped = true;
            }
        }
        return skipped ? "Some illustrations could not be imported." : "";
    }

    private static bool HasImage(SqliteConnection db, string id, string url) =>
        Scalar(db, "SELECT 1 FROM images WHERE novel=@p0 AND url=@p1", id, url) != null;

    private static void AddImage(SqliteConnection db, string id, string url, byte[] data) =>
        Execute(db, "INSERT OR IGNORE INTO images VALUES(@p0,@p1,@p2)", id, url, data);

    public void SaveChapter(string id, Chapter chapter)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        if (Execute(db, """
            UPDATE chapters SET title=@p2,volume=@p3,boundary=@p4
            WHERE novel=@p0 AND id=@p1 AND hash IS NOT NULL
            """, id, chapter.Id, chapter.Title, chapter.Volume, chapter.BreakBefore) != 1)
            throw new InvalidOperationException("Download this chapter before editing.");
        StoreBody(db, id, chapter, true, "");
        transaction.Commit();
    }

    private static void StoreBody(SqliteConnection db, string id, Chapter chapter, bool editing, string warning)
    {
        string text = ChapterFormatter.Preview(chapter, new()).Trim();
        if (text.Length == 0 && !ChapterFormatter.ImageUrls(chapter).Any())
            throw new InvalidDataException("The chapter contains no readable content.");

        int words = Regex.Count(text, @"\S+");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Length > 0 ? text : chapter.HtmlBody)));
        if (text.Length < 80)
            warning += " Very short chapter.";
        if (Scalar(db, "SELECT 1 FROM chapters WHERE novel=@p0 AND hash=@p1 AND id<>@p2 LIMIT 1",
            id, hash, chapter.Id) != null)
            warning += " Duplicate chapter content.";
        Execute(db, """
            UPDATE chapters SET hash=@p1, words=@p2, queued=0, error='', warning=@p3 WHERE id=@p0
            """, chapter.Id, hash, words, warning.Trim());
        Execute(db, editing
            ? "UPDATE bodies SET edited=@p1 WHERE chapter=@p0"
            : "INSERT INTO bodies(chapter,original) VALUES(@p0,@p1)", chapter.Id, chapter.HtmlBody);
    }
}
