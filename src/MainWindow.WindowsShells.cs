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
        if (!closing)
            UpdateShellChoices();
    }

    private void UpdateShellChoices()
    {
        var initial = WindowsShellPublication.Initial(supportedShells, savedShells,
            freshDefaultShellProfile && existingShellIdentity == false && UseInput.IsChecked != true);
        WindowsShellPanel.Visibility = supportedShells == WindowsShells.None
            ? Visibility.Collapsed : Visibility.Visible;
        PublishCmd.Visibility = (supportedShells & WindowsShells.Cmd) != 0
            ? Visibility.Visible : Visibility.Collapsed;
        PublishPowerShell.Visibility = (supportedShells & WindowsShells.PowerShell) != 0
            ? Visibility.Visible : Visibility.Collapsed;
        PublishCmd.IsChecked = (initial & WindowsShells.Cmd) != 0;
        PublishPowerShell.IsChecked = (initial & WindowsShells.PowerShell) != 0;
        ArrangeStage();
    }

    private WindowsShells ReviewedShells() => supportedShells & WindowsShellPublication.Choices(
        PublishCmd.IsChecked == true, PublishPowerShell.IsChecked == true);

    private void ChangeShellChoices(object sender, RoutedEventArgs e)
    {
        savedShells = ReviewedShells() | (savedShells.GetValueOrDefault() & ~supportedShells);
        try { shellPreference.Save(savedShells.Value); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Notify("未能保存命令选择；本次仍按当前勾选发布。", true);
        }
    }
}
