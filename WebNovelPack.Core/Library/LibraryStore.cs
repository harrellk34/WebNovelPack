using System.Text.Json;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using WebNovelPack.Core.Exporting;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Core.Library;

public sealed partial class LibraryStore
{
    private readonly string path;

    public LibraryStore(string path)
    {
        this.path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
        using var db = Open();
        using var transaction = db.BeginTransaction();
        switch ((long)Scalar(db, "PRAGMA user_version")!)
        {
            case 0:
                Execute(db, """
                    CREATE TABLE novels (
                        id TEXT PRIMARY KEY, origin TEXT NOT NULL UNIQUE, details TEXT NOT NULL, cover BLOB
                    );
                    CREATE TABLE chapters (
                        id TEXT PRIMARY KEY, novel TEXT NOT NULL REFERENCES novels,
                        url TEXT NOT NULL, title TEXT NOT NULL, volume TEXT NOT NULL, published TEXT NOT NULL,
                        position INTEGER NOT NULL, boundary INTEGER NOT NULL DEFAULT 0,
                        fresh INTEGER NOT NULL, queued INTEGER NOT NULL DEFAULT 0,
                        exported INTEGER NOT NULL DEFAULT 0, missing INTEGER NOT NULL DEFAULT 0,
                        error TEXT NOT NULL DEFAULT '', warning TEXT NOT NULL DEFAULT '',
                        words INTEGER NOT NULL DEFAULT 0, hash TEXT, UNIQUE (novel,url)
                    );
                    CREATE INDEX reading_order ON chapters(novel,position);
                    CREATE INDEX content_hash ON chapters(novel,hash);
                    CREATE INDEX pending ON chapters(queued) WHERE queued=1;
                    CREATE TABLE bodies (chapter TEXT PRIMARY KEY REFERENCES chapters, original TEXT NOT NULL, edited TEXT);
                    CREATE TABLE images (novel TEXT REFERENCES novels, url TEXT, data BLOB NOT NULL, PRIMARY KEY(novel,url));
                    CREATE TABLE exports (novel TEXT REFERENCES novels, path TEXT NOT NULL, date TEXT NOT NULL, selection TEXT NOT NULL);
                    PRAGMA user_version=1;
                    """);
                break;
            case 1:
                break;
            default:
                throw new InvalidDataException("This library requires a different version of WebNovelPack.");
        }
        transaction.Commit();
    }

    private SqliteConnection Open() => Connect(path, SqliteOpenMode.ReadWriteCreate);

