using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HtmlAgilityPack;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Core.Exporting;

public static partial class ChapterFormatter
{
    private static readonly HashSet<string> Allowed = new(
        "p div span strong b i em u s sub sup small code pre br blockquote aside section h2 h3 h4 h5 h6 a img ul ol li dl dt dd table caption thead tbody tfoot tr td th figure figcaption ruby rt rp".Split());

    private static readonly HashSet<string> Excluded = new(
        "script style svg math iframe object embed template noscript link head nav header footer form button input select textarea audio video canvas".Split());

    public static string Xhtml(Chapter chapter, BookStyle style) =>
        string.Concat(Format(chapter, style).Nodes().Select(node => node.ToString(SaveOptions.DisableFormatting)));

    public static string Preview(Chapter chapter, BookStyle style) => PlainText(Format(chapter, style));

    private static string PlainText(XElement body)
    {
        body = new XElement(body);
        foreach (var element in body.Descendants().Where(e => e.Name.LocalName is "p" or "div" or "br" or "tr" or "li" or "h2" or "h3" or "pre" or "td" or "th").ToList())
            element.AddAfterSelf("\n");
        return body.Value.Trim();
    }

    public static IEnumerable<string> ImageUrls(Chapter chapter) =>
        Format(chapter, new()).Descendants("img").Select(e => (string)e.Attribute("src")!).Distinct();

    public static XElement Format(Chapter chapter, BookStyle style)
    {
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 160 };
        document.LoadHtml(chapter.HtmlBody);
        var body = new XElement("div");
        var ids = new HashSet<string>();
        foreach (var child in Story(document.DocumentNode).ChildNodes)
            Append(child, body, style, chapter.SourcePath, ids, false);

        NormalizeBlocks(body, DisplayTitle(chapter));

