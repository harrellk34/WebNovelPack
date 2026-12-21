using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace WebNovelPack.Core.Sources;

internal sealed class SourceClient(HttpClient client, TimeSpan delay)
{
    private static readonly ConcurrentDictionary<string, HostState> Hosts = new();
    private sealed class HostState
    {
        public SemaphoreSlim Gate { get; } = new(1);
        public DateTimeOffset NextRequest;
        public DateTimeOffset RulesExpire;
        public RobotsRules Rules = new();
    }

    public static readonly HttpClient Shared = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = ConnectAsync,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    });

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        // Connect directly to a checked address, without a second DNS lookup.
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, token);
        var candidates = addresses.Where(IsPublic).ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException("A public IPv4 address is required.");

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(candidates, 443, token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool IsPublic(IPAddress address) => address.GetAddressBytes() is not
        ([0 or 10 or 127 or >= 224, ..] or [100, >= 64 and <= 127, ..] or [169, 254, ..]
        or [172, >= 16 and <= 31, ..] or [192, 0, 0 or 2, ..] or [192, 88, 99, ..] or [192, 168, ..]
        or [198, 18 or 19, ..] or [198, 51, 100, ..] or [203, 0, 113, ..]);

    public static Uri Validate(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns ||
            !uri.IdnHost.Contains('.') || uri.IdnHost.EndsWith('.'))
            throw new InvalidOperationException("Enter an HTTPS URL on a public website without credentials or a custom port.");

        foreach (var domain in new[] { "royalroad.com", "royalroadl.com", "scribblehub.com" })
        {
            if (uri.IdnHost == domain || uri.IdnHost.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{domain} is local import only. Automated access is restricted or unconfirmed. Import authorized HTML files from a folder.");
        }
        return new Uri(uri.GetLeftPart(UriPartial.Query));
    }

    public async Task<(Uri Url, byte[] Bytes)> GetAsync(Uri url, int maxBytes, CancellationToken token)
    {
        var host = Hosts.GetOrAdd(url.IdnHost, _ => new HostState());
        await host.Gate.WaitAsync(token);
        try
        {
            if (host.RulesExpire <= DateTimeOffset.UtcNow)
            {
                var robots = await RequestAsync(host, new Uri(url, "/robots.txt"), 512_000, true, token);
                host.Rules = RobotsRules.Parse(Encoding.UTF8.GetString(robots.Bytes));
                host.RulesExpire = DateTimeOffset.UtcNow.AddHours(1);
                var earliest = DateTimeOffset.UtcNow.AddSeconds(host.Rules.Delay);
                if (host.NextRequest < earliest)
                    host.NextRequest = earliest;
            }
            return await RequestAsync(host, url, maxBytes, false, token);
        }
        finally
        {
            host.Gate.Release();
        }
    }

    private async Task<(Uri Url, byte[] Bytes)> RequestAsync(HostState host, Uri url, int maxBytes, bool robots, CancellationToken token)
    {
        int redirects = 0;
        int retries = 0;
        while (true)
        {
            if (!robots && !host.Rules.Allows(url))
                throw new InvalidOperationException("This site disallows automated retrieval. Import permitted files locally.");
            var wait = host.NextRequest - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.FromMinutes(1))
                throw new InvalidOperationException($"Site requests a delay. Retry after {host.NextRequest.ToLocalTime():g}.");
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, token);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("WebNovelPack/1.2");
            host.NextRequest = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(Math.Max(delay.TotalSeconds, host.Rules.Delay));
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var retry = response.Headers.RetryAfter;
                var resume = retry?.Date ?? DateTimeOffset.UtcNow + (retry?.Delta ?? TimeSpan.Zero);
                if (resume > host.NextRequest)
                    host.NextRequest = resume;

                var status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    if (++redirects > 5 || response.Headers.Location is not { } location)
                        throw new InvalidDataException("Invalid or excessive redirects.");
                    var destination = Validate(new Uri(url, location).AbsoluteUri);
                    if (destination.IdnHost != url.IdnHost)
                        throw new InvalidOperationException("Redirect to another host blocked. Enter the final authorized URL.");
                    url = destination;
                    continue;
                }
                if (robots && status is 404 or 410)
                    return (url, []);
                if (status is 408 or 429 or 500 or 502 or 503 or 504)
                    throw new HttpRequestException($"Server returned HTTP {status}.");
                if (status != 200)
                    throw new InvalidOperationException($"HTTP {status} for {(robots ? "robots.txt" : "this page")}. Check access or use local import.");

                if (response.Content.Headers.ContentLength > maxBytes)
                    throw new InvalidDataException("Response exceeds size limit.");
                await response.Content.LoadIntoBufferAsync(maxBytes, timeout.Token);
                return (url, await response.Content.ReadAsByteArrayAsync(timeout.Token));
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException)
            {
                if (++retries > 2)
                    throw new IOException($"Could not retrieve {url.Host} after three attempts. {ex.Message}", ex);
                await Task.Delay(TimeSpan.FromSeconds(1 << retries), token);
            }
        }
    }
}

internal sealed class RobotsRules
{
    private readonly List<(string Pattern, bool Allow)> rules = [];
    public double Delay { get; private set; }

    public static RobotsRules Parse(string text)
    {
        var all = new RobotsRules();
        var specific = new RobotsRules();
        bool matched = false, inRules = false, wildcard = false, app = false;
        foreach (var line in text.TrimStart('\uFEFF').Split('\n'))
        {
            var pair = line.Split('#', 2)[0].Split(':', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2)
                continue;
            var key = pair[0].ToLowerInvariant();
            var value = pair[1];
            if (key == "user-agent")
            {
                if (inRules)
                    wildcard = app = inRules = false;
                wildcard |= value == "*";
                app |= value.Equals("WebNovelPack", StringComparison.OrdinalIgnoreCase);
                matched |= app;
                continue;
            }
            inRules = true;
            if (!app && !wildcard)
                continue;
            var target = app ? specific : all;
            if (key is "allow" or "disallow" && value.Length > 0)
                target.rules.Add((value, key == "allow"));
            if (key == "crawl-delay" && double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                && seconds > target.Delay)
                target.Delay = Math.Min(86400, seconds);
        }
        return matched ? specific : all;
    }

    public bool Allows(Uri url)
    {
        foreach (var (pattern, allow) in rules.OrderByDescending(x => x.Pattern.Length).ThenByDescending(x => x.Allow))
        {
            var match = "^" + Regex.Escape(pattern.TrimEnd('$')).Replace(@"\*", ".*") + (pattern.EndsWith('$') ? "$" : "");
            if (Regex.IsMatch(url.PathAndQuery, match, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                return allow;
        }
        return true;
    }
}
