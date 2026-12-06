using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace KRLZPen.Core.Diagnostics;

public static partial class CrashLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024; // 2 MB cap with 1 backup rotation
    private static readonly object SyncLock = new();

    [GeneratedRegex(@"([?&](?:auth|key|access_token|id_token|refresh_token)=)[^&\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex QuerySecretRegex();

    [GeneratedRegex(@"(Bearer\s+)[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerSecretRegex();

    [GeneratedRegex(@"(""(?:idToken|refreshToken|id_token|refresh_token|password)""\s*:\s*"")[^""]*""", RegexOptions.IgnoreCase)]
    private static partial Regex JsonSecretRegex();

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

    public static string RedactSecrets(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        string s = QuerySecretRegex().Replace(input, "$1[REDACTED]");
        s = BearerSecretRegex().Replace(s, "$1[REDACTED]");
        s = JsonSecretRegex().Replace(s, "$1[REDACTED]\"");
        return s;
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
            sb.AppendLine($"Context   : {RedactSecrets(context)}");
            sb.AppendLine($"Type      : {ex.GetType().FullName}");
            sb.AppendLine($"Message   : {RedactSecrets(ex.Message)}");
            sb.AppendLine("StackTrace:");
            sb.AppendLine(RedactSecrets(ex.ToString()));
            sb.AppendLine();

            lock (SyncLock)
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length >= MaxLogBytes)
                    {
                        string backup = path + ".old";
                        File.Move(path, backup, overwrite: true);
                    }
                }
                catch
                {
                    // Ignore rotation error
                }

                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Never throw from crash logger itself
        }
    }
}
