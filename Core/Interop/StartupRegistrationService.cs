using System.IO;
using Microsoft.Win32;

namespace KRLZPen.Core.Interop;

/// <summary>
/// Manages optional per-user Windows Startup registration under
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run (off by default, no elevation required).
/// Passes --startup so auto-start boots quietly into Click-Through Mode and refreshes moved portable paths.
/// </summary>
public static class StartupRegistrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "KRLZPen";
    public const string StartupArg = "--startup";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var raw = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string? targetPath = ExtractFirstQuotedPath(raw);
            return !string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Refreshes the registered executable path (and --startup argument) on startup if a user
    /// already enabled "Start with Windows" and later moved the portable KRLZPen.exe to a new folder.
    /// </summary>
    public static void RefreshRegisteredPathIfPresent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var raw = key?.GetValue(ValueName) as string;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                string? expected = BuildStartupCommand();
                if (!string.IsNullOrEmpty(expected) && !string.Equals(raw, expected, StringComparison.Ordinal))
                    SetEnabled(true);
            }
        }
        catch
        {
            // Ignore read-only environments
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
                return false;

            if (enabled)
            {
                string? command = BuildStartupCommand();
                if (string.IsNullOrEmpty(command))
                    return false;

                key.SetValue(ValueName, command, RegistryValueKind.String);
                return true;
            }

            if (key.GetValue(ValueName) is not null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? BuildStartupCommand()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return null;

        string fileName = Path.GetFileName(exePath);
        if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            string dllPath = Path.Combine(AppContext.BaseDirectory, "KRLZPen.dll");
            if (!File.Exists(dllPath))
                return null;
            return $"\"{exePath}\" \"{dllPath}\" {StartupArg}";
        }

        return $"\"{exePath}\" {StartupArg}";
    }

    private static string? ExtractFirstQuotedPath(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote] : null;
        }

        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }
}
