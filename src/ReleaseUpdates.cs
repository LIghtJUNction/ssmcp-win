using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ssmcp.Windows;

internal sealed record ReleaseAsset(Uri Uri, long Size, string Sha256);
internal sealed record DesktopUpdate(Version Version, Uri Page, ReleaseAsset? Installer);

internal sealed class ReleaseUpdates(HttpClient http)
{
    private const string Repo = "https://github.com/LIghtJUNction/ssmcp-win/releases";
    private const string Latest = "https://api.github.com/repos/LIghtJUNction/ssmcp-win/releases/latest";
    private const int MaxMetadata = 256 * 1024;
    private const long MaxInstaller = 256 * 1024 * 1024;

    public static HttpClient CreateHttp() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false,
    });

    internal static bool StableVersion(string? tag, out Version version)
    {
        version = new(0, 0, 0);
        if (tag is null || tag.Length is < 6 or > 14 || tag[0] != 'v' ||
            !Version.TryParse(tag[1..], out var parsed) ||
            parsed.Revision != -1 || parsed.Build is < 0 or > 65535 ||
            parsed.Major > 255 || parsed.Minor > 255 || tag[1..] != parsed.ToString(3))
            return false;
        version = parsed;
        return true;
    }

    private static string? Text(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static bool False(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.False;

    private static DesktopUpdate? FromRelease(JsonElement release, Version current)
    {
        if (release.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("无效的发布信息。");
        var tag = Text(release, "tag_name");
        if (!False(release, "draft") || !False(release, "prerelease") ||
            !StableVersion(tag, out var version))
            throw new InvalidDataException("未能核实最新稳定版。");
        var page = new Uri($"{Repo}/tag/{tag}");
        if (!string.Equals(Text(release, "html_url"), page.AbsoluteUri, StringComparison.Ordinal))
            throw new InvalidDataException("发布信息不属于 SSMCP 官方仓库。");
        if (version <= current)
            return null;

        ReleaseAsset? verified = null;
        int matching = 0;
        string file = $"ssmcp-win-{tag}-x64.msi";
        var assetUri = new Uri($"{Repo}/download/{tag}/{file}");
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object || Text(asset, "name") != file)
                    continue;
                matching++;
                var digest = Text(asset, "digest");
                if (Text(asset, "state") != "uploaded" || Text(asset, "browser_download_url") != assetUri.AbsoluteUri ||
                    !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number ||
                    !size.TryGetInt64(out var bytes) ||
                    bytes <= 0 || bytes > MaxInstaller ||
                    digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                    !digest.AsSpan(7).ContainsOnlyLowerHex())
                    continue;
                verified = new(assetUri, bytes, digest[7..]);
            }
        }
        return new DesktopUpdate(version, page, matching == 1 ? verified : null);
    }

    public async Task<DesktopUpdate?> CheckAsync(Version current, CancellationToken token)
    {
        using var response = await GetAsync(new Uri(Latest), "application/vnd.github+json", token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxMetadata)
            throw new InvalidDataException("发布信息过大。");
        using var input = await response.Content.ReadAsStreamAsync(token);
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        for (int n; (n = await input.ReadAsync(buffer, token)) != 0;)
        {
            if (bytes.Length + n > MaxMetadata)
                throw new InvalidDataException("发布信息过大。");
            bytes.Write(buffer, 0, n);
        }
        bytes.Position = 0;
        using var release = await JsonDocument.ParseAsync(bytes, cancellationToken: token);
        return FromRelease(release.RootElement, current);
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, string accept, CancellationToken token)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, uri);
        message.Headers.UserAgent.ParseAdd("SSMCP-Windows-Update");
        message.Headers.Accept.ParseAdd(accept);
        return await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
    }

    private static bool AssetRedirect(Uri? uri)
        => uri is { IsAbsoluteUri: true, Scheme: "https", Host: "release-assets.githubusercontent.com",
            IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } &&
            uri.AbsolutePath.StartsWith("/github-production-release-asset/1491110339/", StringComparison.Ordinal) &&
            Guid.TryParseExact(uri.AbsolutePath["/github-production-release-asset/1491110339/".Length..], "D", out _);

    public async Task DownloadAsync(ReleaseAsset asset, Stream destination, CancellationToken token)
    {
        using var official = await GetAsync(asset.Uri, "application/octet-stream", token);
        if (official.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
            HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
        {
            var next = official.Headers.Location;
            if (!AssetRedirect(next))
                throw new InvalidDataException("下载地址不是 GitHub 的发布资产服务。");
            using var redirected = await GetAsync(next!, "application/octet-stream", token);
            await VerifyAsync(redirected, asset, destination, token);
        }
        else
        {
            await VerifyAsync(official, asset, destination, token);
        }
    }

    private static async Task VerifyAsync(HttpResponseMessage response, ReleaseAsset asset,
        Stream destination, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentLength is long contentLength && contentLength != asset.Size)
            throw new InvalidDataException("下载大小与发布信息不符。");

        long received = 0;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[64 * 1024];
        for (int n; (n = await input.ReadAsync(buffer, token)) != 0;)
        {
            received += n;
            if (received > asset.Size)
                throw new InvalidDataException("下载大小与发布信息不符。");
            digest.AppendData(buffer, 0, n);
            await destination.WriteAsync(buffer.AsMemory(0, n), token);
        }
        if (received != asset.Size || !Convert.ToHexString(digest.GetHashAndReset())
                .Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装包校验失败。");
    }
}

internal static class ReleaseHex
{
    internal static bool ContainsOnlyLowerHex(this ReadOnlySpan<char> input)
    {
        foreach (char c in input)
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        return true;
    }
}
