using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace WebNovelPack.Core.Sources;

public sealed partial class NovelSource
{
    public static ChapterLink? RepairSavedTitle(string address, string title)
    {
        // The address disambiguates titles starting with a digit, such as "Ch. 72nd Cycle".
        var number = ChapterPath().Match(address).Groups[1].Value;
        var prefix = "Ch. " + number;
        if (number == "" || !title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var remaining = title[prefix.Length..];
        var timestamp = TrailingTime().Match(remaining);
        if (!timestamp.Success || timestamp.Index == 0 || char.IsWhiteSpace(remaining[0])) return null;
        string name = remaining[..timestamp.Index].Trim();
        if (char.IsWhiteSpace(remaining[timestamp.Index - 1])) return null;
        return new ChapterLink($"Chapter {number} — {name}", address, Published: timestamp.Value);
    }

    [GeneratedRegex(@"(?<!\d)\d{1,2}\s+(?:seconds?|minutes?|hours?|days?|weeks?|months?|years?)\s+ago$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingTime();

    private static string Words(HtmlNode? node) => node == null ? "" :
        string.Join(" ", node.Descendants().OfType<HtmlTextNode>().Select(Text).Where(s => s.Length > 0));

    public static (string Title, string Author, string Description) CleanBookFields(
        Uri address, string title, string author, string description, string site = "")
    {
        string? hostName = address.Host.Split('.').Reverse().Skip(1).FirstOrDefault();
        bool Branding(string value) => value.Equals(site, StringComparison.OrdinalIgnoreCase) ||
            value.Replace(" ", "").Equals(hostName, StringComparison.OrdinalIgnoreCase);
        foreach (var separator in new[] { " - ", " | ", " — " })
        {
            int split = title.LastIndexOf(separator, StringComparison.Ordinal);
            if (split > 0 && Branding(title[(split + separator.Length)..])) title = title[..split].Trim();
        }
        author = AuthorLabel().Replace(author, "").Trim();
        if (Branding(author) || author.Length == 0) author = "Unknown Author";
        if (description.StartsWith("Read ", StringComparison.OrdinalIgnoreCase) &&
            (description.Contains("online free", StringComparison.OrdinalIgnoreCase) ||
             description.Contains("online for free", StringComparison.OrdinalIgnoreCase))) description = "";
        return (title, author, description);
    }

    private static Listing ReadMetadata(Uri first, Uri page, HtmlNode root)
    {
        HtmlNode? Find(params string[] classes) => root.Descendants().FirstOrDefault(n =>
            classes.Any(c => n.HasClass(c) || n.Id == c || Attr(n, "itemprop") == c));
        string site = Meta(root, "og:site_name");
        string title = First(Words(Find("novel-title", "book-title")), Words(root.Descendants("h1").FirstOrDefault()),
            Meta(root, "og:title"), Words(root.Descendants("title").FirstOrDefault()), first.Host);
        var authorNode = Find("author-name", "novel-author", "author");
        string author = First(Words(authorNode?.Descendants("a").FirstOrDefault()), Words(authorNode),
            Words(root.Descendants("a").FirstOrDefault(a => Attr(a, "href").StartsWith("/author/"))), Meta(root, "author"));
        string translator = Words(Find("translator", "translator-name"));
        string description = Words(Find("novel-description", "book-description", "synopsis", "summary", "description"));
        if (description == "") description = First(Meta(root, "description"), Meta(root, "og:description"));
        (title, author, description) = CleanBookFields(first, title, author, description, site);
        var tags = root.Descendants("a").Where(a => IsCategory(Resolve(page, Attr(a, "href"))) ||
            a.HasClass("genre") || a.HasClass("tag") || a.Ancestors().Any(n => n.HasClass("genres") || n.HasClass("tags")))
            .Select(Words).Where(t => t != "").Distinct(StringComparer.OrdinalIgnoreCase);
        var cover = Find("novel-cover", "book-cover");
        var image = cover?.Name == "img" ? cover : cover?.Descendants("img").FirstOrDefault();
        return new Listing(title, author, description, first.AbsoluteUri,
            Resolve(page, First(Attr(image, "data-src"), Attr(image, "src"), Meta(root, "og:image"))),
            First(string.Join(", ", tags), Meta(root, "keywords")), First(Words(Find("novel-status")), Meta(root, "status")),
            "Check chapter order and coverage before exporting.",
            Meta(root, "generator").Contains("WordPress", StringComparison.OrdinalIgnoreCase) ? "WordPress" : "HTML", [])
        {
            Translator = TranslatorLabel().Replace(translator, "").Trim()
        };
    }

    private static (string Title, string Published) ChapterFields(HtmlNode link, HtmlNode? row, string address)
    {
        static bool Date(HtmlNode n) => n.Name == "time" || n.HasClass("date") || n.HasClass("published") ||
            n.HasClass("timestamp") || n.HasClass("chapter-date") || n.HasClass("time");
        static bool Extra(HtmlNode n) => Date(n) || n.Name is "svg" or "script" or "style" ||
            n.HasClass("badge") || n.HasClass("views") || n.HasClass("view-count") || n.HasClass("chapter-views") ||
            n.HasClass("chapter-meta") || Attr(n, "aria-hidden") == "true";
        var date = (row ?? link).Descendants().FirstOrDefault(Date);
        var published = First(Attr(date, "datetime"), Words(date));
        var pieces = new List<string>();
        foreach (var text in link.Descendants().OfType<HtmlTextNode>())
        {
            if (text.Ancestors().TakeWhile(a => a != link).Any(Extra)) continue;
            string part = Text(text);
            if (part == "") continue;
            if (pieces.Count > 0 && RelativeTime().IsMatch(part) && text.ParentNode != link &&
                !text.Ancestors().Any(n => n.HasClass("chapter-title") || n.HasClass("title")))
                published = First(published, part);
            else pieces.Add(part);
        }
        var title = string.Join(" ", pieces);
        if (pieces.Count == 1 && RepairSavedTitle(address, title) is { } repaired)
            return (repaired.Title, First(published, repaired.Published));
        var match = NumberPrefix().Match(title);
        if (match.Success)
        {
            string number = "Chapter " + match.Groups[1].Value;
            string name = title[match.Length..].TrimStart(' ', ':', '-', '–', '—');
            return (name.Length == 0 ? number : $"{number} — {name}", published);
        }
        if (title == "" && ChapterPath().Match(address) is { Success: true } path)
            title = $"Chapter {path.Groups[1].Value}";
        return (title, published);
    }

    [GeneratedRegex(@"^authors?\s*:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex AuthorLabel();

    [GeneratedRegex(@"^translators?\s*:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex TranslatorLabel();

    [GeneratedRegex(@"^\d+\s+(?:seconds?|minutes?|hours?|days?|weeks?|months?|years?)\s+ago$", RegexOptions.IgnoreCase)]
    private static partial Regex RelativeTime();

    [GeneratedRegex(@"^(?:chapter|ch\.?)\s*(\d+(?:\.\d+)?)(?=$|\s|[:–—-])", RegexOptions.IgnoreCase)]
    private static partial Regex NumberPrefix();
}
