using System.Net;
using WebNovelPack.Core.Sources;

namespace WebNovelPack.Tests;

public sealed class NovelSourceTests
{
    [Theory]
    [InlineData("https://www.royalroad.com/fiction/12/name")]
    [InlineData("https://scribblehub.com/series/5/title")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://[::1]/")]
    [InlineData("https://user@book.example/")]
    [InlineData("http://book.example/")]
    [InlineData("https://book.example:1234/")]
    public async Task UnsupportedUrlsNeverReachTheNetwork(string url)
    {
        using var http = new HttpClient(new Handler(_ => throw new Exception("Unexpected network request.")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new NovelSource(http, 0).DiscoverAsync(url, default));
    }

    [Fact]
    public async Task ChapterOrderAcrossPagesPreservesInterludesAndRemovesDuplicates()
    {
        using var http = new HttpClient(new Handler(uri => uri.PathAndQuery switch
        {
            "/" => Page("""
                <meta name="author" content="P. Smith"><meta name="generator" content="WordPress">
                <meta property="og:image" content="/cover.jpg"><h1>Salt &amp; Iron</h1>
                <ol id="chapters" data-volume="Part A">
                <li><a href="/first">Prologue</a><time datetime="2020-01-01"></time></li>
                <li><a href="/two">2.5</a></li></ol>
                <a rel="next" href="?page=2">More</a>
                """),
            "/?page=2" => Page("""
                <ul id="toc"><li><a href="/two">2.5</a></li>
                <li><a href="/three">Interlude</a></li>
                <li><a href="https://elsewhere.example">Other</a></li></ul>
                """),
            "/first" => Page("<nav>Wrong</nav><article><div class='entry-content'><p>The tale.</p><img src='/one.png'></div></article>"),
            _ => throw new Exception(uri.AbsoluteUri)
        }));

        var source = new NovelSource(http, 0);
        var listing = await source.DiscoverAsync("https://contents.example", default);
        Assert.Equal("Salt & Iron", listing.Title);
        Assert.Equal("P. Smith", listing.Author);
        Assert.Equal("WordPress", listing.Source);
        Assert.Equal("https://contents.example/cover.jpg", listing.CoverUrl);
        Assert.Equal(["Prologue", "2.5", "Interlude"], listing.Chapters.Select(c => c.Title));
        Assert.Equal("Part A", listing.Chapters[0].Volume);
        Assert.Equal("2020-01-01", listing.Chapters[0].Published);
        Assert.StartsWith("2 invalid", listing.Warning);
        var chapter = await source.DownloadAsync(listing.Chapters[0].Url, default);
        Assert.Contains("The tale.", chapter);
        Assert.Contains("https://contents.example/one.png", chapter);
        Assert.DoesNotContain("Wrong", chapter);
    }

    [Theory]
    [InlineData("<rss><channel><title>Cloud</title><item><title>End</title><link>/end</link><pubDate>2025-03-01</pubDate></item><item><title>Start</title><link>/start</link><pubDate>2024-01-01</pubDate></item></channel></rss>", "RSS")]
    [InlineData("<feed xmlns='http://www.w3.org/2005/Atom'><title>Cloud</title><entry><title>Start</title><link href='/start'/></entry><entry><title>End</title><link href='/end'/></entry></feed>", "Atom")]
    public async Task FeedsPreferPublicationOrderAndWarnOfIncompleteArchives(string xml, string type)
    {
        using var http = new HttpClient(new Handler(_ => Page(xml)));
        var listing = await new NovelSource(http, 0).DiscoverAsync("https://feeds.example/", default);
        Assert.Equal(type, listing.Source);
        Assert.Equal(["Start", "End"], listing.Chapters.Select(c => c.Title));
        Assert.Contains("omit", listing.Warning);
    }

    [Fact]
    public async Task RedirectAndRobotsRestrictionsApplyToEveryRequest()
    {
        using var http = new HttpClient(new Handler(uri =>
        {
            Assert.Equal("/", uri.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.example/") } };
        }, "User-agent: *\nDisallow: /private/*"));
        var source = new NovelSource(http, 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.DownloadAsync("https://deny.example/private/book", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.DownloadAsync("https://deny.example/", default));
    }

    [Fact]
    public async Task TemporaryFailureRetriesOnceThenReadsArticle()
    {
        var attempts = 0;
        using var http = new HttpClient(new Handler(_ => ++attempts == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Page("<article><p>Saved</p></article>")));
        var result = await new NovelSource(http, 0).DownloadAsync("https://retry.example/post", default);
        Assert.Contains("Saved", result);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task LongRetryAfterPreventsFurtherRequests()
    {
        var attempts = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            attempts++;
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            { Headers = { RetryAfter = new(TimeSpan.FromHours(1)) } };
        }));
        var source = new NovelSource(http, 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.DownloadAsync("https://wait.example/post", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.DownloadAsync("https://wait.example/next", default));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task SeparateIndexSkipsTagsAndLatestReleaseAcrossNinePages()
    {
        const string path = "/novel/orchard";
        var pages = new List<string>
        {
            """
            <main><h1>The Orchard</h1><span>863 total chapters</span>
            <li><a href="/tags/trees">Trees</a></li><li><a href="/genre-fantasy">Fantasy</a></li>
            <a href="/novel/orchard/chapter-863">Latest release</a>
            <a href="/novel/orchard/chapters">All chapters</a></main>
            """
        };
        for (int page = 1; page <= 9; page++)
        {
            var rows = Enumerable.Range((page - 1) * 100 + 1, page == 9 ? 63 : 100).Reverse()
                .Select(i => $"<li><a href='{path}/chapter-{i}'>Chapter {i}</a></li>");
            string next = page == 9 ? "" : $"<a href='?page={page + 1}'>Next {page * 100 + 1} - {page * 100 + 100}</a>";
            pages.Add($"""
                <a href="{path}/chapter-863">Latest release</a>
                <ul class="chapter-list">{string.Concat(rows)}</ul><nav>{next}</nav>
                """);
        }
        var requests = new List<string>();
        using var http = new HttpClient(new Handler(uri =>
        {
            requests.Add(uri.PathAndQuery);
            return Page(pages[requests.Count - 1]);
        }));
        const string url = "https://index.example" + path;
        var listing = await new NovelSource(http, 0).DiscoverAsync(url, default);
        Assert.Equal(10, requests.Count);
        Assert.Equal(path + "/chapters", requests[1]);
        Assert.Equal(path + "/chapters?page=9", requests.Last());
        Assert.Equal(Enumerable.Range(1, 863).Select(i => $"Chapter {i}"), listing.Chapters.Select(c => c.Title));
        Assert.DoesNotContain("Incomplete", listing.Warning);

        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var files = pages.Select((_, i) => Path.Combine(folder.FullName, $"{i + 1}.html")).ToList();
            for (int i = 0; i < pages.Count; i++) await File.WriteAllTextAsync(files[i], pages[i]);
            var local = await NovelSource.ImportIndexAsync(url, files.AsEnumerable().Reverse(), default);
            Assert.Equal(listing.Chapters, local.Chapters);
            var partial = await NovelSource.ImportIndexAsync(url, files.Take(3), default);
            Assert.Contains("200 of 863", partial.Warning);
            Assert.Contains("Incomplete", partial.Warning);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("<a href='/'>Next</a>")]
    [InlineData("<a href='https://other.example/'>Next page</a>")]
    [InlineData("<button>Load more</button>")]
    [InlineData("<a rel='next' href='/broken'>More</a>")]
    public async Task UnreachablePageKeepsUsableChaptersWithWarning(string next)
    {
        using var http = new HttpClient(new Handler(uri => uri.AbsolutePath == "/"
            ? Page($"<main><li><a href='/tags/wrong'>Wrong</a></li><a href='/chapter-1'>One</a>{next}</main>")
            : Page("<html>broken")));
        var listing = await new NovelSource(http, 0).DiscoverAsync("https://partial.example/", default);
        Assert.Equal("One", Assert.Single(listing.Chapters).Title);
        Assert.StartsWith("Incomplete", listing.Warning);
    }

    [Fact]
    public async Task CategoryListAloneIsNotAChapterList()
    {
        using var http = new HttpClient(new Handler(_ =>
            Page("<main><li><a href='/tags/sea'>Ocean</a></li><li><a href='/genre-fantasy'>Fantasy</a></li></main>")));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new NovelSource(http, 0).DiscoverAsync("https://tags.example/novel/sea", default));
    }

    [Fact]
    public async Task QueryPagerRecoversWhenOnlyTotalAndScriptedRangeArePresent()
    {
        var urls = new List<string>();
        using var http = new HttpClient(new Handler(uri =>
        {
            urls.Add(uri.PathAndQuery);
            int page = urls.Count;
            var rows = Enumerable.Range((page - 1) * 100 + 1, page == 9 ? 63 : 100)
                .Select(i => $"<a href='/chapter-{i}'><span>Ch. {i}</span><span>Part ({i})</span><small>2 years ago</small></a>");
            return Page($"<div>863 chapters</div><div id='chapters'>{string.Concat(rows)}</div>");
        }));
        var listing = await new NovelSource(http, 0).DiscoverAsync("https://pager.example/book/chapters?sort=asc", default);
        Assert.Equal(9, urls.Distinct().Count());
        Assert.Equal("/book/chapters?sort=asc&page=2", urls[1]);
        Assert.Equal("/book/chapters?sort=asc&page=9", urls.Last());
        Assert.Equal(863, listing.Chapters.Count);
        Assert.Equal("Chapter 863 — Part (863)", listing.Chapters.Last().Title);
        Assert.Equal("2 years ago", listing.Chapters[0].Published);
        Assert.Contains("Page 9: 63 new", listing.Diagnostics);
        Assert.Contains("Reached advertised", listing.Diagnostics);
    }

    [Fact]
    public async Task DuplicateResponseAtNewAddressStopsWithPartialListing()
    {
        int calls = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            calls++;
            return Page("<main>15 chapters<a href='/chapter-1'>Ch. 1</a></main>");
        }));
        var listing = await new NovelSource(http, 0).DiscoverAsync("https://repeat.example/book/chapters", default);
        Assert.Equal(2, calls);
        Assert.Single(listing.Chapters);
        Assert.Contains("Page 2 failed", listing.Warning);
        Assert.Contains("1 duplicates", listing.Diagnostics);
    }

