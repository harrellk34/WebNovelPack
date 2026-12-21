using System.Text.Json;
using WebNovelPack.Core.Exporting;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Core.Library;

public sealed class ExportOptions
{
    public BookStyle Style { get; set; } = new();
    public int Preset { get; set; } = 5;
    public int Mode { get; set; }
    public int Limit { get; set; } = 100;
    public int Number { get; set; } = 1;
    public string Template { get; set; } = "{title} - Volume {volume} - Chapters {first}-{last}";
}

public sealed partial class LibraryStore
{
    public List<string> ExportBooks(Novel novel, BookProject project, ExportOptions options, string folder)
    {
        var validation = project.Metadata.Validate();
        if (!validation.IsValid) throw new ArgumentException(validation.Message);
        if (project.Chapters.Count == 0) throw new ArgumentException("Select at least one chapter.");
        project.Style = options.Style;
        var volumes = VolumePlanner.Split(project, options.Mode, options.Limit);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new List<string>();
        for (int i = 0; i < volumes.Count; i++)
        {
            var name = VolumePlanner.FileName(options.Template, project.Metadata.Title, options.Number + i, volumes[i]);
            var result = new EpubOutputPathBuilder().Build(folder, name);
            if (!result.IsValid) throw new IOException(result.Message);
            if (!names.Add(result.FileName!)) throw new IOException("Include {volume} in the template to distinguish files.");
            paths.Add(result.OutputPath!);
        }
        novel.Metadata = project.Metadata;
        for (int i = 0; i < volumes.Count; i++)
        {
            var metadata = project.Metadata.Validate().Metadata!;
            metadata.VolumeNumber = options.Number;
            if (volumes.Count > 1 || metadata.VolumeNumber > 1)
            {
                metadata.Title += $" — Volume {metadata.VolumeNumber:D2}";
                if (metadata.Identifier != null) metadata.Identifier += "-" + metadata.VolumeNumber;
            }
            var volume = new BookProject
            {
                Metadata = metadata,
                Chapters = volumes[i],
                Cover = project.Cover,
                Images = project.Images,
                Style = project.Style
            };
            if (options.Mode == 5) volume.MaxBytes = options.Limit * 1_000_000L;
            var result = new EpubExportService().Export(volume, folder, Path.GetFileName(paths[i]));
            if (!result.IsSuccess) throw new IOException($"{i} of {volumes.Count} written. {result.Message}");
            RecordExport(novel.Id, paths[i], volumes[i].Select(c => c.Id));
            options.Number++;
            novel.Settings = JsonSerializer.Serialize(options);
            Save(novel);
        }
        return paths;
    }
}
