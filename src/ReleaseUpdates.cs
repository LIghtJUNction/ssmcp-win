using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ssmcp.Windows;

internal enum UpdateFlavor { Full, Light }
internal sealed record ReleaseAsset(Uri Uri, long Size, string Sha256);
internal sealed record DesktopUpdate(Version Version, Uri Page, ReleaseAsset? Installer, UpdateFlavor Flavor);

internal sealed class ReleaseUpdates(HttpClient http)
{
    private const string Official = "https://github.com/LIghtJUNction/ssmcp-win/releases";
    private const string Latest = "https://api.github.com/repos/LIghtJUNction/ssmcp-win/releases/latest";
    private const int MetadataLimit = 256 * 1024;
    private const long InstallerLimit = 256 * 1024 * 1024;
    private const string AssetPrefix = "/github-production-release-asset/1491110339/";

    public static HttpClient CreateHttp() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
    });

    private static string? Text(JsonElement obj, string key)
        => obj.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static bool False(JsonElement obj, string key)
        => obj.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.False;

    internal static bool StableVersion(string? tag, out Version version)
    {
        version = new(0, 0, 0);
        if (tag is null || tag.Length is < 6 or > 14 || tag[0] != 'v' ||
            !Version.TryParse(tag[1..], out var candidate) || candidate.Revision != -1 ||
            candidate.Build is < 0 or > 65535 || candidate.Major > 255 || candidate.Minor > 255 ||
            tag[1..] != candidate.ToString(3))
            return false;
        version = candidate;
        return true;
    }

    private static bool ValidHex(string digest)
        => digest.Length == 71 && digest.StartsWith("sha256:", StringComparison.Ordinal) &&
           digest.Skip(7).All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static DesktopUpdate? Select(JsonElement release, Version current, UpdateFlavor flavor)
    {
        if (release.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("无效的发布信息。");
        var tag = Text(release, "tag_name");
        if (!False(release, "draft") || !False(release, "prerelease") || !StableVersion(tag, out var version))
            throw new InvalidDataException("未能核实最新稳定版。");
        var page = new Uri($"{Official}/tag/{tag}");
        if (Text(release, "html_url") != page.AbsoluteUri)
            throw new InvalidDataException("发布信息不属于 SSMCP 官方仓库。");
        if (version <= current) return null;

        var suffix = flavor == UpdateFlavor.Light ? "-light" : "";
        var filename = $"ssmcp-win-{tag}-x64{suffix}.msi";
        var url = new Uri($"{Official}/download/{tag}/{filename}");
        ReleaseAsset? installer = null;
        int matches = 0;
        if (release.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in list.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object || Text(asset, "name") != filename) continue;
                matches++;
                var digest = Text(asset, "digest");
                if (Text(asset, "state") != "uploaded" || Text(asset, "browser_download_url") != url.AbsoluteUri ||
                    !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number ||
                    !size.TryGetInt64(out var sizeBytes) || sizeBytes <= 0 || sizeBytes > InstallerLimit ||
                    digest is null || !ValidHex(digest))
                    continue;
                installer = new(url, sizeBytes, digest[7..]);
            }
        }
        return new(version, page, matches == 1 ? installer : null, flavor);
    }

    public async Task<DesktopUpdate?> CheckAsync(Version current, UpdateFlavor flavor, CancellationToken token)
    {
        using var response = await GetAsync(new Uri(Latest), "application/vnd.github+json", token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MetadataLimit)
            throw new InvalidDataException("发布信息过大。");
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        for (int count; (count = await stream.ReadAsync(chunk, token)) != 0;)
        {
            if (buffer.Length + count > MetadataLimit) throw new InvalidDataException("发布信息过大。");
            buffer.Write(chunk, 0, count);
        }
        buffer.Position = 0;
        using var document = await JsonDocument.ParseAsync(buffer, cancellationToken: token);
        return Select(document.RootElement, current, flavor);
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, string accept, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("SSMCP-Windows-Update");
        request.Headers.Accept.ParseAdd(accept);
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }

    internal static bool IsCdnAsset(Uri? uri)
        => uri is { IsAbsoluteUri: true, Scheme: "https", Host: "release-assets.githubusercontent.com",
             IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } &&
           uri.AbsolutePath.StartsWith(AssetPrefix, StringComparison.Ordinal) &&
           Guid.TryParseExact(uri.AbsolutePath[AssetPrefix.Length..], "D", out _);

    public async Task DownloadAsync(ReleaseAsset asset, Stream destination, CancellationToken token)
    {
        using var response = await GetAsync(asset.Uri, "application/octet-stream", token);
        if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
        {
            var location = response.Headers.Location;
            if (!IsCdnAsset(location)) throw new InvalidDataException("下载地址不属于该 GitHub 仓库。");
            using var redirected = await GetAsync(location!, "application/octet-stream", token);
            await VerifyAsync(redirected, asset, destination, token);
        }
        else
            await VerifyAsync(response, asset, destination, token);
    }

    private static async Task VerifyAsync(HttpResponseMessage response, ReleaseAsset asset, Stream destination,
        CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentLength is long length && length != asset.Size)
            throw new InvalidDataException("下载大小与发布信息不符。");
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        long total = 0;
        for (int count; (count = await stream.ReadAsync(buffer, token)) != 0;)
        {
            total += count;
            if (total > asset.Size) throw new InvalidDataException("下载大小与发布信息不符。");
            hash.AppendData(buffer, 0, count);
            await destination.WriteAsync(buffer.AsMemory(0, count), token);
        }
        if (total != asset.Size || !Convert.ToHexString(hash.GetHashAndReset())
                .Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装包校验失败。");
    }
}

