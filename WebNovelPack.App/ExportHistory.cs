using System.Diagnostics;
using Avalonia.Input.Platform;

namespace WebNovelPack.App;

public partial class MainWindow
{
    private void ShowHistory(List<Novel> books, List<string>? files = null)
    {
        var panel = Stack(14);
        var entries = books.SelectMany(n => n.History).OrderByDescending(e => e.Date)
            .Where(e => files == null || files.Contains(e.Path));
        foreach (var entry in entries)
        {
            string path = entry.Path;
            var buttons = Row(10, Command("Open folder", () =>
            {
                var folder = Path.GetDirectoryName(path);
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("The export folder was moved or removed.");
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }), ActionButton("Copy path", async () =>
            {
                await Clipboard!.SetTextAsync(path);
                Notice.Text = "Path copied.";
            }));
            if (OperatingSystem.IsWindows())
                buttons.Children.Add(Command("Select in Explorer", () =>
                {
                    if (!File.Exists(path)) throw new FileNotFoundException("The file was moved or removed.");
                    Process.Start("explorer.exe", $"/select,\"{path}\"");
                }));
            panel.Children.Add(Card(Stack(10, Line(Path.GetFileName(path), 16, bold: true),
                Label($"{entry.Date.LocalDateTime:g}    ·    {entry.Count:N0} chapters", 13, Muted), buttons)));
        }
        var actions = Row(10);
        if (books.Count == 1) actions.Children.Add(Command(files == null ? "Chapters" : "Another volume", () => ShowDetails(books[0])));
        if (panel.Children.Count > 0)
            actions.Children.Add(Command("Open Send to Kindle", () =>
                Process.Start(new ProcessStartInfo("https://www.amazon.com/sendtokindle") { UseShellExecute = true }), true));
        ShowPage(4, files == null ? "Exports" : "Export complete",
            panel.Children.Count == 0 ? Empty("Exports", "No exports yet", "Choose chapters from your library to create an EPUB.") : Scroll(panel), actions);
    }
}
