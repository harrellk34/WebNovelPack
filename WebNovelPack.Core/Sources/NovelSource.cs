using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HtmlAgilityPack;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WebNovelPack.Tests")]

namespace WebNovelPack.Core.Sources;

public sealed record ChapterLink(string Title, string Url, string Volume = "", string Published = "");

public sealed record Listing(string Title, string Author, string Description, string Url, string CoverUrl,
    string Tags, string Status, string Warning, string Source, IReadOnlyList<ChapterLink> Chapters)
{
    public string Translator { get; init; } = "";
    public string Diagnostics { get; init; } = "";
}

public sealed partial class NovelSource
{
    private readonly SourceClient client;
    private const int PageLimit = 8 * 1024 * 1024;

    public NovelSource(int delaySeconds = 3) : this(SourceClient.Shared, Math.Clamp(delaySeconds, 2, 60)) { }

    internal NovelSource(HttpClient http, int delaySeconds)
    {
        client = new SourceClient(http, TimeSpan.FromSeconds(delaySeconds));
    }

    public async Task<string> DownloadAsync(string url, CancellationToken token)
    {
        var page = await client.GetAsync(SourceClient.Validate(url), PageLimit, token);
        var root = ParseHtml(Decode(page.Bytes));
        var article = Article(root) ?? throw new InvalidDataException("No article found. Check access or import a local copy.");
        foreach (var image in article.Descendants("img"))
        {
            var src = Resolve(page.Url, First(Attr(image, "data-src"), Attr(image, "src")));
            image.Attributes.Remove("srcset");
            image.Attributes.Remove("data-src");
            image.SetAttributeValue("src", WebUtility.HtmlEncode(src));
        }
        return article.InnerHtml;
    }

    public async Task<byte[]> ImageAsync(string url, CancellationToken token)
    {
        var page = await client.GetAsync(SourceClient.Validate(url), 12 * 1024 * 1024, token);
        if (page.Bytes is not ([0xff, 0xd8, 0xff, ..] or [137, 80, 78, 71, 13, 10, 26, 10, ..]))
            throw new InvalidDataException("Expected a JPEG or PNG image.");
        return page.Bytes;
    }

    private static Listing Finish(Listing listing, List<ChapterLink> chapters)
    {
        var unique = chapters.Where(c => c.Title != "" && c.Url != "").DistinctBy(c => c.Url).ToList();
        if (unique.Count == 0)
            throw new InvalidDataException("No titled chapter links to this HTTPS host. Try local import.");
        if (unique.Count != chapters.Count)
            listing = listing with { Warning = $"{chapters.Count - unique.Count} invalid, external or repeated links excluded. {listing.Warning}" };
        return listing with { Chapters = unique };
    }

    private static bool LooksLikeFeed(string text) =>
        text.Contains("<rss", StringComparison.OrdinalIgnoreCase) || text.Contains("<feed", StringComparison.OrdinalIgnoreCase);

    private static Listing ParseFeed(Uri url, string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var root = XElement.Load(reader);
        var channel = Child(root, "channel") ?? root;
        var items = channel.Elements().Where(n => n.Name.LocalName is "item" or "entry").ToList();
        var links = new List<ChapterLink>();
        foreach (var item in items)
        {
            var link = item.Elements().FirstOrDefault(n => n.Name.LocalName == "link"
                && n.Attribute("rel")?.Value is null or "alternate");
            var date = First(Value(item, "published"), Value(item, "pubDate"), Value(item, "updated"));
            links.Add(new ChapterLink(Value(item, "title"), Resolve(url, link?.Attribute("href")?.Value ?? link?.Value ?? ""), "", date));
        }

        if (links.All(c => DateTimeOffset.TryParse(c.Published, out _)))
            links = links.OrderBy(c => DateTimeOffset.Parse(c.Published)).ToList();

        var listing = new Listing(First(Value(channel, "title"), url.Host),
            First(Value(channel, "author"), Value(items.FirstOrDefault(), "creator"), Value(items.FirstOrDefault(), "author")),
            First(Value(channel, "description"), Value(channel, "subtitle")), url.AbsoluteUri,
            Resolve(url, First(Value(Child(channel, "image"), "url"), Value(channel, "logo"))),
            string.Join(", ", channel.Elements().Where(n => n.Name.LocalName == "category").Select(n => n.Attribute("term")?.Value ?? n.Value)),
            "", "Feeds can omit older chapters or include other posts. Check the list before downloading.",
            root.Name.LocalName == "feed" ? "Atom" : "RSS", []);
        return Finish(listing, links);

        static XElement? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(n => n.Name.LocalName == name);
        static string Value(XElement? parent, string name) => Child(parent, name)?.Value.Trim() ?? "";
    }

    private static HtmlNode ParseHtml(string text)
    {
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 128 };
        document.LoadHtml(text);
        var root = document.DocumentNode;
        if (root.SelectSingleNode("//input[@type='password']|//*[@id='challenge-form']|//*[@class='g-recaptcha']") != null)
            throw new InvalidOperationException("This page may require login or verification. Use local import.");
        return root;
    }

    private static HtmlNode? Article(HtmlNode root) =>
        root.Descendants().FirstOrDefault(n => n.HasClass("chapter-content") || n.HasClass("entry-content")
            || n.HasClass("wp-block-post-content") || Attr(n, "itemprop") == "articleBody")
        ?? root.Descendants("section").FirstOrDefault(n => Attr(n, "epub:type").Split(' ').Contains("chapter"))
        ?? root.Descendants("article").FirstOrDefault() ?? root.Descendants("main").FirstOrDefault();

    private static string Meta(HtmlNode root, string key) =>
        Attr(root.Descendants("meta").FirstOrDefault(n => Attr(n, "name") == key || Attr(n, "property") == key), "content");

    private static string First(params string[] fields) => fields.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";
    private static string Attr(HtmlNode? node, string name) => WebUtility.HtmlDecode(node?.GetAttributeValue(name, "") ?? "").Trim();
    private static string Text(HtmlNode? node) => WebUtility.HtmlDecode(node?.InnerText ?? "").Trim();
    private static string Decode(byte[] bytes) => new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');

    private static string Resolve(Uri page, string link)
    {
        if (string.IsNullOrWhiteSpace(link) || link.StartsWith('#') || !Uri.TryCreate(page, link, out var uri)
            || uri.IdnHost != page.IdnHost || uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return "";
        return uri.GetLeftPart(UriPartial.Query);
    }
}
