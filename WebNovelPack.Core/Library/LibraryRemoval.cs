namespace WebNovelPack.Core.Library;

public sealed partial class LibraryStore
{
    public void Remove(IEnumerable<string> ids, bool permanent = false)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        foreach (var id in ids.Distinct())
        {
            if (permanent)
            {
                Execute(db, "DELETE FROM bodies WHERE chapter IN (SELECT id FROM chapters WHERE novel=@p0)", id);
                Execute(db, "DELETE FROM exports WHERE novel=@p0", id);
                Execute(db, "DELETE FROM images WHERE novel=@p0", id);
                Execute(db, "DELETE FROM chapters WHERE novel=@p0", id);
                Execute(db, "DELETE FROM novels WHERE id=@p0", id);
            }
            else
            {
                Execute(db, "UPDATE chapters SET queued=0 WHERE novel=@p0", id);
                Execute(db, "UPDATE novels SET details=json_set(details,'$.RemovedAt',@p1) WHERE id=@p0",
                    id, DateTimeOffset.UtcNow.ToString("O"));
            }
        }
        transaction.Commit();
    }

    public void RestoreNovel(string id)
    {
        using var db = Open();
        Execute(db, "UPDATE novels SET details=json_remove(details,'$.RemovedAt') WHERE id=@p0", id);
    }
}
