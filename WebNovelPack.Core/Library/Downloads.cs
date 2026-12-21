using Microsoft.Data.Sqlite;
using WebNovelPack.Core.Exporting;
using WebNovelPack.Core.Models;
using WebNovelPack.Core.Sources;

namespace WebNovelPack.Core.Library;

public sealed partial class LibraryStore
{
    private readonly SemaphoreSlim worker = new(1);

    public void Queue(string id, IEnumerable<string> chapterIds)
    {
        using var db = Open();
        Execute(db, """
            UPDATE chapters SET queued=1,error=''
            WHERE novel=@p0 AND hash IS NULL AND url LIKE 'https://%'
            AND EXISTS (SELECT 1 FROM novels WHERE id=@p0 AND json_extract(details,'$.RemovedAt') IS NULL
                AND coalesce(json_extract(details,'$.OfflineIndex'),0)=0)
            AND id IN (SELECT value FROM json_each(@p1))
            """, id, System.Text.Json.JsonSerializer.Serialize(chapterIds));
    }

    public void Cancel(string id)
    {
        using var db = Open();
        Execute(db, "UPDATE chapters SET queued=0 WHERE novel=@p0", id);
    }

    public async Task RunAsync(NovelSource source, CancellationToken token)
    {
        await worker.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var db = Open();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                using var query = Command(db, """
                    SELECT novel,id,url FROM chapters WHERE queued=1 AND hash IS NULL ORDER BY rowid LIMIT 1
                    """);
                var chapter = new Chapter();
                string id;
                using (var reader = query.ExecuteReader())
                {
                    if (!reader.Read())
                        return;
                    id = reader.GetString(0);
                    chapter.Id = reader.GetString(1);
                    chapter.SourcePath = reader.GetString(2);
                }

                try
                {
                    chapter.HtmlBody = await source.DownloadAsync(chapter.SourcePath, token).ConfigureAwait(false);
                    string warning = await DownloadImages(db, id, chapter, source, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    using var transaction = db.BeginTransaction();
                    if (Scalar(db, "SELECT 1 FROM chapters WHERE id=@p0 AND queued=1", chapter.Id) != null)
                        StoreBody(db, id, chapter, false, warning);
                    transaction.Commit();
                }
                catch (Exception ex) when (ex is not SqliteException && !token.IsCancellationRequested)
                {
                    Execute(db, "UPDATE chapters SET queued=0,error=@p1 WHERE id=@p0 AND queued=1",
                        chapter.Id, ex.Message);
                }
            }
        }
        finally
        {
            worker.Release();
        }
    }

    private static async Task<string> DownloadImages(SqliteConnection db, string id, Chapter chapter,
        NovelSource source, CancellationToken token)
    {
        string warning = "";
        int count = 0;
        foreach (var url in ChapterFormatter.ImageUrls(chapter))
        {
            if (HasImage(db, id, url))
                continue;
            if (++count > 40)
                return "Illustration limit reached. Review this chapter.";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var imageUrl) ||
                imageUrl.IdnHost != new Uri(chapter.SourcePath).IdnHost)
            {
                warning = "External illustration omitted.";
                continue;
            }
            if (Scalar(db, "SELECT 1 FROM chapters WHERE id=@p0 AND queued=1", chapter.Id) == null)
                break;
            try
            {
                var image = await source.ImageAsync(url, token).ConfigureAwait(false);
                AddImage(db, id, url, image);
            }
            catch (Exception ex) when (ex is not SqliteException && !token.IsCancellationRequested)
            {
                warning = "Missing illustration. " + ex.Message;
            }
        }
        return warning;
    }
}
