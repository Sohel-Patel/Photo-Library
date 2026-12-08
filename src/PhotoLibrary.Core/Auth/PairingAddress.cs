namespace PhotoLibrary.Core.Auth;

/// <summary>
/// The form of an address in a pairing QR code: "http://host:port" or "https://host", nothing more (no user name, path,
/// query or fragment). Pure text work; the rules about WHICH addresses are allowed are in the server's picker.
/// </summary>
public static class PairingAddress
{
    /// <summary>
    /// Cleans the address ("HTTP://Host:5080/" becomes "http://host:5080") or says it is not a plain server address.
    /// A default port (80 for http, 443 for https) is left out.
    /// </summary>
    public static bool TryNormalize(string? text, out string address)
    {
        address = "";
        if (string.IsNullOrWhiteSpace(text)
            || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || uri.UserInfo.Length > 0
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0
            || uri.AbsolutePath != "/")
        {
            return false;
        }

        address = uri.GetLeftPart(UriPartial.Authority);
        return true;
    }
}
