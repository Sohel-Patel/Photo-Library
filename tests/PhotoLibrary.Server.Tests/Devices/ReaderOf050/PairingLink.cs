// FROZEN COPY of the reader in the apps 0.4.1 and 0.5.0 (tag v0.5.0; the same file in v0.4.1). Never change it: it says what those phones can read.
using System.Text.RegularExpressions;

namespace PhotoLibrary.Server.Tests.Devices.ReaderOf050;

/// <summary>The words of the pairing flow, in simple words.</summary>
public static class PairingTexts
{
    public const string NotAPairingCode = "This is not a PhotoLibrary pairing code.";

    public const string OtherServer = "This QR code belongs to another server.";

    /// <summary>The server said 429. Calm: the code is probably fine, the app only tried too often.</summary>
    public const string TooManyTries = "Too many tries. Wait a minute, then scan the code again.";

    public const string CodeNotValid = "This code is not valid.";

    /// <summary>Asked when the phone is already logged in to the server of the QR code.</summary>
    public const string SameServerQuestion = "You are already logged in on this phone. Log in with this code instead?";
}

/// <summary>The result of reading the text of a QR code: a link, or the message for the person.</summary>
public sealed record PairingLinkResult(PairingLink? Link, string? Error)
{
    public bool IsValid => Link is not null;
}

/// <summary>
/// What a pairing QR code says: the server's addresses, its id and the one-time code. The code is a secret, so this class never
/// prints it (a record would print every member in <c>ToString</c>, in a log or in a test report).
/// <see cref="Parse"/> reads the text made by the server (<c>PairingLinkBuilder</c>). It is strict, because the text comes from a
/// camera and anybody can print any QR code:
/// <c>http(s)://host[:port]/pair#v=1&amp;id=&lt;32 hex&gt;&amp;code=&lt;22 characters&gt;[&amp;also=&lt;full address&gt;]...</c>
/// <list type="bullet">
/// <item>at most 512 characters, only plain visible ASCII (no spaces, no line breaks, no letters outside ASCII);</item>
/// <item>http or https, no user name or password, the path is exactly <c>/pair</c>, no <c>?query</c>;</item>
/// <item><c>v=1</c>, a server id of 32 hex digits, a code of 22 letters, digits, <c>-</c> or <c>_</c>;</item>
/// <item>at most 3 <c>also=</c> addresses, each a full address (<c>scheme://host[:port]</c>, nothing after it), percent-encoded;</item>
/// <item>nothing else: another key or the same key twice is refused.</item>
/// </list>
/// Parse only reads. Whether an address may be used (the home-network rule) and whether the server really is the one with this
/// id are decided by PhonePairing, before the code goes anywhere.
/// </summary>
public sealed partial class PairingLink
{
    public const int MaxLength = 512;

    /// <summary>The address of the link itself and up to three <c>also=</c>.</summary>
    public const int MaxAddresses = 4;

    private PairingLink(IReadOnlyList<Uri> addresses, Guid serverId, string code)
    {
        Addresses = addresses;
        ServerId = serverId;
        Code = code;
    }

    /// <summary>The addresses to try, in order, without repeats. At least one, at most <see cref="MaxAddresses"/>.</summary>
    public IReadOnlyList<Uri> Addresses { get; }

    /// <summary>The server the code belongs to. The app sends the code only to a server that says it has this id.</summary>
    public Guid ServerId { get; }

    /// <summary>The secret one-time code. Lives in memory only.</summary>
    public string Code { get; }

    public override string ToString() => $"PairingLink({Addresses.Count} address(es), server {ServerId:N}, code hidden)";

    public static PairingLinkResult Parse(string? text) =>
        ParseCore(text, "/pair") is { } link ? new PairingLinkResult(link, null) : Refused();

    /// <summary>
    /// The strict reader behind <see cref="Parse"/> and InviteLink.Parse (task 4.6g): a pairing code and an invite have
    /// the same form and differ only in the path (<c>/pair</c> or <c>/invite</c>). Null when the text is not exactly such a link.
    /// </summary>
    internal static PairingLink? ParseCore(string? text, string path)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxLength || !VisibleAscii().IsMatch(trimmed))
        {
            return null;
        }

        var hash = trimmed.IndexOf('#');
        if (hash < 0)
        {
            return null;
        }

        var first = AddressOfLink(trimmed[..hash], path);
        if (first is null)
        {
            return null;
        }

        string? version = null, id = null, code = null;
        var also = new List<string>();
        foreach (var part in trimmed[(hash + 1)..].Split('&'))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0 || equals == part.Length - 1)
            {
                return null;
            }

            var key = part[..equals];
            var value = part[(equals + 1)..];
            switch (key)
            {
                case "v" when version is null:
                    version = value;
                    break;
                case "id" when id is null:
                    id = value;
                    break;
                case "code" when code is null:
                    code = value;
                    break;
                case "also":
                    also.Add(value);
                    break;
                default:
                    return null; // an unknown key, or a known key twice
            }
        }

        if (version != "1"
            || id is not { Length: 32 }
            || !Guid.TryParseExact(id, "N", out var serverId)
            || code is null
            || !CodeShape().IsMatch(code)
            || also.Count > MaxAddresses - 1)
        {
            return null;
        }

        var addresses = new List<Uri> { first };
        foreach (var raw in also)
        {
            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(raw);
            }
            catch (UriFormatException)
            {
                return null;
            }

            var address = FullAddress(decoded);
            if (address is null)
            {
                return null;
            }

            if (!addresses.Contains(address))
            {
                addresses.Add(address);
            }
        }

        return new PairingLink(addresses, serverId, code);
    }

    private static PairingLinkResult Refused() => new(null, PairingTexts.NotAPairingCode);

    /// <summary>The part before the <c>#</c>: <c>scheme://authority</c> + the path, nothing more. Returns its server address.</summary>
    private static Uri? AddressOfLink(string beforeHash, string path) =>
        beforeHash.EndsWith(path, StringComparison.Ordinal) ? FullAddress(beforeHash[..^path.Length]) : null;

    /// <summary>
    /// <c>scheme://host[:port]</c> and nothing after it (no path, query, fragment or user name). The clean address is made by
    /// <see cref="ServerAddress"/>, the same code that reads a typed address, so both give the same address for the same server.
    /// </summary>
    private static Uri? FullAddress(string text)
    {
        var schemeLength = text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7
            : text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8
            : 0;
        if (schemeLength == 0 || !VisibleAscii().IsMatch(text))
        {
            return null;
        }

        var authority = text[schemeLength..];
        if (authority.Length == 0 || authority.IndexOfAny(['/', '?', '#', '@', '\\']) >= 0)
        {
            return null;
        }

        return ServerAddress.Parse(text).Address;
    }

    [GeneratedRegex(@"^[\x21-\x7E]+$")]
    private static partial Regex VisibleAscii();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{22}$")]
    private static partial Regex CodeShape();
}
