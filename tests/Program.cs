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
