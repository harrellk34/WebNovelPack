using WebNovelPack.Core.Exporting;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Core.Library;

public sealed record ChapterRepair(string Id, string Title, string Url, string Original, string Extracted);

public sealed partial class LibraryStore
{
    public List<ChapterRepair> PreviewRepairs(string novel, IProgress<int> progress, CancellationToken token)
    {
        using var db = Open();
        using var query = Command(db, """
            SELECT id,title,url,original FROM chapters JOIN bodies ON chapter=id
            WHERE novel=@p0 AND edited IS NULL ORDER BY position
            """, novel);
        using var reader = query.ExecuteReader();
        var changes = new List<ChapterRepair>();
        int count = 0;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            string original = reader.GetString(3);
            string extracted = ChapterFormatter.Extract(original);
            if (original != extracted && !string.IsNullOrWhiteSpace(extracted))
                changes.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), original, extracted));
            progress.Report(++count);
        }
        return changes;
    }

    public string ApplyRepairs(string novel, IReadOnlyList<ChapterRepair> changes, IProgress<int> progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string backup = Path.ChangeExtension(path, $"before-cleaning-{Guid.NewGuid():N}.db");
        Backup(backup);
        using var db = Open();
        using var transaction = db.BeginTransaction();
        int count = 0;
        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            if (Scalar(db, """
                SELECT 1 FROM bodies JOIN chapters ON chapter=id WHERE novel=@p0 AND id=@p1
                AND edited IS NULL AND original=@p2 AND title=@p3 AND url=@p4
                """, novel, change.Id, change.Original, change.Title, change.Url) == null)
                throw new InvalidOperationException("Library changed. Preview again before applying.");
            var chapter = new Chapter
            {
                Id = change.Id,
                Title = change.Title,
                SourcePath = change.Url,
                HtmlBody = change.Extracted
            };
            StoreBody(db, novel, chapter, true, "");
            progress.Report(++count);
        }
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return backup;
    }
}
