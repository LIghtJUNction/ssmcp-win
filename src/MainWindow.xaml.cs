using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Ssmcp.Windows;

public partial class MainWindow : Window
{
    private readonly Cli cli = new();
    private readonly ObservableCollection<PublisherJob> publishers = [];
    private readonly ObservableCollection<PublisherRoute> routes = [];
    private readonly List<AuthorizationRequest> authorization = [];
    private readonly List<HostRow> hosts = [];
    private PublisherJob? loginJob;
    private Process? command;
    private string? defaultConfig;
    private string? config;
    private string? originalToml;
    private string editorBaseline = "";
    private string? revision;
    private bool supportsAtomicResourceMount;
    private bool editorReady;
    private bool busy;
    private bool closing;

    public MainWindow() : this(WindowsShellPreference.DefaultPath()) { }

    internal MainWindow(string? shellPreferenceFile)
    {
        shellPreference = new WindowsShellPreference(shellPreferenceFile);
        savedShells = shellPreference.Read();
        InitializeComponent();
        DeviceTitle.Text = Environment.MachineName;
        Strip.Replayed += DisplayMoment;
        Strip.Pick += index => PublisherGrid.SelectedIndex = PublisherGrid.SelectedIndex == index ? -1 : index;
        UpdatePublishers();
        EditorChanged(this, null);
    }

    private static readonly string[] PageNames = ["Connect", "Resources", "Accounts", "Config", "Console"];

    private void ToggleMenu(object sender, RoutedEventArgs e)
    {
        var menu = MenuButton.ContextMenu;
        if (menu.IsOpen) { menu.IsOpen = false; return; }
        menu.PlacementTarget = MenuButton;
        menu.CustomPopupPlacementCallback = (_, target, _) =>
            [new System.Windows.Controls.Primitives.CustomPopupPlacement(new Point(0, target.Height + 4),
                System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)];
        menu.IsOpen = true;
    }

    private void SetMenu(bool show) => MenuButton.ContextMenu.IsOpen = show;

