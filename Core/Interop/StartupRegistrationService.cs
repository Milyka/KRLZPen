using System.IO;
using Microsoft.Win32;

namespace KRLZPen.Core.Interop;

/// <summary>
/// Manages optional per-user Windows Startup registration under
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run (off by default, no elevation required).
/// </summary>
public static class StartupRegistrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "KRLZPen";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var raw = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(raw);
        }
        catch
        {
            return false;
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
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                    return false;

                // Never register bare dotnet.exe when launched via `dotnet KRLZPen.dll`
                string fileName = Path.GetFileName(exePath);
                string command;
                if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    string dllPath = Path.Combine(AppContext.BaseDirectory, "KRLZPen.dll");
                    if (!File.Exists(dllPath))
                        return false;
                    command = $"\"{exePath}\" \"{dllPath}\"";
                }
                else
                {
                    command = $"\"{exePath}\"";
                }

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
}
