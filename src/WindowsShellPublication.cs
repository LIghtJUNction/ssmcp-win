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

    internal static WindowsShells Initial(WindowsShells available,
        WindowsShells? preference, bool cleanDefaultProfile) =>
        available & (preference ?? (cleanDefaultProfile ? WindowsShells.PowerShell : WindowsShells.None));

    internal static bool IsFreshDefault(string? originalToml, JsonElement sources, string? selected, string? defaultPath) =>
        originalToml is null && selected is not null && defaultPath is not null
        && string.Equals(selected, defaultPath, StringComparison.OrdinalIgnoreCase)
        && sources.ValueKind == JsonValueKind.Array && sources.GetArrayLength() == 1
        && sources[0].ValueKind == JsonValueKind.String
        && SameLocalPath(sources[0].GetString(), defaultPath);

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
        WindowsShells selected, WindowsShells available)
    {
        var shells = new List<string>();
        selected &= available;
        if (selected != WindowsShells.None && !SupportsOwnerAddress(target))
            throw new InvalidOperationException("发布 Windows 命令时请填写完整的 user@host。");
        if ((selected & WindowsShells.Cmd) != 0)
            shells.AddRange([PublishFlag, "cmd"]);
        if ((selected & WindowsShells.PowerShell) != 0)
            shells.AddRange([PublishFlag, "powershell"]);
        return LoginAuthorization.Publish([.. launch.Flags, .. shells], target, mode);
    }
}

// This app preference records user intent; it never changes the shared CLI config or adds a mount.
internal sealed class WindowsShellPreference(string? file)
{
    internal static string? DefaultPath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(root) ? null : Path.Combine(root, "ssmcp-win", "shell-publish-v1");
    }

    internal WindowsShells? Read()
    {
        if (file is null)
            return WindowsShells.None;
        try
        {
            using var input = File.OpenRead(file);
            var preference = input.ReadByte();
            return input.ReadByte() == -1 && preference is >= '0' and <= '3'
                ? (WindowsShells)(preference - '0') : WindowsShells.None;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (IOException) { return WindowsShells.None; }
        catch (UnauthorizedAccessException) { return WindowsShells.None; }
    }

    internal void Save(WindowsShells selection)
    {
        if (file is null)
            throw new IOException("找不到用户应用数据目录。");
        var directory = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        // Use an adjacent exclusive file so updates do not expose a partial preference.
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.WriteByte((byte)('0' + (int)(selection & WindowsShells.Both)));
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            if (created)
                File.Delete(temporary);
        }
    }
}
