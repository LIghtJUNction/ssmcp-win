namespace Ssmcp.Windows;

// A single snapshot is shared by validation, publish and any trust-confirmed restart.
internal sealed class LaunchConfig
{
    public string? File { get; }
    public string? Input { get; }
    public string[] Flags { get; }

    private LaunchConfig(string? file, string? input, string[] flags)
        => (File, Input, Flags) = (file, input, flags);

    internal static string[] Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static LaunchConfig Create(string? file, string? input, string text)
    {
        if (input is not null && string.IsNullOrWhiteSpace(input))
            throw new InvalidOperationException("请填写独立 TOML，或选择当前文件。");
        var flags = new List<string>();
        foreach (var line in Lines(text))
        {
            int equal = line.IndexOf('=');
            if (equal < 1 || string.IsNullOrWhiteSpace(line[..equal]) || line[(equal + 1)..].Trim().Length == 0)
                throw new InvalidOperationException("请按 KEY=VALUE 填写覆盖项，每行一项。");
            flags.Add("--set");
            flags.Add(line[..equal].Trim() + "=" + line[(equal + 1)..].Trim());
        }
        return new(input is null ? file : "-", input, flags.ToArray());
    }

    internal static bool HasOwnSource(string[] args)
    {
        for (int i = 0; i < args.Length; i += 2)
        {
            if (args[i] is "-F" or "--config-toml" or "trust") return true;
            if (args[i] != "--set") break;
        }
        return false;
    }
}
