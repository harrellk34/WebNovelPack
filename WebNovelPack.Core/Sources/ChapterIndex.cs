using System.Text.RegularExpressions;
using HtmlAgilityPack;
using WebNovelPack.Core.Importing;

namespace WebNovelPack.Core.Sources;

public sealed record DiscoveryProgress(int Page, int Pages, int Found, int Expected, string Detail)
{
    public override string ToString() => $"Page {Page}" + (Pages > 0 ? $" of {Pages}" : "") +
        $"   ·   {Found:N0}" + (Expected > 0 ? $" of {Expected:N0}" : "") + " chapters found";
}

public sealed partial class NovelSource
{
    public Task<Listing> DiscoverAsync(string url, CancellationToken token, IProgress<DiscoveryProgress>? progress = null) =>
        DiscoverAsync(SourceClient.Validate(url), uri => client.GetAsync(uri, PageLimit, token), token, progress: progress);

    public static Task<Listing> ImportIndexAsync(string url, IEnumerable<string> files, CancellationToken token, IProgress<DiscoveryProgress>? progress = null)
    {
        var pages = new Queue<string>(files.Order(NaturalFileNameComparer.OrdinalIgnoreCase));
        return DiscoverAsync(SourceClient.Validate(url), async uri =>
        {
            if (!pages.TryDequeue(out var path))
                throw new InvalidDataException("Select the remaining saved pages too.");
            if (new FileInfo(path).Length > PageLimit)
                throw new InvalidDataException("Saved page exceeds 8 MiB.");
            return (uri, await File.ReadAllBytesAsync(path, token));
        }, token, pages.Count, progress);
    }

