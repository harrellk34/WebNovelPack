using Avalonia;

namespace WebNovelPack.App;

class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject, "Unhandled");
        TaskScheduler.UnobservedTaskException += (_, e) => CrashLog.Write(e.Exception, "Background task");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // The Avalonia designer also calls this entry point.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
