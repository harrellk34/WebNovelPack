using System.Text;
using System.Text.RegularExpressions;
using WebNovelPack.Core.Models;

namespace WebNovelPack.Core.Exporting;

public static partial class VolumePlanner
{
    public static string FileName(string template, string title, int number, List<Chapter> chapters) =>
        template.Replace("{volume}", number.ToString("D2"))
            .Replace("{first}", chapters.First().Order.ToString())
            .Replace("{last}", chapters.Last().Order.ToString())
            .Replace("{title}", title.Replace('/', '-').Replace('\\', '-'));

    public static (long Words, long Minutes, long Bytes) Estimate(BookProject book)
    {
        long words = 0;
        long bytes = Overhead(book);
        var images = new HashSet<string>();
        foreach (var chapter in book.Chapters)
        {
            var size = Measure(book, chapter, images);
            words += size.Words;
            bytes += size.Bytes;
        }
        return (words, (words + 219) / 220, bytes);
    }

    public static List<List<Chapter>> Split(BookProject book, int mode, int limit)
    {
        if (mode is >= 2 and <= 5 && limit <= 0)
            throw new ArgumentException("Enter a positive volume limit.");

        var volumes = new List<List<Chapter>>();
        var current = new List<Chapter>();
        long bytes = Overhead(book);
        long words = 0;
        long maxBytes = mode == 5 ? Math.Min(190, limit) * 1_000_000L : 190_000_000;
        var images = new HashSet<string>();
        foreach (var chapter in book.Chapters.OrderBy(c => c.Order))
        {
            var size = Measure(book, chapter, images);
            bool boundary = mode switch
            {
                1 => current.Count > 0 && current[^1].Volume != chapter.Volume,
                2 => current.Count >= limit,
                3 => words + size.Words > limit,
                4 => words + size.Words > 220L * limit,
                6 => chapter.BreakBefore,
                _ => false
            };

            if (current.Count > 0 && (boundary || bytes + size.Bytes > maxBytes))
            {
                volumes.Add(current);
                current = [];
                bytes = Overhead(book);
                words = 0;
                images.Clear();
                size = Measure(book, chapter, images);
            }
            current.Add(chapter);
            words += size.Words;
            bytes += size.Bytes;
        }
        if (current.Count > 0)
            volumes.Add(current);
        return volumes;
    }

    private static long Overhead(BookProject book) => 8192L + (book.Cover?.Length ?? 0);

    private static (long Words, long Bytes) Measure(BookProject book, Chapter chapter, HashSet<string> images)
    {
        long bytes = 1024L + Encoding.UTF8.GetByteCount(chapter.HtmlBody);
        if (book.Style.KeepImages && book.Images.Count > 0)
            foreach (var url in ChapterFormatter.ImageUrls(chapter))
                if (images.Add(url) && book.Images.TryGetValue(url, out var image))
                    bytes += image.Length;
        return (Word().Count(Tags().Replace(chapter.HtmlBody, " ")), bytes);
    }

    [GeneratedRegex("<[^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex Tags();

    [GeneratedRegex(@"\S+")]
    private static partial Regex Word();
}
