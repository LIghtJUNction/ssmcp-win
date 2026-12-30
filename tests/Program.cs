using Ssmcp.Windows;

static void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
}

var fromFile = LaunchConfig.Create("my settings.toml", null, "name=first\r\n\r\nname=second\n/hosts/a@b/alias=x=y");
Check(fromFile.File == "my settings.toml" && fromFile.Input is null, "File path lost");
Check(fromFile.Flags.SequenceEqual(["--set", "name=first", "--set", "name=second", "--set", "/hosts/a@b/alias=x=y"]),
    "Keep override order and embedded equals signs");

const string toml = "publisher_name = \"desk\"\r\n";
var fromStdin = LaunchConfig.Create("ignore.toml", toml, "publisher_name = light");
Check(fromStdin.File == "-" && fromStdin.Input == toml, "Independent TOML must use stdin");
Check(!string.Join(" ", fromStdin.Flags).Contains("desk"), "Full config appeared in arguments");
Check(LaunchConfig.HasOwnSource(["--set", "name=light", "-F", "-", "--check-config"]), "Explicit file");
Check(LaunchConfig.HasOwnSource(["--config-toml", toml, "--check-config"]), "Inline TOML");
Check(!LaunchConfig.HasOwnSource(["shell", "exec", "--config-toml"]), "Shell operand isn't a global option");
Check(!LaunchConfig.HasOwnSource(["--set", "name=light", "--check-config"]), "Keep active file with overrides");

Check(LaunchConfig.DefaultPublisherName == "${HOSTNAME}", "Default publisher name must be dynamic hostname marker");
var defaulted = LaunchConfig.Create("my settings.toml", null, "").WithDefaultPublisher(null, "");
Check(defaulted.Flags.SequenceEqual(["--set", "prefix=${HOSTNAME}"]), "Empty profile uses dynamic hostname prefix");
var keepTomlPrefix = LaunchConfig.Create("my settings.toml", null, "")
    .WithDefaultPublisher("prefix = \"workstation\"\n[mounts]\n", "");
Check(keepTomlPrefix.Flags.Length == 0, "Explicit top-level prefix in TOML must not be overridden");
var keepLegacyName = LaunchConfig.Create("my settings.toml", null, "")
    .WithDefaultPublisher("publisher_name = \"desk\"\n", "");
Check(keepLegacyName.Flags.Length == 0, "Explicit top-level publisher_name in TOML must not be overridden");
var sectionOnly = LaunchConfig.Create("my settings.toml", null, "")
    .WithDefaultPublisher("[hosts.\"a@b\"]\nprefix = \"host-a\"\n", "");
Check(sectionOnly.Flags.SequenceEqual(["--set", "prefix=${HOSTNAME}"]), "Section-scoped prefix still defaults top-level to dynamic hostname");
var keepOverride = LaunchConfig.Create("my settings.toml", null, "/publisher_name=custom")
    .WithDefaultPublisher(null, "/publisher_name=custom");
Check(keepOverride.Flags.SequenceEqual(["--set", "/publisher_name=custom"]), "Explicit override must not be replaced by default");

foreach (var invalid in new[] { "broken", "=empty", "foo=" })
{
    try { LaunchConfig.Create(null, null, invalid); }
    catch (InvalidOperationException) { continue; }
    throw new Exception("Accepted invalid override");
}

var history = new RouteHistory(100);
history.Record(RouteState.Online, 200);
history.Record(RouteState.Online, 300);
history.Record(RouteState.Retrying, 400);
history.Record(RouteState.Online, 500);
Check(history.Changes.Count == 4 && history.At(99) is null, "No invented time or duplicate events");
Check(history.At(150) == RouteState.Connecting && history.At(399) == RouteState.Online, "Connection interval");
Check(history.At(400) == RouteState.Retrying && history.At(500) == RouteState.Online, "Recovery interval");
history.Record(RouteState.Retrying, 65_000);
Check(history.Changes.Count == 2 && history.At(5_000) == RouteState.Online, "Retain the left boundary");
for (int i = 0; i < 1_000; i++)
    history.Record(i % 2 == 0 ? RouteState.Online : RouteState.Retrying, 66_000 + i);
