using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using Ssmcp.Windows;

// Exercise the real WPF minimalist home page and Process.Start against a fixture executable, never a real relay.
internal static class Program
{
    private const string FixtureRoot = "SSMCP_TEST_UI_FIXTURE_ROOT";
    private const string NewConfig = "config.toml";

    [STAThread]
    private static int Main(string[] args)
    {
        if (string.Equals(Path.GetFileName(Environment.ProcessPath), "ssmcp.exe", StringComparison.OrdinalIgnoreCase))
            return FakeCli(args);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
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

            var fresh = Path.Combine(root, "fresh-minimal-profile");
            var fakeAutoStart = new InMemoryAutoStartStore();
            var window = Start(fresh, fakeAutoStart);
            try
            {
                CheckAndroidDesign(window);
                CheckUpdatePreview(window);

                // 1. Fresh install creates default config.toml with powershell & cmd and prompts for address.
                var configPath = Path.Combine(fresh, NewConfig);
                Check(File.Exists(configPath), "Fresh launch must materialize default config.toml");
                var defaultToml = File.ReadAllText(configPath);
                Check(defaultToml.Contains("\"/powershell\"") && defaultToml.Contains("\"/cmd\"") &&
                      defaultToml.Contains("[windows_terminal]") && defaultToml.Contains("powershell = true") && defaultToml.Contains("cmd = true"),
                    "Default Windows config.toml must include powershell and cmd");
                Check(Get<Border>(window, "EmptyAddressPrompt").Visibility == Visibility.Visible &&
                      Get<ItemsControl>(window, "TargetList").Visibility == Visibility.Collapsed,
                    "Empty config must prompt the user to fill in connection addresses");

                // 2. Adding multiple addresses writes directly to config.toml and displays them.
                Get<TextBox>(window, "AddressInput").Text = "alice@ssmcp.lmm.best, bob@api.lmm.best";
                Click(Get<Button>(window, "AddAddressButton"));
                WaitFor(() => Get<ItemsControl>(window, "TargetList").Items.Count == 2);
                Check(Get<Border>(window, "EmptyAddressPrompt").Visibility == Visibility.Collapsed &&
                      Get<ItemsControl>(window, "TargetList").Visibility == Visibility.Visible,
                    "Configured targets must be displayed directly");
                var updatedToml = File.ReadAllText(configPath);
                Check(ConfigStore.ReadTargets(updatedToml).SequenceEqual(["alice@ssmcp.lmm.best", "bob@api.lmm.best"]),
                    "config.toml must be the single source of truth for added targets");

                // 3. Background service toggle starts/stops ssmcp --background.
                var serviceToggle = Get<CheckBox>(window, "ServiceToggle");
                Click(serviceToggle);
                WaitFor(() => Get<TextBlock>(window, "ServiceStatusText").Text.Contains("运行中", StringComparison.Ordinal)
                    && Invocations(fresh).Any(a => a.SequenceEqual(["--background"])));
                Click(serviceToggle);
                WaitFor(() => Get<TextBlock>(window, "ServiceStatusText").Text == "已停止");

                // 4. Start on boot toggle enables/disables AutoStartStore cleanly.
                var autoStartToggle = Get<CheckBox>(window, "AutoStartToggle");
                Check(autoStartToggle.IsChecked == false, "AutoStart starts disabled");
                Click(autoStartToggle);
                Check(autoStartToggle.IsChecked == true && fakeAutoStart.GetValue(AutoStartManager.ValueName) is not null,
                    "AutoStart toggle ON must register startup entry");
                Click(autoStartToggle);
                Check(autoStartToggle.IsChecked == false && fakeAutoStart.GetValue(AutoStartManager.ValueName) is null,
                    "AutoStart toggle OFF must remove startup entry");
            }
            finally { window.Close(); }

            // 5. Reopening with existing config.toml immediately displays saved addresses without prompting.
            var reopen = Start(fresh, fakeAutoStart);
            try
            {
                WaitFor(() => Get<ItemsControl>(reopen, "TargetList").Items.Count == 2);
                Check(Get<Border>(reopen, "EmptyAddressPrompt").Visibility == Visibility.Collapsed,
                    "Reopened app must directly display existing targets from config.toml");
            }
            finally { reopen.Close(); }

            Console.WriteLine("All native minimalist WPF UI checks passed.");
            return 0;
        }
        finally
        {
            if (Directory.Exists(cli)) Directory.Delete(cli, recursive: true);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static MainWindow Start(string root, IAutoStartStore autoStartStore)
    {
        Directory.CreateDirectory(root);
        foreach (var record in Directory.EnumerateFiles(root, "*.call"))
            File.Delete(record);
        Environment.SetEnvironmentVariable(FixtureRoot, root);
        var mgr = new AutoStartManager(autoStartStore, @"C:\Users\demo\AppData\Local\SSMCP Desktop\SSMCP.exe");
        var window = new MainWindow(mgr, startMinimized: false);
        window.Show();
        WaitFor(() => Invocations(root).Any(a => a.SequenceEqual(["config", "path"])));
        var field = typeof(MainWindow).GetField("busy", BindingFlags.NonPublic | BindingFlags.Instance)!;
        WaitFor(() => !(bool)field.GetValue(window)!);
        return window;
    }

    private static void CheckAndroidDesign(MainWindow window)
    {
        var brand = Get<System.Windows.Shapes.Path>(window, "ToolbarBrandMark");
        Check(window.Icon is not null && brand.Data.Bounds.Width > 90 && brand.Data.Bounds.Height > 85,
            "The window has a launcher icon and official brand mark");
        var apply = typeof(App).GetMethod("ApplyAndroidAppearance", BindingFlags.Static | BindingFlags.NonPublic)!;
        apply.Invoke(null, [Application.Current.Resources, true, false]);
        WaitFor(() => ((SolidColorBrush)brand.Fill).Color == Color.FromRgb(0x14, 0x17, 0x1B));
        apply.Invoke(null, [Application.Current.Resources, false, true]);
        WaitFor(() => ((SolidColorBrush)brand.Fill).Color == SystemColors.WindowTextColor);
        apply.Invoke(null, [Application.Current.Resources, false, false]);
        WaitFor(() => ((SolidColorBrush)brand.Fill).Color == Color.FromRgb(0xF5, 0xF5, 0xF6));
        Console.WriteLine("Brand mark and live palette updates passed.");
    }

    private static void CheckUpdatePreview(MainWindow window)
    {
        var release = new DesktopUpdate(
            new Version(0, 99, 0),
            new Uri("https://github.com/LIghtJUNction/ssmcp-win/releases/tag/v0.99.0"),
            new ReleaseAsset(
                new Uri("https://github.com/LIghtJUNction/ssmcp-win/releases/download/v0.99.0/ssmcp-win-v0.99.0-x64.msi"),
                48 * 1024 * 1024,
                new string('a', 64)),
            UpdateFlavor.Full);
        var dialog = window.CreateUpdateOffer(new Version(0, 3, 0), release, installed: true);
        bool captured = false;
        dialog.ContentRendered += (_, _) =>
        {
            try
            {
                var path = Environment.GetEnvironmentVariable("SSMCP_WINDOWS_UPDATE_PREVIEW");
                if (!string.IsNullOrWhiteSpace(path))
                {
                    var width = Math.Max(1, (int)Math.Ceiling(dialog.ActualWidth));
                    var height = Math.Max(1, (int)Math.Ceiling(dialog.ActualHeight));
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(dialog);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var output = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
                    png.Save(output);
                }
                captured = true;
            }
            finally { dialog.DialogResult = false; }
        };
        Check(dialog.ShowDialog() == false && captured,
            "The actual update dialog must render; the offline fixture never installs");
        var startupDialog = window.CreateStartupUpdateOffer(new Version(0, 3, 0), release, installed: true, out var skipBox);
        bool startupCaptured = false;
        startupDialog.ContentRendered += (_, _) =>
        {
            startupCaptured = skipBox.IsChecked == false;
            startupDialog.DialogResult = false;
        };
        Check(startupDialog.ShowDialog() == false && startupCaptured,
            "Startup update prompt dialog must render with skip-version checkbox unchecked by default");
        Console.WriteLine("Native WPF update and startup prompt dialogs rendered with a synthetic stable release.");
    }

    private static int FakeCli(string[] arguments)
    {
        var root = Environment.GetEnvironmentVariable(FixtureRoot) ?? Path.GetTempPath();
        var record = Path.Combine(root, $"{DateTime.UtcNow.Ticks}-{Environment.ProcessId}.call");
        File.WriteAllText(record, JsonSerializer.Serialize(arguments));

        if (arguments.SequenceEqual(["--version"]))
        {
            Console.WriteLine("ssmcp 0.30.79");
            return 0;
        }
        if (arguments.SequenceEqual(["config", "path"]))
        {
            Console.WriteLine(Path.Combine(root, NewConfig));
            return 0;
        }
        if (arguments.Contains("--background"))
        {
            Console.Error.WriteLine("""ssmcp-event-v1 {"event":"online","target":"alice@ssmcp.lmm.best"}""");
            Console.Error.Flush();
            Thread.Sleep(TimeSpan.FromSeconds(30));
            return 0;
        }
        return 0;
    }

    private static string[][] Invocations(string root)
        => Directory.EnumerateFiles(root, "*.call")
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? [])
            .ToArray();

    private static T Get<T>(FrameworkElement root, string name) where T : FrameworkElement
        => root.FindName(name) as T ?? throw new InvalidOperationException($"Missing element {name}");

    private static void Click(ButtonBase button)
    {
        if (button is CheckBox cb)
            cb.IsChecked = !(cb.IsChecked == true);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump();
    }

    private static void WaitFor(Func<bool> condition, int timeoutMs = 8000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
                throw new TimeoutException("Timed out waiting for UI condition.");
            Pump();
            Thread.Sleep(25);
        }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }), null);
        Dispatcher.PushFrame(frame);
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private sealed class InMemoryAutoStartStore : IAutoStartStore
    {
        private readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        public string? GetValue(string name) => values.TryGetValue(name, out var v) ? v : null;
        public void SetValue(string name, string value) => values[name] = value;
        public void DeleteValue(string name) => values.Remove(name);
    }
}
