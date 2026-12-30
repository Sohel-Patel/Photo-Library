// FROZEN COPY of the reader in the apps 0.4.1 and 0.5.0 (tag v0.5.0; the same file in v0.4.1). Never change it: it says what those phones can read.
using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoLibrary.Server.Tests.Devices.ReaderOf050;

/// <summary>The result of reading what the person typed: a clean address, or a message that says what is wrong.</summary>
public sealed record ServerAddressResult(Uri? Address, string? Error)
{
    public bool IsValid => Address is not null;

    public static ServerAddressResult Ok(Uri address) => new(address, null);

    public static ServerAddressResult Refused(string message) => new(null, message);
}

/// <summary>
/// Turns what the person typed on the "Connect to your server" screen into a clean server address.
/// <list type="bullet">
/// <item>no scheme: <c>http://</c>; no port: <see cref="DefaultPort"/> for http (an https address keeps the normal https port);</item>
/// <item>a pasted link with a path (<c>http://192.168.1.20:5080/login</c>) is cut to the server part;</item>
/// <item>anything that is not a plain http or https address of a host (other schemes, a user name and password in
/// the address, port 0, spaces) is refused.</item>
/// </list>
/// </summary>
public static partial class ServerAddress
{
    /// <summary>
    /// The server's default port, used when the person types none. The app cannot read the server's config file, so
    /// it needs its own copy of the number: a test checks that it equals <c>Port</c> in the server's appsettings.json.
    /// </summary>
    public const int DefaultPort = 5080;

    public const string Example = "192.168.1.20:5080";

    public const string NotAnAddressMessage = "This is not a server address. Example: " + Example;

    public static ServerAddressResult Parse(string? typed)
    {
        var text = typed?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return ServerAddressResult.Refused(NotAnAddressMessage);
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.UserInfo.Length > 0
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || uri.Host.Length == 0)
        {
            return ServerAddressResult.Refused(NotAnAddressMessage);
        }

        // Uri.Port says 80 for "http://host" and for "http://host:80". Only the text tells which one the person typed.
        var typedPort = TypedPort(text);
        int? port = typedPort ?? (uri.Scheme == Uri.UriSchemeHttp ? DefaultPort : null);
        if (port is 0)
        {
            return ServerAddressResult.Refused(NotAnAddressMessage);
        }

        var portText = port is { } p ? ":" + p.ToString(CultureInfo.InvariantCulture) : "";
        return ServerAddressResult.Ok(new Uri($"{uri.Scheme}://{uri.Host}{portText}/", UriKind.Absolute));
    }

    /// <summary>The port in the text after "scheme://" (up to the first / ? or #), or null if there is none.</summary>
    private static int? TypedPort(string text)
    {
        var authority = text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var end = authority.IndexOfAny(['/', '?', '#']);
        if (end >= 0)
        {
            authority = authority[..end];
        }

        var match = PortAtEnd().Match(authority);
        return match.Success && int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            ? port
            : null;
    }

    [GeneratedRegex(@":(\d+)$")]
    private static partial Regex PortAtEnd();
}
