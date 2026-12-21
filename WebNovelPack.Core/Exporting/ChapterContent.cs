using System.Text.RegularExpressions;
using System.Xml.Linq;
using HtmlAgilityPack;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Core.Exporting;

public static partial class ChapterFormatter
{
    private static HtmlNode Story(HtmlNode root) =>
        root.SelectSingleNode("//*[@data-reader-chapter-container]//div[@id='content' and @data-chapter-id]") ?? root;

    internal static string Extract(string html)
    {
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 160 };
        document.LoadHtml(html);
        var story = Story(document.DocumentNode);
        return story == document.DocumentNode ? html : story.InnerHtml;
    }

    private static bool SameHeading(string value, string title)
    {
        if (value.Trim().Equals(title.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        var a = ChapterHeading().Match(value.Trim());
        var b = ChapterHeading().Match(title.Trim());
        return a.Success && b.Success && Key(a.Groups[1].Value) is { Length: > 0 } key &&
               key.Equals(Key(b.Groups[1].Value), StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^Chapter\s+\d+\s*[:—-]\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterHeading();

    private static string Key(string text) => new(text.Where(char.IsLetterOrDigit).ToArray());

    public static string DisplayTitle(Chapter chapter)
    {
        string title = DisplayTitle(chapter.Title);
        // Some indexes append the entire first sentence directly after a numbered subtitle.
        if (!Regex.IsMatch(title, @"\(\d+\)\p{L}")) return title;
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 160 };
        document.LoadHtml(chapter.HtmlBody);
        var opening = Story(document.DocumentNode).Elements("p").Take(2).ToArray();
        if (opening.Length != 2) return title;
        var embedded = ChapterHeading().Match(System.Net.WebUtility.HtmlDecode(opening[0].InnerText).Trim());
        var indexed = ChapterHeading().Match(title);
        string sentence = Key(System.Net.WebUtility.HtmlDecode(opening[1].InnerText));
        if (embedded.Success && indexed.Success && sentence.Length >= 12 &&
            Key(indexed.Groups[1].Value) == Key(embedded.Groups[1].Value) + sentence)
            return title[..indexed.Groups[1].Index] + embedded.Groups[1].Value;
        return title;
    }

    private static string DisplayTitle(string title)
    {
        var outer = ChapterHeading().Match(title);
        var inner = ChapterHeading().Match(outer.Groups[1].Value);
        return inner.Success ? title[..outer.Groups[1].Index] + inner.Groups[1].Value : title;
    }

    [GeneratedRegex(@"^(?:Discord:\s*https://(?:dsc\.gg|discord\.gg)/\S+|Link to donations in the discord!|Join the Discord for chapter updates(?: donations| and other stuff| and (?:any )?important news)!|Support:\s*https://(?:www\.)?buymeacoffee\.com/\S+|\[Read at\s+https://wetriedtls\.site/\s*\]|(?:Ko-Fi:\s*)?https://ko-fi\.com/\S+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Promotion();

    private static void NormalizeBlocks(XElement body, string title)
    {
        // Keep adjacent inline nodes together, including bare dialogue between paragraphs.
        foreach (var container in body.DescendantsAndSelf().Where(e =>
                     e.Name.LocalName is "div" or "section" or "blockquote" or "aside").ToList())
        {
            XElement? paragraph = null;
            foreach (var node in container.Nodes().ToList())
            {
                if (node is XElement item && item.Name.LocalName is not
                    ("span" or "a" or "strong" or "b" or "em" or "i" or "u" or "s" or "small" or
                     "sup" or "sub" or "ruby" or "code" or "br" or "img"))
                {
                    paragraph = null;
                    continue;
                }
                if (paragraph == null)
                {
                    if (node is XText text && string.IsNullOrWhiteSpace(text.Value)) continue;
                    paragraph = new XElement("p");
                    node.AddBeforeSelf(paragraph);
                }
                node.Remove();
                paragraph.Add(node);
            }
        }

        var start = body;
        while (start.Elements().FirstOrDefault() is { } wrapper &&
               wrapper.Name.LocalName is "div" or "section" && wrapper.Attribute("class") == null)
            start = wrapper;
        foreach (var first in start.Elements().Take(4).ToList())
        {
            if (first.Attribute("class") != null || first.Name.LocalName is not ("h2" or "h3" or "p") ||
                first.Descendants("img").Any()) break;
            if ((first == start.Elements().First() || ChapterHeading().IsMatch(first.Value.Trim())) &&
                SameHeading(DisplayTitle(first.Value.Trim()), title) && body.Value.Trim() != first.Value.Trim())
                first.Remove();
        }
    }

    public static Dictionary<int, string> QualityReport(BookProject book)
    {
        var issues = new Dictionary<int, string>();
        var seen = new Dictionary<string, int>();
        for (int i = 0; i < book.Chapters.Count; i++)
        {
            var chapter = book.Chapters[i];
            var body = Format(chapter, book.Style);
            string text = PlainText(body);
            var warnings = new List<string>();
            var paragraphs = body.Descendants("p").ToList();
            if (text.Length == 0 && !body.Descendants("img").Any()) warnings.Add("Empty chapter");
            else if (text.Length < 80) warnings.Add("Very short chapter");
            if (paragraphs.Count == 1) warnings.Add("One paragraph");
            if (paragraphs.Any(p => p.Value.Length > 2000)) warnings.Add("Long paragraph");
            if (text.Length > 500 && (paragraphs.Count < 2 || Regex.IsMatch(text, @"[a-z]{3}[.!?][A-Z][a-z]{2}")))
                warnings.Add("Check paragraph boundaries");
            if (paragraphs.Any(p => p.Value.Trim() is "Next Chapter" or "Previous Chapter") ||
                Regex.IsMatch(text, @"Restore scroll position|Reading Options|\[\s*\.\.\.\s*words\s*\]", RegexOptions.IgnoreCase))
                warnings.Add("Possible website controls");
            if (body.Descendants().Any(e => e.Name.LocalName is "p" or "h2" or "h3" &&
                    (SameHeading(e.Value, chapter.Title) || ChapterHeading().IsMatch(e.Value.Trim()))))
                warnings.Add("Check chapter heading");
            if (Regex.IsMatch(text, @"</?(?:p|div|br|span|script|html|iframe)\b[^>]*>", RegexOptions.IgnoreCase))
                warnings.Add("HTML in text");
            if (text.Length > 0 && !seen.TryAdd(text, i))
                warnings.Add($"Same text as {book.Chapters[seen[text]].Title}");
            if (warnings.Count > 0) issues[i] = string.Join(" · ", warnings);
        }
        return issues;
    }
}
