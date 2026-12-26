namespace TypoSwitch;

internal static class AppLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Sync = new();

    public static string FilePath => Path.Combine(AppConfig.DirectoryPath, "log.txt");

    public static void Info(string message) => Write("INFO", message, null);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(AppConfig.DirectoryPath);
                RotateIfNeeded();

                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
                if (ex is not null)
                    line += Environment.NewLine + ex;

                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Журнал не должен ронять программу.
        }
    }

    private static void RotateIfNeeded()
    {
        if (!File.Exists(FilePath))
            return;

        var info = new FileInfo(FilePath);
        if (info.Length < MaxBytes)
            return;

        var backup = FilePath + ".old";
        if (File.Exists(backup))
            File.Delete(backup);
        File.Move(FilePath, backup);
    }
}
