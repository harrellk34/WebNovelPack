using WebNovelPack.Core.Exporting;

namespace WebNovelPack.Core.Models;

public sealed class BookProject
{
    public BookMetadata Metadata { get; set; } = new();
    public List<Chapter> Chapters { get; set; } = [];
    public byte[]? Cover { get; set; }
    public Dictionary<string, byte[]> Images { get; set; } = [];
    public BookStyle Style { get; set; } = new();
    public long MaxBytes { get; set; } = 200_000_000;

    public BookMetadataValidationResult UpdateMetadata(BookMetadata metadata)
    {
        var result = metadata.Validate();

        if (result.IsValid && result.Metadata is not null)
        {
            Metadata = result.Metadata;
        }

        return result;
    }
}