Check(history.Changes.Count <= 256 && history.At(66_999) == RouteState.Retrying, "Bounded event history");
Console.WriteLine("Launch configuration and route history checks passed.");

var lane = new RouteHistory(15_000);
lane.Record(RouteState.Online, 30_000);
lane.Record(RouteState.Retrying, 45_000);
lane.Record(RouteState.Online, 75_000);
Check(lane.Segments(15_000).Count() == 0, "No line before recording starts");
Check(lane.Segments(60_000).SequenceEqual(new[] {
    (.25, .50, RouteState.Connecting),
    (.50, .75, RouteState.Online),
    (.75, 1.0, RouteState.Retrying)
}), "Freeze the replay window and clip events after the probe origin");
Check(lane.Segments(90_000).SequenceEqual(new[] {
    (0.0, .25, RouteState.Online),
    (.25, .75, RouteState.Retrying),
    (.75, 1.0, RouteState.Online)
}), "Reconnect must appear on the same clock as the target label");
Check(lane.Segments(150_000).Single() == (0, 1, RouteState.Online), "Stable connection spans the lane");
lane.Record(RouteState.Retrying, 151_000);
lane.Record(RouteState.Stopping, 151_000);
Check(lane.Segments(152_000).All(segment => segment.End > segment.Start && segment.State != RouteState.Retrying),
    "Co-timed events should not draw a false retry interval");
var live = new RouteHistory(0);
live.Record(RouteState.Online, 5_000);
var replay = live.Snapshot();
live.Record(RouteState.Retrying, 66_000);
Check(live.At(1_000) is null && replay.At(1_000) == RouteState.Connecting, "Pruning changed a frozen replay");
Check(replay.Segments(60_000).Count() == 2 && live.At(66_000) == RouteState.Retrying, "Live events must continue during replay");
Console.WriteLine("Timeline and replay checks passed.");


var mode = LoginAuthorization.Mode(1);
Check(mode == LoginModeChoice.DeviceCode, "Device code choice lost");
Check(LoginAuthorization.Login("demo@relay.example", mode).SequenceEqual(["login", "demo@relay.example", "--device-code"]),
    "Stand-alone login must use the bundled CLI device-code mode");
Check(LoginAuthorization.RelayLogin("demo@relay.example").SequenceEqual(["route", "login", "demo@relay.example", "--browser"]),
    "Relay authorization is browser-only and never reuses the publishing device-code preference");
Check(LoginAuthorization.Publish(["--set", "publisher_name=test"], "demo@relay.example", mode)
    .SequenceEqual(["--set", "publisher_name=test", "demo@relay.example", "--device-code"]),
    "Publishing must preserve configuration arguments and use device-code mode");
Check(LoginAuthorization.Login("demo", LoginAuthorization.Mode(0)).SequenceEqual(["login", "demo"]),
    "Keep automatic login on old relays");
Check(LoginAuthorization.Login("demo", LoginAuthorization.Mode(2)).SequenceEqual(["login", "demo", "--mobile"]),
    "Mobile confirmation uses the bundled CLI mobile mode");
Check(LoginAuthorization.Login("demo", LoginAuthorization.Mode(3)).SequenceEqual(["login", "demo", "--browser"]),
    "Keep browser login available");

var now = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
const string eventPrefix = "ssmcp-event-v1 ";
const string device = """{"type":"device_code","relay":"https://relay.example","code":"TEST-42","url":"https://relay.example/device?user_code=TEST-42","expires_in":120}""";
const string mobile = """{"type":"mobile_confirmation","relay":"https://relay.example","code":"MOB-42","url":"https://relay.example/device?user_code=MOB-42","expires_in":120}""";
const string browser = """{"type":"browser_authorization","url":"https://relay.example/authorize?state=test","expires_in":300}""";
using (var reader = new StreamReader(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
    $"connecting\n{eventPrefix}{device}\n{eventPrefix}{mobile}\n{eventPrefix}{browser}\n"))))
{
    var prompts = new List<LoginPrompt?>();
    string output = await Cli.ReadLinesAsync(reader, null, item => prompts.Add(LoginPrompt.FromEvent(item, now)), 4096, true);
    Check(output.Trim() == "connecting" && prompts.Count == 3, "Read structured challenges from the bundled CLI stderr");
    Check(prompts[0] is { Code: "TEST-42" } p && p.Url.Query == "?user_code=TEST-42"
        && !p.IsExpired(now.AddSeconds(119)) && p.IsExpired(now.AddSeconds(120)),
        "Device-code link, code and exact expiry");
    Check(prompts[1] is { Code: "MOB-42" } m && !m.IsExpired(now.AddSeconds(119)), "Mobile confirmation event semantics");
    Check(prompts[2] is { Code: null } b && b.ExpiresAt == now.AddMinutes(5), "Browser QR/link semantics unchanged");
}

