using System.IO;
using System.Text;

namespace KRLZPen.Core.Diagnostics;

public static class CrashLogger
{
    private static readonly object SyncLock = new();

    public static string LogFilePath
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KRLZPen");
            return Path.Combine(dir, "crash.log");
        }
    }

    public static void LogException(string context, Exception? ex)
    {
        if (ex is null)
            return;

        try
        {
            string path = LogFilePath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var sb = new StringBuilder();
            sb.AppendLine("======================================================================");
            sb.AppendLine($"Timestamp : {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
            sb.AppendLine($"Context   : {context}");
            sb.AppendLine($"Type      : {ex.GetType().FullName}");
            sb.AppendLine($"Message   : {ex.Message}");
            sb.AppendLine("StackTrace:");
            sb.AppendLine(ex.ToString());
            sb.AppendLine();

            lock (SyncLock)
            {
                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Never throw from crash logger itself
        }
    }
}
