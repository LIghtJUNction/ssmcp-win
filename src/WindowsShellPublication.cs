using System.IO;
using System.Text.Json;

namespace Ssmcp.Windows;

[Flags]
internal enum WindowsShells
{
    None = 0,
    Cmd = 1,
    PowerShell = 2,
    Both = Cmd | PowerShell,
}

internal static class WindowsShellPublication
{
    // A leading flag cannot be interpreted as a configured publisher alias by older CLI builds.
    internal const string CapabilityFlag = "--windows-shells-capabilities";
    internal const string PublishFlag = "--windows-shell";
    internal const string ConfiguredPublishFlag = "--windows-config-shell";

    internal static string? ExplainPublicationFailure(CliResult result)
    {
        const string ownerOnly = "Windows shell publishing requires authenticated owner-only relay execution";
        if (result.ExitCode == 0)
            return null;
        using var lines = new StringReader(result.Errors);
        while (lines.ReadLine() is { } line)
        {
            string diagnostic = line.Trim();
            if (diagnostic == ownerOnly || diagnostic == "Error: " + ownerOnly ||
                diagnostic == "Error: \"" + ownerOnly + "\"" || diagnostic == "ssmcp: " + ownerOnly)
                return "该中继不支持所选的 Windows 终端授权模式。可继续只发布配置资源；本次不会挂载终端。";
        }
        return null;
    }

    internal static WindowsShells Capabilities(CliResult result)
    {
        if (result.ExitCode != 0)
            return WindowsShells.None;
        try
        {
            using var response = JsonDocument.Parse(result.Output);
            var root = response.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryCapability(root, "cmd", out var cmd)
                || !TryCapability(root, "powershell", out var powerShell))
                return WindowsShells.None;
            return Choices(cmd, powerShell);
        }
        catch (JsonException) { return WindowsShells.None; }
    }

    private static bool TryCapability(JsonElement root, string key, out bool supported)
    {
        supported = false;
        if (!root.TryGetProperty(key, out var value)
            || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return false;
        supported = value.GetBoolean();
        return true;
    }

    internal static WindowsShells Choices(bool cmd, bool powerShell) =>
        (cmd ? WindowsShells.Cmd : WindowsShells.None) |
        (powerShell ? WindowsShells.PowerShell : WindowsShells.None);

    internal static bool SameLocalPath(string? left, string? right)
    {
        if (left is null || right is null || !Path.IsPathFullyQualified(left) || !Path.IsPathFullyQualified(right)) return false;
        try { return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    internal static bool SupportsOwnerAddress(string target)
    {
        var at = target.IndexOf('@');
        return at > 0 && at < target.Length - 1 && target.IndexOf('@', at + 1) < 0;
    }

    internal static string[] Foreground(LaunchConfig launch, string target, LoginModeChoice mode,
        WindowsShells selected, WindowsShells available, bool configured = false)
    {
        var flag = configured ? ConfiguredPublishFlag : PublishFlag;
        var shells = new List<string>();
        selected &= available;
        if (selected != WindowsShells.None && !SupportsOwnerAddress(target))
            throw new InvalidOperationException("发布 Windows 命令时请填写完整的 user@host。");
        if ((selected & WindowsShells.Cmd) != 0)
            shells.AddRange([flag, "cmd"]);
        if ((selected & WindowsShells.PowerShell) != 0)
            shells.AddRange([flag, "powershell"]);
        return LoginAuthorization.Publish([.. launch.Flags, .. shells], target, mode);
    }
}
