using System.Net;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Ssmcp.Windows;

internal static class ReleaseUpdateChecks
{
    private const string AssetUrl = "https://github.com/LIghtJUNction/ssmcp-win/releases/download/v0.2.5/ssmcp-win-v0.2.5-x64.msi";
    private const string ReleaseUrl = "https://github.com/LIghtJUNction/ssmcp-win/releases/tag/v0.2.5";
    private const string CdnUrl = "https://release-assets.githubusercontent.com/github-production-release-asset/1491110339/20e53a9b-0b34-44ca-9fee-03c7ee19a352?fixture=only";
    private static readonly byte[] Payload = "synthetic installer fixture"u8.ToArray();
    private static readonly string Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Payload)).ToLowerInvariant();

    private static HttpResponseMessage Release(string url = AssetUrl, string? digest = null, bool prerelease = false,
        bool draft = false, bool duplicate = false, string page = ReleaseUrl, bool light = false)
    {
        var asset = new { name = light ? "ssmcp-win-v0.2.5-x64-light.msi" : "ssmcp-win-v0.2.5-x64.msi", size = Payload.Length, state = "uploaded",
            digest = digest ?? Digest, browser_download_url = url };
        var metadata = JsonSerializer.Serialize(new { tag_name = "v0.2.5", html_url = page, prerelease, draft,
            assets = duplicate ? new[] { asset, asset } : new[] { asset } });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(metadata, Encoding.UTF8, "application/json") };
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Unsafe update response was accepted");
    }

    public static async Task RunAsync()
    {
        var current = new Version(0, 2, 4);
        foreach (var tag in new[] { "v0.2.5-preview", "v00.2.5", "v0.2.5.0", "v256.2.1", "v0.2.65536", "v0/2/5" })
            Assert(!ReleaseUpdates.StableVersion(tag, out _), "Reject non-canonical or out-of-range stable tag");
        using (var latest = new HttpClient(new ScriptedHandler(request =>
        {
            Assert(request.RequestUri!.AbsoluteUri == "https://api.github.com/repos/LIghtJUNction/ssmcp-win/releases/latest",
                "Latest check must stay pinned to the official repo");
            Assert(request.Headers.Authorization is null && !request.Headers.Contains("Cookie"), "Never send account credentials");
            return Release();
        })))
        {
            var client = new ReleaseUpdates(latest);
            var update = await client.CheckAsync(current, UpdateFlavor.Full, default);
            Assert(update?.Installer?.Sha256 == Digest[7..] && update.Version == new Version(0, 2, 5), "Recognize verified newer MSI");
            Assert(await client.CheckAsync(new Version(0, 2, 5), UpdateFlavor.Full, default) is null, "No same-version reinstall");
            Assert(await client.CheckAsync(new Version(0, 2, 6), UpdateFlavor.Full, default) is null, "No downgrade");
        }

        foreach (var response in new Func<HttpResponseMessage>[] {
            () => Release(url: "https://example.org/SSMCP.msi"),
            () => Release(digest: ""),
            () => Release(duplicate: true)
        })
        {
            using var client = new HttpClient(new ScriptedHandler(_ => response()));
            var update = await new ReleaseUpdates(client).CheckAsync(current, UpdateFlavor.Full, default);
            Assert(update is { Installer: null } && update.Page.AbsoluteUri == ReleaseUrl,
                "Do not install when exact official asset/digest cannot be uniquely verified");
        }

        foreach (var response in new Func<HttpResponseMessage>[] {
            () => Release(prerelease: true), () => Release(draft: true), () => Release(page: "https://example.org/")
        })
        {
            using var client = new HttpClient(new ScriptedHandler(_ => response()));
            await Reject(async () => { _ = await new ReleaseUpdates(client).CheckAsync(current, UpdateFlavor.Full, default); });
        }

        using (var onlyFull = new HttpClient(new ScriptedHandler(_ => Release())))
        {
            var light = await new ReleaseUpdates(onlyFull).CheckAsync(current, UpdateFlavor.Light, default);
            Assert(light is { Installer: null, Flavor: UpdateFlavor.Light }, "Light must not switch to full silently");
        }
        var lightUrl = AssetUrl.Replace("-x64.msi", "-x64-light.msi", StringComparison.Ordinal);
        using (var onlyLight = new HttpClient(new ScriptedHandler(_ => Release(url: lightUrl, light: true))))
        {
            var light = await new ReleaseUpdates(onlyLight).CheckAsync(current, UpdateFlavor.Light, default);
            Assert(light?.Installer?.Uri.AbsoluteUri == lightUrl && light.Flavor == UpdateFlavor.Light,
                "A light install must select the exact light MSI");
        }

        var candidate = new ReleaseAsset(new Uri(AssetUrl), Payload.Length, Digest[7..]);
        static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri(url) }
        };
        using (var client = new HttpClient(new ScriptedHandler(request => request.RequestUri!.AbsoluteUri switch {
            AssetUrl => Redirect(CdnUrl),
            CdnUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) },
            _ => throw new Exception("Unexpected request")
        })))
        {
            using var output = new MemoryStream();
            await new ReleaseUpdates(client).DownloadAsync(candidate, output, default);
            Assert(output.ToArray().SequenceEqual(Payload), "Verify exact expected bytes across the official CDN redirect");
        }

        foreach (var badRedirect in new[] {
            "https://release-assets.githubusercontent.com.evil.example/asset",
            CdnUrl.Replace("1491110339", "1234"), CdnUrl.Replace("https:", "http:")
        })
        {
            using var client = new HttpClient(new ScriptedHandler(request => request.RequestUri!.AbsoluteUri == AssetUrl
                ? Redirect(badRedirect) : throw new Exception("Unexpected redirect was followed")));
            using var output = new MemoryStream();
            await Reject(() => new ReleaseUpdates(client).DownloadAsync(candidate, output, default));
            Assert(output.Length == 0, "Bad redirects do not write installer bytes");
        }

        foreach (var bytes in new[] { Payload[..^1], new byte[Payload.Length], new byte[Payload.Length + 1] })
        {
            using var client = new HttpClient(new ScriptedHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(bytes) }));
            using var output = new MemoryStream();
            await Reject(() => new ReleaseUpdates(client).DownloadAsync(candidate, output, default));
        }
        Assert(UpdatePromptPolicy.ParseDismissed("0.3.1") == new Version(0, 3, 1), "Parse bare dismissed version");
        Assert(UpdatePromptPolicy.ParseDismissed("v0.3.1") == new Version(0, 3, 1), "Parse v-prefixed dismissed version");
        Assert(UpdatePromptPolicy.ParseDismissed("v0.3.1-beta") is null && UpdatePromptPolicy.ParseDismissed("") is null,
            "Reject invalid dismissed version");
        Assert(UpdatePromptPolicy.ShouldPrompt(new Version(0, 3, 0), new Version(0, 3, 1), null),
            "Prompt when newer release exists and none dismissed");
        Assert(!UpdatePromptPolicy.ShouldPrompt(new Version(0, 3, 0), new Version(0, 3, 0), null),
            "Never prompt for current version");
        Assert(!UpdatePromptPolicy.ShouldPrompt(new Version(0, 3, 0), new Version(0, 3, 1), new Version(0, 3, 1)),
            "Do not re-prompt a skipped version");
        Assert(UpdatePromptPolicy.ShouldPrompt(new Version(0, 3, 0), new Version(0, 3, 2), new Version(0, 3, 1)),
            "Prompt again when an even newer version ships");
        var t0 = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        Assert(UpdatePromptPolicy.ShouldAutoCheck(null, t0), "First auto-check must run");
        Assert(!UpdatePromptPolicy.ShouldAutoCheck(t0, t0.AddHours(2)), "Respect auto-check cooldown");
        Assert(UpdatePromptPolicy.ShouldAutoCheck(t0, t0.AddHours(6)), "Run auto-check once cooldown expires");
        Assert(UpdatePromptPolicy.ShouldAutoCheck(t0, t0.AddMinutes(-5)), "Recover if system clock moved backward");
        Console.WriteLine("Stable update selection, prompt policy, exact official asset/provenance, size, digest, and redirect checks passed.");
    }

    private sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> callback) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(callback(request));
    }
}
