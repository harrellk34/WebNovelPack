using System.Net;
using HtmlAgilityPack;

namespace WebNovelPack.Core.Importing;

internal static class HtmlChapterExtractor
{
    private const string ContentCleanupXPath = "//script|//style|//nav|//footer|//header";
    private const string ExtraCleanupXPath = "//form|//button|//noscript";

    public static HtmlExtractionResult Extract(string html, out HtmlDocument sanitizedDocument)
    {
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 128 };
        document.LoadHtml(html);

        if (document.DocumentNode.SelectSingleNode("//*[@id='challenge-form' or @id='cf-challenge-running']") != null)
            throw new InvalidDataException("This saved page is a verification screen.");
        int removedNodeCount = RemoveReadingChromeAndUnsafeHtml(document);
        sanitizedDocument = document;

        string cleaned = ExtractSavedChapter(document.DocumentNode)
            ?? FindBestContentNode(document)?.InnerHtml ?? document.DocumentNode.InnerHtml;

        var normalized = NormalizeFragment(cleaned);
        removedNodeCount += normalized.RemovedNodeCount;

        return new HtmlExtractionResult(normalized.Html, removedNodeCount);
    }

    private static string? ExtractSavedChapter(HtmlNode root)
    {
        var chapter = root.Descendants().FirstOrDefault(n => n.HasClass("chapter-content") || n.Id == "chp_raw");
        if (chapter == null)
        {
            if (root.Descendants().Any(n => n.HasClass("fiction-info") || n.HasClass("fic_title")
                || n.Id == "chapter-table" || n.Id == "chapter-list"))
                throw new InvalidDataException("This looks like a novel overview. Import the individual chapter files.");
            return null;
        }

        if (string.IsNullOrWhiteSpace(chapter.InnerText) && !chapter.Descendants("img").Any())
            throw new InvalidDataException("No story text found in the saved chapter.");

        // Royal Road puts notes beside the story. Keep their position and mark them for the export toggle.
        var parts = new List<HtmlNode>();
        foreach (var node in root.Descendants())
        {
            if (node == chapter)
                parts.Add(chapter);
            else if (IsNote(node) && !node.Ancestors().Any(IsNote))
            {
                if (node.Ancestors().Contains(chapter) && !node.HasClass("author-note"))
                    node.AddClass("author-note");
                else if (!chapter.Ancestors().Contains(node) && !node.Ancestors().Contains(chapter))
                    parts.Add(node);
            }
        }
        return string.Join(Environment.NewLine, parts.Select(n =>
            n == chapter ? n.InnerHtml : $"<aside class=\"author-note\">{n.InnerHtml}</aside>"));

        static bool IsNote(HtmlNode node) => node.HasClass("author-note-portlet") || node.HasClass("author-note")
            || node.HasClass("wi_authornotes") || node.HasClass("wi_authornotes_body");
    }

    private static int RemoveNodes(HtmlDocument document, string xpath)
    {
        var nodes = document.DocumentNode.SelectNodes(xpath);

        if (nodes is null)
        {
            return 0;
        }

        int count = nodes.Count;

        foreach (var node in nodes.ToList())
        {
            node.Remove();
        }

        return count;
    }

    private static HtmlNode? FindBestContentNode(HtmlDocument document)
    {
        var candidates = document.DocumentNode
            .SelectNodes("//article|//main|//section|//div|//body");

        return candidates?.MaxBy(ScoreNode);
    }

    private static int ScoreNode(HtmlNode node)
    {
        int paragraphCount = node.SelectNodes(".//p")?.Count ?? 0;
        int headingCount = node.SelectNodes(".//h1|.//h2|.//h3")?.Count ?? 0;
        int linkCount = node.SelectNodes(".//a")?.Count ?? 0;
        int textLength = NormalizeWhitespace(node.InnerText).Length;

        return textLength + (paragraphCount * 100) + (headingCount * 50) - (linkCount * 25);
    }

    public static HtmlExtractionResult NormalizeFragment(string html)
    {
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 128 };
        document.LoadHtml(html);

        int removedNodeCount = RemoveReadingChromeAndUnsafeHtml(document);

        return new HtmlExtractionResult(document.DocumentNode.InnerHtml.Trim(), removedNodeCount);
    }

    private static string NormalizeWhitespace(string value)
    {
        return string.Join(" ", value.Split(default(string[]), StringSplitOptions.RemoveEmptyEntries));
    }

    public static int GetReadableTextLength(string rawText, string extension)
    {
        if (extension is ".html" or ".htm")
        {
            var document = new HtmlDocument { OptionMaxNestedChildNodes = 128 };
            document.LoadHtml(rawText);

            RemoveReadingChromeAndUnsafeHtml(document);

            return NormalizeWhitespace(WebUtility.HtmlDecode(document.DocumentNode.InnerText)).Length;
        }

        return NormalizeWhitespace(rawText).Length;
    }

    private static int RemoveReadingChromeAndUnsafeHtml(HtmlDocument document)
    {
        int removedNodeCount = RemoveNodes(document, ContentCleanupXPath);
        var sanitization = HtmlChapterSanitizer.Sanitize(document);
        RemoveNodes(document, ExtraCleanupXPath);

        return removedNodeCount + sanitization.TotalRemoved;
    }

    public sealed record HtmlExtractionResult(string Html, int RemovedNodeCount);
}
