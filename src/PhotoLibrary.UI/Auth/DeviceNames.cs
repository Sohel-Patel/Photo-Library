namespace PhotoLibrary.UI.Auth;

/// <summary>
/// A name for this browser in the person's device list, made from the browser's user agent text,
/// for example "Web: Chrome on Windows". The server needs a device name at every login.
/// </summary>
public static class DeviceNames
{
    public const string Unknown = PhotoLibrary.Contracts.Auth.DeviceKinds.WebUnknown;

    /// <summary>What the phone app calls itself when the phone has no name and no model.</summary>
    public const string UnknownPhone = "Android phone";

    /// <summary>The longest device name the server takes (<c>LoginRequest.DeviceName</c>).</summary>
    public const int MaxLength = 100;

    /// <summary>
    /// The phone's own name from Android settings, for example "Galaxy S21 FE" (the owner decided: no "Android:" in front).
    /// An empty name falls back to the model, and then to <see cref="UnknownPhone"/>. Cut to <see cref="MaxLength"/>.
    /// </summary>
    public static string FromPhone(string? deviceName, string? model)
    {
        var name = Clean(deviceName);
        if (name.Length == 0)
        {
            name = Clean(model);
        }

        if (name.Length == 0)
        {
            return UnknownPhone;
        }

        return name.Length <= MaxLength ? name : name[..MaxLength].TrimEnd();
    }

    // Spaces at the ends and line breaks or other control characters would show up in the person's device list.
    private static string Clean(string? text) =>
        text is null ? "" : new string([.. text.Where(c => !char.IsControl(c))]).Trim();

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
