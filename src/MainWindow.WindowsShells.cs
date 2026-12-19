using System.IO;
using System.Windows;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private readonly WindowsShellPreference shellPreference;
    private WindowsShells? savedShells;
    private WindowsShells supportedShells;
    private bool freshDefaultShellProfile;
    // Unknown (e.g. missing CLI or a failed identity read) is not a clean profile.
    private bool? existingShellIdentity;

    private async Task RefreshShellCapabilities()
    {
        try
        {
            supportedShells = WindowsShellPublication.Capabilities(
                await cli.RunAsync([WindowsShellPublication.CapabilityFlag]));
        }
        catch (InvalidOperationException) { supportedShells = WindowsShells.None; }
        catch (System.ComponentModel.Win32Exception) { supportedShells = WindowsShells.None; }
    }

    private WindowsShells ShellPreferenceDefault() => savedShells ??
        (freshDefaultShellProfile && existingShellIdentity == false ? WindowsShells.PowerShell : WindowsShells.None);

    private WindowsShells SelectedShells() => supportedShells & (UseInput.IsChecked == true
        ? savedShells.GetValueOrDefault() : ShellPreferenceDefault());

    private void LoadShellPreferences()
    {
        var preference = ShellPreferenceDefault();
        PreferPowerShell.IsChecked = preference.HasFlag(WindowsShells.PowerShell);
        PreferCmd.IsChecked = preference.HasFlag(WindowsShells.Cmd);
    }

    private void SaveShellPreferences(object sender, RoutedEventArgs e)
    {
        var chosen = WindowsShellPublication.Choices(PreferCmd.IsChecked == true, PreferPowerShell.IsChecked == true);
        try
        {
            shellPreference.Save(chosen);
            savedShells = chosen;
            Notify("终端首选项已保存。已启动的线路不变。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Notify("未能保存终端首选项；原设置没有改变。", true);
        }
    }
}
