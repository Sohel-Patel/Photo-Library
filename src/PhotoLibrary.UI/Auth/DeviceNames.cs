namespace PhotoLibrary.UI.Auth;

/// <summary>
/// A name for this browser in the person's device list, made from the browser's user agent text,
/// for example "Web: Chrome on Windows". The server needs a device name at every login.
/// </summary>
public static class DeviceNames
{
    public const string Unknown = "Web browser";

    public static string FromUserAgent(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return Unknown;
        }

        var browser = FindBrowser(userAgent);
        var system = FindSystem(userAgent);
        return (browser, system) switch
        {
            (null, null) => Unknown,
            (null, _) => $"Web: browser on {system}",
            (_, null) => $"Web: {browser}",
            _ => $"Web: {browser} on {system}",
        };
    }

    // The order matters: Edge and Opera also say "Chrome", and Chrome also says "Safari".
    private static string? FindBrowser(string ua) =>
        Has(ua, "Edg/") ? "Edge"
        : Has(ua, "OPR/") ? "Opera"
        : Has(ua, "Firefox/") || Has(ua, "FxiOS/") ? "Firefox"
        : Has(ua, "Chrome/") || Has(ua, "CriOS/") ? "Chrome"
        : Has(ua, "Safari/") ? "Safari"
        : null;

    // Android says "Linux" too, and iPhones say "like Mac OS X".
    private static string? FindSystem(string ua) =>
        Has(ua, "Android") ? "Android"
        : Has(ua, "iPhone") ? "iPhone"
        : Has(ua, "iPad") ? "iPad"
        : Has(ua, "Windows") ? "Windows"
        : Has(ua, "Mac OS X") || Has(ua, "Macintosh") ? "Mac"
        : Has(ua, "CrOS") ? "ChromeOS"
        : Has(ua, "Linux") ? "Linux"
        : null;

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.Ordinal);
}
