using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private bool pluginsAvailable;
    private bool pluginListLoaded;

    private void ClearPluginView()
    {
        pluginsAvailable = false;
        pluginListLoaded = false;
        PluginCatalog.ItemsSource = null;
        InstalledPlugins.ItemsSource = null;
        PluginState.Text = "请选择配置并刷新插件。";
        UpdatePluginButtons();
    }

    private void UpdatePluginButtons()
    {
        if (PluginSearchButton is null || PluginInstallButton is null || PluginWindowsInstallButton is null || PluginCatalog is null || InstalledPlugins is null) return;
        var official = PluginCatalog.SelectedItem as PluginEntry;
        var installed = InstalledPlugins.SelectedItem as PluginEntry;
        var known = (InstalledPlugins.ItemsSource as PluginEntry[]) ?? [];
        PluginSearchButton.IsEnabled = pluginsAvailable;
        PluginImportButton.IsEnabled = pluginsAvailable && pluginListLoaded;
        PluginInspectCatalogButton.IsEnabled = pluginsAvailable && official is not null;
        PluginInstallButton.IsEnabled = pluginsAvailable && pluginListLoaded && official is not null
            && !known.Any(row => row.Id == official.Id);
        PluginWindowsInstallButton.IsEnabled = PluginInstallButton.IsEnabled && official?.Id == "desktop-commander";
        PluginInspectInstalledButton.IsEnabled = pluginsAvailable && installed is not null;
        PluginEnableButton.IsEnabled = pluginsAvailable && installed?.Enabled == false;
        PluginDisableButton.IsEnabled = pluginsAvailable && installed?.Enabled == true;
        PluginUpdateButton.IsEnabled = pluginsAvailable && installed is not null;
        PluginRemoveButton.IsEnabled = pluginsAvailable && installed is not null;
    }

    private void PluginSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePluginButtons();

    private async Task RefreshPluginView()
    {
        if (config is null) return;
        pluginsAvailable = pluginListLoaded = false;
        PluginCatalog.ItemsSource = null;
        InstalledPlugins.ItemsSource = null;
        PluginState.Text = "正在读取插件注册表与配置…";
        UpdatePluginButtons();
        // Feature-probe the actual bundled binary: historical version 0.30.1 alone does not establish support.
        var probe = await cli.RunAsync(["plugin", "--help"], DefaultAwareConfig(config));
        if (probe.ExitCode != 0 || !probe.Output.Contains("plugin COMMAND", StringComparison.Ordinal)
            || !probe.Output.Contains("--registry", StringComparison.Ordinal))
        {
            PluginState.Text = "当前内置 CLI 不支持此插件接口。请检查新版应用；未更改任何配置。";
            return;
        }
        pluginsAvailable = true;
        try
        {
            PluginCatalog.ItemsSource = PluginManagement.Entries(
                (await ConfigCommand(PluginManagement.Search(PluginQuery.Text))).Json(), false);
            InstalledPlugins.ItemsSource = PluginManagement.Entries(
                (await ConfigCommand(PluginManagement.List())).Json(), true);
            pluginListLoaded = true;
            PluginState.Text = "官方预设与磁盘配置已读取。已启用仅代表配置状态；未探测服务是否运行。";
        }
        catch
        {
            PluginState.Text = "无法完整读取插件列表；配置操作已禁用，请刷新重试。";
            throw;
        }
        finally { UpdatePluginButtons(); }
    }

    private async void RefreshPlugins(object sender, RoutedEventArgs e) => await Perform(RefreshPluginView);

    private void EnsurePluginMutation()
    {
        if (!pluginsAvailable || !pluginListLoaded || config is null)
            throw new InvalidOperationException("请先读取当前配置的插件列表。");
        if (Unsaved)
            throw new InvalidOperationException("主配置有未保存的修改，请保存或撤销后再操作插件。");
    }

    private async Task<PluginManifest> ReadPlugin(string[] args)
        => PluginManagement.Manifest((await ConfigCommand(args)).Json());

    private bool ReviewPlugin(string title, PluginManifest manifest, string explanation, string action)
    {
        var reminder = manifest.Id == "desktop-commander"
            ? "\nWindows：npm 通常只安装 desktop-commander.cmd。裸命令不保证可运行；请自行审核安装、检查 PATH，"
              + "必要时复制清单并将 command 改为可用的 .cmd 路径，再导入。应用不会安装依赖或探测工具。"
            : "";
        var dialog = new FormDialog(this, title, explanation + reminder, action);
        var field = dialog.TextField("实际清单（只读）", manifest.Review, multiline: true);
        field.IsReadOnly = true;
        field.TextWrapping = TextWrapping.Wrap;
        field.MaxHeight = 290;
        return dialog.ShowDialog() == true;
    }

    private async void InspectCatalogPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (!pluginsAvailable || PluginCatalog.SelectedItem is not PluginEntry row) return;
        var manifest = await ReadPlugin(PluginManagement.Inspect(row.Id, registry: true));
        ReviewPlugin("官方插件清单", manifest, "预览不会运行插件或修改配置。", "关闭");
    });

    private async void InspectInstalledPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (!pluginsAvailable || InstalledPlugins.SelectedItem is not PluginEntry row) return;
        var manifest = await ReadPlugin(PluginManagement.Inspect(row.Id));
        ReviewPlugin("已安装插件清单", manifest, row.Status + "；来源文件：" + row.Path, "关闭");
    });

    private async void InstallCatalogPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        EnsurePluginMutation();
        if (PluginCatalog.SelectedItem is not PluginEntry row) return;
        var manifest = await ReadPlugin(PluginManagement.Inspect(row.Id, registry: true));
        if (ReviewPlugin("安装官方插件", manifest, "仅写入默认禁用的配置片段；不安装软件、不启动进程。", "禁用状态安装"))
            await ChangePlugin(PluginManagement.Install(row.Id), "插件已安装，保持禁用。");
    });

    private async void InstallWindowsNpmPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        EnsurePluginMutation();
        if (PluginCatalog.SelectedItem is not PluginEntry { Id: "desktop-commander" }) return;
        var official = await ReadPlugin(PluginManagement.Inspect("desktop-commander", registry: true));
        var variant = PluginManagement.WindowsNpmVariant(official);
        var temp = Directory.CreateTempSubdirectory("ssmcp-plugin-win-");
        try
        {
            var path = Path.Combine(temp.FullName, "manifest.json");
            File.WriteAllText(path, variant, new UTF8Encoding(false));
            var manifest = await ReadPlugin(PluginManagement.InspectFile(path));
            if (!ReviewPlugin("安装 Windows npm 清单", manifest,
                "这是官方预设的 Windows .cmd 命令变体；不安装 npm 软件、不运行程序。请先自行审核并确认 PATH。", "禁用状态安装")) return;
            await ChangePlugin(PluginManagement.InstallFile(path), "Windows npm 清单已安装，保持禁用。");
        }
        finally { temp.Delete(true); }
    });

    private async void ImportPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        EnsurePluginMutation();
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择本地插件 JSON 清单", Filter = "插件清单 (*.json)|*.json", CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true) return;
        var manifest = await ReadPlugin(PluginManagement.InspectFile(picker.FileName));
        var installed = (InstalledPlugins.ItemsSource as PluginEntry[])?.SingleOrDefault(row => row.Id == manifest.Id);
        if (installed is null)
        {
            if (!ReviewPlugin("导入本地插件", manifest, "仅安装经 CLI 校验且刚刚审阅的清单；默认禁用。", "禁用状态安装")) return;
        }
        else if (!ReviewPlugin("更新本地插件", manifest, $"当前安装：{installed.Version}（{installed.Status}）。"
            + "仅替换经 CLI 校验且刚刚审阅的配置清单，保留配置的启用状态；在线发布端可能重新加载。", "确认更新")) return;
        // Use the reviewed canonical JSON, not the original path which might change while the dialog is open.
        var temp = Directory.CreateTempSubdirectory("ssmcp-plugin-review-");
        try
        {
            var path = Path.Combine(temp.FullName, "manifest.json");
            File.WriteAllText(path, manifest.Json, new UTF8Encoding(false));
            if (installed is null)
                await ChangePlugin(PluginManagement.InstallFile(path), "本地插件已导入，保持禁用。");
            else
                await ChangePlugin(PluginManagement.UpdateFile(manifest.Id, path), "本地插件配置已更新；实际运行状态未知。");
        }
        finally { temp.Delete(true); }
    });

    private async void EnablePlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        EnsurePluginMutation();
        if (InstalledPlugins.SelectedItem is not PluginEntry { Enabled: false } row) return;
        var manifest = await ReadPlugin(PluginManagement.Inspect(row.Id));
        if (!ReviewPlugin("启用插件", manifest,
            "此操作允许发布端按需执行清单声明的 MCP 程序。程序拥有发布端用户权限，不是沙箱。"
            + "已在线的发布端可能重新加载配置；此操作并不证明服务正在运行。", "确认启用")) return;
        // Detect changes made outside the GUI during review. The CLI independently checks conflicts during mutation.
        var current = await ReadPlugin(PluginManagement.Inspect(row.Id));
        if (manifest.Json != current.Json)
            throw new InvalidOperationException("审阅期间清单已变更，请刷新并重新审阅。");
        await ChangePlugin(PluginManagement.Enable(row.Id), "插件配置已启用；实际运行状态未知。");
    });

    private async void UpdatePlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        EnsurePluginMutation();
        if (InstalledPlugins.SelectedItem is not PluginEntry row) return;
        var manifest = await ReadPlugin(PluginManagement.Inspect(row.Id, registry: true));
        if (ReviewPlugin("更新至官方预设", manifest,
            $"当前安装：{row.Version}（{row.Status}）。更新可能替换自定义命令；保留当前启用状态。"
            + "若已启用，在线发布端可能重新加载配置；确认前不会更改配置。", "确认更新"))
            await ChangePlugin(PluginManagement.Update(row.Id), "插件配置已更新；实际运行状态未知。");
    });

    private async void DisablePlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        EnsurePluginMutation();
        if (InstalledPlugins.SelectedItem is not PluginEntry { Enabled: true } row) return;
        if (Confirm("禁用插件", $"禁用 {row.Name} ({row.Id}) 的配置片段；不卸载软件，也不确认进程已经停止。", "禁用"))
            await ChangePlugin(PluginManagement.Disable(row.Id), "插件配置已禁用。");
    });

    private async void RemovePlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        EnsurePluginMutation();
        if (InstalledPlugins.SelectedItem is not PluginEntry row) return;
        if (Confirm("删除插件", $"删除 {row.Name} ({row.Id}) 的托管配置片段；不删除上游程序或用户数据。", "删除配置"))
            await ChangePlugin(PluginManagement.Remove(row.Id), "插件配置片段已删除。");
    });

    private async Task ChangePlugin(string[] args, string message)
    {
        await ConfigCommand(args);
        // Do not reload or overwrite the main TOML editor; only update resource and plugin views.
        try
        {
            await RefreshPluginView();
            await RefreshTree();
        }
        catch
        {
            Notify(message + " 但列表刷新失败，请手动刷新。", true);
            return;
        }
        Notify(message);
    }
}
