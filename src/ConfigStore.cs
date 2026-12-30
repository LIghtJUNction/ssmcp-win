using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Ssmcp.Windows;

// config.toml is the single source of truth for targets, mounts, and Windows shells.
internal static partial class ConfigStore
{
    internal const string DefaultPrefix = "${HOSTNAME}";

    internal static string DefaultWindowsToml(string? systemRoot = null, IReadOnlyList<string>? targets = null)
    {
        var root = string.IsNullOrWhiteSpace(systemRoot)
            ? Environment.GetEnvironmentVariable("SystemRoot")
            : systemRoot;
        if (string.IsNullOrWhiteSpace(root))
            root = @"C:\Windows";
        root = root.TrimEnd('\\', '/');

        var powerShell = $@"{root}\System32\WindowsPowerShell\v1.0\powershell.exe";
        var cmd = $@"{root}\System32\cmd.exe";

        var sb = new StringBuilder();
        sb.AppendLine($"prefix = {QuoteToml(DefaultPrefix)}");
        sb.AppendLine();
        if (targets is { Count: > 0 })
        {
            sb.AppendLine("[background]");
            sb.AppendLine($"targets = {FormatStringArray(targets)}");
            sb.AppendLine();
        }
        sb.AppendLine("[windows_terminal]");
        sb.AppendLine("powershell = true");
        sb.AppendLine("cmd = true");
        sb.AppendLine();
        sb.AppendLine("[mounts]");
        sb.AppendLine($@"""/powershell"" = {{ source = {QuoteToml(powerShell)}, mode = ""0500"" }}");
        sb.AppendLine($@"""/cmd"" = {{ source = {QuoteToml(cmd)}, mode = ""0500"" }}");
        return sb.ToString();
    }

    internal static string[] ParseAddressInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        var parts = raw.Split(
            ['\r', '\n', ',', '，', ';', '；', ' ', '\t'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts)
        {
            if (part.StartsWith('-') || part.Any(char.IsControl))
                throw new InvalidOperationException($"无效的连接地址：{part}");
            if (seen.Add(part))
                result.Add(part);
        }
        return result.ToArray();
    }

    internal static string[] ReadTargets(string? toml)
    {
        if (string.IsNullOrWhiteSpace(toml))
            return [];

        var backgroundTargets = new List<string>();
        var hostTargets = new List<string>();
        var seenBg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenHost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var lines = NormalizeLines(toml);
        string? section = null;
        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = StripComment(lines[i]).Trim();
            if (trimmed.Length == 0) continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && !trimmed.StartsWith("[["))
            {
                section = trimmed[1..^1].Trim();
                var hostKey = TryExtractHostSection(section);
                if (hostKey is not null && seenHost.Add(hostKey))
                    hostTargets.Add(hostKey);
                continue;
            }

            if (!string.Equals(section, "background", StringComparison.Ordinal))
                continue;

            int eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;
            var key = trimmed[..eq].Trim();
            var valuePart = trimmed[(eq + 1)..].Trim();

            if (key == "target")
            {
                var single = ParseTomlString(valuePart);
                if (!string.IsNullOrWhiteSpace(single) && seenBg.Add(single))
                    backgroundTargets.Add(single);
            }
            else if (key == "targets")
            {
                var arrayText = valuePart;
                while (!HasClosingBracket(arrayText) && i + 1 < lines.Length)
                {
                    i++;
                    arrayText += "\n" + StripComment(lines[i]);
                }
                foreach (var item in ParseTomlStringArray(arrayText))
                {
                    if (!string.IsNullOrWhiteSpace(item) && seenBg.Add(item))
                        backgroundTargets.Add(item);
                }
            }
        }

