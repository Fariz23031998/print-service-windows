namespace PrintService.Config;

public static class AppLog
{
    private static readonly object Gate = new();

    public static event Action<string>? LineWritten;

    public static string TodayFile => Path.Combine(AppPaths.LogDirectory, $"{DateTime.Now:yyyy-MM-dd}.log");

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? exception = null)
    {
        var text = exception is null ? message : $"{message}: {exception}";
        Write("ERROR", text);
    }

    public static string Tail(int maxLines = 200)
    {
        try
        {
            if (!File.Exists(TodayFile)) return "";
            var lines = File.ReadAllLines(TodayFile);
            var start = Math.Max(0, lines.Length - maxLines);
            return string.Join(Environment.NewLine, lines[start..]);
        }
        catch
        {
            return "";
        }
    }

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss} [{level}] {message}";
        lock (Gate)
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            File.AppendAllText(TodayFile, line + Environment.NewLine);
        }
        LineWritten?.Invoke(line);
    }
}