using (var parsed = System.Text.Json.JsonDocument.Parse(
    device.Replace("https://relay.example/device", "https://issuer.example:8443/device")))
{
    Check(LoginPrompt.FromEvent(parsed.RootElement, now) is { Relay.Host: "relay.example", Url.Host: "issuer.example", Url.Port: 8443 },
        "Keep the CLI's verified authorization issuer distinct from the original relay");
}

foreach (string invalid in new[] {
    device.Replace("https://relay.example/device", "http://relay.example/device"),
    device.Replace("https://relay.example/device", "https://relay.example/device#unsafe"),
    device.Replace("https://relay.example", "https://user@relay.example"),
    device.Replace("https://relay.example/device", "https://user@relay.example/device"),
    device.Replace("\"TEST-42\"", "null"),
    device.Replace(":120", ":0"),
    device.Replace(":120", ":\"120\""),
})
{
    using var parsed = System.Text.Json.JsonDocument.Parse(invalid);
    Check(LoginPrompt.FromEvent(parsed.RootElement, now) is null, "Reject malformed or unsafe authorization event");
}
Console.WriteLine("Device-code login/publish arguments and stderr authorization prompt checks passed.");

var issuerLink = new LoginPrompt(new Uri("https://issuer.example/oauth/device?user_code=ABCD-EFGH"),
    DateTimeOffset.UtcNow.AddMinutes(5), "ABCD-EFGH", new Uri("https://target.example"));
Check(issuerLink.HasCompleteDeviceLink && issuerLink.Url.Host != issuerLink.Relay!.Host,
    "A copied device link must keep the issuing authorization page, not the publishing target");
Check(!(issuerLink with { Url = new Uri("https://issuer.example/oauth/device") }).HasCompleteDeviceLink,
    "A manual-entry page is not a complete device link");
Check(!(issuerLink with { Url = new Uri("https://issuer.example/oauth/device?user_code=WRONG") }).HasCompleteDeviceLink,
    "Do not identify a mismatched code link as complete");

const string nativeWindows = """{"cmd":true,"powershell":true}""";
var capability = WindowsShellPublication.Capabilities(new(0, nativeWindows, ""));
Check(capability == WindowsShells.Both, "Tool pair from the pinned CLI");
Check(WindowsShellPublication.Capabilities(new(0, """{"cmd":false,"powershell":true}""", ""))
    == WindowsShells.PowerShell, "Unavailable native executable must be omitted separately");
foreach (var result in new CliResult[]
         { new(2, nativeWindows, "unknown option"), new(0, "help", ""), new(0, """{"cmd":"true","powershell":true}""", ""),
           new(0, """{"cmd":true}""", "") })
    Check(WindowsShellPublication.Capabilities(result) == WindowsShells.None, "Old or malformed CLI must fail closed");
Check(WindowsShellPublication.CapabilityFlag.StartsWith('-'), "Do not probe the CLI's publisher-alias namespace");

// The portable test suite runs on Windows and Linux: use a fully-qualified
// fixture path in the host OS rather than a Windows path interpreted on Linux.
string selectedPath = Path.Combine(Path.GetTempPath(), "ssmcp-default-fixture", "config.toml");
using var cleanSources = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new[] { selectedPath }));
using var fragmentSources = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(
    new[] { selectedPath, Path.Combine(Path.GetDirectoryName(selectedPath)!, "config.d", "20-existing.toml") }));
Check(WindowsShellPublication.IsFreshDefault(null, cleanSources.RootElement, selectedPath, selectedPath),
    "A missing main file on the default path is represented as the first source");
Check(!WindowsShellPublication.IsFreshDefault("", cleanSources.RootElement, selectedPath, selectedPath),
    "An existing empty file can represent an intentional unmount");
