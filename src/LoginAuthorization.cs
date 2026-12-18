using System.Text.Json;

namespace Ssmcp.Windows;

internal enum LoginModeChoice
{
    Automatic,
    DeviceCode,
    Browser,
}

internal static class LoginAuthorization
{
    public static LoginModeChoice Mode(int index) => index switch
    {
        1 => LoginModeChoice.DeviceCode,
        2 => LoginModeChoice.Browser,
        _ => LoginModeChoice.Automatic,
    };

    private static string[] Flags(LoginModeChoice mode) => mode switch
    {
        LoginModeChoice.DeviceCode => ["--device-code"],
        LoginModeChoice.Browser => ["--browser"],
        _ => [],
    };

    public static string[] Login(string target, LoginModeChoice mode) => ["login", target, .. Flags(mode)];

    public static string[] RelayLogin(string target, LoginModeChoice mode) => ["route", "login", target, .. Flags(mode)];

    public static string[] Publish(string[] options, string target, LoginModeChoice mode)
        => [.. options, target, .. Flags(mode)];
}

internal sealed record LoginPrompt(Uri Url, DateTimeOffset ExpiresAt, string? Code)
{
    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;

    public static LoginPrompt? FromEvent(JsonElement message, DateTimeOffset now)
    {
        if (message.ValueKind != JsonValueKind.Object)
            return null;
        string? kind = message.Text("type");
        if (kind is not ("device_code" or "browser_authorization")
            || !Uri.TryCreate(message.Text("url"), UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(url.UserInfo)
            || !string.IsNullOrEmpty(url.Fragment)
            || !message.TryGetProperty("expires_in", out var seconds)
            || seconds.ValueKind != JsonValueKind.Number || !seconds.TryGetInt32(out int duration)
            || duration is < 1 or > 600)
            return null;
        string? code = null;
        if (kind == "device_code")
        {
            code = message.Text("code");
            // Match the bundled CLI's device user-code and same-origin relay contract.
            if (code is null || code.Length is < 1 or > 64
                || !code.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-')
                || !Uri.TryCreate(message.Text("relay"), UriKind.Absolute, out var relay)
                || relay.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(relay.UserInfo)
                || !string.Equals(url.IdnHost, relay.IdnHost, StringComparison.OrdinalIgnoreCase)
                || url.Port != relay.Port)
                return null;
        }

        return new(url, now.AddSeconds(duration), code);
    }
}
