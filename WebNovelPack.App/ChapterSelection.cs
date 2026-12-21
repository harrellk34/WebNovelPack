namespace WebNovelPack.App;

internal sealed class ChapterSelection(Novel novel)
{
    public HashSet<string> Ids { get; private set; } = novel.Chapters.Where(c => !c.Exported && (!c.Missing || c.Downloaded)).Select(c => c.Id).ToHashSet();

    public void Replace(IEnumerable<ChapterInfo> chapters) => Ids = chapters.Select(c => c.Id).ToHashSet();

    public void SelectRanges(string ranges)
    {
        var result = new HashSet<string>();
        foreach (var range in ranges.Split(','))
        {
            var parts = range.Split('-', StringSplitOptions.TrimEntries);
            if (!int.TryParse(parts[0], out int first) || first < 1 || parts.Length > 2)
                throw new ArgumentException("Enter chapter positions, for example 1-5,8,12-");
            int last = first;
            if (parts.Length == 2)
            {
                if (parts[1] == "") last = novel.Chapters.Count;
                else if (!int.TryParse(parts[1], out last)) throw new ArgumentException("Invalid range end.");
            }
            if (first > last || last > novel.Chapters.Count)
                throw new ArgumentException($"Choose positions from 1 to {novel.Chapters.Count}.");
            for (int position = first; position <= last; position++) result.Add(novel.Chapters[position - 1].Id);
        }
        Ids = result;
    }
}
