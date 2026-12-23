using Microsoft.Win32;

namespace Benson.Windows.UI;

/// <summary>Opens Benson when the person signs in to Windows, through their own Run key.</summary>
internal static class LaunchAtLogin
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Benson";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                return key?.GetValue(RunValueName) is string s && !string.IsNullOrWhiteSpace(s);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Throws when Windows refuses the change.</summary>
    public static void Set(bool enable)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                        ?? (enable ? Registry.CurrentUser.CreateSubKey(RunKeyPath) : null);
        if (!enable)
        {
            key?.DeleteValue(RunValueName, throwOnMissingValue: false);
            return;
        }
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) throw new InvalidOperationException("could not determine executable path");
        if (key is null) throw new InvalidOperationException("could not open Windows startup registry key");
        key.SetValue(RunValueName, $"\"{exePath}\"", RegistryValueKind.String);
    }
}
