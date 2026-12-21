using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using SkiaSharp;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Core.Exporting;

public sealed class EpubExportService
{
    public EpubExportResult Export(BookProject project, string? outputFolder, string? outputFileName)
    {
        var validation = project.Metadata.Validate();
        if (validation.Metadata is not { } metadata)
            return EpubExportResult.Failure(EpubExportStatus.InvalidMetadata, validation.Message);

        var chapters = project.Chapters.OrderBy(c => c.Order).ToList();
        if (chapters.Count == 0)
            return EpubExportResult.Failure(EpubExportStatus.NoChapters, "There are no imported chapters.");

        var path = new EpubOutputPathBuilder().Build(outputFolder, outputFileName ?? metadata.Title);
        if (!path.IsValid)
            return EpubExportResult.Failure(EpubExportStatus.InvalidOutputPath, path.Message!);

        string destination = path.OutputPath!;
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, $".{Guid.NewGuid():N}.epub");
        try
        {
            if (chapters.Select(c => c.Id).Distinct().Count() != chapters.Count)
                throw new InvalidDataException("Selection contains duplicate chapter identifiers.");

            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                new Package(zip, project, metadata).Write(chapters);

            EpubValidator.Validate(temp, chapters.Count, Math.Min(200_000_000, project.MaxBytes));
            File.Move(temp, destination);
            return EpubExportResult.Success(destination, chapters.Count);
        }
        catch (Exception ex)
        {
            try { File.Delete(temp); }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                // Preserve the original export failure if the temporary file is still locked.
                System.Diagnostics.Trace.WriteLine(cleanupError);
            }
            return EpubExportResult.Failure(EpubExportStatus.ExportFailed, $"Export failed: {ex.Message}");
        }
    }

    private sealed class Package(ZipArchive zip, BookProject project, BookMetadata metadata)
    {
        private static readonly XNamespace Html = "http://www.w3.org/1999/xhtml";
        private static readonly XNamespace Epub = "http://www.idpf.org/2007/ops";
        private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
        private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
        private readonly XElement manifest = new(Opf + "manifest");
        private readonly XElement spine = new(Opf + "spine");
        private readonly Dictionary<string, string> images = [];

        public void Write(List<Chapter> chapters)
        {
            WriteText("mimetype", "application/epub+zip", CompressionLevel.NoCompression);
            WriteText("META-INF/container.xml", """
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="EPUB/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);
            Register("style.css", "text/css");
            WriteText("EPUB/style.css", project.Style.Css());
            WriteFrontMatter();
            WriteNavigation(chapters);

            var links = new Dictionary<string, string>();
            for (int i = 0; i < chapters.Count; i++)
                if (chapters[i].SourcePath.Length > 0)
                    links.TryAdd(chapters[i].SourcePath, $"chapter-{i + 1}.xhtml");

            for (int i = 0; i < chapters.Count; i++)
            {
                var chapter = chapters[i];
                var body = ChapterFormatter.Format(chapter, project.Style);
                if (string.IsNullOrWhiteSpace(body.Value) && !body.Descendants("img").Any())
                    throw new InvalidDataException($"No readable content in {ChapterFormatter.DisplayTitle(chapter)}. Check your cleaning preferences.");

                foreach (var image in body.Descendants("img"))
                {
                    string src = (string)image.Attribute("src")!;
                    if (!images.TryGetValue(src, out string? file))
                    {
                        if (!project.Images.TryGetValue(src, out var bytes))
                            throw new InvalidDataException($"Missing image in {ChapterFormatter.DisplayTitle(chapter)}. Cache the image or turn off illustrations.");
                        images[src] = file = WriteImage($"image-{images.Count + 1}", bytes);
                    }
                    image.SetAttributeValue("src", file);
                }
                foreach (var anchor in body.Descendants("a"))
                    if (anchor.Attribute("href") is { } href && links.TryGetValue(href.Value, out var target))
                        href.Value = target;

                WritePage($"chapter-{i + 1}", ChapterFormatter.DisplayTitle(chapter), new XElement("body",
                    new XElement("h1", ChapterFormatter.DisplayTitle(chapter)),
                    chapter.Published.Length > 0 ? new XElement("p", new XAttribute("class", "note"), chapter.Published) : null,
                    body.Nodes()));
            }
            WriteMetadata(chapters);
        }

        private void WriteFrontMatter()
        {
            if (project.Cover is { } cover)
            {
                string file = WriteImage("art", cover, "cover-image");
                WritePage("cover", metadata.Title, new XElement("body", new XAttribute("class", "cover"),
                    new XElement("img", new XAttribute("src", file), new XAttribute("alt", metadata.Title))));
            }
            var title = new XElement("body", new XElement("h1", metadata.Title),
                new XElement("p", new XAttribute("class", "center"), metadata.Author));
            if (metadata.Series.Length > 0)
                title.Add(new XElement("p", new XAttribute("class", "center"), metadata.Series));
            if (metadata.VolumeNumber > 0)
                title.Add(new XElement("p", new XAttribute("class", "center"), $"Volume {metadata.VolumeNumber}"));
            foreach (var paragraph in metadata.Description.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                title.Add(new XElement("p", paragraph.Trim()));
            if (metadata.SourceUrl.Length > 0)
                title.Add(new XElement("p", metadata.SourceUrl));
            WritePage("title", metadata.Title, title);
        }

        private void WriteNavigation(List<Chapter> chapters)
        {
            var toc = new XElement("ol");
            var list = toc;
            string volume = "";
            for (int i = 0; i < chapters.Count; i++)
            {
                var chapter = chapters[i];
                if (chapter.Volume != volume)
                {
                    volume = chapter.Volume;
                    list = toc;
                    if (volume.Length > 0)
                    {
                        list = new XElement("ol");
                        toc.Add(new XElement("li", new XElement("span", volume), list));
                    }
                }
                list.Add(new XElement("li", new XElement("a", new XAttribute("href", $"chapter-{i + 1}.xhtml"), ChapterFormatter.DisplayTitle(chapter))));
            }
            WritePage("nav", "Contents", new XElement("body", new XElement("nav", new XAttribute(Epub + "type", "toc"),
                new XElement("h1", "Contents"), toc)));
        }

        private void WriteMetadata(List<Chapter> chapters)
        {
            string key = string.Join('\n', chapters.Select(c => c.Id));
            string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            var info = new XElement(Opf + "metadata", new XAttribute(XNamespace.Xmlns + "dc", Dc),
                new XElement(Dc + "identifier", new XAttribute("id", "bookid"), metadata.Identifier ?? $"wnp-{digest}"),
                new XElement(Dc + "title", metadata.Title),
                new XElement(Dc + "creator", metadata.Author),
                new XElement(Dc + "language", metadata.Language),
                new XElement(Opf + "meta", new XAttribute("property", "dcterms:modified"),
                    DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)));
            if (metadata.Description.Length > 0)
                info.Add(new XElement(Dc + "description", metadata.Description));
            if (metadata.SourceUrl.Length > 0)
                info.Add(new XElement(Dc + "source", metadata.SourceUrl));
            if (metadata.Series.Length > 0)
            {
                info.Add(new XElement(Opf + "meta", new XAttribute("id", "series"),
                    new XAttribute("property", "belongs-to-collection"), metadata.Series));
                info.Add(new XElement(Opf + "meta", new XAttribute("refines", "#series"),
                    new XAttribute("property", "collection-type"), "series"));
                if (metadata.VolumeNumber > 0)
                    info.Add(new XElement(Opf + "meta", new XAttribute("refines", "#series"),
                        new XAttribute("property", "group-position"), metadata.VolumeNumber));
            }
            var package = new XElement(Opf + "package", new XAttribute("version", "3.0"),
                new XAttribute("unique-identifier", "bookid"), info, manifest, spine);
            WriteText("EPUB/content.opf", package.ToString());
        }

        private string WriteImage(string id, byte[] bytes, string? properties = null)
        {
            using var stream = new MemoryStream(bytes);
            using var codec = SKCodec.Create(stream);
            if (codec == null || (long)codec.Info.Width * codec.Info.Height > 32_000_000)
                throw new InvalidDataException($"Invalid or oversized image ({id}).");
            using var bitmap = new SKBitmap(codec.Info.WithColorType(SKColorType.Rgba8888));
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException($"Cannot decode image ({id}).");

            int edge = Math.Max(bitmap.Width, bitmap.Height);
            double scale = Math.Min(1, 2400d / edge);
            using var resized = scale < 1 ? bitmap.Resize(new SKSizeI(Math.Max(1, (int)(bitmap.Width * scale)),
                Math.Max(1, (int)(bitmap.Height * scale))), new SKSamplingOptions(SKFilterMode.Linear)) : null;
            bool jpeg = bitmap.AlphaType == SKAlphaType.Opaque || codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
            string file = id + (jpeg ? ".jpg" : ".png");
            Register(file, jpeg ? "image/jpeg" : "image/png", properties);
            using var output = zip.CreateEntry($"EPUB/{file}", CompressionLevel.NoCompression).Open();
            using var encoded = (resized ?? bitmap).Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 88);
            encoded.SaveTo(output);
            return file;
        }

        private void WritePage(string id, string title, XElement body)
        {
            Register($"{id}.xhtml", "application/xhtml+xml", id == "nav" ? "nav" : null);
            spine.Add(new XElement(Opf + "itemref", new XAttribute("idref", id)));
            foreach (var node in body.DescendantsAndSelf())
                node.Name = Html + node.Name.LocalName;
            var root = new XElement(Html + "html", new XAttribute(XNamespace.Xmlns + "epub", Epub),
                new XAttribute("lang", metadata.Language), new XAttribute(XNamespace.Xml + "lang", metadata.Language),
                new XElement(Html + "head", new XElement(Html + "title", title),
                    new XElement(Html + "link", new XAttribute("rel", "stylesheet"), new XAttribute("href", "style.css"))),
                body);
            WriteText($"EPUB/{id}.xhtml", root.ToString(SaveOptions.DisableFormatting));
        }

        private void Register(string file, string type, string? properties = null)
        {
            manifest.Add(new XElement(Opf + "item", new XAttribute("id", Path.GetFileNameWithoutExtension(file)),
                new XAttribute("href", file), new XAttribute("media-type", type),
                properties == null ? null : new XAttribute("properties", properties)));
        }

        private void WriteText(string path, string content, CompressionLevel level = CompressionLevel.Fastest)
        {
            using var writer = new StreamWriter(zip.CreateEntry(path, level).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }
}
