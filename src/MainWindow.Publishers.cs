using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private readonly Queue<ActivityLine> activity = [];
    private PublisherJob? inspectedJob;
    private int activitySize;
    private bool stackedDeck;

    private void ResizePublishDeck(object sender, SizeChangedEventArgs e)
    {
        var stack = e.NewSize.Width < 850;
        if (stackedDeck == stack)
            return;
        stackedDeck = stack;
        DeckGutter.Width = new GridLength(stack ? 0 : 24);
        DeckJournal.Width = stack ? new GridLength(0) : new GridLength(0.83, GridUnitType.Star);
        Grid.SetColumn(JournalPane, stack ? 0 : 2);
        Grid.SetRow(JournalPane, stack ? 1 : 0);
        JournalPane.Margin = stack ? new Thickness(0, 22, 0, 0) : new Thickness(0);
        Activity.Height = stack ? 173 : 278;
    }

    private void StartPublisher(object sender, RoutedEventArgs e)
    {
        try
        {
            var target = RequireTarget(Target.Text);
            var selected = ChooseMode("发布 " + target, "授权方式");
            if (selected is not null)
                StartJob(new(target, [target, .. selected], config, false,
                    hosts.FirstOrDefault(host => host.Preferred == target)?.Target ?? target));
        }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private void StartBackground(object sender, RoutedEventArgs e)
        => StartJob(new("[background]", ["--background"], config, false, null));

    private static string RequireTarget(string? target)
    {
        var trimmed = target?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('-') || trimmed.Any(char.IsWhiteSpace))
            throw new InvalidOperationException("请输入配置别名或 user@host。");
        return trimmed;
    }

    private string[]? ChooseMode(string title, string field)
    {
        var dialog = new FormDialog(this, title, "首次连接需要核对服务器 TLS 指纹。", "继续");
        var mode = dialog.Choices(field, new[] { "自动", "设备码", "本机浏览器" });
        if (dialog.ShowDialog() != true) return null;
        return mode.SelectedIndex switch { 1 => ["--device-code"], 2 => ["--browser"], _ => [] };
    }

    private void AuthorizeCurrent(object sender, RoutedEventArgs e)
    {
        if (loginJob is not null)
        {
            Notify("已有登录正在进行，请在连接页完成或取消。");
            return;
        }
        var dialog = new FormDialog(this, "保存授权", "授权完成后可以用此前保存的身份发布资源。", "登录");
        var target = dialog.TextField("目标（别名或 user@host）", Target.Text);
        var mode = dialog.Choices("授权方式", new[] { "自动", "设备码", "本机浏览器" });
        if (dialog.ShowDialog() != true) return;
        try
        {
            var selected = RequireTarget(target.Text);
            string[] flags = mode.SelectedIndex switch { 1 => ["--device-code"], 2 => ["--browser"], _ => [] };
            StartJob(new(selected, ["login", selected, .. flags], config, true, selected));
        }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private async void StartJob(PublisherJob job)
    {
        try
        {
            if (closing)
                return;
            if (job.Config is null)
                throw new InvalidOperationException("请先读取或选择配置。");
            if (job.Login ? loginJob is not null : publishers.Any(other =>
                other.Config == job.Config && other.Identity == job.Identity))
                throw new InvalidOperationException("该操作已经在运行。");

            var process = cli.Start(job.Args, job.Config);
            job.Process = process;
            job.Pid = process.Id;
            if (job.Login)
            {
                loginJob = job;
                CancelLoginButton.Visibility = Visibility.Visible;
                ConnectNav.IsChecked = true;
                ShowPage("Connect");
                Notify($"正在为 {job.Label} 获取授权。");
            }
            else
            {
                publishers.Add(job);
                routes.Add(new PublisherRoute(job, job.Label, null));
                UpdatePublishers();
            }
            Log(job, job.Login ? "授权中" : "正在连接");
            var result = await cli.ReadAsync(process, null, line => Log(job, line),
                message => HandleEvent(job, message), captureOutput: false);
            if (!job.Cancelled && result.ExitCode != 0 && !authorization.Any(request => request.Job == job))
                Notify($"{job.Label} 已退出（{result.ExitCode}）。请查看活动日志。", true);
            else if (!job.Cancelled && job.Login && result.ExitCode == 0)
                Notify($"{job.Label} 已保存授权。");
            Log(job, job.Cancelled ? "已停止" : $"进程已退出（{result.ExitCode}）");
        }
        catch (Exception error) { Notify(error.Message, true); }
        finally
        {
            job.Process = null;
            if (loginJob == job)
            {
                loginJob = null;
                CancelLoginButton.Visibility = Visibility.Collapsed;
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
                when Uri.TryCreate(message.Text("url"), UriKind.Absolute, out var url)
                && url.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(url.UserInfo):
                var expires = message.TryGetProperty("expires_in", out var seconds) && seconds.TryGetInt32(out var duration)
                    ? DateTime.Now.AddSeconds(Math.Clamp(duration, 0, 600)) : DateTime.Now;
                var code = message.Text("code");
                authorization.RemoveAll(request => request is OAuthRequest && request.Job == job);
                authorization.Add(new OAuthRequest(job, url, expires, code));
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

    private void UpdatePublishers()
    {
        PublisherCount.Text = routes.Where(route => route.State == RouteState.Online)
            .Select(route => route.Target).Distinct().Count().ToString();
        PublisherSummary.Text = publishers.Count == 0 ? "" : $"{publishers.Count} 个进程";
        NoPublishers.Visibility = publishers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateAuthorization()
    {
        var next = authorization.FirstOrDefault();
        AuthorizationBanner.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
        ReviewTrustButton.Visibility = next is TrustRequest ? Visibility.Visible : Visibility.Collapsed;
        OpenDeviceButton.Visibility = next is OAuthRequest ? Visibility.Visible : Visibility.Collapsed;
        CopyCodeButton.Visibility = next is OAuthRequest { Code: not null } ? Visibility.Visible : Visibility.Collapsed;
        switch (next)
        {
            case TrustRequest trust:
                AuthorizationTitle.Text = "等待核对 TLS 指纹";
                AuthorizationDetail.Text = $"{trust.Authority}  ·  {trust.Fingerprint}";
                break;
            case OAuthRequest oauth:
                AuthorizationTitle.Text = oauth.Code is null ? "等待浏览器授权" : $"设备码  {oauth.Code}";
                AuthorizationDetail.Text = $"{oauth.Url.GetLeftPart(UriPartial.Path)}\n{oauth.Job.Label} · {oauth.ExpiresAt:t} 到期";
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
                StartJob(request.Job.Restart());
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
        if (authorization.FirstOrDefault() is not OAuthRequest { Code: { } code }) return;
        try { Clipboard.SetText(code); }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private void OpenDevice(object sender, RoutedEventArgs e)
    {
        if (authorization.FirstOrDefault() is not OAuthRequest oauth) return;
        try { Open(oauth.Url.AbsoluteUri); }
        catch (Exception error) { Notify(error.Message, true); }
    }

    private void StopPublisher(object sender, RoutedEventArgs e)
    {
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
        activity.Enqueue(new(job, text));
        activitySize += text.Length + 2;
        while (activitySize > 64000)
            activitySize -= activity.Dequeue().Text.Length + 2;
        if (inspectedJob is null || inspectedJob == job)
            AppendBounded(Activity, text, 24000);
    }

    private void InspectPublisher(object sender, SelectionChangedEventArgs e)
    {
        if (PublisherGrid.SelectedItem is PublisherRoute route)
        {
            inspectedJob = route.Job;
            ReloadActivity();
        }
    }

    private void ShowAllLogs(object sender, RoutedEventArgs e)
    {
        PublisherGrid.UnselectAll();
        inspectedJob = null;
        ReloadActivity();
    }

    private void ReloadActivity()
    {
        ActivityTitle.Text = inspectedJob is null ? "活动日志" : $"进程日志 · {inspectedJob.Label}";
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
        => ConsoleArgs.Text = ((string)((Button)sender).Tag).Replace("|", Environment.NewLine);

    private async void RunConsole(object sender, RoutedEventArgs e)
    {
        if (command is not null) return;
        try
        {
            var args = Arguments(ConsoleArgs.Text);
            if (args.Length == 0 || args[0].Length == 0)
                throw new InvalidOperationException("请输入命令参数。");
            command = cli.Start(args, args[0] is "-F" or "trust" ? null : config);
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

internal sealed class PublisherJob(string label, string[] args, string? config, bool login, string? identity)
{
    public string Label { get; } = label;
    public string[] Args { get; } = args;
    public string? Config { get; } = config;
    public string? Identity { get; } = identity;
    public bool Login { get; } = login;
    public bool Cancelled { get; set; }
    public Process? Process { get; set; }
    public int Pid { get; set; }
    public PublisherJob Restart() => new(Label, Args, Config, Login, Identity);
}

internal sealed class PublisherRoute(PublisherJob job, string label, string? target) : INotifyPropertyChanged
{
    private RouteState state;
    public PublisherJob Job { get; } = job;
    public string Label { get; private set; } = label;
    public string? Target { get; private set; } = target;
    public string ProcessLabel => Job.Identity is null ? $"后台进程 {Job.Pid}" : $"PID {Job.Pid}";
    public string ChangedAt { get; private set; } = DateTime.Now.ToString("HH:mm:ss");
    public RouteState State
    {
        get => state;
        set
        {
            if (state == value) return;
            state = value;
            ChangedAt = DateTime.Now.ToString("HH:mm:ss");
            PropertyChanged?.Invoke(this, new(nameof(ChangedAt)));
            PropertyChanged?.Invoke(this, new(nameof(State)));
            PropertyChanged?.Invoke(this, new(nameof(Status)));
        }
    }

    public string Status => State switch
    {
        RouteState.Online => "已连接",
        RouteState.Retrying => "等待重连",
        RouteState.Stopping => "正在停止",
        _ => "正在连接",
    };

    public void AssignTarget(string value, bool keepAlias)
    {
        Target = value;
        if (!keepAlias || Label == value) Label = value;
        else Label = $"{Label}  ·  {value}";
        PropertyChanged?.Invoke(this, new(nameof(Label)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed record ActivityLine(PublisherJob Job, string Text);

internal abstract record AuthorizationRequest(PublisherJob Job);
internal sealed record TrustRequest(PublisherJob Job, string Authority, string Fingerprint) : AuthorizationRequest(Job);
internal sealed record OAuthRequest(PublisherJob Job, Uri Url, DateTime ExpiresAt, string? Code) : AuthorizationRequest(Job);