Check(!WindowsShellPublication.IsFreshDefault(null, fragmentSources.RootElement, selectedPath, selectedPath),
    "A fragment-only profile is existing data");
Check(!WindowsShellPublication.IsFreshDefault(null, default, selectedPath, selectedPath),
    "Unknown config state is not a clean profile");
Check(!WindowsShellPublication.IsFreshDefault(null, cleanSources.RootElement, selectedPath + "-custom", selectedPath),
    "A manually selected profile is not a fresh default");
Check(WindowsShellPublication.Initial(capability, null, true) == WindowsShells.PowerShell, "Clean profile defaults");
Check(WindowsShellPublication.Initial(capability, null, false) == WindowsShells.None, "No defaults for an existing profile");
Check(WindowsShellPublication.Initial(capability, WindowsShells.None, true) == WindowsShells.None,
    "Both unchecked must remain unchecked across starts");
Check(WindowsShellPublication.Initial(WindowsShells.PowerShell, WindowsShells.Cmd, true) == WindowsShells.None,
    "A saved choice cannot activate a missing interpreter");
Check(WindowsShellPublication.Foreground(fromFile, "demo@relay.example", mode, WindowsShells.Both, capability)
    .SequenceEqual([.. fromFile.Flags, "--windows-shell", "cmd", "--windows-shell", "powershell",
        "demo@relay.example", "--device-code"]), "Only the foreground snapshot forwards selected shells and device-code mode");
Check(WindowsShellPublication.Foreground(fromStdin, "demo@relay.example", mode, WindowsShells.Cmd, WindowsShells.None)
    .SequenceEqual([.. fromStdin.Flags, "demo@relay.example", "--device-code"]),
    "No shell flags with unsupported CLI, even if previously selected; stdin snapshot unchanged");
Check(WindowsShellPublication.Foreground(fromFile, "demo@relay.example", mode, WindowsShells.PowerShell, capability)
    .SequenceEqual([.. fromFile.Flags, "--windows-shell", "powershell", "demo@relay.example", "--device-code"]),
    "Unchecking CMD must not publish it");
Check(WindowsShellPublication.Foreground(fromFile, "demo-alias", mode, WindowsShells.None, capability)
    .SequenceEqual([.. fromFile.Flags, "demo-alias", "--device-code"]), "Keep aliases for ordinary publishing");
try
{
    _ = WindowsShellPublication.Foreground(fromFile, "demo-alias", mode, WindowsShells.Cmd, capability);
    throw new Exception("Shell publishing requires the same explicit owner@relay constraint as the native CLI");
}
catch (InvalidOperationException) { }

var preferenceRoot = Path.Combine(Path.GetTempPath(), $"ssmcp-win-checks-{Guid.NewGuid():N}");
try
{
    var preferenceFile = Path.Combine(preferenceRoot, "shell-publish-v1");
    var preference = new WindowsShellPreference(preferenceFile);
    Check(preference.Read() is null && !Directory.Exists(preferenceRoot), "Read-only preview touches no profile file");
    preference.Save(WindowsShells.PowerShell);
    Check(new WindowsShellPreference(preferenceFile).Read() == WindowsShells.PowerShell, "Single opt-out survives restart");
    preference.Save(WindowsShells.None);
    Check(new WindowsShellPreference(preferenceFile).Read() == WindowsShells.None, "Disabling both survives restart");
    Check(Directory.EnumerateFiles(preferenceRoot).Count() == 1, "No leftover staged preferences");
    File.WriteAllText(preferenceFile, "unexpected");
    Check(preference.Read() == WindowsShells.None, "Unreadable preferences do not reactivate shells");
}
finally
{
    if (Directory.Exists(preferenceRoot))
        Directory.Delete(preferenceRoot, recursive: true);
}
Console.WriteLine("Windows shell capabilities, preservation, explicit publish arguments, and persistent opt-outs passed.");

await ReleaseUpdateChecks.RunAsync();

// Plugin UI commands preserve argv boundaries; changes never implicitly enable or launch.
Check(PluginManagement.Search("--system").SequenceEqual(["plugin", "search", "--", "--system"]),
    "A search string cannot become a CLI option");
