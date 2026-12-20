using System.Text.Json;

namespace Ssmcp.Windows;

internal enum LoginModeChoice
{
    Automatic,
    DeviceCode,
    MobileConfirm,
    Browser,
}

internal static class LoginAuthorization
{
    public static LoginModeChoice Mode(int index) => index switch
    {
        1 => LoginModeChoice.DeviceCode,
        2 => LoginModeChoice.MobileConfirm,
        3 => LoginModeChoice.Browser,
        _ => LoginModeChoice.Automatic,
    };

    private static string[] Flags(LoginModeChoice mode) => mode switch
    {
        LoginModeChoice.DeviceCode => ["--device-code"],
        LoginModeChoice.MobileConfirm => ["--mobile"],
        LoginModeChoice.Browser => ["--browser"],
        _ => [],
    };

    public static string[] Login(string target, LoginModeChoice mode) => ["login", target, .. Flags(mode)];

    // Consumer authorization uses /mcp, not the publisher's device-code resource.
    public static string[] RelayLogin(string target) => ["route", "login", target, "--browser"];

    public static string[] Publish(string[] options, string target, LoginModeChoice mode)
        => [.. options, target, .. Flags(mode)];
}

internal sealed record LoginPrompt(Uri Url, DateTimeOffset ExpiresAt, string? Code, Uri? Relay)
{
    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;
    public bool HasCompleteDeviceLink => Code is not null &&
        string.Equals(Url.Query, "?user_code=" + Uri.EscapeDataString(Code), StringComparison.Ordinal);

    public static LoginPrompt? FromEvent(JsonElement message, DateTimeOffset now)
    {
        if (message.ValueKind != JsonValueKind.Object)
            return null;
        string? kind = message.Text("type");
        if (kind is not ("device_code" or "mobile_confirmation" or "browser_authorization")
            || !Uri.TryCreate(message.Text("url"), UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(url.UserInfo)
            || !string.IsNullOrEmpty(url.Fragment)
            || !message.TryGetProperty("expires_in", out var seconds)
            || seconds.ValueKind != JsonValueKind.Number || !seconds.TryGetInt32(out int duration)
            || duration is < 1 or > 600)
            return null;
        string? code = null;
        Uri? relay = null;
        if (kind is "device_code" or "mobile_confirmation")
        {
            code = message.Text("code");
            // The CLI validates the verification URL against the authorized issuer.
            // The event's relay is the original request origin, not necessarily that issuer.
            if (code is null || code.Length is < 1 or > 64
                || !code.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-')
                || !Uri.TryCreate(message.Text("relay"), UriKind.Absolute, out relay)
                || relay.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(relay.UserInfo)
                || relay.AbsolutePath != "/" || !string.IsNullOrEmpty(relay.Query) || !string.IsNullOrEmpty(relay.Fragment))
                return null;
        }

        return new(url, now.AddSeconds(duration), code, relay);
    }
}