    private static async Task<Listing> DiscoverAsync(Uri first,
        Func<Uri, Task<(Uri Url, byte[] Bytes)>> load, CancellationToken token, int savedPages = 0,
        IProgress<DiscoveryProgress>? progress = null)
    {
        var visited = new HashSet<Uri>();
        var chapters = new List<ChapterLink>();
        var seen = new HashSet<string>();
        Listing? listing = null;
        Uri? next = first;
        int expected = 0;
        int pageNumber = 0;
        int indexPage = 1;
        string issue = "";
        int pages = 0;
        var diagnostics = new List<string>();
        void Report(string detail)
        {
            diagnostics.Add(detail);
            progress?.Report(new(indexPage, pages, seen.Count, expected, detail));
        }
        while (next != null)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                pageNumber++;
                if ((!visited.Add(next) && savedPages == 0) || pageNumber > 500)
                    throw new InvalidDataException("Repeated address or 500-page safety limit reached.");
                progress?.Report(new(indexPage, pages, seen.Count, expected, "Retrieving listing"));
                var page = await load(next);
                var text = Decode(page.Bytes);
                if (savedPages == 0 && listing == null && LooksLikeFeed(text))
                    return ParseFeed(page.Url, text);

                var root = ParseHtml(text);
                listing ??= ReadMetadata(first, page.Url, root);
                var total = ChapterTotal().Match(string.Join(" ", root.Descendants().OfType<HtmlTextNode>().Select(Text)));
                if (int.TryParse(First(total.Groups[1].Value, total.Groups[2].Value).Replace(",", ""), out int count))
                    expected = Math.Max(expected, count);

                var anchors = root.Descendants("a").ToList();
                string Address(HtmlNode a) => Resolve(page.Url, First(Attr(a, "href"), Attr(a, "data-url"), Attr(a, "data-href")));
                var index = page.Url.AbsolutePath.TrimEnd('/') + "/chapters";
                var indexLink = anchors.FirstOrDefault(a => Uri.TryCreate(Address(a), UriKind.Absolute, out var target)
                    && target.AbsolutePath.TrimEnd('/') == index && !PageParameter().IsMatch(target.Query));
                if (pageNumber == 1 && indexLink != null)
                {
                    diagnostics.Add("Following separate chapter index.");
                    next = new Uri(Address(indexLink));
                    continue;
                }

                var toc = root.Descendants().FirstOrDefault(n => n.Id is "chapters" or "toc" or "chapter-list"
                    || n.HasClass("chapter-list") || n.HasClass("table-of-contents") || n.HasClass("wp-block-list"));
                var container = toc ?? Article(root) ?? root;
                var more = FindNext(root, anchors, indexPage);
                int before = chapters.Count;
                chapters.AddRange(ReadLinks(container, toc != null, more, page.Url));
                if (before == chapters.Count)
                {
                    if (savedPages == 0 && pageNumber == 1 && toc == null && Article(root) is { } article &&
                        !anchors.Any(a => IsCategory(Address(a))) &&
                        article.Descendants("p").Any() && expected == 0 && !page.Url.AbsolutePath.TrimEnd('/').EndsWith("/chapters"))
                        return listing with
                        {
                            Warning = "Single article only. Supply a contents page or feed for the full series.",
                            Chapters = [new ChapterLink(listing.Title, page.Url.AbsoluteUri, "", Meta(root, "article:published_time"))]
                        };
                    throw new InvalidDataException("No readable chapter links. Try a static index or local files.");
                }
                int added = 0, duplicates = 0;
                foreach (var chapter in chapters.Skip(before))
                {
                    if (chapter.Url == "" || chapter.Title == "") continue;
                    if (seen.Add(chapter.Url)) added++;
                    else duplicates++;
                }
                if (indexPage == 1 && added > 0 && expected > 0)
                    pages = (int)Math.Ceiling((double)expected / added);
                Report($"Page {indexPage}: {added} new, {duplicates} duplicates ignored, {chapters.Count - before - added - duplicates} invalid.");
                if (added == 0)
                    throw new InvalidDataException("Page contains no new usable links.");

                if (expected > 0 && seen.Count >= expected && savedPages == 0 && more == null)
                    break;
                if (savedPages > pageNumber)
                    next = more != null && Address(more) != "" ? new Uri(Address(more)) : page.Url;
                else if (more != null)
                {
                    if (Address(more) == "")
                        throw new InvalidDataException("Next page has no usable same-host link.");
                    var link = SourceClient.Validate(Address(more));
                    next = PreservePageQuery(page.Url, link);
                }
                else if (expected > seen.Count && savedPages == 0 && page.Url.AbsolutePath.TrimEnd('/').EndsWith("/chapters"))
                {
                    // Some static indexes advertise a total but render only a scripted pager.
                    var query = page.Url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                        .Where(part => !part.StartsWith("page=", StringComparison.OrdinalIgnoreCase));
                    next = new UriBuilder(page.Url) { Query = string.Join("&", query.Append($"page={indexPage + 1}")) }.Uri;
                    diagnostics.Add($"No Next link. Trying page={indexPage + 1} on the same index.");
                }
                else next = null;
                if (next != null) indexPage++;
                if (next == null && root.Descendants().Any(n => n.Name is "button" or "a" &&
                    (NextPage().IsMatch(Text(n)) || Text(n).StartsWith("Load more", StringComparison.OrdinalIgnoreCase))))
                    issue = "Additional pages need interactive loading.";
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or HttpRequestException)
            {
                issue = $"Page {indexPage} failed. {ex.Message}";
                Report(issue);
                if (chapters.Count == 0)
                {
                    if (pageNumber == 1) throw;
                    throw new InvalidDataException("Incomplete listing. " + issue, ex);
                }
                break;
            }
        }

        token.ThrowIfCancellationRequested();
        var result = Finish(listing!, chapters);
        result = result with { Chapters = ReadingOrder(result.Chapters) };
        if (expected > result.Chapters.Count)
            issue = $"Found {result.Chapters.Count} of {expected} chapters. " + issue;
        Report(issue != "" ? "Stopped: " + issue : expected == result.Chapters.Count
            ? "Reached advertised chapter count." : "No further page links. Coverage unverified.");
        diagnostics.Insert(0, $"{seen.Count:N0} distinct chapters" + (expected > 0 ? $" of {expected:N0} expected" : "") +
            (pages > 0 ? $" · {pages} estimated pages" : ""));
        return result with
        {
            Warning = issue == "" ? result.Warning : $"Incomplete listing. {issue} {result.Warning}",
            Diagnostics = string.Join("\n", diagnostics)
        };
    }

    private static Uri PreservePageQuery(Uri page, Uri link)
    {
        if (page.AbsolutePath != link.AbsolutePath || !PageParameter().IsMatch(link.Query)) return link;
        var parts = link.Query.TrimStart('?').Split('&');
        var keys = parts.Select(p => p.Split('=')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var carry = page.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !keys.Contains(p.Split('=')[0]));
        return new UriBuilder(link) { Query = string.Join("&", carry.Concat(parts)) }.Uri;
    }

    private static HtmlNode? FindNext(HtmlNode root, List<HtmlNode> anchors, int page)
    {
        var explicitNext = root.Descendants().FirstOrDefault(n => n.Name is "a" or "link" &&
            Attr(n, "rel").Split(' ').Contains("next", StringComparer.OrdinalIgnoreCase));
        var controls = root.Descendants().Where(n => n.Name is "a" or "button" &&
            (n.Attributes["href"] != null || n.Attributes["data-url"] != null || n.Attributes["data-href"] != null));
        return explicitNext ?? controls.FirstOrDefault(a =>
            NextPage().IsMatch(Words(a)) || RangeNext().IsMatch(Words(a)) || NextPage().IsMatch(Attr(a, "aria-label")) ||
            NextPage().IsMatch(Attr(a, "title")) || a.HasClass("next") || a.HasClass("next-page") ||
            a.Ancestors("li").Any(li => li.HasClass("next")))
            ?? anchors.FirstOrDefault(a => PageParameter().Match(Attr(a, "href")) is { Success: true } match &&
                int.TryParse(match.Groups[1].Value, out int number) && number == page + 1)
            ?? anchors.FirstOrDefault(a => a.Ancestors().Any(n => n.HasClass("pagination") || n.Name == "nav")
                && int.TryParse(Words(a), out int number) && number == page + 1);
    }

    private static IEnumerable<ChapterLink> ReadLinks(HtmlNode container, bool explicitList, HtmlNode? more, Uri page)
    {
        foreach (var link in container.Descendants("a"))
        {
            if (link == more || link.Attributes["href"] == null || link.Ancestors().TakeWhile(a => a != container)
                .Any(a => a.Name is "nav" or "footer" or "aside" || a.HasClass("pagination") || a.HasClass("latest-release")))
                continue;
            var title = Words(link);
            string href = Attr(link, "href");
            if (!explicitList && !link.HasClass("chapter") && !ChapterPath().IsMatch(href)
                && !ChapterTitle().IsMatch(title))
                continue;
            string address = Resolve(page, href);
            if (IsCategory(address) || link.HasClass("latest-release") ||
                title.StartsWith("Latest release", StringComparison.OrdinalIgnoreCase) ||
                title.StartsWith("Latest chapter", StringComparison.OrdinalIgnoreCase)) continue;
            var volume = link.AncestorsAndSelf().FirstOrDefault(n => n.Attributes["data-volume"] != null);
            var row = link.Ancestors().FirstOrDefault(n => n.Name is "li" or "tr");
            var (name, published) = ChapterFields(link, row, address);
            yield return new ChapterLink(name, address, Attr(volume, "data-volume"), published);
        }
    }

    private static IReadOnlyList<ChapterLink> ReadingOrder(IReadOnlyList<ChapterLink> chapters)
    {
        var ordered = new SortedDictionary<decimal, ChapterLink>();
        foreach (var chapter in chapters)
        {
            var number = First(ChapterPath().Match(chapter.Url).Groups[1].Value,
                ChapterTitle().Match(chapter.Title).Groups[1].Value);
            // Preserve source order for interludes, repeated volume numbers and ambiguous parts.
            if (!decimal.TryParse(number, System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out var position) || !ordered.TryAdd(position, chapter))
                return chapters;
        }
        return ordered.Values.ToList();
    }

    internal static bool IsCategory(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.AbsolutePath.StartsWith("/tags/", StringComparison.OrdinalIgnoreCase) ||
         uri.AbsolutePath.StartsWith("/genre-", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"(?:^|/)chapter[-_/](\d+(?:\.\d+)?)(?:[/?#-]|\.x?html?$|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterPath();

    [GeneratedRegex(@"^(?:chapter|ch\.?)\s*(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterTitle();

    [GeneratedRegex(@"\b(\d[\d,]*)\s+(?:total\s+)?chapters\b|\bchapters\s*:\s*(\d[\d,]*)", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterTotal();

    [GeneratedRegex(@"^\d+\s*[-–—]\s*\d+\s*next\b", RegexOptions.IgnoreCase)]
    private static partial Regex RangeNext();

    [GeneratedRegex(@"[?&]page=(\d+)(?:&|$)", RegexOptions.IgnoreCase)]
    private static partial Regex PageParameter();

    [GeneratedRegex(@"^(?:[›»→>\s]*)next(?:\s*(?:page|chapters?|range|\d|[:(\[›»→>])|$)", RegexOptions.IgnoreCase)]
    private static partial Regex NextPage();
}
