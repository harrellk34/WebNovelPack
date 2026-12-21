namespace WebNovelPack.App;

internal static class CrashLog
{
    public static volatile string Screen = "Startup";
    public static volatile string Operation = "Startup";
    private static readonly object Gate = new();

    public static void Write(object error, string context)
    {
        try
        {
            var now = DateTimeOffset.Now;
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WebNovelPack", "Logs");
            lock (Gate)
            {
                Directory.CreateDirectory(path);
                File.AppendAllText(Path.Combine(path, $"{now:yyyy-MM-dd}.log"),
                    $"{now:O} WebNovelPack {typeof(Program).Assembly.GetName().Version} " +
                    $"thread {Environment.CurrentManagedThreadId} | {Screen} | {Operation} | {context}\n{error}\n\n");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine(ex);
        }
    }
}