internal static class UpdatePromptPolicy
{
    public static readonly TimeSpan AutoCheckCooldown = TimeSpan.FromHours(6);

    public static Version? ParseDismissed(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        var tag = trimmed.StartsWith('v') ? trimmed : "v" + trimmed;
        return ReleaseUpdates.StableVersion(tag, out var version) ? version : null;
    }

    public static bool ShouldPrompt(Version current, Version latest, Version? dismissed)
        => latest > current && (dismissed is null || latest > dismissed);

    public static bool ShouldAutoCheck(DateTimeOffset? lastCheckedUtc, DateTimeOffset nowUtc, TimeSpan? cooldown = null)
    {
        if (lastCheckedUtc is null) return true;
        var elapsed = nowUtc - lastCheckedUtc.Value;
        return elapsed < TimeSpan.Zero || elapsed >= (cooldown ?? AutoCheckCooldown);
    }
}

internal sealed record UpdatePromptState(DateTimeOffset? LastCheckedUtc = null, string? SkippedVersion = null);

internal static class UpdatePromptStore
{
    private static string StatePath()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SSMCP Desktop",
            "update-prompt.json");

    public static UpdatePromptState Load()
    {
        try
        {
            var path = StatePath();
            if (!File.Exists(path)) return new();
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            DateTimeOffset? lastChecked = null;
            if (root.TryGetProperty("lastCheckedUtc", out var ts) && ts.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(ts.GetString(), out var parsed))
                lastChecked = parsed;
            string? skipped = root.TryGetProperty("skippedVersion", out var sk) && sk.ValueKind == JsonValueKind.String
                ? sk.GetString() : null;
            return new(lastChecked, skipped);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public static void Save(UpdatePromptState state)
    {
        try
        {
            var path = StatePath();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var payload = JsonSerializer.Serialize(new
            {
                lastCheckedUtc = state.LastCheckedUtc?.ToString("O"),
                skippedVersion = state.SkippedVersion,
            });
            File.WriteAllText(path, payload);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Persisting startup update cooldown is best-effort.
        }
    }
}
