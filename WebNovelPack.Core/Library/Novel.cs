using System.Text.Json.Serialization;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Core.Library;

public sealed class Novel
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public BookMetadata Metadata { get; set; } = new();
    public string Status { get; set; } = "Plan to Read";
    public string Tags { get; set; } = "";
    public string Collection { get; set; } = "";
    public string Source { get; set; } = "Local";
    public string PublicationStatus { get; set; } = "";
    public string Warning { get; set; } = "";
    public string Settings { get; set; } = "";
    public DateTimeOffset? RemovedAt { get; set; }
    public string DiscoveryDetails { get; set; } = "";
    public string Translator { get; set; } = "";
    public bool OfflineIndex { get; set; }
    public bool Favorite { get; set; }
    public int Read { get; set; }
    public DateTimeOffset Checked { get; set; }

    [JsonIgnore] public byte[]? Cover { get; set; }
    [JsonIgnore] public List<ChapterInfo> Chapters { get; } = [];
    [JsonIgnore] public List<ExportEntry> History { get; } = [];
}

public sealed record ChapterInfo(string Id, string Title, string Volume, string Published, string Url,
    string Error, string Warning, int Order, int Words, bool Downloaded, bool Queued, bool Exported,
    bool IsNew, bool BreakBefore, bool Missing = false);

public sealed record ExportEntry(string Path, DateTimeOffset Date, int Count);
