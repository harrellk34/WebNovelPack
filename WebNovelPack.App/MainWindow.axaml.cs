using System.Text.Json;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Styling;
using WebNovelPack.Core.Sources;

namespace WebNovelPack.App;

public partial class MainWindow : Window
{
    private static readonly string DataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebNovelPack");
    private static readonly string PreferencesPath = Path.Combine(DataFolder, "preferences.json");
    private static readonly string[] Pages = ["Library", "Add novel", "Downloads", "Updates", "Exports", "Settings"];
    private static readonly string[] Shelves = ["Reading", "Plan to Read", "Completed", "On Hold", "Dropped", "Archived"];

    private sealed class Preferences
    {
        public bool Light { get; set; }
        public bool List { get; set; }
        public int CoverWidth { get; set; } = 166;
        public bool Dates { get; set; } = true;
        public int Delay { get; set; } = 4;
    }

    private Preferences preferences = new();
    private LibraryStore store = null!;
    private NovelSource source = null!;
    private List<Novel> novels = [];
    private readonly List<Button> links = [];
    private int page;
    private TextBox? search;
    private IBrush Muted => Ink(preferences.Light ? "#536373" : "#A3B2C4");
    private IBrush Accent => Ink(preferences.Light ? "#006B61" : "#64DDC5");
    private IBrush Amber => Ink(preferences.Light ? "#965100" : "#FFC36A");
    private IBrush Danger => Ink(preferences.Light ? "#AC2238" : "#FF8892");
    private IBrush Surface => Ink(preferences.Light ? "#FFFFFF" : "#202832");
    private IBrush Selected => Ink(preferences.Light ? "#D3F3ED" : "#1F3D40");

    public MainWindow()
    {
        InitializeComponent();
        Opened += async (_, _) => await Guard(async () =>
        {
            await Task.Run(() =>
            {
                store = new LibraryStore(Path.Combine(DataFolder, "library.db"));
                if (File.Exists(PreferencesPath))
                {
                    try { preferences = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferencesPath)) ?? new(); }
                    catch (JsonException) { preferences = new(); }
                }
                source = new NovelSource(Math.Clamp(preferences.Delay, 3, 60));
            });
            ApplyTheme();
            await Navigate(0);
            if (Pending > 0) StartQueue();
        });
        StopCheck.Click += (_, _) => checkCancellation?.Cancel();
        Closed += (_, _) =>
        {
            downloads?.Cancel();
            checkCancellation?.Cancel();
        };
        KeyDown += async (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Control || Busy.IsVisible || links.Count == 0) return;
            if (e.Key == Key.F) search?.Focus();
            if (e.Key == Key.N) await Guard(() => Navigate(1));
            if (e.Key == Key.L) await Guard(() => Navigate(0));
        };
    }

    private void ApplyTheme()
    {
        RequestedThemeVariant = preferences.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        Background = Ink(preferences.Light ? "#F3F6F8" : "#131921");
        Rail.Background = Ink(preferences.Light ? "#E5EBF0" : "#10151C");
        Foreground = Ink(preferences.Light ? "#172634" : "#EFF4FA");
        Notice.Foreground = Accent;
        links.Clear();
        Navigation.Children.Clear();
        LowerRail.Children.Clear();
        foreach (var name in Pages)
        {
            int index = links.Count;
            var link = ActionButton(name, () => Navigate(index), icon: name);
            link.Classes.Add("flat");
            link.Height = 43;
            links.Add(link);
            (index == 5 ? LowerRail : Navigation).Children.Add(link);
        }
        LowerRail.Children.Add(Label("   Version 1.3", 12, Muted));
    }

    private Task SavePreferences() => Task.Run(() =>
    {
        File.WriteAllText(PreferencesPath + ".tmp", JsonSerializer.Serialize(preferences));
        File.Move(PreferencesPath + ".tmp", PreferencesPath, true);
    });

    private async Task Guard(Func<Task> action, string operation = "Navigation")
    {
        if (Busy.IsVisible) return;
        Busy.IsVisible = true;
        Rail.IsEnabled = Heading.IsEnabled = Body.IsEnabled = false;
        Notice.Foreground = Accent;
        Notice.Text = "";
        CrashLog.Operation = operation;
        try { await action(); }
        catch (OperationCanceledException) { Notice.Text = "Check stopped or timed out."; }
        catch (Exception error) { CrashLog.Write(error, operation); Notice.Foreground = Danger; Notice.Text = error.Message; }
        finally
        {
            Rail.IsEnabled = Heading.IsEnabled = Body.IsEnabled = true;
            Busy.IsVisible = false;
            CrashLog.Operation = "Viewing";
        }
    }

    private Button ActionButton(string title, Func<Task> action, bool primary = false, string? icon = null)
    {
        var color = primary ? Ink("#092A29") : Foreground!;
        var button = new Button { Content = icon == null ? title : Row(10, Icon(icon, color), Label(title)) };
        if (primary)
        {
            button.Background = Ink("#5EDBC3");
            button.Foreground = color;
        }
        button.Click += async (_, _) => await Guard(action, title);
        return button;
    }

    private Button Command(string title, Action action, bool primary = false, string? icon = null) =>
        ActionButton(title, () => { action(); return Task.CompletedTask; }, primary, icon);

    private Border Card(Control child, int padding = 20) => new()
    {
        Background = Surface,
        CornerRadius = new CornerRadius(9),
        Padding = new Thickness(padding),
        Child = child
    };

    private Control Field(string caption, Control input) => Stack(6, Label(caption, 13, Muted), input);

    private Action? rememberScroll;
    private readonly Dictionary<string, Vector> offsets = [];

    private void RememberScroll(string key, Control content)
    {
        ScrollViewer? Viewer() => content as ScrollViewer ?? content.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        rememberScroll = () => offsets[key] = Viewer()?.Offset ?? default;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (offsets.TryGetValue(key, out var offset) && Viewer() is { } viewer)
                viewer.Offset = offset;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void ShowPage(int index, string title, Control content, Control? actions = null)
    {
        rememberScroll?.Invoke();
        rememberScroll = null;
        page = index;
        CrashLog.Screen = Pages[index];
        foreach (var link in links) link.Background = link == links[index] ? Selected : Brushes.Transparent;
        Heading.Content = Columns("*,Auto", Line(title, 26, bold: true), actions ?? new Border());
        Body.Content = content;
        if (search != null && !content.GetVisualDescendants().Contains(search)) search = null;
    }

    private async Task Navigate(int index)
    {
        search = null;
        if (index is not (1 or 5)) novels = await Task.Run(() => store.All());
        switch (index)
        {
            case 0: ShowLibrary(); break;
            case 1: ShowAdd(); break;
            case 2: ShowDownloads(); break;
            case 3: ShowUpdates(); break;
            case 4: ShowHistory(novels); break;
            case 5: ShowSettings(); break;
        }
    }
}
