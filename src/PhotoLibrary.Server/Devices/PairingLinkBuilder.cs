namespace PhotoLibrary.Server.Devices;

/// <summary>
/// Builds the text of the pairing QR code. A normal web link, so a phone's camera app does something sensible with it:
/// <c>http://192.168.1.20:5080/pair#v=1&amp;id=&lt;ServerId, 32 hex&gt;&amp;code=&lt;22 characters&gt;&amp;also=&lt;address&gt;</c>.
/// The secret is after the "#": a browser never sends that part to a server. It holds the server's address(es), the server id,
/// a version number and the one-time code. NEVER a password, a token or a user name.
/// </summary>
public static class PairingLinkBuilder
{
    public const int Version = 1;

    /// <summary>What the phone app reads at most (<c>PairingLink.MaxLength</c>).</summary>
    public const int MaxLength = 512;

    /// <summary>The most extra addresses (<c>also=</c>) after the first one.</summary>
    public const int MaxAlso = 3;

    /// <param name="addresses">At least one, from <see cref="PairingAddressPicker"/>. The first is the link's own address.</param>
    /// <param name="path">The page the link opens: "pair" for a pairing code, "invite" for an invite (task 4.6b). Same format otherwise.</param>
    /// <param name="keyAddress">The server's key as a made-up address (<see cref="PhotoLibrary.Contracts.Server.ServerKeyInLink"/>), or null without HTTPS.
    /// It is the last one, so an app that does not know it tries every real address first. It takes the place of one address.</param>
    public static string Build(IReadOnlyList<string> addresses, Guid serverId, string code, string path = "pair", string? keyAddress = null)
    {
        // The phone reads at most 512 characters. Long names: rather one address less than no key.
        for (var count = Math.Min(addresses.Count, MaxAlso + 1 - (keyAddress is null ? 0 : 1)); ; count--)
        {
            var link = $"{addresses[0]}/{path}#v={Version}&id={serverId:N}&code={code}"
                // Each extra address is written in full (with http / https: they can differ), and percent-encoded.
                + string.Concat(addresses.Take(count).Skip(1).Append(keyAddress).OfType<string>().Select(other => "&also=" + Uri.EscapeDataString(other)));
            if (link.Length <= MaxLength || count <= 1)
            {
                return link;
            }
        }
    }
}
