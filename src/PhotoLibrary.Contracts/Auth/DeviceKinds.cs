namespace PhotoLibrary.Contracts.Auth;

/// <summary>
/// Tells a browser login from a phone-app login by the device name. The web app names every login "Web: Chrome on Windows"
/// (or "Web browser" when the browser says nothing); the phone app uses the phone's own name. The Users page counts only phones (gate 4.6j).
/// </summary>
public static class DeviceKinds
{
    /// <summary>How the web app starts the name of its browser logins.</summary>
    public const string WebPrefix = "Web:";

    /// <summary>The name the web app uses when the browser's user agent says nothing.</summary>
    public const string WebUnknown = "Web browser";

    /// <summary>True when the device name is one the web app gave to a browser login.</summary>
    public static bool IsBrowser(string? deviceName) =>
        deviceName is not null && (deviceName.StartsWith(WebPrefix, StringComparison.Ordinal) || deviceName == WebUnknown);
}