    private static SqliteConnection Connect(string file, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file,
            Mode = mode,
            Pooling = false,
            ForeignKeys = true
        }.ToString());
        db.Open();
        Execute(db, "PRAGMA trusted_schema=OFF");
        return db;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params object?[] args)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < args.Length; i++)
            command.Parameters.AddWithValue($"@p{i}", args[i] ?? DBNull.Value);
        return command;
    }

    private static int Execute(SqliteConnection db, string sql, params object?[] args)
    {
        using var command = Command(db, sql, args);
        return command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection db, string sql, params object?[] args)
    {
        using var command = Command(db, sql, args);
        return command.ExecuteScalar();
    }

    public List<Novel> All(bool removed = false)
    {
        using var db = Open();
        return Read(db, null).Where(n => n.RemovedAt.HasValue == removed).ToList();
    }

    public Novel Get(string id)
    {
        using var db = Open();
        return Read(db, id).Single();
    }

    private static List<Novel> Read(SqliteConnection db, string? id)
    {
        var novels = new Dictionary<string, Novel>();
        using (var query = Command(db, "SELECT id,details,cover FROM novels WHERE @p0 IS NULL OR id=@p0", id))
        using (var reader = query.ExecuteReader())
        {
            while (reader.Read())
            {
                var novel = JsonSerializer.Deserialize<Novel>(reader.GetString(1));
                if (novel?.Metadata == null || novel.Id != reader.GetString(0) || novel.Metadata.Title == null ||
                    novel.Metadata.Author == null || novel.Metadata.Description == null || novel.Metadata.SourceUrl == null ||
                    novel.Warning == null)
                    throw new InvalidDataException("Invalid library record. Restore a known good backup.");
                novel.Cover = reader[2] as byte[];
                if (novel.Cover is { } cover && !ValidCover(cover, decode: false))
                {
                    novel.Cover = null;
                    novel.Warning = (novel.Warning + " Invalid cover removed from view. Choose another image.").Trim();
                }
                novels.Add(novel.Id, novel);
            }
        }
        using (var query = Command(db, """
            SELECT novel,id,title,volume,published,url,error,warning,position,words,hash,queued,exported,fresh,boundary,missing
            FROM chapters WHERE @p0 IS NULL OR novel=@p0 ORDER BY novel,position
            """, id))
        using (var reader = query.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.IsDBNull(2) || reader.IsDBNull(3) || reader.IsDBNull(4) || reader.IsDBNull(5) ||
                    reader.IsDBNull(6) || reader.IsDBNull(7) || reader.GetInt32(8) < 1)
                    throw new InvalidDataException("Invalid chapter metadata. Restore a known good backup.");
                string warning = reader.GetString(7);
                if (reader.GetBoolean(15))
                    warning = ("Missing from latest listing. " + warning).Trim();
                novels[reader.GetString(0)].Chapters.Add(new ChapterInfo(reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), warning,
                    reader.GetInt32(8), reader.GetInt32(9), !reader.IsDBNull(10), reader.GetBoolean(11),
                    reader.GetBoolean(12), reader.GetBoolean(13), reader.GetBoolean(14), reader.GetBoolean(15)));
            }
        }
        using (var query = Command(db, """
            SELECT novel,path,date,json_array_length(selection) FROM exports
            WHERE @p0 IS NULL OR novel=@p0 ORDER BY rowid DESC
            """, id))
        using (var reader = query.ExecuteReader())
        {
            while (reader.Read())
                novels[reader.GetString(0)].History.Add(new ExportEntry(reader.GetString(1), reader.GetDateTimeOffset(2), reader.GetInt32(3)));
        }
        // 1.0 treated the Novel Phoenix genre and tag menus as chapters. Leave the original rows on disk.
        foreach (var novel in novels.Values)
        {
            if (!novel.Metadata.SourceUrl.StartsWith("https://novelphoenix.com/novel/", StringComparison.OrdinalIgnoreCase))
                continue;
            novel.Chapters.RemoveAll(c => !c.Downloaded && !c.Exported && !c.Queued && Sources.NovelSource.IsCategory(c.Url));
            if (novel.Chapters.Count == 0)
                novel.Warning = "No chapters discovered. Version 1.0 saved category links. Update from a permitted index or import saved pages.";
        }
        return novels.Values.ToList();
    }

    public void Save(Novel novel)
    {
        CheckCover(novel);
        using var db = Open();
        if (Execute(db, "UPDATE novels SET details=@p1,cover=@p2 WHERE id=@p0",
            novel.Id, JsonSerializer.Serialize(novel), novel.Cover) == 0)
            throw new InvalidOperationException("Novel no longer exists.");
    }

    private static void CheckCover(Novel novel)
    {
        if (novel.Cover is { } cover && !ValidCover(cover, decode: true))
            throw new InvalidDataException("Choose a readable cover up to 12 MiB and 32 megapixels.");
    }

    private static bool ValidCover(byte[] data, bool decode)
    {
        if (data.Length is 0 or > 12 * 1024 * 1024)
            return false;
        using var stream = new MemoryStream(data);
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
            (long)codec.Info.Width * codec.Info.Height > 32_000_000 ||
            codec.Info.Height > 10L * codec.Info.Width)
            return false;
        if (!decode)
            return true;
        using var bitmap = new SKBitmap(codec.Info.WithColorType(SKColorType.Rgba8888));
        return codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success;
    }

    public BookProject Project(string id, IEnumerable<string> chapterIds)
    {
        using var db = Open();
        var novel = Read(db, id).Single();
        var selection = chapterIds.ToHashSet();
        var project = new BookProject { Metadata = novel.Metadata, Cover = novel.Cover };
        using var body = Command(db, "SELECT coalesce(edited,original) FROM bodies WHERE chapter=@p0", "");
        foreach (var item in novel.Chapters.Where(c => selection.Contains(c.Id)))
        {
            body.Parameters[0].Value = item.Id;
            if (body.ExecuteScalar() is not string html || string.IsNullOrWhiteSpace(html))
                throw new InvalidOperationException($"Download or deselect “{item.Title}” before exporting.");
            project.Chapters.Add(new Chapter
            {
                Id = item.Id,
                Title = item.Title,
                Volume = item.Volume,
                Published = item.Published,
                SourcePath = item.Url,
                BreakBefore = item.BreakBefore,
                Order = item.Order,
                HtmlBody = html
            });
        }
        if (project.Chapters.Count != selection.Count)
            throw new InvalidOperationException("Selection changed. Select chapters again.");
        var urls = project.Chapters.Where(c => c.HtmlBody.Contains("<img", StringComparison.OrdinalIgnoreCase))
            .SelectMany(ChapterFormatter.ImageUrls).Distinct();
        using var image = Command(db, "SELECT data FROM images WHERE novel=@p0 AND url=@p1", id, "");
        foreach (string url in urls)
        {
            image.Parameters[1].Value = url;
            if (image.ExecuteScalar() is byte[] data)
                project.Images.Add(url, data);
        }
        return project;
    }

    public void RecordExport(string id, string path, IEnumerable<string> chapterIds)
    {
        var ids = chapterIds.Distinct().ToArray();
        using var db = Open();
        using var transaction = db.BeginTransaction();
        string selection = JsonSerializer.Serialize(ids);
        int count = Execute(db, """
            UPDATE chapters SET exported=1,fresh=0 WHERE novel=@p0
            AND id IN (SELECT value FROM json_each(@p1)) AND hash IS NOT NULL
            """, id, selection);
        if (count == 0 || count != ids.Length)
            throw new InvalidOperationException("Export selection includes missing chapters.");
        Execute(db, "INSERT INTO exports VALUES(@p0,@p1,@p2,@p3)", id, path, DateTimeOffset.UtcNow, selection);
        transaction.Commit();
    }

    public void Backup(string destination)
    {
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var db = Open())
            using (var copy = Connect(temp, SqliteOpenMode.ReadWriteCreate))
                db.BackupDatabase(copy);
            File.Move(temp, destination);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public void Restore(string source)
    {
        using var copy = Connect(source, SqliteOpenMode.ReadOnly);
        using var db = Open();
        if ((long)Scalar(copy, "PRAGMA user_version")! != 1 || Scalar(copy, "PRAGMA integrity_check") as string != "ok"
            || Scalar(copy, "PRAGMA foreign_key_check") != null || Schema(copy) != Schema(db))
            throw new InvalidDataException("Choose an intact WebNovelPack backup.");
        Read(copy, null);
        copy.BackupDatabase(db);
    }

    private static string? Schema(SqliteConnection db) =>
        Scalar(db, "SELECT group_concat(sql) FROM (SELECT sql FROM sqlite_master ORDER BY name)") as string;
}
