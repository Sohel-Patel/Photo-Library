using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PhotoLibrary.Contracts.Server;

/// <summary>The server's key in a QR code: the fingerprint of the public key, and the port for encrypted connections.</summary>
public sealed record KeyInLink(string Fingerprint, int Port);

/// <summary>
/// Puts the fingerprint of the server's key into a pairing or invite QR code (task 5.4e, question H4), in a form that the apps 0.4.1 and 0.5.0 read
/// without knowing it: as one more <c>also=</c> address,
/// <c>https://k-&lt;52 letters and digits&gt;.photolibrary.invalid:5443</c>. No computer can ever have this name (".invalid" is reserved for that), so an old
/// app that tries it finds nobody. A new app takes it out of the addresses and lets only a server with this key have the code.
/// </summary>
public static class ServerKeyInLink
{
    private const string HostEnd = ".photolibrary.invalid";
    private const string HostStart = "k-";
    private const string Letters = "abcdefghijklmnopqrstuvwxyz234567"; // base32: fits a name on the network, where big and small letters are the same

    /// <summary>SHA-256 of the public key (SubjectPublicKeyInfo), as 52 letters and digits.</summary>
    public static string Fingerprint(ReadOnlySpan<byte> publicKey)
    {
        var text = new StringBuilder(52);
        int bits = 0, count = 0;
        foreach (var b in SHA256.HashData(publicKey))
        {
            bits = (bits << 8) | b;
            count += 8;
            while (count >= 5)
            {
                count -= 5;
                text.Append(Letters[(bits >> count) & 31]);
            }

            bits &= (1 << count) - 1;
        }

        return text.Append(Letters[(bits << (5 - count)) & 31]).ToString(); // 256 bits = 51 x 5 + 1
    }

    public static string BuildAddress(ReadOnlySpan<byte> publicKey, int port) =>
        string.Create(CultureInfo.InvariantCulture, $"https://{HostStart}{Fingerprint(publicKey)}{HostEnd}:{port}");

    /// <summary>Is this one of these made-up names (also a damaged one)? Such an address must never be asked.</summary>
    public static bool IsKeyAddress(Uri address) => address.Host.EndsWith(HostEnd, StringComparison.OrdinalIgnoreCase);

    /// <summary>The key in the address, or null when it is not exactly in the form of <see cref="BuildAddress"/>.</summary>
    public static KeyInLink? Read(Uri address)
    {
        var host = address.Host.ToLowerInvariant();
        if (address.Scheme != Uri.UriSchemeHttps
            || address.Port is <= 0 or > 65535
            || !host.StartsWith(HostStart, StringComparison.Ordinal)
            || !host.EndsWith(HostEnd, StringComparison.Ordinal))
        {
            return null;
        }

        var fingerprint = host[HostStart.Length..^HostEnd.Length];
        return fingerprint.Length == 52 && fingerprint.All(letter => Letters.Contains(letter)) && fingerprint[^1] is 'a' or 'q' // the last one holds 1 bit
            ? new KeyInLink(fingerprint, address.Port)
            : null;
    }
}