    [Theory]
    [InlineData("Ch. 1", "Prologue", "Chapter 1 — Prologue")]
    [InlineData("Ch. 7", "2nd Cycle (1)", "Chapter 7 — 2nd Cycle (1)")]
    [InlineData("Ch. 2.5", "Interlude: 3 & 4", "Chapter 2.5 — Interlude: 3 & 4")]
    [InlineData("Chapter 12", "", "Chapter 12")]
    [InlineData("Epilogue", "", "Epilogue")]
    [InlineData("Bonus", "Part 2", "Bonus Part 2")]
    [InlineData("Side story", "(1)", "Side story (1)")]
    public async Task StructuredFieldsSeparateBadgesAndDates(string number, string name, string expected)
    {
        using var http = new HttpClient(new Handler(_ => Page($"""
            <meta property="og:site_name" content="Hosting"><h1>Fog - Hosting</h1>
            <meta name="author" content="Hosting"><meta name="description" content="SEO">
            <div class="translator">Translator: Sol</div><div class="synopsis">A voyage.</div>
            <a href="/tags/ship">Ship</a>
            <ul id="chapters"><li><a href="/entry"><b>{number}</b><span>{name}</span>
            <span class="views">400</span><span class="badge">New</span>
            <time datetime="2025-01-04">2 years ago</time></a></li></ul>
            """)));
        var listing = await new NovelSource(http, 0).DiscoverAsync("https://fields.example/book", default);
        Assert.Equal("Fog", listing.Title);
        Assert.Equal("Unknown Author", listing.Author);
        Assert.Equal("Sol", listing.Translator);
        Assert.Equal("A voyage.", listing.Description);
        Assert.Equal("Ship", listing.Tags);
        Assert.Equal(expected, Assert.Single(listing.Chapters).Title);
        Assert.Equal("2025-01-04", listing.Chapters[0].Published);
    }

