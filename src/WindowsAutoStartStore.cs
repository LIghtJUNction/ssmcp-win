using System.IO;
using Microsoft.Win32;

namespace Ssmcp.Windows;

internal sealed class WindowsRegistryAutoStartStore : IAutoStartStore
{
    internal static AutoStartManager CreateDefault()
    {
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SSMCP.exe");
        return new AutoStartManager(new WindowsRegistryAutoStartStore(), exe);
    }

    public string? GetValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(AutoStartManager.RegistryKeyPath, writable: false);
        return key?.GetValue(name) as string;
    }

    public void SetValue(string name, string value)
    {
        using var key = Registry.CurrentUser.OpenSubKey(AutoStartManager.RegistryKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(AutoStartManager.RegistryKeyPath, writable: true)
            ?? throw new InvalidOperationException("无法打开 Windows 启动项注册表键。");
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void DeleteValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(AutoStartManager.RegistryKeyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}
