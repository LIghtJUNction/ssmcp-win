using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Ssmcp.Windows;

public partial class MainWindow : Window
{
    private readonly Cli cli = new();
    private readonly AutoStartManager autoStart;
    private readonly bool startMinimized;
    private readonly ObservableCollection<TargetRow> targets = [];
    private readonly Queue<string> logLines = [];

    private Process? serviceProcess;
    private bool serviceStopping;
    private Process? loginProcess;
    private AuthState? activeAuth;
    private string? configPath;
    private bool busy;
    private bool closing;
    private bool journalOpen;

    public MainWindow() : this(WindowsRegistryAutoStartStore.CreateDefault(), App.AutoStartMode) { }

    internal MainWindow(AutoStartManager autoStart, bool startMinimized = false)
    {
        this.autoStart = autoStart;
        this.startMinimized = startMinimized;
        InitializeComponent();
        TargetList.ItemsSource = targets;
        if (startMinimized)
            WindowState = WindowState.Minimized;
        SyncAutoStartUi();
        UpdateServiceUi();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await Perform(async () =>
        {
            var versionResult = await Checked(["--version"]);
            CliVersion.Text = versionResult.Output.Trim();
            var pathResult = await Checked(["config", "path"]);
            configPath = Path.GetFullPath(pathResult.Output.TrimEnd('\r', '\n'));
            LoadConfigFromDisk(initializeIfMissing: true);
        });

        if (targets.Count == 0 && !startMinimized)
        {
            AddressInput.Focus();
        }
        else if (startMinimized && targets.Count > 0 && serviceProcess is null)
        {
            StartBackgroundService();
        }

        if (!startMinimized)
            TriggerStartupUpdateCheck();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState != WindowState.Minimized && configPath is not null)
            TriggerStartupUpdateCheck();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        closing = true;
        updateDuringWindow.Cancel();
        StopBackgroundServiceInternal();
        StopLoginProcess();
        cli.StopAll();
    }

    private async Task<CliResult> Checked(string[] args, string? selected = null, string? input = null)
    {
        var result = await cli.RunAsync(args, selected, input);
        result.RequireSuccess();
        return result;
    }

    private async Task Perform(Func<Task> action)
    {
        if (closing) return;
        if (busy)
        {
            Notify("正在处理上一项操作，请稍候。");
            return;
        }
        busy = true;
        try { await action(); }
        catch (Exception error) { Notify(error.Message, error: true); }
        finally { busy = false; }
    }

    private void Notify(string message, bool error = false)
    {
        if (closing) return;
        NoticeText.Text = message;
        var tone = error ? "Danger" : "Accent";
        var softTone = error ? "DangerSoft" : "AccentSoft";
        Notice.SetResourceReference(Border.BorderBrushProperty, tone);
        NoticeBadge.SetResourceReference(Border.BorderBrushProperty, tone);
        NoticeBadge.SetResourceReference(Border.BackgroundProperty, softTone);
        NoticeBadgeText.SetResourceReference(TextBlock.ForegroundProperty, tone);
        NoticeBadgeText.Text = error ? "异常" : "状态";
        NoticeText.SetResourceReference(TextBlock.ForegroundProperty, error ? "Danger" : "Text");
        Notice.Visibility = Visibility.Visible;
        PageScroll.ScrollToTop();
    }

    private void DismissNotice(object sender, RoutedEventArgs e)
        => Notice.Visibility = Visibility.Collapsed;

    private static void Open(string target)
        => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    private void LoadConfigFromDisk(bool initializeIfMissing)
    {
        if (configPath is null) return;
        string content;
        bool created = false;
        if (initializeIfMissing)
            (content, created) = ConfigStore.EnsureDefaultFile(configPath);
        else
            content = File.Exists(configPath) ? File.ReadAllText(configPath) : "";

        var parsedTargets = ConfigStore.ReadTargets(content);
        var mounts = ConfigStore.ReadMountNames(content);
        var statusByAddress = targets.ToDictionary(t => t.Address, t => (t.Status, t.State), StringComparer.OrdinalIgnoreCase);

        targets.Clear();
        foreach (var address in parsedTargets)
        {
            var row = new TargetRow(address);
            if (statusByAddress.TryGetValue(address, out var prev) && serviceProcess is not null)
                row.SetState(prev.State, prev.Status, Resources);
            else
                row.SetState(TargetConnectionState.Stopped, "未运行", Resources);
            targets.Add(row);
        }

        RefreshTargetListVisibility();
        var mountSummary = mounts.Length > 0 ? string.Join(", ", mounts) : "无";
        ConfigSummaryText.Text = $"mounts: {mountSummary}  ·  {configPath}";
        ConfigSummaryText.ToolTip = configPath;
        OpenConfigButton.ToolTip = $"打开配置文件：{configPath}";

        if (created)
            AppendLog($"[config] 已生成默认 Windows 配置（含 /powershell, /cmd）：{configPath}");
    }

    private void RefreshTargetListVisibility()
    {
        bool hasTargets = targets.Count > 0;
        EmptyAddressPrompt.Visibility = hasTargets ? Visibility.Collapsed : Visibility.Visible;
        TargetList.Visibility = hasTargets ? Visibility.Visible : Visibility.Collapsed;
        TargetCountText.Text = hasTargets ? $"({targets.Count})" : "";
    }

    private void ReloadConfig(object sender, RoutedEventArgs e)
    {
        if (configPath is null) return;
        try
        {
            LoadConfigFromDisk(initializeIfMissing: true);
            Notify("已从配置文件重新加载。");
        }
        catch (Exception error) { Notify(error.Message, error: true); }
    }

    private void AddressInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddAddresses(sender, e);
    }

    private void AddAddresses(object sender, RoutedEventArgs e)
    {
        if (configPath is null)
        {
            Notify("配置文件路径尚未就绪。", error: true);
            return;
        }
        try
        {
            var incoming = ConfigStore.ParseAddressInput(AddressInput.Text);
            if (incoming.Length == 0)
            {
                AddressInput.Focus();
                Notify("请输入至少一个连接地址（例如 user@ssmcp.lmm.best）。", error: true);
                return;
            }

            var existingContent = File.Exists(configPath) ? File.ReadAllText(configPath) : null;
            var merged = ConfigStore.ReadTargets(existingContent).ToList();
            int added = 0;
            foreach (var addr in incoming)
            {
                if (!merged.Contains(addr, StringComparer.OrdinalIgnoreCase))
                {
                    merged.Add(addr);
                    added++;
                }
            }

            var updated = ConfigStore.WriteTargets(existingContent, merged);
            ConfigStore.WriteAtomic(configPath, updated);
            AddressInput.Clear();
            LoadConfigFromDisk(initializeIfMissing: false);

            if (added == 0)
            {
                Notify("输入的连接地址已存在于配置文件中。");
                return;
            }

            AppendLog($"[config] 已写入 {added} 个连接地址到 {configPath}");
            if (serviceProcess is not null)
            {
                RestartBackgroundService();
                Notify($"已添加 {added} 个连接地址并重启后台服务。");
            }
            else
            {
                Notify($"已添加 {added} 个连接地址到配置文件。");
            }
        }
        catch (Exception error) { Notify(error.Message, error: true); }
    }

    private void RemoveTarget(object sender, RoutedEventArgs e)
    {
        if (configPath is null || sender is not Button { Tag: string address }) return;
        try
        {
            var existingContent = File.Exists(configPath) ? File.ReadAllText(configPath) : null;
            var remaining = ConfigStore.ReadTargets(existingContent)
                .Where(item => !string.Equals(item, address, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var updated = ConfigStore.WriteTargets(existingContent, remaining);
            ConfigStore.WriteAtomic(configPath, updated);
            LoadConfigFromDisk(initializeIfMissing: false);
            AppendLog($"[config] 已移除连接地址：{address}");

            if (serviceProcess is not null)
            {
                if (targets.Count == 0)
                {
                    StopBackgroundServiceInternal();
                    Notify("已移除最后一个连接地址，后台服务已停止。");
                }
                else
                {
                    RestartBackgroundService();
                }
            }
        }
        catch (Exception error) { Notify(error.Message, error: true); }
    }

    private void OpenConfigFile(object sender, RoutedEventArgs e)
    {
        if (configPath is null) return;
        try
        {
            ConfigStore.EnsureDefaultFile(configPath);
            try
            {
                Open(configPath);
            }
            catch (Win32Exception)
            {
                var notepad = new ProcessStartInfo("notepad.exe") { UseShellExecute = true };
                notepad.ArgumentList.Add(configPath);
                Process.Start(notepad);
            }
        }
        catch (Exception error) { Notify($"无法打开配置文件：{error.Message}", error: true); }
    }

    private void OpenConfigFolder(object sender, RoutedEventArgs e)
    {
        if (configPath is null) return;
        try
        {
            ConfigStore.EnsureDefaultFile(configPath);
            var folder = Path.GetDirectoryName(configPath);
            if (!string.IsNullOrEmpty(folder))
                Open(folder);
        }
        catch (Exception error) { Notify($"无法打开目录：{error.Message}", error: true); }
    }

    // --- Background Service Control ---

    private void ToggleService(object sender, RoutedEventArgs e)
    {
        bool wantRun = ServiceToggle.IsChecked == true;
        if (wantRun)
        {
            // If user typed addresses without clicking "添加", commit them to config.toml first.
            if (!string.IsNullOrWhiteSpace(AddressInput.Text))
                AddAddresses(sender, e);

            if (targets.Count == 0)
            {
                ServiceToggle.IsChecked = false;
                AddressInput.Focus();
                Notify("请先填写至少一个连接地址，再启动后台服务。", error: true);
                return;
            }
            StartBackgroundService();
        }
        else
        {
            StopBackgroundServiceInternal();
        }
    }

    private void RestartBackgroundService()
    {
        StopBackgroundServiceInternal();
        if (targets.Count > 0)
            StartBackgroundService();
    }

    private void StartBackgroundService()
    {
        if (serviceProcess is not null || closing) return;
        try
        {
            serviceStopping = false;
            var process = cli.Start(["--background"]);
            serviceProcess = process;
            foreach (var row in targets)
                row.SetState(TargetConnectionState.Connecting, "连接中…", Resources);
            UpdateServiceUi();
            AppendLog($"[service] 已启动后台服务 (PID {process.Id}) · 目标数: {targets.Count}");
            _ = MonitorBackgroundServiceAsync(process);
        }
        catch (Exception error)
        {
            serviceProcess = null;
            UpdateServiceUi();
            Notify($"无法启动后台服务：{error.Message}", error: true);
        }
    }

    private async Task MonitorBackgroundServiceAsync(Process process)
    {
        var result = await cli.ReadAsync(
            process,
            input: null,
            log: line => Dispatcher.InvokeAsync(() => AppendLog(line)),
            onEvent: ev => Dispatcher.InvokeAsync(() => HandleServiceEvent(ev.Clone())),
            captureOutput: false);

        if (closing) return;
        if (ReferenceEquals(serviceProcess, process))
        {
            serviceProcess = null;
            foreach (var row in targets)
                row.SetState(TargetConnectionState.Stopped, "未运行", Resources);
            UpdateServiceUi();
            if (!serviceStopping)
            {
                var reason = string.IsNullOrWhiteSpace(result.Errors) ? $"退出码 {result.ExitCode}" : result.Errors.Trim().Split('\n')[0];
                AppendLog($"[service] 后台服务已退出：{reason}");
                Notify($"后台服务已停止：{reason}", error: result.ExitCode != 0);
            }
            else
            {
                AppendLog("[service] 后台服务已手动停止。");
            }
        }
    }

    private void StopBackgroundServiceInternal()
    {
        var process = serviceProcess;
        serviceStopping = true;
        serviceProcess = null;
        if (process is not null)
            Cli.Stop(process);
        foreach (var row in targets)
            row.SetState(TargetConnectionState.Stopped, "未运行", Resources);
        UpdateServiceUi();
    }

    private void HandleServiceEvent(JsonElement ev)
    {
        var type = ev.Text("type") ?? ev.Text("event") ?? ev.Text("kind") ?? "";
        var state = ev.Text("state") ?? "";
        var target = ev.Text("target") ?? ev.Text("destination") ?? ev.Text("host") ?? ev.Text("relay");
        if (string.IsNullOrWhiteSpace(type)) return;

        if (string.Equals(type, "trust", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "device_authorization", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "mobile_authorization", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "browser_authorization", StringComparison.OrdinalIgnoreCase))
        {
            HandleAuthEvent(target ?? targets.FirstOrDefault()?.Address ?? "", ev);
            return;
        }

        var effectiveState = string.Equals(type, "publisher", StringComparison.OrdinalIgnoreCase)
            ? state
            : type;

        TargetRow? row = target is null
            ? null
            : targets.FirstOrDefault(t => string.Equals(t.Address, target, StringComparison.OrdinalIgnoreCase));

        switch (effectiveState)
        {
            case "connected" or "online" or "published":
                if (row is not null) row.SetState(TargetConnectionState.Online, "在线", Resources);
                else foreach (var t in targets) t.SetState(TargetConnectionState.Online, "在线", Resources);
                break;
            case "retrying" or "disconnected" or "reconnecting":
                if (row is not null) row.SetState(TargetConnectionState.Retrying, "重连中…", Resources);
                else foreach (var t in targets) t.SetState(TargetConnectionState.Retrying, "重连中…", Resources);
                break;
            case "connecting" or "starting":
                if (row is not null) row.SetState(TargetConnectionState.Connecting, "连接中…", Resources);
                break;
        }
        UpdateServiceUi();
    }

    private void UpdateServiceUi()
    {
        bool running = serviceProcess is not null;
        ServiceToggle.IsChecked = running;
        if (!running)
        {
            ServiceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Muted");
            ServiceStatusText.Text = "已停止";
            ProcessInfo.Text = "";
            return;
        }

        int online = targets.Count(t => t.State == TargetConnectionState.Online);
        int retrying = targets.Count(t => t.State == TargetConnectionState.Retrying);
        var pid = SafePid(serviceProcess);
        if (online > 0 && retrying == 0)
            ServiceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Success");
        else
            ServiceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Waiting");

        ServiceStatusText.Text = online > 0
            ? $"运行中 · {online}/{targets.Count} 在线 · PID {pid}"
            : $"运行中 · 连接 {targets.Count} 个目标 · PID {pid}";
        ProcessInfo.Text = $"PID {pid}";
    }

    private static string SafePid(Process? process)
    {
        if (process is null) return "—";
        try { return process.Id.ToString(); }
        catch { return "—"; }
    }

    // --- Start on Boot (AutoStart) ---

    private void SyncAutoStartUi()
    {
        bool enabled = autoStart.IsEnabled();
        AutoStartToggle.IsChecked = enabled;
        AutoStartStatusText.Text = enabled
            ? "已开启 · 登录 Windows 时自动在后台运行"
            : "已关闭";
    }

    private void ToggleAutoStart(object sender, RoutedEventArgs e)
    {
        bool want = AutoStartToggle.IsChecked == true;
        try
        {
            autoStart.SetEnabled(want);
            SyncAutoStartUi();
            AppendLog(want ? "[autostart] 已开启开机自启动。" : "[autostart] 已关闭开机自启动。");
        }
        catch (Exception error)
        {
            SyncAutoStartUi();
            Notify($"设置开机自启动失败：{error.Message}", error: true);
        }
    }

    // --- Per-Target Authorization (OAuth / TLS Trust) ---

    private async void AuthorizeTarget(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string address }) return;
        await RunAuthorizationAsync(address);
    }

    private async Task RunAuthorizationAsync(string address)
    {
        StopLoginProcess();
        HideAuthBanner();
        try
        {
            var process = cli.Start(["login", address]);
            loginProcess = process;
            AppendLog($"[auth] 开始授权：{address}");
            Notify($"正在为 {address} 执行授权…");

            var result = await cli.ReadAsync(
                process,
                input: null,
                log: line => Dispatcher.InvokeAsync(() => AppendLog(line)),
                onEvent: ev => Dispatcher.InvokeAsync(() => HandleAuthEvent(address, ev.Clone())),
                captureOutput: false);

            if (closing) return;
            if (ReferenceEquals(loginProcess, process))
            {
                loginProcess = null;
                // Keep the TLS fingerprint trust banner visible when login exited due to untrusted server.
                bool awaitingTrust = activeAuth?.Fingerprint is not null;
                if (!awaitingTrust)
                    HideAuthBanner();

                if (result.ExitCode == 0)
                {
                    if (serviceProcess is not null)
                    {
                        RestartBackgroundService();
                        Notify($"{address} 授权完成，已重启后台服务。");
                    }
                    else
                    {
                        Notify($"{address} 授权完成。");
                    }
                }
                else if (awaitingTrust)
                {
                    Notify($"首次连接 {activeAuth!.Authority}，请核对上方 TLS 指纹后继续。");
                }
                else if (!string.IsNullOrWhiteSpace(result.Errors))
                {
                    Notify($"{address} 授权失败：{result.Errors.Trim().Split('\n')[0]}", error: true);
                }
            }
        }
        catch (Exception error)
        {
            loginProcess = null;
            HideAuthBanner();
            Notify($"无法启动授权：{error.Message}", error: true);
        }
    }

    private void HandleAuthEvent(string target, JsonElement ev)
    {
        var kind = ev.Text("type") ?? ev.Text("event") ?? ev.Text("kind") ?? "";
        var url = ev.Text("verification_uri_complete") ?? ev.Text("verification_uri") ?? ev.Text("url");
        var code = ev.Text("user_code") ?? ev.Text("code");
        var fingerprint = ev.Text("fingerprint") ?? ev.Text("sha256");
        var authority = ev.Text("authority") ?? ev.Text("host") ?? ev.Text("relay") ?? target;

        if (kind.Contains("trust", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(fingerprint))
        {
            activeAuth = new AuthState(target, authority, fingerprint, null, null);
            AuthorizationTitle.Text = $"首次连接 {authority} · 核对 TLS 指纹";
            AuthorizationDetail.Text = $"SHA-256: {fingerprint}";
            ReviewTrustButton.Visibility = Visibility.Visible;
            CopyLinkButton.Visibility = Visibility.Collapsed;
            CopyCodeButton.Visibility = Visibility.Collapsed;
            OpenDeviceButton.Visibility = Visibility.Collapsed;
            AuthorizationBanner.Visibility = Visibility.Visible;
            PageScroll.ScrollToTop();
        }
        else if (!string.IsNullOrWhiteSpace(url) || !string.IsNullOrWhiteSpace(code))
        {
            activeAuth = new AuthState(target, authority, null, url, code);
            var label = kind switch
            {
                "mobile_authorization" => "手机审批授权",
                "device_authorization" => "设备码授权",
                "browser_authorization" => "浏览器授权",
                _ => "授权登录",
            };
            AuthorizationTitle.Text = $"{label} · {target}";
            AuthorizationDetail.Text = string.Join("\n", new[]
            {
                string.IsNullOrWhiteSpace(code) ? null : $"设备码：{code}",
                string.IsNullOrWhiteSpace(url) ? null : $"链接：{url}",
            }.Where(x => x is not null));
            ReviewTrustButton.Visibility = Visibility.Collapsed;
            CopyLinkButton.Visibility = string.IsNullOrWhiteSpace(url) ? Visibility.Collapsed : Visibility.Visible;
            CopyCodeButton.Visibility = string.IsNullOrWhiteSpace(code) ? Visibility.Collapsed : Visibility.Visible;
            OpenDeviceButton.Visibility = string.IsNullOrWhiteSpace(url) ? Visibility.Collapsed : Visibility.Visible;
            AuthorizationBanner.Visibility = Visibility.Visible;
            PageScroll.ScrollToTop();
        }
    }

    private async void ReviewTrust(object sender, RoutedEventArgs e)
    {
        if (activeAuth?.Fingerprint is null) return;
        var auth = activeAuth;
        var dialog = new FormDialog(this, "核对服务器 TLS 指纹",
            $"服务器：{auth.Authority}\nSHA-256：{auth.Fingerprint}\n\n确认信任此服务器吗？", "信任并保存");
        if (dialog.ShowDialog() != true) return;
        bool trusted = false;
        await Perform(async () =>
        {
            await Checked(["trust", "add", auth.Authority, auth.Fingerprint]);
            HideAuthBanner();
            trusted = true;
            Notify($"已信任 {auth.Authority}，正在继续授权…");
        });
        if (trusted && !closing && !string.IsNullOrWhiteSpace(auth.Target))
            await RunAuthorizationAsync(auth.Target);
    }

    private void CopyLink(object sender, RoutedEventArgs e)
    {
        if (activeAuth?.Url is { } url)
        {
            Clipboard.SetText(url);
            Notify("已复制授权链接。");
        }
    }

    private void CopyCode(object sender, RoutedEventArgs e)
    {
        if (activeAuth?.Code is { } code)
        {
            Clipboard.SetText(code);
            Notify("已复制设备码。");
        }
    }

    private void OpenDevice(object sender, RoutedEventArgs e)
    {
        if (activeAuth?.Url is { } url)
            Open(url);
    }

    private void CancelAuthorization(object sender, RoutedEventArgs e)
    {
        StopLoginProcess();
        HideAuthBanner();
    }

    private void StopLoginProcess()
    {
        var proc = loginProcess;
        loginProcess = null;
        if (proc is not null)
            Cli.Stop(proc);
    }

    private void HideAuthBanner()
    {
        activeAuth = null;
        AuthorizationBanner.Visibility = Visibility.Collapsed;
    }

    // --- Live Log Drawer ---

    private void ToggleJournal(object sender, RoutedEventArgs e)
    {
        journalOpen = !journalOpen;
        Activity.Visibility = journalOpen ? Visibility.Visible : Visibility.Collapsed;
        ClearLogButton.Visibility = journalOpen ? Visibility.Visible : Visibility.Collapsed;
        LogArrow.Data = Geometry.Parse(journalOpen ? "M5 7 L10 12 15 7" : "M7 5 L12 10 7 15");
    }

    private void ClearActivity(object sender, RoutedEventArgs e)
    {
        logLines.Clear();
        Activity.Clear();
    }

    private void AppendLog(string line)
    {
        if (closing) return;
        logLines.Enqueue(line);
        while (logLines.Count > 240)
            logLines.Dequeue();
        Activity.Text = string.Join(Environment.NewLine, logLines);
        Activity.ScrollToEnd();
    }

    private sealed record AuthState(string Target, string Authority, string? Fingerprint, string? Url, string? Code);
}

internal enum TargetConnectionState
{
    Stopped,
    Connecting,
    Online,
    Retrying,
}

internal sealed class TargetRow(string address) : INotifyPropertyChanged
{
    private string status = "未运行";
    private TargetConnectionState state = TargetConnectionState.Stopped;
    private Brush dotBrush = Brushes.Gray;

    public string Address { get; } = address;

    public string Status
    {
        get => status;
        private set { if (status != value) { status = value; OnChanged(nameof(Status)); } }
    }

    public TargetConnectionState State => state;

    public Brush DotBrush
    {
        get => dotBrush;
        private set { if (!Equals(dotBrush, value)) { dotBrush = value; OnChanged(nameof(DotBrush)); } }
    }

    public void SetState(TargetConnectionState nextState, string nextStatus, ResourceDictionary resources)
    {
        state = nextState;
        Status = nextStatus;
        var key = nextState switch
        {
            TargetConnectionState.Online => "Success",
            TargetConnectionState.Connecting or TargetConnectionState.Retrying => "Waiting",
            _ => "Muted",
        };
        if (Application.Current?.TryFindResource(key) is Brush appBrush)
            DotBrush = appBrush;
        else if (resources[key] is Brush localBrush)
            DotBrush = localBrush;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