        return backgroundTargets.Count > 0 ? backgroundTargets.ToArray() : hostTargets.ToArray();
    }

    internal static string WriteTargets(string? existingToml, IReadOnlyList<string> targets, string? systemRoot = null)
    {
        var deduped = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in targets)
        {
            var item = raw?.Trim();
            if (string.IsNullOrEmpty(item)) continue;
            if (item.StartsWith('-') || item.Any(char.IsWhiteSpace) || item.Any(char.IsControl))
                throw new InvalidOperationException($"无效的连接地址：{item}");
            if (seen.Add(item))
                deduped.Add(item);
        }

        if (string.IsNullOrWhiteSpace(existingToml))
            return DefaultWindowsToml(systemRoot, deduped);

        var lines = NormalizeLines(existingToml).ToList();
        int bgHeader = -1;
        int bgEnd = lines.Count;
        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = StripComment(lines[i]).Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && !trimmed.StartsWith("[["))
            {
                var header = trimmed[1..^1].Trim();
                if (bgHeader >= 0)
                {
                    bgEnd = i;
                    break;
                }
                if (string.Equals(header, "background", StringComparison.Ordinal))
                    bgHeader = i;
            }
        }

        if (bgHeader >= 0)
        {
            // Remove existing target / targets entries inside [background], preserving other keys/comments.
            var remainingBody = new List<string>();
            for (int i = bgHeader + 1; i < bgEnd; i++)
            {
                var trimmed = StripComment(lines[i]).Trim();
                int eq = trimmed.IndexOf('=');
                if (eq > 0)
                {
                    var key = trimmed[..eq].Trim();
                    if (key is "target" or "targets")
                    {
                        var val = trimmed[(eq + 1)..].Trim();
                        if (key == "targets")
                        {
                            while (!HasClosingBracket(val) && i + 1 < bgEnd)
                            {
                                i++;
                                val += "\n" + StripComment(lines[i]);
                            }
                        }
                        continue;
                    }
                }
                remainingBody.Add(lines[i]);
            }

            // Trim trailing blank lines in the section body so formatting stays tidy.
            while (remainingBody.Count > 0 && string.IsNullOrWhiteSpace(remainingBody[^1]))
                remainingBody.RemoveAt(remainingBody.Count - 1);

            var replacement = new List<string>();
            if (deduped.Count > 0)
            {
                replacement.Add("[background]");
                replacement.Add($"targets = {FormatStringArray(deduped)}");
                replacement.AddRange(remainingBody);
                if (bgEnd < lines.Count)
                    replacement.Add("");
            }
            else if (remainingBody.Any(line => !string.IsNullOrWhiteSpace(StripComment(line))))
            {
                replacement.Add("[background]");
                replacement.AddRange(remainingBody);
                if (bgEnd < lines.Count)
                    replacement.Add("");
            }

            lines.RemoveRange(bgHeader, bgEnd - bgHeader);
            lines.InsertRange(bgHeader, replacement);
            return JoinLines(lines);
        }

        if (deduped.Count == 0)
            return JoinLines(lines);

        // Insert [background] right before the first section header (after top-level keys like prefix).
        int insertAt = lines.Count;
        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = StripComment(lines[i]).Trim();
            if (trimmed.StartsWith('['))
            {
                insertAt = i;
                break;
            }
        }

        var block = new List<string>();
        if (insertAt > 0 && !string.IsNullOrWhiteSpace(lines[insertAt - 1]))
            block.Add("");
        block.Add("[background]");
        block.Add($"targets = {FormatStringArray(deduped)}");
        if (insertAt < lines.Count && !string.IsNullOrWhiteSpace(lines[insertAt]))
            block.Add("");
        lines.InsertRange(insertAt, block);
        return JoinLines(lines);
    }

    internal static string[] ReadMountNames(string? toml)
    {
        if (string.IsNullOrWhiteSpace(toml))
            return [];
        var mounts = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? section = null;
        foreach (var raw in NormalizeLines(toml))
        {
            var trimmed = StripComment(raw).Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && !trimmed.StartsWith("[["))
            {
                section = trimmed[1..^1].Trim();
                continue;
            }
            if (!string.Equals(section, "mounts", StringComparison.Ordinal))
                continue;
            int eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;
            var key = ParseTomlString(trimmed[..eq].Trim()) ?? trimmed[..eq].Trim();
            if (!string.IsNullOrWhiteSpace(key) && seen.Add(key))
                mounts.Add(key);
        }
        return mounts.ToArray();
    }

    internal static (string Content, bool Created) EnsureDefaultFile(string path, string? systemRoot = null)
    {
        if (File.Exists(path))
            return (File.ReadAllText(path, Encoding.UTF8), false);
        var content = DefaultWindowsToml(systemRoot);
        WriteAtomic(path, content);
        return (content, true);
    }

    internal static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory ?? ".", ".ssmcp-" + Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
            }
        }
    }

    internal static string QuoteToml(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var ch in value)
        {
            sb.Append(ch switch
            {
                '\\' => @"\\",
                '"' => @"\""",
                '\n' => @"\n",
                '\r' => @"\r",
                '\t' => @"\t",
                _ => ch.ToString(),
            });
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static string FormatStringArray(IReadOnlyList<string> items)
        => "[" + string.Join(", ", items.Select(QuoteToml)) + "]";

    private static string[] NormalizeLines(string text)
        => text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n');

    private static string JoinLines(List<string> lines)
    {
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            lines.RemoveAt(lines.Count - 1);
        return lines.Count == 0 ? "" : string.Join("\n", lines) + "\n";
    }

    private static string StripComment(string line)
    {
        bool inDouble = false;
        bool inSingle = false;
        bool escape = false;
        for (int i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (escape) { escape = false; continue; }
            if (inDouble)
            {
                if (c == '\\') escape = true;
                else if (c == '"') inDouble = false;
            }
            else if (inSingle)
            {
                if (c == '\'') inSingle = false;
            }
            else
            {
                if (c == '"') inDouble = true;
                else if (c == '\'') inSingle = true;
                else if (c == '#') return line[..i];
            }
        }
        return line;
    }

    private static bool HasClosingBracket(string text)
    {
        bool inDouble = false;
        bool inSingle = false;
        bool escape = false;
        int depth = 0;
        foreach (var c in text)
        {
            if (escape) { escape = false; continue; }
            if (inDouble)
            {
                if (c == '\\') escape = true;
                else if (c == '"') inDouble = false;
            }
            else if (inSingle)
            {
                if (c == '\'') inSingle = false;
            }
            else
            {
                if (c == '"') inDouble = true;
                else if (c == '\'') inSingle = true;
                else if (c == '[') depth++;
                else if (c == ']')
                {
                    depth--;
                    if (depth <= 0) return true;
                }
            }
        }
        return false;
    }

    private static string? TryExtractHostSection(string header)
    {
        var match = HostSectionRegex().Match(header);
        if (!match.Success) return null;
        if (match.Groups[1].Success) return UnescapeTomlString(match.Groups[1].Value);
        if (match.Groups[2].Success) return match.Groups[2].Value;
        return match.Groups[3].Value;
    }

    private static string? ParseTomlString(string raw)
    {
        raw = raw.Trim();
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
            return UnescapeTomlString(raw[1..^1]);
        if (raw.Length >= 2 && raw[0] == '\'' && raw[^1] == '\'')
            return raw[1..^1];
        return null;
    }

    private static IEnumerable<string> ParseTomlStringArray(string raw)
    {
        int start = raw.IndexOf('[');
        int end = raw.LastIndexOf(']');
        if (start < 0 || end <= start) yield break;
        var inner = raw[(start + 1)..end];
        int i = 0;
        while (i < inner.Length)
        {
            while (i < inner.Length && (char.IsWhiteSpace(inner[i]) || inner[i] == ',')) i++;
            if (i >= inner.Length) break;
            if (inner[i] == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < inner.Length)
                {
                    if (inner[i] == '\\' && i + 1 < inner.Length)
                    {
                        sb.Append(inner[i]);
                        sb.Append(inner[i + 1]);
                        i += 2;
                        continue;
                    }
                    if (inner[i] == '"') { i++; break; }
                    sb.Append(inner[i++]);
                }
                yield return UnescapeTomlString(sb.ToString());
            }
            else if (inner[i] == '\'')
            {
                i++;
                int begin = i;
                while (i < inner.Length && inner[i] != '\'') i++;
                yield return inner[begin..i];
                if (i < inner.Length) i++;
            }
            else
            {
                i++;
            }
        }
    }

    private static string UnescapeTomlString(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                sb.Append(value[++i] switch
                {
                    '\\' => '\\',
                    '"' => '"',
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    var other => other,
                });
            }
            else
            {
                sb.Append(value[i]);
            }
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"^hosts\.(?:""((?:\\.|[^""\\])+)""|'([^']+)'|([A-Za-z0-9_@.\-:]+))$")]
    private static partial Regex HostSectionRegex();
}