Check(PluginManagement.Install("desktop-commander").SequenceEqual(["plugin", "install", "desktop-commander"]),
    "Preset installation is disabled by default");
Check(PluginManagement.Inspect("p2mcp", true).SequenceEqual(["plugin", "inspect", "p2mcp", "--registry"]),
    "Inspect the proposed registry version rather than only the installed manifest");
Check(PluginManagement.Enable("p2mcp").SequenceEqual(["plugin", "enable", "p2mcp", "--yes"]) &&
      PluginManagement.Update("p2mcp").SequenceEqual(["plugin", "update", "p2mcp", "--yes"]),
    "Explicit approval flags only belong to reviewed GUI actions");
Check(PluginManagement.InstallFile(Path.GetFullPath("manifest ; --enable.json"))
        .SequenceEqual(["plugin", "install", "--", Path.GetFullPath("manifest ; --enable.json")]),
    "A file path is one operand and cannot activate a plugin");
Check(PluginManagement.UpdateFile("p2mcp", Path.GetFullPath("manifest ; --system.json"))
    .SequenceEqual(["plugin", "update", "--yes", "--", "p2mcp", Path.GetFullPath("manifest ; --system.json")]),
    "Reviewed local updates preserve literal path arguments");
try
{
    PluginManagement.Remove("--system");
    throw new Exception("Invalid ID reached mutation");
}
catch (InvalidOperationException) { }
using (var catalog = System.Text.Json.JsonDocument.Parse("""
    {"plugins":[{"id":"p2mcp","name":"P2MCP","version":"1","description":"Coding assistant"}]}
    """))
{
    var row = PluginManagement.Entries(catalog.RootElement, false).Single();
    Check(row.Enabled is null && row.Status == "官方预设", "Presets never claim installed or running status");
}
using (var installed = System.Text.Json.JsonDocument.Parse("""
    {"plugins":[{"id":"p2mcp","name":"P2MCP","version":"1","description":"Coding assistant","enabled":true,"path":"config.d/plugin-p2mcp.toml"}]}
    """))
{
    var row = PluginManagement.Entries(installed.RootElement, true).Single();
    Check(row.Enabled == true && row.Status.Contains("运行未知"), "Config state must not imply running");
}
using (var manifest = System.Text.Json.JsonDocument.Parse("""
    {"schema_version":1,"id":"desktop-commander","name":"Desktop Commander","version":"1",
     "description":"Local MCP","homepage":"https://example.org","config":"command = 'desktop-commander.cmd'"}
    """))
{
    var model = PluginManagement.Manifest(manifest.RootElement);
    Check(model.Review.Contains("desktop-commander.cmd") && model.Config.Contains("command"), "Review actual command");
    using var restored = System.Text.Json.JsonDocument.Parse(model.Json);
    Check(restored.RootElement.GetProperty("config").GetString() == model.Config, "Reviewed manifest round-trip");
}
var npmManifest = new PluginManifest("desktop-commander", "Desktop Commander", "1", "Local MCP",
    "https://example.org", @"command = ""desktop-commander""" + (char)10 + "args = []" + (char)10, "{}");
using (var adapted = System.Text.Json.JsonDocument.Parse(PluginManagement.WindowsNpmVariant(npmManifest)))
    Check(adapted.RootElement.GetProperty("config").GetString() ==
        @"command = ""desktop-commander.cmd""" + (char)10 + "args = []" + (char)10, "Only the reviewed command changes");
Console.WriteLine("Plugin registry, strict argv and manifest preview checks passed.");

var digest = new string('a', 64);
var review = npmManifest with { Fingerprint = digest, Json = "synthetic-secret-never-in-argv" };
Check(PluginManagement.InstallReviewed(review).SequenceEqual(["plugin", "install-reviewed", "desktop-commander", digest]),
    "Registry installation sends only the reviewed fingerprint");
Check(PluginManagement.UpdateReviewed(review).SequenceEqual(["plugin", "update-reviewed", "desktop-commander", digest, "--yes"])
    && PluginManagement.EnableExact(review).SequenceEqual(["plugin", "enable-exact", "desktop-commander", digest, "--yes"]),
    "Reviewed update/enable transmit no manifest bytes");
