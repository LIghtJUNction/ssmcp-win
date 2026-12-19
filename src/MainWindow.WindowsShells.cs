using System.Text.Json;
using System.Windows;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private WindowsShells supportedShells;
    private WindowsShells configuredShells;
    private bool supportsShellConfig;
    private bool writableShellConfig;
    private bool freshDefaultShellProfile;
    private string? shellConfigSource;

    private async Task RefreshShellCapabilities()
    {
        try
        {
            supportedShells = WindowsShellPublication.Capabilities(
                await cli.RunAsync([WindowsShellPublication.CapabilityFlag]));
        }
        catch (InvalidOperationException) { supportedShells = WindowsShells.None; }
        catch (System.ComponentModel.Win32Exception) { supportedShells = WindowsShells.None; }
        LoadShellPreferences();
    }

    private WindowsShells SelectedShells() =>
        supportsShellConfig && UseInput.IsChecked != true && LaunchConfig.Lines(Overrides.Text).Length == 0
            ? supportedShells & configuredShells : WindowsShells.None;

    private void ReadShellConfig(JsonElement tree)
    {
        supportsShellConfig = tree.TryGetProperty("capabilities", out var capabilities)
            && IsTrue(capabilities, "windows_terminal_config")
            && tree.TryGetProperty("windows_terminal", out var section) && section.ValueKind == JsonValueKind.Object;
        var policy = supportsShellConfig ? tree.GetProperty("windows_terminal") : default;
        var effective = supportsShellConfig && policy.TryGetProperty("effective", out var value) ? value : default;
        var fresh = supportsShellConfig && IsTrue(policy, "fresh_default_available");
        freshDefaultShellProfile = fresh && WindowsShellPublication.SameLocalPath(config, defaultConfig);
        configuredShells = fresh && !freshDefaultShellProfile ? WindowsShells.None
            : WindowsShellPublication.Choices(IsTrue(effective, "cmd"), IsTrue(effective, "powershell"));
        writableShellConfig = supportsShellConfig && IsTrue(policy, "editable");
        shellConfigSource = supportsShellConfig ? policy.Text("source_file") : null;
        LoadShellPreferences();
    }

    private static bool IsTrue(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private void LoadShellPreferences()
    {
        PreferPowerShell.IsChecked = freshDefaultShellProfile || configuredShells.HasFlag(WindowsShells.PowerShell);
        PreferPowerShell.Content = freshDefaultShellProfile ? "PowerShell（默认）" : "PowerShell";
        PreferCmd.IsChecked = configuredShells.HasFlag(WindowsShells.Cmd);
        PreferPowerShell.IsEnabled = writableShellConfig;
        PreferCmd.IsEnabled = writableShellConfig;
        SaveShellPreferencesButton.IsEnabled = writableShellConfig;
        ShellConfigStatus.Text = !supportsShellConfig ? "当前 CLI 版本不支持从配置编辑终端；不会写入不兼容配置。"
            : shellConfigSource is not null && !writableShellConfig ? $"由配置片段设置：{shellConfigSource}"
            : freshDefaultShellProfile ? "新配置推荐仅启用 PowerShell。保存后才写入配置，不会自动发布。"
            : shellConfigSource is null ? "当前配置未启用终端。可在此选择后保存到 TOML。"
            : "来自当前 TOML 配置；修改不影响已启动的线路。";
    }

    private async void SaveShellPreferences(object sender, RoutedEventArgs e)
    {
        if (!writableShellConfig || config is null || revision is null || busy) return;
        if (Unsaved)
        {
            Notify("请先保存或撤销 TOML 页未保存的修改。", true);
            return;
        }
        var path = config;
        var cmd = PreferCmd.IsChecked == true;
        var powershell = PreferPowerShell.IsChecked == true;
        var request = JsonSerializer.Serialize(new {
            revision, cmd, powershell, initialize_fresh = freshDefaultShellProfile && !cmd && powershell
        });
        await Perform(async () =>
        {
            await ConfigCommand(["config", "terminal"], request);
            await SelectConfig(path);
            Notify("终端设置已写入当前配置。已启动的线路不变。");
        });
    }
}
