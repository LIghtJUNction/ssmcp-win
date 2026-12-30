using System.IO;
using System.Security;

namespace Ssmcp.Windows;

internal interface IAutoStartStore
{
    string? GetValue(string name);
    void SetValue(string name, string value);
    void DeleteValue(string name);
}

internal sealed class AutoStartManager(IAutoStartStore store, string executablePath)
{
    internal const string RegistryKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ValueName = "SSMCP";
    internal const string AutoStartFlag = "--autostart";

    internal static string BuildCommand(string executablePath)
        => $"\"{executablePath}\" {AutoStartFlag}";

    internal static bool IsCommandEnabled(string? value, string? expectedExecutable = null)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var trimmed = value.Trim();
        if (string.IsNullOrWhiteSpace(expectedExecutable))
            return trimmed.Contains(AutoStartFlag, StringComparison.OrdinalIgnoreCase);

        var expected = BuildCommand(expectedExecutable);
        if (string.Equals(trimmed, expected, StringComparison.OrdinalIgnoreCase))
            return true;

        var exeName = Path.GetFileName(expectedExecutable);
        return trimmed.Contains(exeName, StringComparison.OrdinalIgnoreCase)
            && trimmed.Contains(AutoStartFlag, StringComparison.OrdinalIgnoreCase);
    }

    internal bool IsEnabled()
    {
        try
        {
            return IsCommandEnabled(store.GetValue(ValueName), executablePath);
        }
        catch (Exception error) when (error is SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
                throw new InvalidOperationException("无法确定 SSMCP.exe 路径，无法设置开机自启动。");
            store.SetValue(ValueName, BuildCommand(executablePath));
        }
        else
        {
            store.DeleteValue(ValueName);
        }
    }
}