        if (style.StackTables)
            foreach (var table in body.Descendants("table").Reverse().ToList())
                Stack(table);
        return body;
    }

    private static void Append(HtmlNode node, XElement parent, BookStyle style, string source,
        HashSet<string> ids, bool preformatted)
    {
        if (node is HtmlTextNode text)
        {
            string value = WebUtility.HtmlDecode(text.Text);
            parent.Add(preformatted ? value : Space().Replace(value, " "));
            return;
        }
        if (node.NodeType != HtmlNodeType.Element || Excluded.Contains(node.Name) ||
            node.Attributes.Contains("hidden") || node.GetAttributeValue("aria-hidden", "") == "true")
            return;

        var classes = node.GetClasses().ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool note = classes.Overlaps(["author-note", "authors-note", "author-notes", "authornote"]);
        if (node.Attributes.Contains("data-chapter-ad") || node.Attributes.Contains("data-chapter-nav") ||
            node.Id == "restore-scroll-btn" || node.Id.StartsWith("bg-ssp-pre-", StringComparison.Ordinal) ||
            (style.RemovePromotions && node.Name.StartsWith("az") && node.InnerText.TrimStart().StartsWith("Newest update provided by ")) ||
            classes.Overlaps(["chapternav", "nf-ads", "reader-controls", "report-container", "ad", "ads", "advertisement", "navigation", "comments", "social-share",
                "voting", "related-posts", "recommendations", "share-buttons", "tracker"]) ||
            (!style.KeepNotes && note) ||
            (!style.KeepAnnouncements && classes.Overlaps(["announcement", "chapter-announcement"])) ||
            (style.RemovePromotions && classes.Overlaps(["promo", "promotion", "subscribe", "subscription-prompt"])))
            return;

        if (style.RemovePromotions && node.Name == "p" && node.ChildNodes.Count == 1 &&
            node.FirstChild is HtmlTextNode promo && Promotion().IsMatch(WebUtility.HtmlDecode(promo.Text).Trim()))
            return;

        if (node.Name == "hr" || (node.Name == "p" && node.ChildNodes.Count == 1 && Scene().IsMatch(node.InnerText.Trim())))
        {
            parent.Add(new XElement("p", new XAttribute("class", "scene"), style.SceneBreak));
            return;
        }

        string tag = node.Name == "h1" ? "h2" : node.Name;
        if (!Allowed.Contains(tag))
            tag = node.ChildNodes.Any(c => c.Name is "div" or "p" or "table") ||
                tag is "body" or "article" or "main" or "html" ? "div" : "span";
        var element = new XElement(tag);

        string id = Attribute(node, "id");
        if (id.Length > 0 && !id.Any(char.IsWhiteSpace) && ids.Add(id))
            element.SetAttributeValue("id", id);

        if (tag == "img")
        {
            if (!style.KeepImages || node.GetAttributeValue("width", "") == "1" || node.GetAttributeValue("height", "") == "1")
                return;
            string url = Resolve(source, Attribute(node, "src"));
            if (url.Length == 0)
                return;
            element.SetAttributeValue("src", url);
            element.SetAttributeValue("alt", Attribute(node, "alt"));
        }
        if (tag == "a")
        {
            string href = Attribute(node, "href");
            if (href.StartsWith('#') && href.Length > 1)
                element.SetAttributeValue("href", href);
            else if (Resolve(source, href) is { Length: > 0 } resolved && Uri.TryCreate(resolved, UriKind.Absolute, out var uri) &&
                     uri.Scheme is "http" or "https")
                element.SetAttributeValue("href", resolved);
        }
        if (tag is "td" or "th")
            foreach (string attribute in new[] { "colspan", "rowspan" })
                if (int.TryParse(Attribute(node, attribute), out int span) && span is > 1 and <= 100)
                    element.SetAttributeValue(attribute, span);

        string alignment = Attribute(node, "align").ToLowerInvariant();
        if (Alignment().Match(Attribute(node, "style")) is { Success: true } match)
            alignment = match.Groups[1].Value.ToLowerInvariant();

        if (classes.Overlaps(["system", "system-message", "system-box", "status-screen", "skill", "character-sheet"]))
            element.SetAttributeValue("class", "system");
        else if (note)
            element.SetAttributeValue("class", "note");
        else if (alignment is "right" or "center")
            element.SetAttributeValue("class", alignment);

        if (tag is not ("br" or "img"))
            foreach (var child in node.ChildNodes)
                Append(child, element, style, source, ids, preformatted || tag == "pre");

        if (tag == "p" && string.IsNullOrWhiteSpace(element.Value) && !element.HasElements)
            return;
        parent.Add(element);
    }

    private static string Attribute(HtmlNode node, string name) =>
        WebUtility.HtmlDecode(node.GetAttributeValue(name, "")).Trim();

    private static string Resolve(string source, string value)
    {
        if (value.Length == 0 || value.Any(char.IsControl))
            return "";
        if (Uri.TryCreate(source, UriKind.Absolute, out var origin) && origin.Scheme is "https" or "http" &&
            Uri.TryCreate(origin, value, out var target) && target.Scheme is "https" or "http")
            return target.AbsoluteUri;
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute))
            return absolute.Scheme is "https" or "http" ? absolute.AbsoluteUri : "";
        return !value.Contains(':') && !value.Contains('\\') && !value.StartsWith('/') &&
               !value.Split('/').Contains("..") ? value : "";
    }

    private static void Stack(XElement table)
    {
        var rows = table.Descendants("tr").ToList();
        if (rows.Count == 0 || table.Descendants().Any(e => e.Attribute("rowspan") != null || e.Attribute("colspan") != null))
            return;
        var result = new XElement("div", table.Attributes(), table.Elements("caption").Select(e => new XElement("strong", e.Nodes())));
        var labels = rows[0].Elements("th").Select(e => e.Value).ToArray();
        bool header = labels.Length > 0 && !rows[0].Elements("td").Any() && rows.Count > 1;
        foreach (var row in rows.Skip(header ? 1 : 0))
        {
            var group = new XElement("div", new XAttribute("class", "row"));
            int column = 0;
            foreach (var cell in row.Elements())
            {
                var field = new XElement("div");
                if (header && column < labels.Length)
                    field.Add(new XElement("strong", labels[column] + ": "));
                field.Add(cell.Nodes());
                group.Add(field);
                column++;
            }
            result.Add(group);
        }
        table.ReplaceWith(result);
    }

    [GeneratedRegex(@"[ \r\n\t]+")]
    private static partial Regex Space();

    [GeneratedRegex(@"^(?:\*\s*\*\s*\*|---+|◆◆◆)$")]
    private static partial Regex Scene();

    [GeneratedRegex(@"text-align\s*:\s*(center|right)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Alignment();
}
