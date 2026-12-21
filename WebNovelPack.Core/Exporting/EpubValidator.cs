using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;

namespace WebNovelPack.Core.Exporting;

internal static class EpubValidator
{
    public static void Validate(string path, int chapters, long maxBytes)
    {
        if (new FileInfo(path).Length > maxBytes)
            throw new InvalidDataException($"Book exceeds {maxBytes / 1_000_000d:g} MB. Choose smaller volumes.");

        using var zip = ZipFile.OpenRead(path);
        XNamespace opf = "http://www.idpf.org/2007/opf";
        using var stream = zip.GetEntry("EPUB/content.opf")!.Open();
        var package = XDocument.Load(stream);
        var manifest = package.Descendants(opf + "item").ToDictionary(
            item => (string)item.Attribute("id")!, item => (string)item.Attribute("href")!);
        var files = manifest.Values.ToHashSet();
        var order = package.Descendants(opf + "itemref").Select(item => manifest[(string)item.Attribute("idref")!]);
        var expected = Enumerable.Range(1, chapters).Select(i => $"chapter-{i}.xhtml").ToList();
        if (!order.Where(file => file.StartsWith("chapter-", StringComparison.Ordinal)).SequenceEqual(expected))
            throw new InvalidDataException("Incorrect spine order.");

        foreach (string file in files)
        {
            var entry = zip.GetEntry($"EPUB/{file}");
            if (entry == null || entry.Length == 0)
                throw new InvalidDataException($"Missing resource {file}.");
            if (!file.EndsWith(".xhtml", StringComparison.Ordinal))
                continue;

            using var page = entry.Open();
            var doc = XDocument.Load(page);
            var ids = doc.Descendants().Attributes("id").Select(a => a.Value).ToList();
            if (ids.Distinct().Count() != ids.Count)
                throw new InvalidDataException($"Duplicate identifiers in {file}.");
            foreach (var link in doc.Descendants().Attributes().Where(a => a.Name.LocalName is "src" or "href"))
            {
                if (link.Value.StartsWith('#') && ids.Contains(link.Value[1..]))
                    continue;
                if (files.Contains(link.Value))
                    continue;
                if (link.Name == "href" && Uri.TryCreate(link.Value, UriKind.Absolute, out var url) && url.Scheme is "https" or "http")
                    continue;
                throw new InvalidDataException($"Broken link in {file}: {link.Value}");
            }
            if (file == "nav.xhtml" &&
                !doc.Descendants(XName.Get("a", "http://www.w3.org/1999/xhtml")).Attributes("href").Select(a => a.Value).SequenceEqual(expected))
                throw new InvalidDataException("Incomplete table of contents.");
        }
        RunEpubCheck(path);
    }

    private static void RunEpubCheck(string path)
    {
        string? jar = Environment.GetEnvironmentVariable("EPUBCHECK_JAR");
        if (string.IsNullOrWhiteSpace(jar))
            return;

        string? home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (string.IsNullOrWhiteSpace(home) || !Path.IsPathFullyQualified(home) || !Path.IsPathFullyQualified(jar))
            throw new InvalidOperationException("Set JAVA_HOME and EPUBCHECK_JAR to absolute paths.");

        var start = new ProcessStartInfo(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"))
        {
            ArgumentList = { "-jar", jar, path },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start EPUBCheck.");
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(300_000))
        {
            process.Kill();
            process.WaitForExit();
            throw new TimeoutException("EPUBCheck timed out.");
        }
        if (process.ExitCode != 0)
        {
            string message = errors.GetAwaiter().GetResult();
            throw new InvalidDataException($"EPUBCheck failed. {message[..Math.Min(600, message.Length)]}");
        }
    }
}
