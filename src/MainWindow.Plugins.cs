using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private bool pluginsAvailable;
    private bool pluginListLoaded;
    private bool reviewedManagement;
    private PluginEntry[] allInstalledPlugins = [];
    private string pluginFilterMode = "all";

    private void ClearPluginView()
    {
        reviewedManagement = false;
        pluginsAvailable = false;
        pluginListLoaded = false;
        allInstalledPlugins = [];
        PluginCatalog.ItemsSource = null;
        InstalledPlugins.ItemsSource = null;
        UpdatePluginStats(0, 0, 0, 0);
        PluginState.Text = "请选择配置并刷新插件。";
        UpdatePluginButtons();
    }

    private void UpdatePluginStats(int installedCount, int enabledCount, int updatesCount, int catalogCount)
    {
        if (StatInstalledCount is not null) StatInstalledCount.Text = installedCount.ToString();
        if (StatEnabledCount is not null) StatEnabledCount.Text = enabledCount.ToString();
        if (StatUpdatesCount is not null) StatUpdatesCount.Text = updatesCount.ToString();
        if (StatCatalogCount is not null) StatCatalogCount.Text = catalogCount.ToString();
    }

    private void ApplyPluginFilter()
    {
        if (InstalledPlugins is null) return;
        var prevId = (InstalledPlugins.SelectedItem as PluginEntry)?.Id;
        var filtered = pluginFilterMode switch
        {
            "enabled" => allInstalledPlugins.Where(p => p.Enabled == true).ToArray(),
            "disabled" => allInstalledPlugins.Where(p => p.Enabled == false).ToArray(),
            "updates" => allInstalledPlugins.Where(p => p.HasUpdate).ToArray(),
            _ => allInstalledPlugins
        };
        InstalledPlugins.ItemsSource = filtered;
        if (prevId is not null)
            InstalledPlugins.SelectedItem = filtered.FirstOrDefault(p => p.Id == prevId);
        UpdatePluginButtons();
    }

    private void PluginFilterChanged(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string mode })
        {
            pluginFilterMode = mode;
            ApplyPluginFilter();
        }
    }

    private async void PluginQueryKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && pluginsAvailable)
        {
            e.Handled = true;
            await Perform(RefreshPluginView);
        }
    }

    private void UpdatePluginButtons()
    {
        if (PluginSearchButton is null || PluginInstallButton is null || PluginWindowsInstallButton is null || PluginCatalog is null || InstalledPlugins is null) return;
        var official = PluginCatalog.SelectedItem as PluginEntry;
        var installed = InstalledPlugins.SelectedItem as PluginEntry;
        PluginSearchButton.IsEnabled = pluginsAvailable;
        PluginImportButton.IsEnabled = reviewedManagement && pluginListLoaded;
        PluginInspectCatalogButton.IsEnabled = pluginsAvailable && official is not null;
        PluginInstallButton.IsEnabled = reviewedManagement && pluginListLoaded && official is not null
            && !allInstalledPlugins.Any(row => row.Id == official.Id);
        PluginWindowsInstallButton.IsEnabled = PluginInstallButton.IsEnabled && official?.Id == "desktop-commander";
        PluginInspectInstalledButton.IsEnabled = pluginsAvailable && installed is not null;
        PluginEnableButton.IsEnabled = reviewedManagement && installed?.Enabled == false;
        PluginSettingsButton.IsEnabled = reviewedManagement && pluginListLoaded && installed?.Enabled == false;
        PluginDisableButton.IsEnabled = pluginsAvailable && installed?.Enabled == true;
        PluginUpdateButton.IsEnabled = reviewedManagement && installed is not null;
        PluginRemoveButton.IsEnabled = pluginsAvailable && installed is not null;
    }

    private void PluginSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePluginButtons();

    private async Task RefreshPluginView()
    {
        if (config is null) return;
        reviewedManagement = pluginsAvailable = pluginListLoaded = false;
        allInstalledPlugins = [];
        PluginCatalog.ItemsSource = null;
        InstalledPlugins.ItemsSource = null;
        UpdatePluginStats(0, 0, 0, 0);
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
        reviewedManagement = PluginManagement.HasReviewedManagement(probe.Output);
        try
        {
            var allRegistry = PluginManagement.Entries(
                (await ConfigCommand(PluginManagement.Search(""))).Json(), false);
            var catalog = string.IsNullOrWhiteSpace(PluginQuery.Text)
                ? allRegistry
                : PluginManagement.Entries(
                    (await ConfigCommand(PluginManagement.Search(PluginQuery.Text))).Json(), false);
            var installedRaw = PluginManagement.Entries(
                (await ConfigCommand(PluginManagement.List())).Json(), true);
            var registryVersions = allRegistry.ToDictionary(row => row.Id, row => row.Version, StringComparer.Ordinal);
            allInstalledPlugins = installedRaw.Select(row => row with
            {
                RegistryVersion = registryVersions.TryGetValue(row.Id, out var rv) ? rv : null
            }).ToArray();
            var installedIds = allInstalledPlugins.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
            PluginCatalog.ItemsSource = catalog.Select(row => row with
                { InstalledInCurrentConfig = installedIds.Contains(row.Id) }).ToArray();
            pluginListLoaded = true;
            var enabledCount = allInstalledPlugins.Count(p => p.Enabled == true);
            var updatesCount = allInstalledPlugins.Count(p => p.HasUpdate);
            UpdatePluginStats(allInstalledPlugins.Length, enabledCount, updatesCount, catalog.Length);
            ApplyPluginFilter();
            PluginState.Text = reviewedManagement
                ? (updatesCount > 0
                    ? $"已加载 {allInstalledPlugins.Length} 个已安装插件（{updatesCount} 个有可用更新）。点击行内按钮即可启用、禁用、更新或配置。"
                    : "官方预设与磁盘配置已读取。点击行内按钮即可直接启用、禁用、更新、安装或配置插件。")
                : "当前 CLI 尚不支持原子审阅与设置接口。可以查看、禁用或删除；安装、启用、更新及配置编辑需要新版 CLI。";
        }
        catch
        {
            PluginState.Text = "无法完整读取插件列表；配置操作已禁用，请刷新重试。";
            throw;
        }
        finally { UpdatePluginButtons(); }
    }

    private async void RefreshPlugins(object sender, RoutedEventArgs e) => await Perform(RefreshPluginView);

    private void EnsurePluginMutation(bool requireReview = true)
    {
        if (!pluginsAvailable || !pluginListLoaded || config is null)
            throw new InvalidOperationException("请先读取当前配置的插件列表。");
        if (requireReview && !reviewedManagement)
            throw new InvalidOperationException("当前 CLI 缺少原子审阅接口，请更新后再操作；配置未改变。");
        if (Unsaved)
            throw new InvalidOperationException("主配置有未保存的修改，请保存或撤销后再操作插件。");
    }

    private async Task<PluginManifest> ReadPlugin(string[] args)
    {
        var response = (await ConfigCommand(args)).Json();
        return args.Contains("--fingerprint") ? PluginManagement.ReviewedManifest(response)
            : PluginManagement.Manifest(response);
    }

    private string[] InspectPlugin(string id, bool registry = false) => reviewedManagement
        ? PluginManagement.InspectReviewed(id, registry) : PluginManagement.Inspect(id, registry);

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

    private static PluginEntry? RowEntry(object sender)
        => (sender as FrameworkElement)?.DataContext as PluginEntry;

    private async void RowTogglePlugin(object sender, RoutedEventArgs e)
    {
        if (RowEntry(sender) is not PluginEntry row) return;
        InstalledPlugins.SelectedItem = row;
        if (row.Enabled == true) await Perform(() => DisablePluginRow(row));
        else await Perform(() => EnablePluginRow(row));
    }

    private async void RowUpdatePlugin(object sender, RoutedEventArgs e)
    {
        if (RowEntry(sender) is not PluginEntry row) return;
        InstalledPlugins.SelectedItem = row;
        await Perform(() => UpdatePluginRow(row));
    }

    private async void RowConfigurePlugin(object sender, RoutedEventArgs e)
    {
        if (RowEntry(sender) is not PluginEntry row) return;
        InstalledPlugins.SelectedItem = row;
        await Perform(() => ConfigurePluginRow(row));
    }

    private async void RowRemovePlugin(object sender, RoutedEventArgs e)
    {
        if (RowEntry(sender) is not PluginEntry row) return;
        InstalledPlugins.SelectedItem = row;
        await Perform(() => RemovePluginRow(row));
    }

    private async void RowInstallPlugin(object sender, RoutedEventArgs e)
    {
        if (RowEntry(sender) is not PluginEntry row) return;
        PluginCatalog.SelectedItem = row;
        await Perform(() => InstallCatalogRow(row));
    }

    private async void RowInstallWindowsNpm(object sender, RoutedEventArgs e)
    {
        if (RowEntry(sender) is not PluginEntry { Id: "desktop-commander" } row) return;
        PluginCatalog.SelectedItem = row;
        await Perform(InstallWindowsNpmCore);
    }

    private async void RowInspectCatalog(object sender, RoutedEventArgs e)
    {
        if (RowEntry(sender) is not PluginEntry row) return;
        PluginCatalog.SelectedItem = row;
        await Perform(async () =>
        {
            if (!pluginsAvailable) return;
            var manifest = await ReadPlugin(InspectPlugin(row.Id, registry: true));
            ReviewPlugin("官方插件清单", manifest, "预览不会运行插件或修改配置。", "关闭");
        });
    }

    private async void InspectCatalogPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (!pluginsAvailable || PluginCatalog.SelectedItem is not PluginEntry row) return;
        var manifest = await ReadPlugin(InspectPlugin(row.Id, registry: true));
        ReviewPlugin("官方插件清单", manifest, "预览不会运行插件或修改配置。", "关闭");
    });

    private async void InspectInstalledPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (!pluginsAvailable || InstalledPlugins.SelectedItem is not PluginEntry row) return;
        var manifest = await ReadPlugin(InspectPlugin(row.Id));
        ReviewPlugin("已安装插件清单", manifest, row.Status + "；来源文件：" + row.Path, "关闭");
    });

    private async Task InstallCatalogRow(PluginEntry row)
    {
        EnsurePluginMutation();
        var manifest = await ReadPlugin(InspectPlugin(row.Id, registry: true));
        if (ReviewPlugin("安装官方插件", manifest, "仅写入默认禁用的配置片段；不安装软件、不启动进程。", "禁用状态安装"))
            await ChangePlugin(PluginManagement.InstallReviewed(manifest), "插件已安装，保持禁用。");
    }

    private async void InstallCatalogPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (PluginCatalog.SelectedItem is not PluginEntry row) return;
        await InstallCatalogRow(row);
    });

    private async Task InstallWindowsNpmCore()
    {
        EnsurePluginMutation();
        var official = await ReadPlugin(PluginManagement.InspectReviewed("desktop-commander", registry: true));
        var variant = PluginManagement.WindowsNpmVariant(official);
        var temp = Directory.CreateTempSubdirectory("ssmcp-plugin-win-");
        try
        {
            var path = Path.Combine(temp.FullName, "manifest.json");
            File.WriteAllText(path, variant, new UTF8Encoding(false));
            var manifest = await ReadPlugin(PluginManagement.InspectFileReviewed(path));
            if (!ReviewPlugin("安装 Windows npm 清单", manifest,
                "这是官方预设的 Windows .cmd 命令变体；不安装 npm 软件、不运行程序。请先自行审核并确认 PATH。", "禁用状态安装")) return;
            await ChangePlugin(PluginManagement.InstallFile(path), "Windows npm 清单已安装，保持禁用。");
        }
        finally { temp.Delete(true); }
    }

    private async void InstallWindowsNpmPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (PluginCatalog.SelectedItem is not PluginEntry { Id: "desktop-commander" }) return;
        await InstallWindowsNpmCore();
    });

    private async void ImportPlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        EnsurePluginMutation();
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择本地插件 JSON 清单", Filter = "插件清单 (*.json)|*.json", CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true) return;
        var manifest = await ReadPlugin(PluginManagement.InspectFileReviewed(picker.FileName));
        var installed = allInstalledPlugins.SingleOrDefault(row => row.Id == manifest.Id);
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

    private async Task EnablePluginRow(PluginEntry row)
    {
        EnsurePluginMutation();
        if (row.Enabled != false) return;
        var manifest = await ReadPlugin(InspectPlugin(row.Id));
        if (!ReviewPlugin("启用插件", manifest,
            "此操作允许发布端按需执行清单声明的 MCP 程序。程序拥有发布端用户权限，不是沙箱。"
            + "已在线的发布端可能重新加载配置；此操作并不证明服务正在运行。", "确认启用")) return;
        // The exact content is checked atomically by the CLI under its configuration lock.
        await ChangePlugin(PluginManagement.EnableExact(manifest), "插件配置已启用；实际运行状态未知。");
    }

    private async void EnablePlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (InstalledPlugins.SelectedItem is not PluginEntry { Enabled: false } row) return;
        await EnablePluginRow(row);
    });

    private async Task UpdatePluginRow(PluginEntry row)
    {
        EnsurePluginMutation();
        var manifest = await ReadPlugin(PluginManagement.InspectUpdate(row.Id));
        if (ReviewPlugin("更新至官方预设", manifest,
            $"当前安装：{row.Version}（{row.Status}）→ 目标版本：{manifest.Version}。更新可能替换自定义命令；保留当前启用状态。"
            + "若已启用，在线发布端可能重新加载配置；确认前不会更改配置。", "确认更新"))
            await ChangePlugin(PluginManagement.UpdateReviewed(manifest), "插件配置已更新；实际运行状态未知。");
    }

    private async void UpdatePlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (InstalledPlugins.SelectedItem is not PluginEntry row) return;
        await UpdatePluginRow(row);
    });

    private async Task ConfigurePluginRow(PluginEntry row)
    {
        EnsurePluginMutation();
        if (row.Enabled == true)
        {
            if (!Confirm("需先禁用插件", $"编辑 {row.Name} ({row.Id}) 的结构化设置前需要先禁用该插件。是否现在禁用并继续配置？", "禁用并配置"))
                return;
            await ChangePlugin(PluginManagement.Disable(row.Id), "插件已禁用，正在打开设置…");
            row = allInstalledPlugins.FirstOrDefault(p => p.Id == row.Id) ?? (row with { Enabled = false });
        }
        var settings = PluginManagement.ParseSettings((await ConfigCommand(PluginManagement.Settings(row.Id))).Json(), row);
        if (settings.Fields.Length == 0)
        {
            Notify("该插件没有可安全编辑的结构化设置；可审阅清单。");
            return;
        }
        if (settings.Enabled)
        {
            Notify("请先禁用插件，再编辑设置。", true);
            return;
        }
        var dialog = new FormDialog(this, "插件设置", "更新单项设置并核对旧值，仅写入禁用配置；不会启动插件。", "保存");
        var choose = dialog.Choices("设置项", settings.Fields.Select(f => (object)f.Key));
        var first = settings.Fields[0];
        var value = dialog.TextField("新整数值", first.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var detail = dialog.TextField("允许范围 / 默认值", "", multiline: true);
        detail.IsReadOnly = true;
        void ShowSetting()
        {
            var f = settings.Fields[choose.SelectedIndex];
            value.Text = f.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            detail.Text = $"{f.Description}\n{f.Minimum}–{f.Maximum}，默认 {f.Default}";
        }
        choose.SelectionChanged += (_, _) => { if (choose.SelectedIndex >= 0) ShowSetting(); };
        ShowSetting();
        if (dialog.ShowDialog() == true)
            await ChangePlugin(PluginManagement.Configure(row.Id, settings.Fields[choose.SelectedIndex], value.Text), "插件设置已保存；保持禁用。");
    }

    private async void ConfigurePlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (InstalledPlugins.SelectedItem is not PluginEntry row) return;
        await ConfigurePluginRow(row);
    });

    private async Task DisablePluginRow(PluginEntry row)
    {
        EnsurePluginMutation(requireReview: false);
        if (row.Enabled != true) return;
        if (Confirm("禁用插件", $"禁用 {row.Name} ({row.Id}) 的配置片段；不卸载软件，也不确认进程已经停止。", "禁用"))
            await ChangePlugin(PluginManagement.Disable(row.Id), "插件配置已禁用。");
    }

    private async void DisablePlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (InstalledPlugins.SelectedItem is not PluginEntry { Enabled: true } row) return;
        await DisablePluginRow(row);
    });

    private async Task RemovePluginRow(PluginEntry row)
    {
        EnsurePluginMutation(requireReview: false);
        if (Confirm("删除插件", $"删除 {row.Name} ({row.Id}) 的托管配置片段；不删除上游程序或用户数据。", "删除配置"))
            await ChangePlugin(PluginManagement.Remove(row.Id), "插件配置片段已删除。");
    }

    private async void RemovePlugin(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (InstalledPlugins.SelectedItem is not PluginEntry row) return;
        await RemovePluginRow(row);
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