    private void WindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ConnectNav.IsChecked = true;
            adding = routes.Count > 0;
            ArrangeStage();
            ShowPage("Connect");
            FocusTarget();
        }
        else if (e.Key == Key.Escape)
        {
            if (MenuButton.ContextMenu.IsOpen) SetMenu(false);
            else if (OptionsPanel.Visibility == Visibility.Visible) ToggleOptions(this, e);
            else if (LaunchMenu.IsOpen) ToggleTools(this, e);
            else if (adding) ToggleLauncher(this, e);
            else return;
        }
        else return;
        e.Handled = true;
    }

    private static void Reveal(UIElement element)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(.45, 1, TimeSpan.FromMilliseconds(145))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    private void Navigate(object sender, RoutedEventArgs e)
        => ShowPage((string)((MenuItem)sender).Tag);

    private void ShowPage(string selected)
    {
        foreach (var name in PageNames)
            ((FrameworkElement)FindName(name + "Page")).Visibility = name == selected ? Visibility.Visible : Visibility.Collapsed;
        SetMenu(false);
        foreach (var item in MenuButton.ContextMenu.Items.OfType<MenuItem>())
            item.IsChecked = Equals(item.Tag, selected);
        RefreshButton.Visibility = selected == "Connect" ? Visibility.Collapsed : Visibility.Visible;
        if (selected != "Connect") LaunchMenu.IsOpen = false;
        if (selected == "Resources") LoadShellPreferences();
        if (selected != "Connect" && publishNotice) DismissNotice(this, new RoutedEventArgs());
        FileBar.Visibility = selected == "Config" ? Visibility.Visible : Visibility.Collapsed;
        if (selected == "Connect")
        {
            if (Launcher.Visibility == Visibility.Visible) Target.Focus();
            else AddTarget.Focus();
        }
        PageScroll.ScrollToTop();
        CheckLaunchButton.Content = "校验启动配置";
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Target.Focus();
        await Perform(async () =>
        {
            CliVersion.Text = (await Checked(["--version"])).Output.Trim();
            defaultConfig = Path.GetFullPath((await Checked(["config", "path"])).Output.TrimEnd('\r', '\n'));
            await SelectConfig(defaultConfig);
        });
        await Perform(RefreshIdentity);
        await Perform(RefreshShellCapabilities);
    }

    private Task<CliResult> ConfigCommand(string[] args, string? input = null)
        => Checked(args, DefaultAwareConfig(config), input);

    private string? DefaultAwareConfig(string? path) =>
        WindowsShellPublication.SameLocalPath(path, defaultConfig) ? null : path;

    private async Task<CliResult> Checked(string[] args, string? selected = null, string? input = null)
    {
        var result = await cli.RunAsync(args, selected, input);
        result.RequireSuccess();
        return result;
    }

    private async Task Perform(Func<Task> action)
    {
        if (closing)
            return;
        if (busy)
        {
            Notify("正在处理上一项配置或账号操作。");
            return;
        }
        busy = true;
        try { await action(); }
        catch (Exception error) { Notify(error.Message, true); }
        finally { busy = false; }
    }

    private void Notify(string message, bool error = false)
    {
        if (closing)
            return;
        ResetNoticeActions();
        NoticeText.Text = message;
        Notice.SetResourceReference(Border.BorderBrushProperty, error ? "Danger" : "Accent");
        NoticeText.SetResourceReference(TextBlock.ForegroundProperty, error ? "Danger" : "Text");
        Notice.Visibility = Visibility.Visible;
        PageScroll.ScrollToTop();
    }

    private bool publishNotice;
    private Action? noticePrimary;
    private Action? noticeSecondary;

    private void ResetNoticeActions()
    {
        publishNotice = false;
        noticePrimary = noticeSecondary = null;
        NoticeActions.Visibility = Visibility.Collapsed;
    }

    private void AskInNotice(string message, string action, Action primary,
        string? alternative = null, Action? secondary = null, bool error = false)
    {
        if (closing || ConnectPage.Visibility != Visibility.Visible) return;
        Notify(message, error);
        publishNotice = true;
        noticePrimary = primary;
        noticeSecondary = secondary;
        NoticePrimary.Content = action;
        NoticeSecondary.Content = alternative;
        NoticeSecondary.Visibility = secondary is null ? Visibility.Collapsed : Visibility.Visible;
        NoticeActions.Visibility = Visibility.Visible;
    }

    private void RunNoticeAction(Action? action)
    {
        if (action is null || closing) return;
        ResetNoticeActions();
        Notice.Visibility = Visibility.Collapsed;
        try { action(); }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private void ClickNoticePrimary(object sender, RoutedEventArgs e) => RunNoticeAction(noticePrimary);
    private void ClickNoticeSecondary(object sender, RoutedEventArgs e) => RunNoticeAction(noticeSecondary);

    private void DismissNotice(object sender, RoutedEventArgs e)
    {
        ResetNoticeActions();
        Notice.Visibility = Visibility.Collapsed;
    }

    private bool Confirm(string title, string message, string action = "确定")
        => new FormDialog(this, title, message, action).ShowDialog() == true;

    private bool Unsaved => editorReady && TomlEditor.Text != editorBaseline;

    private bool DiscardEdits()
        => !Unsaved || Confirm("配置尚未保存", "继续会丢弃主配置编辑器里的修改。", "丢弃修改");

    private async void ChooseConfig(object sender, RoutedEventArgs e)
    {
        if (busy || defaultConfig is null) return;
        var dialog = new FormDialog(this, "更改配置", "发布进程会继续使用它启动时选择的文件。", "切换");
        var path = dialog.TextField("TOML 文件路径", config ?? defaultConfig, picker: "file");
        var useDefault = dialog.Check("使用默认配置路径");
        if (dialog.ShowDialog() != true || !DiscardEdits())
            return;
        await Perform(async () =>
        {
            var value = useDefault.IsChecked == true ? defaultConfig : path.Text.Trim();
            if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
                throw new InvalidOperationException("请输入绝对配置路径。");
            await SelectConfig(Path.GetFullPath(value));
        });
    }

    private async Task SelectConfig(string path)
    {
        var read = (await Checked(["config", "read"], DefaultAwareConfig(path))).Json();
        if (config is not null && !string.Equals(config, path, StringComparison.OrdinalIgnoreCase))
            Target.Text = "";
        config = path;
        CheckLaunchButton.Content = "校验启动配置";
        ConfigPathText.Text = config;
        SetEditor(read.ValueKind == JsonValueKind.Null ? null : read.GetString());
        try { await RefreshTree(); }
        catch
        {
            ClearTree();
            throw;
        }
    }

    private void SetEditor(string? content)
    {
        originalToml = content;
        editorReady = true;
        TomlEditor.Text = content ?? "";
        editorBaseline = TomlEditor.Text;
        EditorChanged(this, null);
    }

    private void EditorChanged(object sender, TextChangedEventArgs? e)
    {
        if (SaveButton is null || ConfigState is null)
            return;
        SaveButton.IsEnabled = editorReady && (Unsaved || originalToml is null);
        ConfigState.Text = !editorReady ? "尚未读取配置"
            : Unsaved ? "有未保存的修改"
            : originalToml is null ? "主文件尚未创建，可直接编辑并保存" : "已读取主文件";
    }

    private async void Refresh(object sender, RoutedEventArgs e)
    {
        if (config is null || busy || !DiscardEdits()) return;
        await Perform(async () =>
        {
            await SelectConfig(config);
            Notify("配置和资源已刷新。");
        });
        await Perform(RefreshIdentity);
    }

    private async Task RefreshIdentity()
    {
        var accounts = await cli.RunAsync(["auth", "list", "--json"]);
        AccountRow[] identities = [];
        if (!string.IsNullOrWhiteSpace(accounts.Output))
        {
            identities = accounts.Json().EnumerateArray().Select(row => new AccountRow(
                row.Text("id") ?? "", row.Text("label") ?? "",
                row.Text("status") ?? "")).ToArray();
            AccountGrid.ItemsSource = identities;
        }
        else
            accounts.RequireSuccess();

        var trust = await Checked(["trust", "list"]);
        var trusted = trust.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => new TrustRow(parts[0], parts[1])).ToArray();
        TrustGrid.ItemsSource = trusted;
        accounts.RequireSuccess();
        existingShellIdentity = existingShellIdentity == true || identities.Length != 0 || trusted.Length != 0;
    }

    private void ClearTree()
    {
        revision = null;
        supportsAtomicResourceMount = false;
        hosts.Clear();
        Target.ItemsSource = null;
        MountGrid.ItemsSource = null;
        ResourceGrid.ItemsSource = null;
        ConfigSources.Text = "";
        freshDefaultShellProfile = false;
    }

    private async Task RefreshTree()
    {
        var tree = (await ConfigCommand(["config", "tree"])).Json();
        revision = tree.Text("revision");
        supportsAtomicResourceMount = tree.TryGetProperty("capabilities", out var capabilities)
            && capabilities.ValueKind == JsonValueKind.Object
            && capabilities.TryGetProperty("atomic_resource_mount", out var atomic)
            && atomic.ValueKind == JsonValueKind.True;
        var text = Target.Text;
        hosts.Clear();
        var mounts = new List<MountRow>();
        mounts.AddRange(tree.Rows("shared").Select(row => ReadMount(row, null)));
        foreach (var host in tree.Rows("hosts"))
        {
            var target = host.Text("target") ?? "";
            hosts.Add(new HostRow(target, host.Text("alias")));
            mounts.AddRange(host.Rows("mounts").Select(row => ReadMount(row, target)));
        }
        UpdateTargets();
        Target.Text = UseInput.IsChecked != true && string.IsNullOrWhiteSpace(text)
            ? hosts.FirstOrDefault(host => host.Target == tree.Text("primary"))?.Preferred ?? ""
            : text;
        MountGrid.ItemsSource = mounts;
        ResourceGrid.ItemsSource = tree.Rows("resources").Select(row => new ResourceRow(
            row.Text("path") ?? "",
            row.Text("transport") ?? row.Text("kind") ?? "",
            row.Text("source") ?? "",
            row.TryGetProperty("registered", out var registered) ? registered.ValueKind == JsonValueKind.True : null,
            row.TryGetProperty("mount_source", out var mountSource) ? (true, mountSource.ValueKind == JsonValueKind.String ? mountSource.GetString() : null) : default)).ToArray();
        FilterResources(this, null);
        ConfigSources.Text = string.Join(Environment.NewLine, tree.Rows("sources").Select(row => row.GetString()));
        freshDefaultShellProfile = WindowsShellPublication.IsFreshDefault(
            originalToml, tree.TryGetProperty("sources", out var sources) ? sources : default, config, defaultConfig);
        if (tree.TryGetProperty("unavailable", out var unavailable) && unavailable.GetInt32() > 0)
            Notify($"有 {unavailable.GetInt32()} 个导入源无法读取。");
    }

    private void FilterResources(object sender, TextChangedEventArgs? e)
    {
        var query = ResourceFilter?.Text.Trim() ?? "";
        bool Matches(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);

        if (MountGrid?.ItemsSource is { } mounts)
            CollectionViewSource.GetDefaultView(mounts).Filter = query.Length == 0 ? null
                : item => item is MountRow mount && (Matches(mount.Path) || Matches(mount.Scope)
                    || Matches(mount.Source) || Matches(mount.SourceFile ?? ""));
        if (ResourceGrid?.ItemsSource is { } resources)
            CollectionViewSource.GetDefaultView(resources).Filter = query.Length == 0 ? null
                : item => item is ResourceRow resource && (Matches(resource.Path)
                    || Matches(resource.Type) || Matches(resource.Source));
    }

    private static MountRow ReadMount(JsonElement row, string? host)
        => new(row.Text("path") ?? "", row.Text("key") ?? "", row.Text("source") ?? "",
            row.Text("mode") ?? "", row.Text("source_file"), host,
            row.TryGetProperty("editable", out var editable) && editable.GetBoolean());

    private async void SaveConfig(object sender, RoutedEventArgs e)
        => await Perform(async () =>
        {
            var contents = TomlEditor.Text;
            await ConfigCommand(["config", "save"], JsonSerializer.Serialize(new { original = originalToml, contents }));
            originalToml = contents;
            editorBaseline = contents;
            EditorChanged(this, null);
            await RefreshTree();
            Notify("配置已保存并校验。");
        });

    private async void ValidateConfig(object sender, RoutedEventArgs e)
        => await Perform(async () =>
        {
            var result = (await ConfigCommand(["config", "validate"])).Json();
            Notify($"磁盘配置校验通过，读取了 {result.Rows("sources").Count()} 个配置文件。");
        });

    private async void DiscoverConfig(object sender, RoutedEventArgs e)
        => await Perform(async () =>
        {
            var scanned = (await ConfigCommand(["config", "scan"])).Json();
            var dialog = new FormDialog(this, "发现本地 MCP 配置",
                "选择要导入的来源。生成的 TOML 会先显示在预览中。", "生成预览");
            var choices = new List<(string Path, CheckBox Check)>();
            foreach (var row in scanned.EnumerateArray())
            {
                var path = row.Text("path") ?? "";
                var error = row.Text("error");
                var check = dialog.Check($"{row.Text("name")} · {row.GetProperty("servers").GetInt32()} 个服务");
                check.ToolTip = error ?? path;
                check.IsEnabled = error is null;
                choices.Add((path, check));
            }
            var extra = dialog.TextField("其他配置文件（可选）", picker: "file");
            var mount = dialog.Check("挂载导入的 MCP 资源");
            if (dialog.ShowDialog() != true) return;
            var selected = choices.Where(choice => choice.Check.IsChecked == true).Select(choice => choice.Path).ToList();
            if (!string.IsNullOrWhiteSpace(extra.Text))
                selected.Add(extra.Text.Trim());
            if (selected.Count == 0)
                throw new InvalidOperationException("请选择至少一个来源。");
            var args = new List<string> { "config", "generate" };
            foreach (var path in selected) args.AddRange(["--source", path]);
            if (mount.IsChecked == true) args.Add("--mount");
            var preview = new FormDialog(this, "配置预览", "可以复制所需的 TOML 片段，或将预览用作主配置草稿。", "替换编辑器草稿");
            var content = preview.TextField("生成的 TOML", (await ConfigCommand(args.ToArray())).Output, multiline: true);
            content.IsReadOnly = true;
            if (preview.ShowDialog() == true && DiscardEdits())
                TomlEditor.Text = content.Text;
        });

    private async void OpenConfigFolder(object sender, RoutedEventArgs e)
        => await Perform(() =>
        {
            var directory = config is null ? null : Path.GetDirectoryName(config);
            if (directory is null || !Directory.Exists(directory))
                throw new InvalidOperationException("配置目录尚未创建。");
            Open(directory);
            return Task.CompletedTask;
        });

    private async void AddMount(object sender, RoutedEventArgs e) => await Perform(() => ChangeMount(null));

    private async void EditMount(object sender, RoutedEventArgs e)
        => await Perform(() => ChangeMount(SelectedMount()));

    private MountRow SelectedMount()
    {
        if (MountGrid.SelectedItem is not MountRow row)
            throw new InvalidOperationException("请先选择一条挂载。");
        if (!row.Editable)
            throw new InvalidOperationException("该挂载来自配置片段或导入源，请编辑其来源。");
        return row;
    }

    private void CanEditTree()
    {
        if (Unsaved)
            throw new InvalidOperationException("请先保存或放弃主配置编辑器里的修改。");
        if (revision is null)
            throw new InvalidOperationException("请先修复配置并刷新资源。");
    }

    private async Task ChangeMount(MountRow? row)
    {
        CanEditTree();
        var dialog = new FormDialog(this, row is null ? "添加挂载" : "编辑挂载", "来源可填写文件、文件夹、resource:/名称，或留空以创建虚拟目录。");
        var choices = new[] { "所有目标" }.Concat(hosts.Select(host => host.Target)).ToArray();
        var scope = dialog.Choices("作用范围", choices, row?.Host is { } host ? Array.IndexOf(choices, host) : 0);
        scope.IsEnabled = row is null;
        var path = dialog.TextField("挂载路径", row?.Path ?? "/");
        var source = dialog.TextField("来源", row?.Source ?? "", picker: "both");
        var available = (ResourceGrid.ItemsSource as IEnumerable<ResourceRow> ?? [])
            .Where(resource => resource.MountSource is not null)
            .OrderBy(resource => resource.Path, StringComparer.Ordinal)
            .ToArray();
        if (available.Length == 0)
        {
            dialog.Choices("从本地资源选择", new[] { "暂无可选资源，可直接填写来源" }).IsEnabled = false;
        }
        else
        {
            var picker = dialog.Choices("从本地资源选择", available, index: -1);
            picker.DisplayMemberPath = nameof(ResourceRow.Display);
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is ResourceRow { MountSource: { } picked })
                    source.Text = picked;
            };
            source.TextChanged += (_, _) =>
            {
                if (picker.SelectedItem is ResourceRow selected && source.Text != selected.MountSource)
                    picker.SelectedIndex = -1;
            };
        }
        var mode = dialog.TextField("权限（八进制）", row?.Mode ?? "0555");
        if (dialog.ShowDialog() != true) return;
        await WriteTree("mount", new
        {
            revision,
            host = row?.Host ?? (scope.SelectedIndex > 0 ? (string)scope.SelectedItem : null),
            previous = row?.Key,
            path = path.Text.Trim(),
            source = source.Text,
            mode = mode.Text.Trim(),
        });
    }

    private async void RemoveMount(object sender, RoutedEventArgs e)
        => await Perform(async () =>
        {
            var row = SelectedMount();
            CanEditTree();
            if (Confirm("移除挂载", $"移除 {row.Scope} 中的 {row.Path}。", "移除"))
                await WriteTree("mount", new { revision, host = row.Host, previous = row.Key });
        });

    private async void AddResource(object sender, RoutedEventArgs e)
        => await Perform(async () =>
        {
            CanEditTree();
            var dialog = new FormDialog(this, "添加 MCP 资源", supportsAtomicResourceMount
                ? "可同时保存本地挂载。保存不会启动发布；如果另一个进程正在监视此配置，请先停止它。"
                : "此版本的 CLI 只支持先添加资源，再单独添加挂载。", "继续");
            var path = dialog.TextField("资源名称", "/");
            var transport = dialog.Choices("传输方式", new[] { "HTTP", "stdio" });
            var source = dialog.TextField("服务器 URL 或可执行文件", picker: "file");
            var args = dialog.TextField("stdio 参数（每行一个）", multiline: true);
            CheckBox? includeMount = null;
            TextBox? mountPath = null;
            ComboBox? mountScope = null, mountPermission = null;
            if (supportsAtomicResourceMount)
            {
                includeMount = dialog.Check("同时添加挂载");
                includeMount.IsChecked = true;
                mountPath = dialog.TextField("挂载路径（留空使用资源名称）");
                var scopes = new[] { "所有目标" }.Concat(hosts.Select(host => host.Target)).ToArray();
                var selected = hosts.FirstOrDefault(host => host.Preferred == Target.Text.Trim())?.Target;
                mountScope = dialog.Choices("挂载范围（请选择）", scopes,
                    selected is null ? -1 : Array.IndexOf(scopes, selected));
                mountPermission = dialog.Choices("挂载权限", new[] { "仅读取（0400）", "允许调用工具（0500）" });
                void SetFields() => mountPath.IsEnabled = mountScope.IsEnabled = mountPermission.IsEnabled = includeMount.IsChecked == true;
                includeMount.Checked += (_, _) => SetFields();
                includeMount.Unchecked += (_, _) => SetFields();
            }
            if (dialog.ShowDialog() != true) return;
            var resource = path.Text.Trim();
            var mechanism = transport.SelectedIndex == 0 ? "http" : "stdio";
            var request = new Dictionary<string, object?>
            {
                ["revision"] = revision,
                ["path"] = resource,
                ["transport"] = mechanism,
                ["source"] = source.Text,
                ["args"] = mechanism == "http" ? Array.Empty<string>() : Arguments(args.Text),
            };
            if (includeMount?.IsChecked == true)
            {
                if (publishers.Count > 0)
                    throw new InvalidOperationException("请先停止正在发布的线路，再添加挂载。正在发布的进程会监视并重载配置。");
                if (mountScope!.SelectedIndex < 0)
                    throw new InvalidOperationException("请选择挂载范围，不会默认发布给所有目标。");
                var destination = string.IsNullOrWhiteSpace(mountPath!.Text) ? resource : mountPath.Text.Trim();
                var scopedHost = mountScope.SelectedIndex > 0 ? (string)mountScope.SelectedItem : null;
                bool allowTools = mountPermission!.SelectedIndex == 1;
                var mode = allowTools ? "0500" : "0400";
                var activity = mechanism == "stdio"
                    ? "再次发布后，访问该资源可能启动指定的本地程序。"
                    : "再次发布后，访问该资源可能连接指定的 MCP 服务。";
                var permission = allowTools ? "允许调用工具" : "仅读取";
                if (!Confirm("确认资源与挂载",
                    $"{resource} → {destination}\n范围：{scopedHost ?? "所有目标"}；权限：{permission}（{mode}）。\n{activity}\n请确认其他监视此配置的发布进程也已停止。保存后需要手动发布。",
                    "确认保存（不发布）"))
                    return;
                if (publishers.Count > 0)
                    throw new InvalidOperationException("发布线路仍在运行；请停止后再保存挂载。");
                request["mount"] = new { path = destination, host = scopedHost, mode };
            }
            await WriteTree("resource", request);
        });

    private async Task WriteTree(string action, object request)
    {
        await ConfigCommand(["config", action], JsonSerializer.Serialize(request));
        await SelectConfig(config!);
        Notify("资源配置已更新。");
    }

    private static void Open(string path)
        => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!DiscardEdits() || ((publishers.Count > 0 || loginJob is not null || command is not null)
            && !Confirm("退出 SSMCP", "退出会停止此窗口启动的发布、登录和命令进程。", "停止并退出")))
        {
            e.Cancel = true;
            return;
        }
        try
        {
            cli.StopAll();
            closing = true;
            updateDuringWindow.Cancel();
        }
        catch (Exception error)
        {
            e.Cancel = true;
            Notify(error.Message, true);
        }
    }
}