    [Theory]
    [InlineData("1", "Prologue")]
    [InlineData("7", "2nd Cycle")]
    [InlineData("93", "10th Cycle (3)")]
    public void RepairUsesAddressToSeparateJoinedDigits(string number, string title)
    {
        var url = $"https://fiction.example/stories/chapter-{number}";
        var fix = NovelSource.RepairSavedTitle(url, $"Ch. {number}{title}2 years ago");
        Assert.Equal($"Chapter {number} — {title}", fix?.Title);
        Assert.Equal("2 years ago", fix?.Published);
        Assert.Null(NovelSource.RepairSavedTitle(url, $"Ch. {number} A Story 2 years ago"));
        Assert.Null(NovelSource.RepairSavedTitle(url, $"Chapter {number} — {title}"));
    }

    [Theory]
    [InlineData("<a href='?page=2'>101 – 200 Next</a>")]
    [InlineData("<button data-url='?page=2' aria-label='Next page'>→</button>")]
    [InlineData("<a title='Next chapter range' href='?page=2'>›</a>")]
    public async Task PagerRetainsFiltersAndSeparatesQueryPages(string link)
    {
        using var http = new HttpClient(new Handler(uri => uri.PathAndQuery switch
        {
            "/index?order=asc" => Page("<main><a href='/chapter-1'>One</a></main>" + link),
            "/index?order=asc&page=2" => Page("<main><a href='/chapter-2'>Two</a></main>"),
            _ => throw new Exception(uri.ToString())
        }));
        var listing = await new NovelSource(http, 0).DiscoverAsync("https://numbers.example/index?order=asc", default);
        Assert.Equal(["One", "Two"], listing.Chapters.Select(c => c.Title));
    }

    [Fact]
    public void CachedBrandingIsOnlyStrippedWhenItMatchesTheHost()
    {
        var url = new Uri("https://papersea.example/novel/tide");
        Assert.Equal(("Tide — Part II", "Unknown Author", ""),
            NovelSource.CleanBookFields(url, "Tide — Part II - Paper Sea", "Paper Sea", "Read Tide online free at Paper Sea"));
        Assert.Equal(("Sea - A Voyage", "Mira", "An adventure."),
            NovelSource.CleanBookFields(url, "Sea - A Voyage", "Mira", "An adventure."));
    }

    private static HttpResponseMessage Page(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private sealed class Handler(Func<Uri, HttpResponseMessage> respond, string robots = "") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            return Task.FromResult(uri.AbsolutePath == "/robots.txt" ? Page(robots) : respond(uri));
        }
    }
}
