using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using Ssmcp.Windows;

// Exercise the real WPF buttons and Process.Start against a fixture executable, never a real relay.
internal static class Program
{
    private const string FixtureRoot = "SSMCP_TEST_UI_FIXTURE_ROOT";
    private const string Target = "demo@relay.example";
    private const string NewConfig = "config.toml";

    [STAThread]
    private static int Main(string[] args)
    {
        if (string.Equals(Path.GetFileName(Environment.ProcessPath), "ssmcp.exe", StringComparison.OrdinalIgnoreCase))
            return FakeCli(args);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Use the production resource declarations without giving the test app a StartupUri.
        using (var reader = XmlReader.Create(Path.Combine(AppContext.BaseDirectory, "Fixture.App.xaml"),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
        {
            var source = XElement.Load(reader);
            XNamespace ns = source.Name.Namespace;
            var styles = source.Element(ns + "Application.Resources")
                ?? throw new InvalidOperationException("The Windows app has no resource declarations.");
            var dictionary = new XElement(ns + "ResourceDictionary",
                source.Attributes().Where(a => a.IsNamespaceDeclaration), styles.Nodes());
            app.Resources = (ResourceDictionary)XamlReader.Parse(dictionary.ToString(SaveOptions.DisableFormatting));
        }
        return app.Dispatcher.Invoke(RunWindowsChecks, DispatcherPriority.Normal);
    }

    private static int RunWindowsChecks()
    {
        // WPF publishes from a dispatcher's synchronization context in the app.
        // Invoke the fixture within that same context so asynchronous CLI cleanup returns to the UI thread.
        Check(SynchronizationContext.Current is DispatcherSynchronizationContext,
            "Native fixture must run inside a WPF dispatcher operation");
        var root = Directory.CreateTempSubdirectory("ssmcp-ui-").FullName;
        var cli = Path.Combine(AppContext.BaseDirectory, "cli");
        if (Directory.Exists(cli))
            throw new InvalidOperationException("Test output must not contain a production CLI.");
        Directory.CreateDirectory(cli);
        try
        {
            var host = Path.Combine(AppContext.BaseDirectory, "UiChecks.exe");
            File.Copy(host, Path.Combine(cli, "ssmcp.exe"));
            foreach (var file in new[] { "UiChecks.dll", "UiChecks.deps.json", "UiChecks.runtimeconfig.json", "SSMCP.dll" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(cli, file));

            CheckPluginPage(root);
            var fresh = Path.Combine(root, "fresh-shell-profile");
            var window = Start(fresh);
            CheckAndroidDesign(window);
            CheckUnifiedHeader(window);
            CheckLaunchFlyout(window);
            CheckUpdatePreview(window);
            Check(window.FindName("WindowsShellPanel") is null, "Home has no terminal settings card");
            Check(!Invocations(fresh).Any(Launch), "Opening the window must not start publishing");
            var menu = Get<Button>(window, "MenuButton").ContextMenu;
            void Page(string name)
            {
                var item = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, name));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            Page("Resources");
            Check(Get<CheckBox>(window, "PreferPowerShell").IsChecked == true &&
                  Get<CheckBox>(window, "PreferCmd").IsChecked == false, "Fresh profile defaults only to PowerShell");
            Get<CheckBox>(window, "PreferCmd").IsChecked = true;
            Click(Get<Button>(window, "SaveShellPreferencesButton"));
            Check(File.ReadAllText(Path.Combine(fresh, "shell-choice")) == "3", "Stored both explicit terminal choices");
            Page("Connect");
            Get<ComboBox>(window, "LoginMode").SelectedIndex = 1;
            Click(Get<Button>(window, "ConnectButton"));
            Check(!Invocations(fresh).Any(Launch), "Terminal runs only after an explicit publish review");
            Click(Get<Button>(window, "NoticePrimary"));
            Expect(fresh, ["--set", "prefix=${HOSTNAME}", "--windows-shell", "cmd", "--windows-shell", "powershell", Target, "--device-code"]);
            WaitFor(() => Get<ListBox>(window, "PublisherGrid").Items.Count == 0);
            Page("Resources");
            Get<CheckBox>(window, "PreferCmd").IsChecked = false;
            Click(Get<Button>(window, "SaveShellPreferencesButton"));
            Page("Connect");
            Click(Get<Button>(window, "PublishOnlyButton"));
            Click(Get<Button>(window, "NoticePrimary"));
            Expect(fresh, ["--set", "prefix=${HOSTNAME}", "--windows-shell", "powershell", Target, "--device-code"]);
            WaitFor(() => Get<ListBox>(window, "PublisherGrid").Items.Count == 0);
            Click(Get<Button>(window, "CheckLaunchButton"));
            Expect(fresh, ["--set", "prefix=${HOSTNAME}", "--check-config"]);

            Click(Get<Button>(window, "BackgroundButton"));
            Expect(fresh, ["--set", "prefix=${HOSTNAME}", "--background"]);
            WaitFor(() => Get<ListBox>(window, "PublisherGrid").Items.Count == 0);
            Authorize(window, "RelayLoginButton", "登录中继");
            Expect(fresh, ["route", "login", Target, "--browser"]);
            WaitFor(() => Get<Button>(window, "RelayLoginButton").IsEnabled);
            Authorize(window, "LoginButton", "保存发布授权");
            Expect(fresh, ["login", Target, "--device-code"]);
            WaitFor(() => Get<Button>(window, "RelayLoginButton").IsEnabled);
            Check(!File.Exists(Path.Combine(fresh, NewConfig)), "UI never changes the CLI's config");
            window.Close();

            window = Start(fresh);
            Check(File.ReadAllText(Path.Combine(fresh, "shell-choice")) == "2",
                "CMD opt-out is durable across restart");
            window.Close();

            var existing = Path.Combine(root, "existing-empty-cli-config");
            Directory.CreateDirectory(existing);
            File.WriteAllText(Path.Combine(existing, NewConfig), "");
            window = Start(existing);
            Click(Get<Button>(window, "ConnectButton"));
            Expect(existing, ["--set", "prefix=${HOSTNAME}", Target]);
            WaitFor(() => Get<ListBox>(window, "PublisherGrid").Items.Count == 0);
            Check(File.ReadAllText(Path.Combine(existing, NewConfig)) == "", "Preserve the user's explicit config");
            window.Close();

            var unsupported = Path.Combine(root, "unsupported-shell-relay");
            Directory.CreateDirectory(unsupported);
            File.WriteAllText(Path.Combine(unsupported, "reject-owner-shell"), "");
            window = Start(unsupported);
            Click(Get<Button>(window, "ConnectButton"));
            Click(Get<Button>(window, "NoticePrimary"));
            WaitFor(() => Get<TextBlock>(window, "NoticeText").Text.Contains("该中继不支持", StringComparison.Ordinal));
            Check(Get<TextBox>(window, "Activity").Text.Contains("Windows shell publishing requires", StringComparison.Ordinal),
                "Retain the precise CLI diagnostic in the activity log");
            Check(!Get<TextBox>(window, "Activity").Text.Contains("DO-NOT-LOG-DEVICE-CODE", StringComparison.Ordinal),
                "Malformed authorization records must not echo device code in the activity log");
            WaitFor(() => Get<ListBox>(window, "PublisherGrid").Items.Count == 0);
            Check(!Invocations(unsupported).Any(args => args.SequenceEqual([Target])),
                "No silent ordinary publication after unsupported owner relay");
            Click(Get<Button>(window, "NoticePrimary"));
            Expect(unsupported, ["--set", "prefix=${HOSTNAME}", Target]);
            WaitFor(() => Get<ListBox>(window, "PublisherGrid").Items.Count == 0);
            window.Close();

            var legacy = Path.Combine(root, "legacy-cli");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, "legacy"), "");
            window = Start(legacy, oldCli: true);
            Check(window.FindName("WindowsShellPanel") is null,
                "The old CLI also has no settings card on Home.");
            Click(Get<Button>(window, "ConnectButton"));
            Expect(legacy, ["--set", "prefix=${HOSTNAME}", Target]);
            WaitFor(() => Get<ListBox>(window, "PublisherGrid").Items.Count == 0);
            window.Close();
            CheckMissingDefaultConfig(root);
            CheckLocalResourceMountPicker(root);
            CheckAuthorizationLifecycle(root);
            CheckPublishLifecycle(root);
            Console.WriteLine("WPF clean profile, explicit publisher, saved opt-out, existing profile, old CLI, and route separation passed.");
            return 0;
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(cli, recursive: true);
        }
    }

