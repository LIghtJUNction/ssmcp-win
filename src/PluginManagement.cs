using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ssmcp.Windows;

internal sealed record PluginEntry(string Id, string Name, string Version, string Description, bool? Enabled, string? Path,
    bool? InstalledInCurrentConfig = null, string? RegistryVersion = null)
{
    public bool HasUpdate => Enabled is not null && !string.IsNullOrEmpty(RegistryVersion)
        && !string.Equals(RegistryVersion, Version, StringComparison.Ordinal);
    public string UpdateBadge => HasUpdate ? $"可更新 → {RegistryVersion}" : "";
    public string VersionDisplay => HasUpdate ? $"{Version} → {RegistryVersion}" : Version;
    public string ToggleLabel => Enabled == true ? "禁用" : "启用";
    public bool CanInstall => InstalledInCurrentConfig == false;
    public bool IsDesktopCommander => string.Equals(Id, "desktop-commander", StringComparison.Ordinal);
    public string Status => Enabled switch { true => "已启用 · 运行未知", false => "已禁用", null => "官方预设" };
    public string CatalogPresence => InstalledInCurrentConfig switch { true => "已安装", false => "未安装", null => "未知" };
    public string Details => HasUpdate
        ? $"{Name} ({Id}) · 当前 {Version}（预设 {RegistryVersion} 可更新）\n{Description}\n来源：{Path ?? "官方预设目录"}"
        : $"{Name} ({Id}) · {Version}\n{Description}\n来源：{Path ?? "官方预设目录"}";
}

internal sealed record PluginManifest(string Id, string Name, string Version, string Description, string Homepage,
    string Config, string Json, string? Fingerprint = null)
{
    public string Review => $"{Name} ({Id}) · {Version}\n{Description}\n来源：{Homepage}\n\n{Config}";
}

internal sealed record PluginSetting(string Key, int Value, int Minimum, int Maximum, int Default, string Description);
internal sealed record PluginSettings(string Id, bool Enabled, PluginSetting[] Fields);

internal static class PluginManagement
{
    private static readonly Regex IdPattern = new("^[a-z]([a-z0-9-]{0,62}[a-z0-9])?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static string Id(string id)
        => IdPattern.IsMatch(id) ? id : throw new InvalidOperationException("无效的插件 ID。");
    private static string Required(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text ? text : throw new InvalidOperationException("插件 CLI 返回了不完整的清单。");

    public static bool HasReviewedManagement(string help) => new[] {
        "install-reviewed ID FINGERPRINT", "update-reviewed ID FINGERPRINT", "enable-exact ID FINGERPRINT",
        "inspect ID --update", "inspect ID --fingerprint", "configure ID KEY OLD NEW", "config ID [--registry]"
    }.All(token => help.Contains(token, StringComparison.Ordinal));

    public static string[] InstallReviewed(PluginManifest manifest) =>
        ["plugin", "install-reviewed", Id(manifest.Id), Fingerprint(manifest)];
    public static string[] UpdateReviewed(PluginManifest manifest) =>
        ["plugin", "update-reviewed", Id(manifest.Id), Fingerprint(manifest), "--yes"];
    public static string[] EnableExact(PluginManifest manifest) =>
        ["plugin", "enable-exact", Id(manifest.Id), Fingerprint(manifest), "--yes"];
    private static string Fingerprint(PluginManifest manifest) => manifest.Fingerprint is string value
        && Regex.IsMatch(value, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant)
        ? value : throw new InvalidOperationException("缺少已审阅的清单指纹。");
    public static string[] InspectUpdate(string id) => ["plugin", "inspect", Id(id), "--update", "--fingerprint"];
    public static string[] InspectReviewed(string id, bool registry = false) => registry
        ? ["plugin", "inspect", Id(id), "--registry", "--fingerprint"] : ["plugin", "inspect", Id(id), "--fingerprint"];
    public static string[] InspectFileReviewed(string path) => ["plugin", "inspect", "--fingerprint", "--", FilePath(path)];
    public static string[] Settings(string id) => ["plugin", "config", Id(id)];

    public static string[] Configure(string id, PluginSetting field, string input)
    {
        if (!int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || value < field.Minimum || value > field.Maximum)
            throw new InvalidOperationException($"请输入 {field.Minimum} 至 {field.Maximum} 的整数。");
        return ["plugin", "configure", Id(id), Id(field.Key), field.Value.ToString(CultureInfo.InvariantCulture),
            value.ToString(CultureInfo.InvariantCulture)];
    }

    public static PluginSettings ParseSettings(JsonElement element, PluginEntry selected)
    {
        if (element.GetProperty("schema_version").GetInt32() != 1 || Required(element, "kind") != "mcp-resource"
            || Required(element, "source") != "installed" || Required(element, "id") != selected.Id
            || Required(element, "version") != selected.Version
            || element.GetProperty("enabled").GetBoolean() != selected.Enabled)
            throw new InvalidOperationException("插件配置已变化或格式不受支持，请刷新。");
        var enabled = element.GetProperty("enabled").GetBoolean();
        var fields = new List<PluginSetting>();
        var keys = new HashSet<string>();
        foreach (var field in element.GetProperty("fields").EnumerateArray())
        {
            var key = Id(Required(field, "key"));
            if (!keys.Add(key)) throw new InvalidOperationException("设置包含重复字段。");
            // Do not guess the semantics of unrecognized settings or expose sensitive values.
            if (Required(field, "type") != "integer" || !field.GetProperty("mutable_when_disabled").GetBoolean())
                continue;
            var min = field.GetProperty("minimum").GetInt32();
            var max = field.GetProperty("maximum").GetInt32();
            var current = field.GetProperty("value").GetInt32();
            var initial = field.GetProperty("default").GetInt32();
            if (min > max || current < min || current > max || initial < min || initial > max)
                throw new InvalidOperationException("插件返回的设置范围无效。");
            fields.Add(new PluginSetting(key, current, min, max, initial, Required(field, "description")));
        }
        return new PluginSettings(selected.Id, enabled, fields.ToArray());
    }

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

    public static PluginManifest ReviewedManifest(JsonElement element)
    {
        var fingerprint = Required(element, "fingerprint");
        var manifest = Manifest(element.GetProperty("manifest")) with { Fingerprint = fingerprint };
        _ = Fingerprint(manifest);
        return manifest;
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