Check(!PluginManagement.HasReviewedManagement("Usage: ssmcp plugin COMMAND [OPTIONS] --registry"),
    "Legacy CLI cannot trigger unsafe reviewed mutations");
using (var schema = System.Text.Json.JsonDocument.Parse("""
    {"schema_version":1,"id":"p2mcp","version":"1","kind":"mcp-resource","source":"installed","enabled":false,
     "fields":[{"key":"port","type":"integer","minimum":1,"maximum":65535,"value":7330,"default":7330,
                "mutable_when_disabled":true,"description":"Loopback port"}]}
    """))
{
    var settings = PluginManagement.ParseSettings(schema.RootElement,
        new PluginEntry("p2mcp","P2MCP","1","Synthetic",false,"config.d/file.toml"));
    Check(PluginManagement.Configure("p2mcp", settings.Fields.Single(), "7399").SequenceEqual(
        ["plugin","configure","p2mcp","port","7330","7399"]), "Typed settings use old-value CAS");
    try { PluginManagement.Configure("p2mcp", settings.Fields.Single(), "65536"); throw new Exception("Invalid port accepted"); }
    catch (InvalidOperationException) { }
}

if (args.Contains("--real-plugins"))
{
    // Test the exact GUI argv builder against a caller-supplied, real candidate CLI
    // copied into the normal embedded location; never use the user's real config.
    var temp = Directory.CreateTempSubdirectory("ssmcp-win-plugin-check-");
    try
    {
        var file = Path.Combine(temp.FullName, "config.toml");
        File.WriteAllText(file, "");
        var cli = new Cli();
        async Task<CliResult> Run(string[] command)
        {
            var result = await cli.RunAsync(command, file);
            result.RequireSuccess();
            return result;
        }
        Check(PluginManagement.HasReviewedManagement((await Run(["plugin","--help"])).Output), "Expected new fingerprint API");
        var initial = PluginManagement.ReviewedManifest((await Run(PluginManagement.InspectReviewed("p2mcp", true))).Json());
        await Run(PluginManagement.InstallReviewed(initial));
        var row = PluginManagement.Entries((await Run(PluginManagement.List())).Json(), true).Single();
        Check(row.Enabled == false, "Actual CLI installation stays disabled");
        var settings = PluginManagement.ParseSettings((await Run(PluginManagement.Settings(row.Id))).Json(), row);
        await Run(PluginManagement.Configure(row.Id, settings.Fields.Single(), "7399"));
        Check((await cli.RunAsync(PluginManagement.EnableExact(initial), file)).ExitCode != 0, "Stale fingerprint rejected by actual CLI");
        var updated = PluginManagement.ReviewedManifest((await Run(PluginManagement.InspectReviewed(row.Id))).Json());
        await Run(PluginManagement.EnableExact(updated));
        var planned = PluginManagement.ReviewedManifest((await Run(PluginManagement.InspectUpdate(row.Id))).Json());
        await Run(PluginManagement.UpdateReviewed(planned));
        row = PluginManagement.Entries((await Run(PluginManagement.List())).Json(), true).Single();
        Check(row.Enabled == true && PluginManagement.ParseSettings((await Run(PluginManagement.Settings(row.Id))).Json(), row).Fields.Single().Value == 7399, "Actual update preserves configured port");
        await Run(PluginManagement.Disable(row.Id));
        await Run(PluginManagement.Remove(row.Id));
        Check(PluginManagement.Entries((await Run(PluginManagement.List())).Json(), true).Length == 0, "Actual cleanup");
        Console.WriteLine("Actual SSMCP candidate fingerprint/typed setting lifecycle passed.");
    }
    finally { temp.Delete(recursive:true); }
}

