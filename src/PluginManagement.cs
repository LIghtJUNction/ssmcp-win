using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ssmcp.Windows;

internal sealed record PluginEntry(string Id, string Name, string Version, string Description, bool? Enabled, string? Path)
{
    public string Status => Enabled switch { true => "配置已启用 · 运行未知", false => "配置已禁用", null => "官方预设" };
}

internal sealed record PluginManifest(string Id, string Name, string Version, string Description, string Homepage,
    string Config, string Json)
{
    public string Review => $"{Name} ({Id}) · {Version}\n{Description}\n来源：{Homepage}\n\n{Config}";
}

internal static class PluginManagement
{
    private static readonly Regex IdPattern = new("^[a-z]([a-z0-9-]{0,62}[a-z0-9])?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static string Id(string id)
        => IdPattern.IsMatch(id) ? id : throw new InvalidOperationException("无效的插件 ID。");
    private static string Required(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text ? text : throw new InvalidOperationException("插件 CLI 返回了不完整的清单。");

    public static string[] Search(string query) => string.IsNullOrWhiteSpace(query)
        ? ["plugin", "search"] : ["plugin", "search", "--", query.Trim()];
    public static string[] List() => ["plugin", "list"];
    public static string[] Inspect(string id, bool registry = false) => registry
        ? ["plugin", "inspect", Id(id), "--registry"] : ["plugin", "inspect", Id(id)];
    public static string[] InspectFile(string path) => ["plugin", "inspect", "--", FilePath(path)];
    public static string[] Install(string id) => ["plugin", "install", Id(id)];
    public static string[] InstallFile(string path) => ["plugin", "install", "--", FilePath(path)];
    public static string[] Update(string id) => ["plugin", "update", Id(id), "--yes"];
    public static string[] UpdateFile(string id, string path) => ["plugin", "update", "--yes", "--", Id(id), FilePath(path)];
    public static string[] Enable(string id) => ["plugin", "enable", Id(id), "--yes"];
    public static string[] Disable(string id) => ["plugin", "disable", Id(id)];
    public static string[] Remove(string id) => ["plugin", "remove", Id(id)];
    private static string FilePath(string path) => Path.IsPathFullyQualified(path)
        ? path : throw new InvalidOperationException("请选择本地清单的绝对路径。");

    public static PluginEntry[] Entries(JsonElement element, bool installed)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("plugins", out var rows) ||
            rows.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("插件 CLI 返回了无效的列表。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return rows.EnumerateArray().Select(row =>
        {
            var id = Id(Required(row, "id"));
            if (!seen.Add(id)) throw new InvalidOperationException("插件列表包含重复 ID。");
            bool? enabled = null;
            if (installed)
            {
                if (!row.TryGetProperty("enabled", out var value) ||
                    value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidOperationException("缺少插件配置状态。");
                enabled = value.GetBoolean();
            }
            return new PluginEntry(id, Required(row, "name"), Required(row, "version"),
                Required(row, "description"), enabled, installed ? Required(row, "path") : null);
        }).ToArray();
    }

    // Adapt only the exact bundled desktop-commander command, never user-provided TOML.
    // The GUI must still pass the adapted manifest through CLI inspection before review/installation.
    public static string WindowsNpmVariant(PluginManifest manifest)
    {
        const string command = @"command = ""desktop-commander""";
        var lines = manifest.Config.Split('\n');
        if (manifest.Id != "desktop-commander" || lines.Count(line => line.TrimEnd('\r') == command) != 1)
            throw new InvalidOperationException("官方预设的命令已变化，请手动审核本地清单。");
        var config = string.Join("\n", lines.Select(line => line.TrimEnd('\r') == command
            ? @"command = ""desktop-commander.cmd""" : line));
        return JsonSerializer.Serialize(new { schema_version = 1, id = manifest.Id, name = manifest.Name,
            version = manifest.Version, description = manifest.Description, homepage = manifest.Homepage, config });
    }

    public static PluginManifest Manifest(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("schema_version", out var schema)
            || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version != 1)
            throw new InvalidOperationException("插件 CLI 返回了不支持的清单格式。");
        return new PluginManifest(Id(Required(element, "id")), Required(element, "name"),
            Required(element, "version"), Required(element, "description"), Required(element, "homepage"),
            Required(element, "config"), element.GetRawText());
    }
}