    private static bool Exited(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException) { return true; }
    }

    private static int ActiveFixturePid(string fixture)
    {
        var file = Path.Combine(fixture, "fixture.pid");
        int pid = 0;
        WaitFor(() => File.Exists(file) && int.TryParse(File.ReadAllText(file), out pid));
        Check(!Exited(pid), "Fixture child must really remain active during the busy assertion");
        return pid;
    }

    private static void CheckAuthorizationLifecycle(string root)
    {
        using var oauth = new LocalOauthFixture();
        foreach (var (buttonName, title, scope) in new[] {
            ("RelayLoginButton", "登录中继", "中继访问授权"),
            ("LoginButton", "保存发布授权", "发布授权")
        })
        {
            var fixture = Path.Combine(root, buttonName + "-lifecycle");
            Directory.CreateDirectory(fixture);
            File.WriteAllText(Path.Combine(fixture, "fixture.oauth"), oauth.Endpoint);
            var window = Start(fixture);
            try
            {
                bool relay = buttonName == "RelayLoginButton";
                Get<ComboBox>(window, "LoginMode").SelectedIndex = 1;
                var cancel = Get<Button>(window, "CancelLoginButton");
                var toggle = Get<Button>(window, "RelayLoginButton");
                for (int round = 0; round < 2; round++)
                {
                    File.Delete(Path.Combine(fixture, "fixture.pid"));
                    Authorize(window, buttonName, title);
                    WaitFor(() => cancel.IsVisible && !toggle.IsEnabled &&
                        (relay ? Get<TextBlock>(window, "AuthorizationTitle").Text == "等待浏览器授权"
                            : Get<TextBlock>(window, "AuthorizationTitle").Text.Contains("FIXTURE-CODE", StringComparison.Ordinal)));
                    int pid = ActiveFixturePid(fixture);
                    Check(!Get<TextBox>(window, "Activity").Text.Contains("FIXTURE-CODE", StringComparison.Ordinal),
                        "Device-code events belong in authorization UI, not diagnostic logs");
                    if (round == 0)
                        Click(cancel);
                    else
                        File.WriteAllText(Path.Combine(fixture, "fixture.complete"), "");
                    WaitFor(() => Exited(pid) && toggle.IsEnabled && !cancel.IsVisible &&
                        !Get<Border>(window, "AuthorizationBanner").IsVisible);
                    var notice = Get<TextBlock>(window, "NoticeText").Text;
                    Check(round == 0 ? !notice.Contains("已保存", StringComparison.Ordinal)
                        : notice.Contains("已保存" + scope, StringComparison.Ordinal),
                        "Only a completed login may claim it saved authorization");
                }
            }
            finally { CloseFixtureWindow(window); }
        }
        Check(oauth.BrowserRequests == 2 && oauth.DeviceRequests == 2,
            "Relay uses browser OAuth and publish can independently use a device code");
        Console.WriteLine("Both Windows login entry points reported busy, canceled owned processes, and reported successful exits.");
    }

    private static void CheckPublishLifecycle(string root)
    {
        foreach (var entry in new[] { "ConnectButton", "PublishOnlyButton" })
        {
            var fixture = Path.Combine(root, entry + "-lifecycle");
            Directory.CreateDirectory(fixture);
            File.WriteAllText(Path.Combine(fixture, "fixture.publish"), "");
            var window = Start(fixture);
            try
            {
                var grid = Get<ListBox>(window, "PublisherGrid");
                for (int round = 0; round < 2; round++)
                {
                    Console.WriteLine($"Publication lifecycle {entry}, round {round + 1}: begin.");
                    File.Delete(Path.Combine(fixture, "fixture.pid"));
                    Click(Get<Button>(window, entry));
                    Click(Get<Button>(window, "NoticePrimary"));
                    WaitFor(() => grid.Items.Count == 1);
                    int pid = ActiveFixturePid(fixture);
                    Console.WriteLine($"Publication lifecycle {entry}, round {round + 1}: fixture process {pid} active.");
                    Check(Get<TextBox>(window, "Activity").Text.Contains("正在连接", StringComparison.Ordinal),
                        "Foreground publication shows connecting feedback while the process is alive");
                    if (round == 0)
                    {
                        grid.SelectedIndex = 0;
                        var stop = Get<Button>(window, "StopRoute");
                        WaitFor(() => stop.IsVisible);
                        Click(stop);
                    }
                    else
                        File.WriteAllText(Path.Combine(fixture, "fixture.complete"), "");
                    WaitFor(() => Exited(pid) && grid.Items.Count == 0);
                    Console.WriteLine($"Publication lifecycle {entry}, round {round + 1}: process exited.");
                    Check(Get<TextBox>(window, "Activity").Text.Contains(round == 0 ? "已停止" : "进程已退出（0）",
                        StringComparison.Ordinal), "Show intentional stop or process exit separately");
                }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Publication lifecycle {entry} failed: {error}");
                throw;
            }
            finally { CloseFixtureWindow(window); }
        }
        Console.WriteLine("Both Windows publication entry points reported progress and recovered on owned-child stop or exit.");
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    private static int Hit(MainWindow window, UIElement visual, Point point)
    {
        Point screen = visual.PointToScreen(point);
        int x = (int)Math.Round(screen.X), y = (int)Math.Round(screen.Y);
        int location = (x & 0xffff) | ((y & 0xffff) << 16);
        return SendMessage(new WindowInteropHelper(window).Handle, 0x0084, IntPtr.Zero, new IntPtr(location)).ToInt32();
    }

    private static void CheckUnifiedHeader(MainWindow window)
    {
        var chrome = WindowChrome.GetWindowChrome(window);
        Check(chrome is { CaptionHeight: > 0, UseAeroCaptionButtons: false } &&
            chrome.GlassFrameThickness == new Thickness(0), "Only the WPF header should be visible");
        var header = Get<Grid>(window, "WindowHeader");
        var maximize = Get<Button>(window, "MaximizeCaptionButton");
        var menu = Get<Button>(window, "MenuButton");
        var update = Get<Button>(window, "UpdatesButton");
        Check(Hit(window, header, new Point(header.ActualWidth / 2, 29)) == 2,
            "Blank header is native HTCAPTION for dragging and double-clicking");
        int nativeMaximize = Hit(window, maximize, new Point(maximize.ActualWidth / 2, maximize.ActualHeight / 2));
        Check(nativeMaximize == 9,
            $"Maximize is native HTMAXBUTTON, which Windows uses for Snap Layouts (was {nativeMaximize})");
        Check(Hit(window, menu, new Point(menu.ActualWidth / 2, menu.ActualHeight / 2)) == 1 &&
            Hit(window, update, new Point(update.ActualWidth / 2, update.ActualHeight / 2)) == 1,
            "Logo menu and updater are interactive, not drag targets");
        Click(maximize);
        WaitFor(() => window.WindowState == WindowState.Maximized);
        Check(System.Windows.Automation.AutomationProperties.GetName(maximize) == "还原窗口",
            "Expose maximize state as a restore action to accessibility clients");
        Click(maximize);
        WaitFor(() => window.WindowState == WindowState.Normal);

        Click(menu);
        var popup = menu.ContextMenu;
        WaitFor(() => popup.IsOpen && popup.IsVisible);
        var left = menu.PointToScreen(new Point());
        var bottom = menu.PointToScreen(new Point(0, menu.ActualHeight));
        var opened = popup.PointToScreen(new Point());
        Check(Math.Abs(opened.X - left.X) < 12 && opened.Y >= bottom.Y - 1,
            "Brand menu opens vertically, directly below the top-left logo");
        popup.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(popup), 0, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
        WaitFor(() => !popup.IsOpen);
        var root = Get<Grid>(window, "Root");
        var screenshot = Environment.GetEnvironmentVariable("SSMCP_WINDOWS_HEADER_PREVIEW");
        if (!string.IsNullOrWhiteSpace(screenshot))
        {
            var bounds = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                draw.DrawRectangle(window.Background, null, bounds);
                draw.DrawRectangle(new VisualBrush(root), null, bounds);
            }
            var image = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var file = File.Create(screenshot);
            png.Save(file);
        }
        Console.WriteLine("Native single-header hit testing, accessible maximize/restore, and actual WPF window render passed.");
    }

    private static void CheckLaunchFlyout(MainWindow window)
    {
        var tools = Get<Button>(window, "ToolsButton");
        var flyout = Get<System.Windows.Controls.Primitives.Popup>(window, "LaunchMenu");
        var launcher = Get<FrameworkElement>(window, "Launcher");
        var oldHeight = launcher.ActualHeight;
        Click(tools);
        var panel = (FrameworkElement)flyout.Child;
        WaitFor(() => flyout.IsOpen && panel.ActualHeight > 0);
        var popupBottom = panel.PointToScreen(new Point(0, panel.ActualHeight));
        Check(popupBottom.Y <= tools.PointToScreen(new Point()).Y + 1 && launcher.ActualHeight == oldHeight,
            "Publishing options open above sliders without stretching the page");
        panel.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(panel), 0, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        WaitFor(() => !flyout.IsOpen);
    }

    private static void CheckUpdatePreview(MainWindow window)
    {
        var entry = Get<Button>(window, "UpdatesButton");
        Check(entry.IsEnabled && System.Windows.Automation.AutomationProperties.GetName(entry) == "检查更新",
            "The update entry must be accessible and available without a relay");
        var assembly = typeof(MainWindow).Assembly;
        var asset = Activator.CreateInstance(assembly.GetType("Ssmcp.Windows.ReleaseAsset")!,
            new Uri("https://github.com/LIghtJUNction/ssmcp-win/releases/download/v0.2.5/ssmcp-win-v0.2.5-x64.msi"),
            16L, new string('a', 64));
        var release = Activator.CreateInstance(assembly.GetType("Ssmcp.Windows.DesktopUpdate")!,
            new Version(0, 2, 5), new Uri("https://github.com/LIghtJUNction/ssmcp-win/releases/tag/v0.2.5"), asset,
            Enum.Parse(assembly.GetType("Ssmcp.Windows.UpdateFlavor")!, "Full"));
        var method = typeof(MainWindow).GetMethod("CreateUpdateOffer", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var dialog = (Window)method.Invoke(window, [new Version(0, 2, 4), release, true])!;
        Check(dialog.Title == "更新至 v0.2.5", "Native update dialog identifies the newer stable version");
        bool captured = false;
        dialog.ContentRendered += (_, _) =>
        {
            try
            {
                var visual = (FrameworkElement)dialog.Content;
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                var rendered = new DrawingVisual();
                using (var draw = rendered.RenderOpen())
                {
                    var bounds = new Rect(0, 0, visual.ActualWidth, visual.ActualHeight);
                    draw.DrawRectangle(dialog.Background, null, bounds);
                    draw.DrawRectangle(new VisualBrush(visual), null, bounds);
                }
                bitmap.Render(rendered);
                var path = Environment.GetEnvironmentVariable("SSMCP_WINDOWS_UPDATE_PREVIEW");
                if (!string.IsNullOrWhiteSpace(path))
                {
                    var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using var output = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
                    png.Save(output);
                }
                captured = true;
            }
            finally { dialog.DialogResult = false; }
        };
        Check(dialog.ShowDialog() == false && captured,
            "The actual update dialog must render; the offline fixture never installs");
        Console.WriteLine("Native WPF update dialog rendered with a synthetic stable release.");
    }

    private static void CheckAndroidDesign(MainWindow window)
    {
        var brand = Get<System.Windows.Shapes.Path>(window, "ToolbarBrandMark");
        var hero = Get<System.Windows.Shapes.Path>(window, "Mark");
        Check(window.Icon is not null && ReferenceEquals(brand.Data, hero.Data),
            "The window has a launcher icon, and both brand marks share the official geometry");
        Check(brand.Data.Bounds.Width > 90 && brand.Data.Bounds.Height > 85,
            "The full Android mark must be rendered, not a fallback placeholder");
        var nav = Get<Button>(window, "MenuButton").ContextMenu.Items.OfType<MenuItem>().ToArray();
        Check(nav.Select(button => button.Tag as string).SequenceEqual(
            ["Connect", "Resources", "Plugins", "Accounts", "Config", "Console"]),
            "Left popup keeps the Windows labels and tab order");
        var apply = typeof(App).GetMethod("ApplyAndroidAppearance", BindingFlags.Static | BindingFlags.NonPublic)!;
        apply.Invoke(null, [Application.Current.Resources, true, false]);
        WaitFor(() => ((SolidColorBrush)brand.Fill).Color == Color.FromRgb(0x14, 0x17, 0x1B));
        Check(((SolidColorBrush)Application.Current.Resources["Accent"]).Color == Color.FromRgb(0x19, 0x52, 0xCD),
            "Android Blue light palette");
        apply.Invoke(null, [Application.Current.Resources, false, true]);
        WaitFor(() => ((SolidColorBrush)brand.Fill).Color == SystemColors.WindowTextColor);
        apply.Invoke(null, [Application.Current.Resources, false, false]);
        WaitFor(() => ((SolidColorBrush)brand.Fill).Color == Color.FromRgb(0xF5, 0xF5, 0xF6));
        Check(((SolidColorBrush)Application.Current.Resources["Accent"]).Color == Color.FromRgb(0xA3, 0xBF, 0xFF),
            "Android Blue dark palette");
        Console.WriteLine("Android mark, Windows navigation order, and live palette updates passed.");
    }

    private static MainWindow Start(string root, bool oldCli = false)
    {
        Directory.CreateDirectory(root);
        // Discard only this fixture's previous trace, not its saved preference.
        foreach (var record in Directory.EnumerateFiles(root, "*.call"))
            File.Delete(record);
        Environment.SetEnvironmentVariable(FixtureRoot, root);
        var window = (MainWindow)Activator.CreateInstance(typeof(MainWindow),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [Path.Combine(root, "shell-choice")], null)!;
        window.Show();
        WaitFor(() => Invocations(root).Any(a => a.SequenceEqual(["--windows-shells-capabilities"])));
        var field = typeof(MainWindow).GetField("busy", BindingFlags.NonPublic | BindingFlags.Instance)!;
        WaitFor(() => !(bool)field.GetValue(window)!);
        Get<ComboBox>(window, "Target").Text = Target;
        return window;
    }

    private static void CheckMissingDefaultConfig(string root)
    {
        var fixture = Path.Combine(root, "clean-default-config");
        Directory.CreateDirectory(fixture);
        File.WriteAllText(Path.Combine(fixture, "nested-default-config"), "");
        var window = Start(fixture);
        try
        {
            var target = Path.Combine(fixture, ".ssmcp", NewConfig);
            Check(!Directory.Exists(Path.GetDirectoryName(target)!), "Startup must not create the missing config directory");
            Check(Get<Border>(window, "Notice").Visibility == Visibility.Collapsed &&
                  Get<TextBlock>(window, "ConfigState").Text.Contains("新配置（未创建）"),
                "Missing default config must open in the normal empty state");
            var reselect = typeof(MainWindow).GetMethod("SelectConfig", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var task = (Task)reselect.Invoke(window, [Path.GetFullPath(target)])!;
            WaitFor(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
            Check(Invocations(fixture).Where(a => a.Contains("read") || a.Contains("tree")).All(a => !a.Contains("-F")),
                "Selecting the canonical path for the mixed-separator default must still stay implicit");
            Check(Invocations(fixture).Any(a => a.SequenceEqual(["config", "tree"])),
                "Use implicit default config, not explicit -F for empty setup");
            var configPage = Get<Button>(window, "MenuButton").ContextMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Tag, "Config"));
            configPage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Click(Children<Button>(window).Single(button => Equals(button.Content, "检查磁盘配置")));
            WaitFor(() => Get<TextBlock>(window, "NoticeText").Text.Contains("磁盘配置校验通过"));
            Check(Invocations(fixture).Any(a => a.SequenceEqual(["config", "validate"])) &&
                  !Directory.Exists(Path.GetDirectoryName(target)!),
                "Check disk config must stay implicit and must not create directories");
            Get<TextBox>(window, "TomlEditor").Text = "publisher_name = \"fixture\"";
            Click(Get<Button>(window, "SaveButton"));
            WaitFor(() => File.Exists(target) && Get<TextBlock>(window, "ConfigState").Text == "已同步");
            Check(File.ReadAllText(target) == "publisher_name = \"fixture\"", "Explicit save creates the parent and TOML");
        }
        finally { CloseFixtureWindow(window); }
    }

    private static void CheckLocalResourceMountPicker(string root)
    {
        var fixture = Path.Combine(root, "mount-existing-resources");
        Directory.CreateDirectory(fixture);
        var resources = Path.Combine(fixture, "resources.json");
        File.WriteAllText(resources, """
            [{"path":"/mcp/clock","transport":"http","kind":"directory","source":"http://127.0.0.1:19777/mcp","registered":true},
             {"path":"/mcp/local-tool","transport":"stdio","kind":"directory","source":"C:/tools/synthetic.exe","registered":true},
             {"path":"/local/readme","kind":"file","source":"../Files/read me.txt","registered":false},
             {"path":"/local/notes","kind":"directory","source":"C:/Fixture Directory","registered":false},
             {"path":"/network","kind":"directory","transport":"network","source":"","registered":true},
             {"path":"/unknown","kind":"unsupported","source":"should-not-appear","registered":false}]
            """);
        var window = Start(fixture);
        try
        {
            var resourcesMenu = Get<Button>(window, "MenuButton").ContextMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Tag, "Resources"));
            resourcesMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Get<TextBox>(window, "ResourceFilter").Text = "unmatched-visual-filter";
            var add = Children<Button>(window).Single(button => Equals(button.Content, "添加挂载"));
            void Edit(bool confirm)
            {
                Exception? failure = null;
                window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var dialog = Application.Current.Windows.OfType<Window>().Single(w => w.Title == "添加挂载");
                    try
                    {
                        string Name(DependencyObject target) => System.Windows.Automation.AutomationProperties.GetName(target);
                        var combo = Children<ComboBox>(dialog).Single(control => Name(control) == "从本地资源选择");
                        var text = Children<TextBox>(dialog).Single(control => Name(control) == "来源");
                        var destination = Children<TextBox>(dialog).Single(control => Name(control) == "挂载路径");
                        var mode = Children<TextBox>(dialog).Single(control => Name(control) == "权限（八进制）");
                        var scope = Children<ComboBox>(dialog).Single(control => Name(control) == "作用范围");
                        Check(combo.Items.Count == 4 && combo.SelectedIndex == -1 && text.Text == "",
                            "Eligible configured resources are available even when the table is filtered; do not preselect.");
                        Check(combo.Focusable && combo.IsTabStop &&
                            System.Windows.Input.Keyboard.Focus(combo) == combo, "The resource picker accepts keyboard focus.");
                        var mappings = new[] {
                            ("/mcp/clock", "resource:/mcp/clock"),
                            ("/mcp/local-tool", "resource:/mcp/local-tool"),
                            ("/local/readme", "../Files/read me.txt"),
                            ("/local/notes", "C:/Fixture Directory"),
                        };
                        foreach (var (path, expected) in mappings)
                        {
                            combo.SelectedItem = combo.Items.Cast<object>().Single(o =>
                                (string)o.GetType().GetProperty("Path")!.GetValue(o)! == path);
                            Check(text.Text == expected, $"Expected {expected} for {path}");
                            Check(destination.Text == "/" && mode.Text == "0555" && scope.SelectedIndex == 0,
                                "Choosing a source must not alter mount destination, permissions or scope.");
                        }
                        text.Text = "C:/manual override.txt";
                        Check(combo.SelectedIndex == -1, "Manual source overrides selected resource.");
                        Check(!File.Exists(Path.Combine(fixture, "fixture.mount")), "Selecting a source must never write a mount.");
                        if (confirm)
                        {
                            combo.SelectedItem = combo.Items.Cast<object>().Single(o =>
                                (string)o.GetType().GetProperty("Path")!.GetValue(o)! == "/mcp/clock");
                            destination.Text = "/clock-copy";
                            mode.Text = "0500";
                            Click(Children<Button>(dialog).Single(button => Equals(button.Content, "确定")));
                        }
                    }
                    catch (Exception error) { failure = error; }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }));
                Click(add);
                if (failure is not null) throw new InvalidOperationException("Mount picker verification failed.", failure);
            }
            Edit(false);
            Check(!Invocations(fixture).Any(args => args.SequenceEqual(["config", "mount"])), "Cancel must not call CLI.");
            Edit(true);
            var saved = Path.Combine(fixture, "fixture.mount");
            WaitFor(() => File.Exists(saved));
            using var document = JsonDocument.Parse(File.ReadAllText(saved));
            var mount = document.RootElement;
            Check(mount.GetProperty("revision").GetString() == "fixture" &&
                  mount.GetProperty("host").ValueKind == JsonValueKind.Null &&
                  mount.GetProperty("path").GetString() == "/clock-copy" &&
                  mount.GetProperty("source").GetString() == "resource:/mcp/clock" &&
                  mount.GetProperty("mode").GetString() == "0500", "Explicit mount scope and permissions reach the CLI unchanged.");
            Check(!Invocations(fixture).Any(Launch), "Adding a mount never begins publication.");
            Console.WriteLine("Existing MCP/filesystem resource picker, keyboard focus, cancel and explicit CLI payload passed.");
        }
        finally { CloseFixtureWindow(window); }
    }

    private static void CheckPluginPage(string root)
    {
        var fixture = Path.Combine(root, "plugin-configuration");
        var window = Start(fixture);
        try
        {
            var item = Get<Button>(window, "MenuButton").ContextMenu.Items.OfType<MenuItem>()
                .Single(menu => Equals(menu.Tag, "Plugins"));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitFor(() => Get<DataGrid>(window, "PluginCatalog").Items.Count == 2 && Get<Button>(window, "PluginImportButton").IsEnabled);
            Check(!Get<Button>(window, "PluginInstallButton").IsEnabled, "Select a preset before install");
            Get<DataGrid>(window, "PluginCatalog").SelectedIndex = 0;
            Check(Get<Button>(window, "PluginInstallButton").IsEnabled, "Selected preset can be installed disabled");
            WaitFor(() => Get<TextBlock>(window, "CatalogPluginDetails").Text.Contains("P2MCP (p2mcp) · 1"));
            Check(Get<TextBlock>(window, "CatalogPluginDetails").Text.Contains("Synthetic") &&
                Get<TextBlock>(window, "CatalogPluginDetails").Text.Contains("官方预设目录"), "Catalog details reflect actual metadata");
            string Presence(object row) => (string)row.GetType().GetProperty("CatalogPresence")!.GetValue(row)!;
            Check(Presence(Get<DataGrid>(window, "PluginCatalog").Items[0]) == "未安装", "Catalog marker derives from current config");

            void Decide(string title, string button, bool cancel, string trigger)
            {
                Console.WriteLine($"Plugin preview: {title} ({(cancel ? "cancel" : "confirm")}).");
                bool completed = false;
                Exception? failure = null;
                Window? invokedDialog = null;
                var elapsed = Stopwatch.StartNew();
                var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };

                void Finish(Exception? error = null)
                {
                    tick.Stop();
                    failure = error;
                    completed = true;
                    // A failed fixture must unwind ShowDialog's nested dispatcher, not
                    // leave the CI job blocked in WaitFor's Dispatcher.Invoke.
                    if (error is not null)
                        foreach (var dialog in Application.Current.Windows.OfType<Window>()
                            .Where(w => w.Owner == window && w.IsVisible).ToArray())
                            dialog.Close();
                }

                tick.Tick += (_, _) =>
                {
                    try
                    {
                        if (invokedDialog is not null && !invokedDialog.IsVisible)
                        {
                            Finish();
                            return;
                        }
                        if (elapsed.Elapsed >= TimeSpan.FromSeconds(10))
                        {
                            Finish(new TimeoutException($"Plugin preview '{title}' did not open or close."));
                            return;
                        }
                        if (invokedDialog is not null) return;

                        var dialog = Application.Current.Windows.OfType<Window>()
                            .SingleOrDefault(w => w.Owner == window && w.Title == title && w.IsVisible);
                        if (dialog is null) return;
                        var field = Children<TextBox>(dialog).Single();
                        Check(field.IsReadOnly && field.Text.Contains("fixture-mcp"), "Actual command appears in read-only preview");
                        var target = Children<Button>(dialog).Single(b => Equals(b.Content, cancel ? "取消" : button));
                        // RaiseEvent(ButtonBase.ClickEvent) bypasses Button.OnClick and
                        // WPF's IsCancel dialog command. Invoke the actual button instead.
                        var peer = new ButtonAutomationPeer(target);
                        var invoke = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke);
                        invokedDialog = dialog;
                        invoke.Invoke();
                    }
                    catch (Exception error) { Finish(error); }
                };
                tick.Start();
                try
                {
                    Click(Get<Button>(window, trigger));
                    WaitFor(() => completed);
                    if (failure is not null) throw failure;
                    WaitFor(() => !(bool)typeof(MainWindow).GetField("busy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!);
                    Console.WriteLine($"Plugin preview closed: {title}.");
                }
                finally { tick.Stop(); }
            }
            Decide("安装官方插件", "禁用状态安装", true, "PluginInstallButton");
            Expect(fixture, ["plugin", "inspect", "p2mcp", "--registry", "--fingerprint"]);
            Check(!Invocations(fixture).Any(a => a.Take(2).SequenceEqual(["plugin", "install-reviewed"])),
                "Cancelling preview writes no plugin configuration");
            Decide("安装官方插件", "禁用状态安装", false, "PluginInstallButton");
            Expect(fixture, ["plugin", "install-reviewed", "p2mcp", new string('a', 64)]);
            WaitFor(() => Get<DataGrid>(window, "InstalledPlugins").Items.Count == 1);
            Get<DataGrid>(window, "InstalledPlugins").SelectedIndex = 0;
            Check(Get<Button>(window, "PluginEnableButton").IsEnabled, "Installed plugin starts disabled");
            WaitFor(() => Get<TextBlock>(window, "InstalledPluginDetails").Text.Contains("config.d/plugin-p2mcp.toml"));
            Check(Get<TextBlock>(window, "InstalledPluginDetails").Text.Contains("P2MCP (p2mcp) · 1") &&
                Get<TextBlock>(window, "InstalledPluginDetails").Text.Contains("Synthetic"), "Installed details reflect actual metadata");
            Check(Get<Button>(window, "PluginSettingsButton").IsEnabled, "Disabled plugin can open existing settings");
            Check(Presence(Get<DataGrid>(window, "PluginCatalog").Items[0]) == "已安装", "Catalog marker refreshes after install");
            Get<DataGrid>(window, "PluginCatalog").SelectedIndex = 0;
            Check(!Get<Button>(window, "PluginInstallButton").IsEnabled, "Already installed preset cannot be installed again");
            Decide("启用插件", "确认启用", false, "PluginEnableButton");
            Expect(fixture, ["plugin", "enable-exact", "p2mcp", new string('a', 64), "--yes"]);
            var installed = Get<DataGrid>(window, "InstalledPlugins");
            WaitFor(() => installed.Items.Count == 1);
            var row = installed.Items[0];
            Check(row.GetType().GetProperty("Enabled")!.GetValue(row) is true &&
                ((string)row.GetType().GetProperty("Status")!.GetValue(row)!).Contains("运行未知"),
                "Enabled is config status, not evidence of operation");
            installed.SelectedIndex = 0;
            Check(!Get<Button>(window, "PluginSettingsButton").IsEnabled &&
                Get<Button>(window, "PluginDisableButton").IsEnabled,
                "Enabled plugin must be disabled before editing structured settings");
            Check(!Invocations(fixture).Any(Launch), "Plugin UI never starts publication");
        }
        finally { CloseFixtureWindow(window); }
        var oldFixture = Path.Combine(root, "legacy-plugin-configuration");
        Directory.CreateDirectory(oldFixture);
        File.WriteAllText(Path.Combine(oldFixture, "legacy-plugin-api"), "");
        var oldWindow = Start(oldFixture);
        try
        {
            var item = Get<Button>(oldWindow, "MenuButton").ContextMenu.Items.OfType<MenuItem>()
                .Single(menu => Equals(menu.Tag, "Plugins"));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitFor(() => Get<DataGrid>(oldWindow, "PluginCatalog").Items.Count == 2 &&
                !(bool)typeof(MainWindow).GetField("busy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(oldWindow)!);
            Get<DataGrid>(oldWindow, "PluginCatalog").SelectedIndex = 0;
            Check(!Get<Button>(oldWindow, "PluginInstallButton").IsEnabled &&
                  !Get<Button>(oldWindow, "PluginImportButton").IsEnabled &&
                  Get<TextBlock>(oldWindow, "PluginState").Text.Contains("需要新版 CLI"),
                "Legacy plugin API permits inspection, not unreviewed mutation");
            Check(Get<Button>(oldWindow, "PluginInspectCatalogButton").IsEnabled, "Legacy catalog remains readable");
        }
        finally { CloseFixtureWindow(oldWindow); }
        Console.WriteLine("Native plugin page, cancellation, disabled install, exact activation and legacy gate passed.");
    }

    private static bool Launch(string[] args) =>
        args.Contains(Target) || args.Contains("--background");

    private static void Expect(string root, string[] expected) =>
        WaitFor(() => Invocations(root).Any(args => args.SequenceEqual(expected)));

    private static string[][] Invocations(string root) =>
        Directory.GetFiles(root, "*.call").Select(file => JsonSerializer.Deserialize<string[]>(File.ReadAllText(file))!).ToArray();

    private static int FakeCli(string[] arguments)
    {
        var root = Environment.GetEnvironmentVariable(FixtureRoot);
        if (string.IsNullOrEmpty(root))
            return 2;
        var record = Path.Combine(root, Guid.NewGuid().ToString("N"));
        File.WriteAllText(record + ".tmp", JsonSerializer.Serialize(arguments));
        File.Move(record + ".tmp", record + ".call");
        var config = File.Exists(Path.Combine(root, "nested-default-config"))
            ? Path.Combine(root, ".ssmcp", NewConfig) : Path.Combine(root, NewConfig);
        bool explicitPath = arguments.Length >= 2 && arguments[0] == "-F";
        string[] args = explicitPath ? arguments[2..] : arguments;
        if (explicitPath && args.SequenceEqual(["config", "validate"]) && !File.Exists(arguments[1]))
        {
            Console.Error.WriteLine("Configuration path does not exist.");
            return 1;
        }
        if (args.SequenceEqual(["--version"])) Console.WriteLine("ssmcp fixture");
        else if (args.SequenceEqual(["config", "path"])) Console.WriteLine(
            Path.GetDirectoryName(config) + "/" + Path.GetFileName(config));
        else if (args.SequenceEqual(["config", "read"])) Console.WriteLine(JsonSerializer.Serialize(
            File.Exists(config) ? File.ReadAllText(config) : null));
        else if (args.SequenceEqual(["config", "validate"])) Console.WriteLine("""{"valid":true,"sources":[]}""");
        else if (args.SequenceEqual(["config", "save"]))
        {
            using var request = JsonDocument.Parse(Console.ReadLine()!);
            var contents = request.RootElement.GetProperty("contents").GetString()!;
            if (File.Exists(config)) return 1;
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, contents);
        }
        else if (args.SequenceEqual(["config", "mount"]))
        {
            var body = Console.ReadLine()!;
            File.WriteAllText(Path.Combine(root, "fixture.mount.tmp"), body);
            File.Move(Path.Combine(root, "fixture.mount.tmp"), Path.Combine(root, "fixture.mount"));
        }
        else if (args.SequenceEqual(["config", "tree"])) Console.WriteLine(JsonSerializer.Serialize(new
        {
            sources = new[] { Path.GetDirectoryName(config) + "/" + Path.GetFileName(config) }, revision = "fixture", shared = Array.Empty<object>(),
            hosts = Array.Empty<object>(), resources = File.Exists(Path.Combine(root, "resources.json"))
                ? JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root, "resources.json")))
                : JsonSerializer.SerializeToElement(Array.Empty<object>()),
        }));
        else if (args.SequenceEqual(["plugin", "--help"]))
            Console.WriteLine(File.Exists(Path.Combine(root, "legacy-plugin-api"))
                ? "Usage: ssmcp plugin COMMAND [OPTIONS] --registry"
                : "Usage: ssmcp plugin COMMAND [OPTIONS] --registry install-reviewed ID FINGERPRINT update-reviewed ID FINGERPRINT enable-exact ID FINGERPRINT inspect ID --update inspect ID --fingerprint configure ID KEY OLD NEW config ID [--registry]");
        else if (args.Take(2).SequenceEqual(["plugin", "search"]))
            Console.WriteLine("""
                {"plugins":[{"id":"p2mcp","name":"P2MCP","version":"1","description":"Synthetic"},
                            {"id":"desktop-commander","name":"Desktop Commander","version":"1","description":"Synthetic"}]}
                """);
        else if (args.SequenceEqual(["plugin", "list"]))
        {
            var plugin = Path.Combine(root, "fixture.plugin");
            if (!File.Exists(plugin))
                Console.WriteLine("""{"plugins":[]}""");
            else
                Console.WriteLine(JsonSerializer.Serialize(new { plugins = new[] { new
                {
                    id = "p2mcp", name = "P2MCP", version = "1", description = "Synthetic",
                    enabled = File.ReadAllText(plugin) == "enabled", path = "config.d/plugin-p2mcp.toml"
                } } }));
        }
        else if (args.Take(2).SequenceEqual(["plugin", "inspect"]))
        {
            var review = JsonSerializer.Deserialize<JsonElement>("""
                {"schema_version":1,"id":"p2mcp","name":"P2MCP","version":"1",
                 "description":"Synthetic","homepage":"https://example.org","config":"command = 'fixture-mcp'"}
                """);
            Console.WriteLine(args.Contains("--fingerprint")
                ? JsonSerializer.Serialize(new { manifest = review, fingerprint = new string('a', 64) })
                : review.GetRawText());
        }
        else if (args.SequenceEqual(["plugin", "install-reviewed", "p2mcp", new string('a', 64)]))
            File.WriteAllText(Path.Combine(root, "fixture.plugin"), "disabled");
        else if (args.SequenceEqual(["plugin", "enable-exact", "p2mcp", new string('a', 64), "--yes"]))
            File.WriteAllText(Path.Combine(root, "fixture.plugin"), "enabled");
        else if (args.SequenceEqual(["auth", "list", "--json"])) Console.WriteLine("[]");
        else if (args.SequenceEqual(["--windows-shells-capabilities"]))
        {
            if (File.Exists(Path.Combine(root, "legacy"))) return 2;
            Console.WriteLine("""{"cmd":true,"powershell":true}""");
        }
        var authFixture = Path.Combine(root, "fixture.oauth");
        bool login = args.FirstOrDefault() == "login" || args.Take(2).SequenceEqual(["route", "login"]);
        if (login && File.Exists(authFixture))
        {
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            bool relay = args.Take(2).SequenceEqual(["route", "login"]);
            if (relay ? !args.Contains("--browser") || args.Contains("--device-code") : !args.Contains("--device-code"))
                return 3;
            var mode = relay ? "/browser" : "/device";
            var prompt = client.GetStringAsync(File.ReadAllText(authFixture) + mode).GetAwaiter().GetResult();
            Console.Error.WriteLine("ssmcp-event-v1 " + prompt);
            Console.Error.Flush();
            return WaitForFixtureExit(root);
        }
        if (args.Contains("--windows-shell") && File.Exists(Path.Combine(root, "fixture.publish")))
            return WaitForFixtureExit(root);
        if (args.Contains("--windows-shell") && File.Exists(Path.Combine(root, "reject-owner-shell")))
        {
            Console.Error.WriteLine("ssmcp-event-v1 {\"device_code\":\"DO-NOT-LOG-DEVICE-CODE\"");
            Console.Error.WriteLine("Error: Windows shell publishing requires authenticated owner-only relay execution");
            return 1;
        }
        return 0;
    }

    private static int WaitForFixtureExit(string root)
    {
        // Atomic publication prevents the UI-side waiter from seeing an incomplete
        // or exclusively open PID file while the child is still writing it.
        var pidFile = Path.Combine(root, "fixture.pid");
        File.WriteAllText(pidFile + ".tmp", Environment.ProcessId.ToString());
        File.Move(pidFile + ".tmp", pidFile);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            if (File.Exists(Path.Combine(root, "fixture.complete"))) return 0;
            Thread.Sleep(25);
        }
        return 2;
    }

    private static void Authorize(MainWindow owner, string buttonName, string title)
    {
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().Single(w => w.Title == title);
            Click(Children<Button>(dialog).Single(b => Equals(b.Content, "登录")));
        }));
        Click(Get<Button>(owner, buttonName));
    }

    private static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var descendant in Children<T>(child)) yield return descendant;
        }
    }

    // If an assertion fails while a fixture-owned process is active, closing the
    // application's window raises its real exit confirmation. Do not let cleanup
    // hide the original failure in a never-dismissed modal on a headless runner.
    private static void CloseFixtureWindow(MainWindow window)
    {
        if (!window.IsVisible) return;
        var elapsed = Stopwatch.StartNew();
        var handled = new HashSet<Window>();
        Exception? failure = null;
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        tick.Tick += (_, _) =>
        {
            try
            {
                var dialog = Application.Current.Windows.OfType<Window>()
                    .SingleOrDefault(w => w.Owner == window && w.IsVisible);
                if (dialog is null) return;
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(10))
                    throw new TimeoutException($"Fixture cleanup modal '{dialog.Title}' did not close.");
                if (!handled.Add(dialog)) return;
                string action = dialog.Title switch
                {
                    "退出 SSMCP" => "停止并退出",
                    "配置尚未保存" => "丢弃修改",
                    _ => throw new InvalidOperationException($"Unexpected fixture cleanup modal '{dialog.Title}'."),
                };
                var button = Children<Button>(dialog).Single(b => Equals(b.Content, action));
                Console.WriteLine($"Closing fixture-owned dialog: {dialog.Title}.");
                var peer = new ButtonAutomationPeer(button);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            }
            catch (Exception error)
            {
                failure = error;
                tick.Stop();
                foreach (var dialog in Application.Current.Windows.OfType<Window>()
                    .Where(w => w.Owner == window && w.IsVisible).ToArray())
                    dialog.Close();
            }
        };
        tick.Start();
        try { window.Close(); }
        finally { tick.Stop(); }
        if (failure is not null) throw new InvalidOperationException("Fixture cleanup failed.", failure);
        Check(!window.IsVisible, "Fixture window closes after its owned-process confirmation.");
    }

    private static T Get<T>(Window window, string name) => (T)window.FindName(name);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void WaitFor(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            if (condition()) return;
            Thread.Sleep(15);
        } while (timer.Elapsed < TimeSpan.FromSeconds(15));
        throw new TimeoutException("WPF fixture did not reach the expected state.");
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
