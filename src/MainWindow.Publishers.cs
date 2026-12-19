using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private readonly Queue<ActivityLine> activity = [];
    private Guid? inspectedJob;
    private int activitySize;
    private bool readingPublishPolicy;

    private void TargetKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter || Target.IsDropDownOpen) return;
        e.Handled = true;
        // Enter in the address field alone must not start an opted-in shell publication.
        if (SelectedShells() != WindowsShells.None)
        {
            ConnectButton.Focus();
            return;
        }
        StartPublisher(sender, e);
    }

    private void ToggleOptions(object sender, RoutedEventArgs e)
    {
        bool show = OptionsPanel.Visibility != Visibility.Visible;
        LaunchMenu.IsOpen = false;
        CheckLaunchButton.Content = "校验启动配置";
        OptionsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdatePublishers();
        if (show) RevealOptions();
        else PageScroll.ScrollToTop();
        Chevron.Data = System.Windows.Media.Geometry.Parse(show ? "M5 7 L10 12 15 7" : "M7 5 L12 10 7 15");
    }

    private void RevealOptions() => Dispatcher.InvokeAsync(() => OptionsPanel.BringIntoView(),
        System.Windows.Threading.DispatcherPriority.Loaded);

    private void OptionsChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        CheckLaunchButton.Content = "校验启动配置";
        bool inline = UseInput.IsChecked == true;
        if (sender == UseInput || sender == UseFile)
            UpdateTargets();
        LaunchToml.Visibility = inline ? Visibility.Visible : Visibility.Collapsed;
        if (inline && sender == UseInput) RevealOptions();
        int count = LaunchConfig.Lines(Overrides.Text).Length;
        var source = inline ? "独立 TOML" : LaunchToml.Text.Length > 0 ? "当前文件 · TOML 草稿未启用" : "";
        string mode = LoginMode.SelectedIndex switch { 1 => "设备码授权", 2 => "浏览器授权", _ => "" };
        LaunchSummary.Text = string.Join("  ·  ", new[] { mode, source, count > 0 ? $"{count} 项覆盖" : "" }
            .Where(part => part.Length > 0));
        ResetButton.Visibility = LaunchSummary.Text.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTargets()
    {
        var text = Target.Text;
        Target.ItemsSource = UseInput.IsChecked == true ? null : hosts.Select(host => host.Preferred).ToArray();
        Target.Text = text;
    }

    private void ResetOptions(object sender, RoutedEventArgs e)
    {
        LoginMode.SelectedIndex = 0;
        UseFile.IsChecked = true;
        LaunchToml.Clear();
        Overrides.Clear();
        OptionsChanged(sender, e);
    }

    // Omitting -F lets the CLI handle a missing default file on first launch.
    private string? SelectedFile => DefaultAwareConfig(config);

    private LaunchConfig CurrentLaunch()
    {
        if (UseInput.IsChecked != true && config is null)
            throw new InvalidOperationException("请先选择配置文件，或填写独立 TOML。");
        return LaunchConfig.Create(SelectedFile, UseInput.IsChecked == true ? LaunchToml.Text : null, Overrides.Text);
    }

    private async void CheckLaunch(object sender, RoutedEventArgs e)
        => await Perform(async () =>
        {
            Notice.Visibility = Visibility.Collapsed;
            var launch = CurrentLaunch();
            var overrides = Overrides.Text;
            CheckLaunchButton.Content = "校验启动配置";
            await Checked([.. launch.Flags, "--check-config"], launch.File, launch.Input);
            if (launch.Input == (UseInput.IsChecked == true ? LaunchToml.Text : null) && overrides == Overrides.Text)
                CheckLaunchButton.Content = "校验通过";
        });

    private async void StartPublisher(object sender, RoutedEventArgs e)
    {
        if (busy || closing || readingPublishPolicy) return;
        readingPublishPolicy = true;
        try
        {
            var target = RequireTarget(Target.Text);
            var launch = CurrentLaunch();
            var stablePath = config;
            string? startupRevision = null;
            if (launch.Input is null && launch.Flags.Length == 0)
            {
                var tree = (await ConfigCommand(["config", "tree"])).Json();
                if (closing || !WindowsShellPublication.SameLocalPath(config, stablePath) || Target.Text.Trim() != target) return;
                ReadShellConfig(tree);
                if (freshDefaultShellProfile) startupRevision = tree.Text("revision");
                var current = CurrentLaunch();
                if (current.Input != launch.Input || current.Flags.Length != 0) return;
            }
            var mode = LoginAuthorization.Mode(LoginMode.SelectedIndex);
            var identity = launch.Input is null
                ? hosts.FirstOrDefault(host => host.Preferred == target)?.Target ?? target : target;
            var ordinary = new PublisherJob(target,
                WindowsShellPublication.Foreground(launch, target, mode, WindowsShells.None, supportedShells),
                launch.File, false, identity, launch.Input);
            var shells = SelectedShells();
            if (shells == WindowsShells.None) { StartJob(ordinary); return; }
            if (!WindowsShellPublication.SupportsOwnerAddress(target))
            {
                AskInNotice($"{target} 是配置别名。终端发布必须明确填写账号和中继（user@host）。",
                    "本次仅发布配置资源", () => StartJob(ordinary));
                return;
            }
            var terminal = new PublisherJob(target,
                WindowsShellPublication.Foreground(launch, target, mode, shells, supportedShells, configured: true),
                launch.File, false, identity, launch.Input) { OrdinaryFallback = ordinary };
            var names = string.Join("、", new[] { shells.HasFlag(WindowsShells.PowerShell) ? "PowerShell" : null,
                shells.HasFlag(WindowsShells.Cmd) ? "CMD" : null }.Where(item => item is not null));
            var rule = startupRevision is null ? "" : "首次发布会先把 PowerShell 默认值写入当前配置。";
            AskInNotice($"发布到 {target}：当前配置的资源，以及仅发布账号可用的 {names}。{rule}",
                $"确认发布（含 {names}）", async () =>
                {
                    if (!WindowsShellPublication.SameLocalPath(config, stablePath) || UseInput.IsChecked == true
                        || LaunchConfig.Lines(Overrides.Text).Length != 0 || Target.Text.Trim() != target)
                    {
                        Notify("发布配置已切换；请重新选择发布。", true);
                        return;
                    }
                    if (startupRevision is not null && stablePath is not null)
                    {
                        if (busy || Unsaved)
                        {
                            Notify("请先保存或撤销 TOML 草稿，再重新确认发布。", true);
                            return;
                        }
                        await Perform(async () =>
                        {
                            await ConfigCommand(["config", "terminal"], JsonSerializer.Serialize(new {
                                revision = startupRevision, cmd = false, powershell = true, initialize_fresh = true
                            }));
                            await SelectConfig(stablePath);
                            StartJob(terminal);
                        });
                    }
                    else StartJob(terminal);
                },
                "本次仅发布配置资源", () => StartJob(ordinary));
        }
        catch (Exception error) { Notify(error.Message, true); }
        finally { readingPublishPolicy = false; }
    }

    private void StartBackground(object sender, RoutedEventArgs e)
    {
        try
        {
            var launch = CurrentLaunch();
            StartJob(new("[background]", [.. launch.Flags, "--background"], launch.File, false, null, launch.Input));
        }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private static string RequireTarget(string? target)
    {
        var trimmed = target?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('-') || trimmed.Any(char.IsWhiteSpace))
            throw new InvalidOperationException("请输入配置别名或 user@host。");
        return trimmed;
    }

    private void AuthorizeCurrent(object sender, RoutedEventArgs e) => Authorize(relay: false);

    private void AuthorizeRelay(object sender, RoutedEventArgs e) => Authorize(relay: true);

    private void PublishOnly(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Target.Text))
        {
            FocusTarget();
            Notify("请输入发布目标，只挂载你准备共享的资源。");
            return;
        }
        StartPublisher(sender, e);
    }

    private void Authorize(bool relay)
    {
        if (loginJob is not null)
        {
            Notify("已有登录正在进行，请在发布页完成或取消。");
            return;
        }
        string title = relay ? "登录中继" : "保存发布授权";
        string detail = relay
            ? "将在本机浏览器授权此客户端访问中继上获准的资源。不会启动本机发布，也不授予管理权限。"
            : "只保存本机发布所用的授权。可在另一台设备完成设备码确认，登录不会启动发布。";
        var dialog = new FormDialog(this, title, detail, "登录");
        var target = dialog.TextField("目标（别名或 user@host）", Target.Text);
        ComboBox? mode = null;
        if (!relay)
        {
            mode = dialog.Choices("授权方式", new[] { "自动", "设备码", "本机浏览器" });
            mode.SelectedIndex = (int)LoginAuthorization.Mode(LoginMode.SelectedIndex);
        }
        if (dialog.ShowDialog() != true) return;
        try
        {
            var selected = RequireTarget(target.Text);
            var args = relay ? LoginAuthorization.RelayLogin(selected)
                : LoginAuthorization.Login(selected, LoginAuthorization.Mode(mode?.SelectedIndex ?? 0));
            StartJob(new(selected, args, SelectedFile, true, selected, relayLogin: relay));
        }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private async void StartJob(PublisherJob job)
    {
        try
        {
            if (closing)
                return;
            if (job.Login ? loginJob is not null : publishers.Any(job.SamePublication))
                throw new InvalidOperationException("该操作已经在运行。");

            Notice.Visibility = Visibility.Collapsed;
            var process = cli.Start(job.Args, job.Config);
            job.Process = process;
            job.Pid = process.Id;
            if (job.Login)
            {
                loginJob = job;
                LoginButton.Visibility = Visibility.Collapsed;
                RelayLoginButton.IsEnabled = false;
                CancelLoginButton.Visibility = Visibility.Visible;
                ConnectNav.IsChecked = true;
                ShowPage("Connect");
                Notify($"正在为 {job.Label} 获取授权。");
            }
            else
            {
                CloseTools();
                if (ConnectPage.IsVisible) SetMenu(false);
                adding = false;
                publishers.Add(job);
                routes.Add(new PublisherRoute(job, job.Label, null));
                page = (routes.Count - 1) / PageSize;
                UpdatePublishers();
                if (ConnectPage.IsVisible) AddTarget.Focus();
            }
            Log(job, job.Login ? "授权中" : "正在连接");
            var result = await cli.ReadAsync(process, job.Input, line => Log(job, line),
                message => HandleEvent(job, message), captureOutput: false);
            string? shellFailure = !job.Cancelled && !job.Login && job.Args.Contains(WindowsShellPublication.ConfiguredPublishFlag)
                ? WindowsShellPublication.ExplainPublicationFailure(result) : null;
            if (shellFailure is not null && job.OrdinaryFallback is { } ordinary &&
                !authorization.OfType<TrustRequest>().Any(request => request.Job == job))
                AskInNotice(shellFailure, "本次仅发布配置资源", () => StartJob(ordinary), error: true);
            else if (!job.Cancelled && result.ExitCode != 0 && !authorization.OfType<TrustRequest>().Any(request => request.Job == job))
                Notify(shellFailure ?? (result.Errors.Contains("this server does not support device-code login yet", StringComparison.Ordinal)
                    ? $"{job.Label} 不支持设备码登录。请选择浏览器授权，或请服务器管理员更新 Meter。"
                    : $"{job.Label} 已退出（{result.ExitCode}）。请查看活动日志。"), true);
            else if (!job.Cancelled && job.Login && result.ExitCode == 0)
                Notify(job.RelayLogin ? $"{job.Label} 已保存中继访问授权。" : $"{job.Label} 已保存发布授权。");
            Log(job, job.Cancelled ? "已停止" : shellFailure ?? $"进程已退出（{result.ExitCode}）");
        }
        catch (Exception error) { Notify(error.Message, true); }
        finally
        {
            job.Process = null;
            if (loginJob == job)
            {
                loginJob = null;
                CancelLoginButton.Visibility = Visibility.Collapsed;
                LoginButton.Visibility = Visibility.Visible;
                RelayLoginButton.IsEnabled = true;
            }
            publishers.Remove(job);
            foreach (var route in routes.Where(route => route.Job == job).ToArray())
                routes.Remove(route);
            authorization.RemoveAll(request => request.Job == job && (request is not TrustRequest || job.Cancelled));
            if (!closing)
            {
                UpdatePublishers();
                UpdateAuthorization();
                if (job.Login && !job.Cancelled && !authorization.Any(request => request.Job == job))
                    await Perform(RefreshIdentity);
            }
        }
    }

    private void HandleEvent(PublisherJob job, JsonElement message)
    {
        if (closing || job.Cancelled)
            return;
        switch (message.Text("type"))
        {
            case "publisher" when message.Text("target") is { } target:
                var state = message.Text("state");
                if (state is not ("connected" or "disconnected"))
                    break;

                var route = ObserveRoute(job, target);
                var next = state == "connected" ? RouteState.Online : RouteState.Retrying;
                if (next == RouteState.Online
                    && authorization.RemoveAll(request => request is OAuthRequest && request.Job == job) > 0)
                    UpdateAuthorization();
                if (route.State != next)
                {
                    route.State = next;
                    Log(job, $"{target} · {route.Status}");
                }
                UpdatePublishers();
                break;
            case "trust" when message.Text("authority") is { } authority && message.Text("fingerprint") is { } fingerprint:
                if (!authorization.OfType<TrustRequest>().Any(request => request.Job == job && request.Authority == authority && request.Fingerprint == fingerprint))
                    authorization.Add(new TrustRequest(job, authority, fingerprint));
                UpdateAuthorization();
                break;
            case "device_code" or "browser_authorization"
                when LoginPrompt.FromEvent(message, DateTimeOffset.UtcNow) is { } prompt:
                authorization.RemoveAll(request => request is OAuthRequest && request.Job == job);
                authorization.Add(new OAuthRequest(job, prompt));
                UpdateAuthorization();
                break;
        }
    }

    private PublisherRoute ObserveRoute(PublisherJob job, string target)
    {
        var existing = routes.FirstOrDefault(route => route.Job == job && route.Target == target);
        if (existing is not null)
            return existing;

        var placeholder = routes.FirstOrDefault(route => route.Job == job && route.Target is null);
        if (placeholder is not null)
        {
            placeholder.AssignTarget(target, job.Identity is not null);
            return placeholder;
        }

        var created = new PublisherRoute(job, target, target);
        routes.Add(created);
        return created;
    }

    private void UpdateAuthorization()
    {
        var next = authorization.FirstOrDefault();
        AuthorizationBanner.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        ArrangeStage();
        if (next is not null)
            Dispatcher.InvokeAsync(() => AuthorizationBanner.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        ReviewTrustButton.Visibility = next is TrustRequest ? Visibility.Visible : Visibility.Collapsed;
        OpenDeviceButton.Visibility = next is OAuthRequest ? Visibility.Visible : Visibility.Collapsed;
        CopyCodeButton.Visibility = next is OAuthRequest { Prompt.Code: not null } ? Visibility.Visible : Visibility.Collapsed;
        CopyLinkButton.Visibility = CopyCodeButton.Visibility;
        switch (next)
        {
            case TrustRequest trust:
                AuthorizationTitle.Text = "等待核对 TLS 指纹";
                AuthorizationDetail.Text = $"{trust.Authority}  ·  {trust.Fingerprint}";
                break;
            case OAuthRequest oauth:
                var prompt = oauth.Prompt;
                AuthorizationTitle.Text = prompt.Code is null ? "等待浏览器授权" : $"设备码  {prompt.Code}";
                string instruction = prompt.Code is null ? "" : "\n可在手机或其他电脑打开授权页面，并核对设备码。";
                string relay = prompt.Relay is null ? "" : $"中继：{prompt.Relay.GetLeftPart(UriPartial.Authority)}\n";
                AuthorizationDetail.Text = $"{relay}授权页：{prompt.Url.GetLeftPart(UriPartial.Path)}\n{oauth.Job.Label} · {prompt.ExpiresAt.LocalDateTime:t} 到期{instruction}";
                break;
        }
    }

    private async void ReviewTrust(object sender, RoutedEventArgs e)
        => await Perform(async () =>
        {
            if (authorization.FirstOrDefault() is not TrustRequest request) return;
            if (!Confirm("信任服务器身份",
                $"{request.Authority}\n{request.Fingerprint}\n\n请通过可信渠道与服务器管理员核对公钥指纹。", "信任此指纹"))
                return;

            await Checked(["trust", "add", request.Authority, request.Fingerprint]);
            authorization.RemoveAll(item => item is TrustRequest trust
                && trust.Authority == request.Authority && trust.Fingerprint == request.Fingerprint);
            UpdateAuthorization();
            if (request.Job.Process is not { HasExited: false } && !request.Job.Cancelled)
            {
                if (request.Job.Args.Contains(WindowsShellPublication.ConfiguredPublishFlag))
                    Notify("服务器身份已确认。请重新选择发布并核对当前终端设置。");
                else
                    StartJob(request.Job.Restart());
            }
            await RefreshIdentity();
        });

    private void CancelLogin(object sender, RoutedEventArgs e)
    {
        if (loginJob is not null)
            StopJob(loginJob);
    }

    private void CancelAuthorization(object sender, RoutedEventArgs e)
    {
        if (authorization.FirstOrDefault() is not { } request)
            return;
        StopJob(request.Job);
    }

    private void CopyCode(object sender, RoutedEventArgs e)
    {
        if (ActiveLoginPrompt() is not { Code: { } code }) return;
        try { Clipboard.SetText(code); }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private void CopyLink(object sender, RoutedEventArgs e)
    {
        if (ActiveLoginPrompt() is not { Code: not null } prompt) return;
        try { Clipboard.SetText(prompt.Url.AbsoluteUri); }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private void OpenDevice(object sender, RoutedEventArgs e)
    {
        if (ActiveLoginPrompt() is not { } prompt) return;
        try { Open(prompt.Url.AbsoluteUri); }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private LoginPrompt? ActiveLoginPrompt()
    {
        if (authorization.FirstOrDefault() is not OAuthRequest request) return null;
        if (!request.Prompt.IsExpired(DateTimeOffset.UtcNow)) return request.Prompt;
        authorization.Remove(request);
        UpdateAuthorization();
        Notify("授权链接已过期，请重新登录。", true);
        return null;
    }

    private void StopPublisher(object sender, RoutedEventArgs e)
    {
        if (Strip.Probe.HasValue) return;
        if (PublisherGrid.SelectedItem is not PublisherRoute route)
        {
            Notify("请先选择发布线路。");
            return;
        }
        var count = routes.Count(item => item.Job == route.Job);
        if (count > 1 && !Confirm("停止后台发布", $"此进程管理 {count} 条发布线路，停止后这些线路会一起断开。", "停止进程"))
            return;
        StopJob(route.Job);
    }

    private void StopJob(PublisherJob job)
    {
        try
        {
            Cli.Stop(job.Process);
            job.Cancelled = true;
            foreach (var route in routes.Where(route => route.Job == job))
                route.State = RouteState.Stopping;
            UpdatePublishers();
            authorization.RemoveAll(request => request.Job == job);
            UpdateAuthorization();
        }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private void Log(PublisherJob job, string line)
    {
        if (closing)
            return;
        var text = $"[{DateTime.Now:HH:mm:ss}] {job.Label}  {line}";
        text = text[..Math.Min(text.Length, 24000)];
        activity.Enqueue(new(job.Key, text));
        JournalPane.Visibility = Visibility.Visible;
        if (activity.Count == 1) ArrangeStage();
        activitySize += text.Length + 2;
        while (activitySize > 64000)
            activitySize -= activity.Dequeue().Text.Length + 2;
        if (inspectedJob is null || inspectedJob == job.Key)
            AppendBounded(Activity, text, 24000);
    }

    private void InspectPublisher(object sender, SelectionChangedEventArgs e)
    {
        var route = PublisherGrid.SelectedItem as PublisherRoute;
        DisplayMoment();
        inspectedJob = route?.Job.Key;
        ReloadActivity();
    }

    private void ShowAllLogs(object sender, RoutedEventArgs e) => PublisherGrid.SelectedIndex = -1;

    private void ReloadActivity()
    {
        ActivityTitle.Text = inspectedJob is null ? "日志" : "进程日志";
        AllLogs.Visibility = inspectedJob is null ? Visibility.Collapsed : Visibility.Visible;
        Activity.Clear();
        foreach (var line in activity.Where(line => inspectedJob is null || line.Job == inspectedJob))
            AppendBounded(Activity, line.Text, 24000);
    }

    private void ClearActivity(object sender, RoutedEventArgs e)
    {
        if (inspectedJob is null)
            activity.Clear();
        else
        {
            var otherJobs = activity.Where(line => line.Job != inspectedJob).ToArray();
            activity.Clear();
            foreach (var line in otherJobs)
                activity.Enqueue(line);
        }
        activitySize = activity.Sum(line => line.Text.Length + 2);
        Activity.Clear();
        if (activity.Count == 0 && Activity.Visibility == Visibility.Visible) ToggleJournal(this, e);
        UpdatePublishers();
    }

    private static void AppendBounded(TextBox output, string line, int limit)
    {
        var follow = output.CaretIndex == output.Text.Length || output.LineCount <= 1;
        var selection = output.SelectionStart;
        var length = output.SelectionLength;
        var remove = Math.Max(0, output.Text.Length + line.Length + 2 - limit);
        if (remove > 0)
        {
            var existing = output.Text;
            var split = remove < existing.Length ? existing.IndexOf('\n', remove) : -1;
            remove = split < 0 ? existing.Length : split + 1;
            output.Text = existing[remove..];
        }
        output.AppendText(line.Length > limit ? line[..(limit - 2)] : line);
        output.AppendText(Environment.NewLine);
        if (follow)
        {
            output.CaretIndex = output.Text.Length;
            output.ScrollToEnd();
        }
        else
            output.Select(Math.Max(0, selection - remove), Math.Min(length, Math.Max(0, selection + length - remove)));
    }

    private async void Logout(object sender, RoutedEventArgs e) => await ChangeAccount("logout", "退出账号");
    private async void Forget(object sender, RoutedEventArgs e) => await ChangeAccount("forget", "删除登出记录");

    private async Task ChangeAccount(string operation, string action)
        => await Perform(async () =>
        {
            if (AccountGrid.SelectedItem is not AccountRow row)
                throw new InvalidOperationException("请先选择账号。");
            if (!Confirm(action, row.Target, action))
                return;
            var result = await cli.RunAsync(["auth", operation, "--id", row.Id, "--json"]);
            if (result.ExitCode != 0 && !string.IsNullOrWhiteSpace(result.Output))
                throw new InvalidOperationException(string.Join(Environment.NewLine, result.Json().Rows("results")
                    .Select(item => item.Text("error")).OfType<string>()));
            result.RequireSuccess();
            await RefreshIdentity();
            Notify($"{action}已完成。");
        });

    private async void AddTrust(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        var dialog = new FormDialog(this, "添加服务器指纹", "请输入从服务器管理员处核对过的精确 SPKI 公钥指纹。", "添加");
        var host = dialog.TextField("服务器（host:port）");
        var key = dialog.TextField("公钥指纹（SHA256:…）");
        if (dialog.ShowDialog() != true) return;
        await Checked(["trust", "add", host.Text.Trim(), key.Text.Trim()]);
        await RefreshIdentity();
        Notify("已添加服务器指纹。");
    });

    private async void RemoveTrust(object sender, RoutedEventArgs e) => await Perform(async () =>
    {
        if (TrustGrid.SelectedItem is not TrustRow row)
            throw new InvalidOperationException("请先选择一条可信服务器记录。");
        if (!Confirm("移除服务器指纹", $"{row.Authority}\n{row.Fingerprint}", "移除"))
            return;
        await Checked(["trust", "remove", row.Authority, row.Fingerprint]);
        await RefreshIdentity();
        Notify("已移除服务器指纹。");
    });

    private static string[] Arguments(string text) =>
        text.Length == 0 ? [] : text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private void ConsolePreset(object sender, RoutedEventArgs e)
    {
        var preset = (string)((Button)sender).Tag;
        ConsoleArgs.Text = preset.Replace("|", Environment.NewLine);
        if (preset.StartsWith("-F|-|", StringComparison.Ordinal))
        {
            ConsoleInput.Focus();
        }
    }

    private async void RunConsole(object sender, RoutedEventArgs e)
    {
        if (command is not null) return;
        try
        {
            var args = Arguments(ConsoleArgs.Text);
            if (args.Length == 0 || args[0].Length == 0)
                throw new InvalidOperationException("请输入命令参数。");
            command = cli.Start(args, LaunchConfig.HasOwnSource(args) ? null : SelectedFile);
            RunButton.IsEnabled = false;
            StopCommandButton.IsEnabled = true;
            ConsoleOutput.Clear();
            ConsoleStatus.Text = "运行中";
            var result = await cli.ReadAsync(command, ConsoleInput.Text, line => AppendBounded(ConsoleOutput, line, 100000),
                captureOutput: false);
            ConsoleStatus.Text = $"退出码 {result.ExitCode}";
        }
        catch (Exception error)
        {
            ConsoleStatus.Text = "执行失败";
            Notify(error.Message, true);
        }
        finally
        {
            command = null;
            RunButton.IsEnabled = true;
            StopCommandButton.IsEnabled = false;
        }
    }

    private void StopConsole(object sender, RoutedEventArgs e)
    {
        try { Cli.Stop(command); }
        catch (Exception error) { Notify(error.Message, true); }
    }
}

internal sealed class PublisherJob(string label, string[] args, string? config, bool login, string? identity, string? input = null, bool relayLogin = false)
{
    internal PublisherJob? OrdinaryFallback { get; init; }
    public Guid Key { get; } = Guid.NewGuid();
    public string? Input { get; } = input;
    public string Label { get; } = label;
    public string[] Args { get; } = args;
    public string? Config { get; } = config;
    public string? Identity { get; } = identity;
    public bool Login { get; } = login;
    public bool RelayLogin { get; } = relayLogin;
    public bool Cancelled { get; set; }
    public Process? Process { get; set; }
    public int Pid { get; set; }
    // A second launch to the same endpoint may publish a different device or mount set.
    public bool SamePublication(PublisherJob other) =>
        Config == other.Config && Identity == other.Identity && Input == other.Input
        && Overrides(Args).SequenceEqual(Overrides(other.Args));

    private static IEnumerable<string> Overrides(string[] arguments)
    {
        for (int i = 0; i + 1 < arguments.Length && arguments[i] == "--set"; i += 2)
            yield return arguments[i + 1];
    }

    public PublisherJob Restart() => new(Label, Args, Config, Login, Identity, Input, RelayLogin);
}

internal sealed class PublisherRoute(PublisherJob job, string label, string? target) : INotifyPropertyChanged
{
    public RouteHistory History { get; } = new();
    private RouteState state;
    public PublisherJob Job { get; } = job;
    public string Label { get; private set; } = label;
    public string? Target { get; private set; } = target;
    public string ChangedAt { get; private set; } = DateTime.Now.ToString("HH:mm:ss");
    public RouteState State
    {
        get => state;
        set
        {
            if (state == value) return;
            History.Record(value, Environment.TickCount64);
            state = value;
            ChangedAt = DateTime.Now.ToString("HH:mm:ss");
            PropertyChanged?.Invoke(this, new(nameof(ChangedAt)));
            PropertyChanged?.Invoke(this, new(nameof(State)));
            PropertyChanged?.Invoke(this, new(nameof(Status)));
        }
    }

    public string Status => RouteHistory.Describe(State);

    private long? probe;
    private RouteHistory? snapshot;
    public RouteHistory DisplayHistory => snapshot ?? History;
    public RouteState? DisplayState => probe is long at ? DisplayHistory.At(at) : State;
    public string DisplayStatus => DisplayState is RouteState recorded ? RouteHistory.Describe(recorded) : "尚无记录";
    public string DisplayTime => probe is null ? ChangedAt : "";

    public void Preview(long? moment)
    {
        // Live pruning must not remove an interval while it is being inspected.
        if (moment is null) snapshot = null;
        else snapshot ??= History.Snapshot();
        probe = moment;
        PropertyChanged?.Invoke(this, new(nameof(DisplayState)));
        PropertyChanged?.Invoke(this, new(nameof(DisplayStatus)));
        PropertyChanged?.Invoke(this, new(nameof(DisplayTime)));
    }

    public void AssignTarget(string value, bool keepAlias)
    {
        Target = value;
        if (!keepAlias || Label == value) Label = value;
        else Label = $"{Label}  ·  {value}";
        PropertyChanged?.Invoke(this, new(nameof(Label)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed record ActivityLine(Guid Job, string Text);

internal abstract record AuthorizationRequest(PublisherJob Job);
internal sealed record TrustRequest(PublisherJob Job, string Authority, string Fingerprint) : AuthorizationRequest(Job);
internal sealed record OAuthRequest(PublisherJob Job, LoginPrompt Prompt) : AuthorizationRequest(Job);