// ConfigStore (single source of truth) & AutoStartManager checks
{
    var defaultToml = ConfigStore.DefaultWindowsToml(@"C:\Windows");
    Check(defaultToml.Contains("prefix = \"${HOSTNAME}\""), "Default Windows TOML must set dynamic hostname prefix");
    Check(defaultToml.Contains("[windows_terminal]") && defaultToml.Contains("powershell = true") && defaultToml.Contains("cmd = true"),
        "Default Windows TOML must enable powershell and cmd terminals");
    Check(defaultToml.Contains("\"/powershell\"") && defaultToml.Contains("powershell.exe") &&
          defaultToml.Contains("\"/cmd\"") && defaultToml.Contains("cmd.exe"),
        "Default Windows TOML must mount /powershell and /cmd");
    Check(ConfigStore.ReadTargets(defaultToml).Length == 0, "Fresh default config has no targets");
    Check(ConfigStore.ReadMountNames(defaultToml).SequenceEqual(["/powershell", "/cmd"]),
        "Fresh default config mounts must expose /powershell and /cmd");

    var parsed = ConfigStore.ParseAddressInput("alice@ssmcp.lmm.best, bob@api.lmm.best\nALICE@SSMCP.LMM.BEST; charlie@relay.test");
    Check(parsed.SequenceEqual(["alice@ssmcp.lmm.best", "bob@api.lmm.best", "charlie@relay.test"]),
        "Multi-address input must split on commas/semicolons/newlines/spaces and deduplicate");

    var withTargets = ConfigStore.WriteTargets(defaultToml, parsed, @"C:\Windows");
    Check(ConfigStore.ReadTargets(withTargets).SequenceEqual(parsed),
        "Written targets must round-trip from [background].targets");
    Check(withTargets.Contains("\"/powershell\"") && withTargets.Contains("\"/cmd\""),
        "Writing targets must preserve default Windows mounts");

    var cleared = ConfigStore.WriteTargets(withTargets, [], @"C:\Windows");
    Check(ConfigStore.ReadTargets(cleared).Length == 0 && !cleared.Contains("[background]"),
        "Clearing all targets must omit empty [background] section for valid TOML");
    Check(cleared.Contains("\"/powershell\"") && cleared.Contains("\"/cmd\""),
        "Clearing targets must preserve mounts");

    var hostOnlyToml = """
        prefix = "/workstation"
        [hosts."alice@ssmcp.lmm.best"]
        alias = "main"
        [hosts."bob@api.lmm.best".mounts]
        "/docs" = "/tmp"
        """;
    Check(ConfigStore.ReadTargets(hostOnlyToml).SequenceEqual(["alice@ssmcp.lmm.best"]),
        "Fallback host reader must read [hosts.\"<target>\"] without matching sub-tables");

    var tempDir = Directory.CreateTempSubdirectory("ssmcp-config-store-");
    try
    {
        var cfgFile = Path.Combine(tempDir.FullName, "ssmcp", "config.toml");
        var (firstContent, created) = ConfigStore.EnsureDefaultFile(cfgFile, @"D:\Windows");
        Check(created && File.Exists(cfgFile), "EnsureDefaultFile must create missing config.toml");
        Check(firstContent.Contains(@"D:\\Windows\\System32\\cmd.exe"), "Custom SystemRoot must be escaped in TOML");
        var (secondContent, createdAgain) = ConfigStore.EnsureDefaultFile(cfgFile, @"C:\Windows");
        Check(!createdAgain && secondContent == firstContent, "Existing config.toml must never be overwritten");
    }
    finally { tempDir.Delete(recursive: true); }

    var fakeStore = new InMemoryAutoStartStore();
    var mgr = new AutoStartManager(fakeStore, @"C:\Users\demo\AppData\Local\SSMCP Desktop\SSMCP.exe");
    Check(!mgr.IsEnabled(), "AutoStart starts disabled");
    mgr.SetEnabled(true);
    Check(mgr.IsEnabled(), "AutoStart must report enabled after SetEnabled(true)");
    Check(fakeStore.GetValue(AutoStartManager.ValueName) == "\"C:\\Users\\demo\\AppData\\Local\\SSMCP Desktop\\SSMCP.exe\" --autostart",
        "AutoStart command must quote executable path and include --autostart");
    mgr.SetEnabled(false);
    Check(!mgr.IsEnabled() && fakeStore.GetValue(AutoStartManager.ValueName) is null,
        "AutoStart must remove registry value when disabled");
    Console.WriteLine("ConfigStore and AutoStartManager checks passed.");
}

file sealed class InMemoryAutoStartStore : IAutoStartStore
{
    private readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
    public string? GetValue(string name) => values.TryGetValue(name, out var v) ? v : null;
    public void SetValue(string name, string value) => values[name] = value;
    public void DeleteValue(string name) => values.Remove(name);
}