internal sealed record HostRow(string Target, string? Alias)
{
    public string Preferred => string.IsNullOrWhiteSpace(Alias) ? Target : Alias;
}

internal sealed record MountRow(string Path, string Key, string Source, string Mode, string? SourceFile, string? Host, bool Editable)
{
    public string Scope => Host ?? "所有目标";
}
internal sealed record ResourceRow(string Path, string Type, string Source, bool? Registered, (bool Present, string? Value) BackendMount)
{
    public string Display => $"{Path}  ·  {Type}";
    public string? MountSource
    {
        get
        {
            if (BackendMount.Present) return BackendMount.Value;
            if (Path.Length < 2 || !Path.StartsWith('/') || Path.Any(char.IsControl))
                return null;
            // For registered MCP resources, use their logical name rather than
            // exposing the URL, executable, or personal headers as a file path.
            if (Registered != false && Type is "http" or "stdio")
                return $"resource:{Path}";
            // config tree's local file/folder rows are derived from configured
            // filesystem mounts, not registered resource names. Reuse the source
            // exactly so relative paths keep the selected config's resolution.
            if (Registered == false && Type is "file" or "directory" &&
                !string.IsNullOrWhiteSpace(Source) && !Source.Contains('\0'))
                return Source;
            return null;
        }
    }
}
internal sealed record TrustRow(string Authority, string Fingerprint);
internal sealed record AccountRow(string Id, string Target, string RawStatus)
{
    public string Status => RawStatus switch
    {
        "saved" => "已授权",
        "refresh_required" => "待刷新",
        "logged_out" => "已登出",
        "unreadable" => "无法读取",
        _ => RawStatus,
    };
}
