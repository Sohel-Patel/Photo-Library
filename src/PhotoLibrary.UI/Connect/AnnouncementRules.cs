using System.Net;
using System.Net.Sockets;
using System.Text;
using PhotoLibrary.Contracts.Networking;

namespace PhotoLibrary.UI.Connect;

/// <summary>Why the app did not use an announcement. Only these words and numbers go into the log, never what the announcement said.</summary>
public enum Refusal
{
    None,
    Broken,
    OtherServer,
    WrongNetwork,
    TooMany,
    NoProof,
    WrongProof,
    NotReady,

    /// <summary>The phone uses this server only encrypted, and the announcement names no encrypted port.</summary>
    NotEncrypted,
}

/// <summary>
/// The rules for an announcement before anything is sent to its address (task 4.9d): the size limits, "is it our server's id?", and "is the address
/// on this Wi-Fi?". Pure code, no network.
/// </summary>
public static class AnnouncementRules
{
    public const string NamePrefix = "PhotoLibrary-";
    public const string IdKey = "id";
    public const string TlsKey = "tls";
    public const int MaxNameBytes = 63;
    public const int MaxTextEntries = 4;
    public const int MaxTextBytes = 256;
    public const int MaxAddresses = 8;
    private const int IdLength = 32;

    /// <summary>True when the name can be a PhotoLibrary server's: right start, not too long, plain characters only.</summary>
    public static bool IsPlausibleName(string? name) =>
        name is not null
        && name.Length <= MaxNameBytes
        && name.StartsWith(NamePrefix, StringComparison.Ordinal)
        && name.All(c => c is >= ' ' and <= '~');

    /// <summary>The addresses that may get the proof question, or the reason why there are none.</summary>
    public static (Refusal Refusal, IReadOnlyList<IPEndPoint> EndPoints) Judge(AnnouncementDetails? details, Guid serverId, WifiNetwork wifi)
    {
        if (details is null
            || details.Port is < 1 or > IPEndPoint.MaxPort
            || details.Addresses.Count is 0 or > MaxAddresses
            || ReadId(details.Text) is not { } id)
        {
            return (Refusal.Broken, []);
        }

        if (id != serverId)
        {
            return (Refusal.OtherServer, []);
        }

        var usable = details.Addresses
            .Select(address => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
            .Where(address => IsOnThisWifi(address, wifi))
            .Distinct()
            .Select(address => new IPEndPoint(address, details.Port))
            .ToList();
        return usable.Count == 0 ? (Refusal.WrongNetwork, []) : (Refusal.None, usable);
    }

    /// <summary>
    /// True for a private or link-local IPv4 address of ANOTHER device inside the phone's current Wi-Fi network. So never loopback, never a public
    /// address, never another home network, and 169.254.x only when the Wi-Fi itself uses that network.
    /// </summary>
    public static bool IsOnThisWifi(IPAddress address, WifiNetwork wifi)
    {
        // A prefix shorter than 8 bits is no home network (0 would mean "every address in the world").
        if (address.AddressFamily != AddressFamily.InterNetwork
            || wifi.Address.AddressFamily != AddressFamily.InterNetwork
            || wifi.PrefixLength is < 8 or > 30
            || HomeAddressRules.IsLoopbackAddress(address)
            || !HomeAddressRules.IsHomeAddress(address)
            || address.Equals(wifi.Address))
        {
            return false;
        }

        var mask = uint.MaxValue << (32 - wifi.PrefixLength);
        var candidate = ToNumber(address);
        var hostPart = candidate & ~mask;
        return (candidate & mask) == (ToNumber(wifi.Address) & mask)
            && hostPart != 0 // the network itself
            && hostPart != ~mask; // "everybody on the network"
    }

    /// <summary>The encrypted port of an announcement that passed <see cref="Judge"/> (task 5.4d), or null when it names none, or no real port.</summary>
    public static int? ReadTlsPort(AnnouncementDetails details) =>
        details.Text.Where(entry => entry.Key == TlsKey).ToList() is [{ Value: { Length: > 0 and <= 5 } value }]
        && value.All(b => char.IsAsciiDigit((char)b))
        && int.Parse(Encoding.ASCII.GetString(value), System.Globalization.CultureInfo.InvariantCulture) is > 0 and <= IPEndPoint.MaxPort and var port
            ? port
            : null;

    private static Guid? ReadId(IReadOnlyList<KeyValuePair<string, byte[]?>> text)
    {
        if (text.Count is 0 or > MaxTextEntries
            || text.Sum(entry => (long)Encoding.UTF8.GetByteCount(entry.Key) + 1 + (entry.Value?.Length ?? 0)) > MaxTextBytes)
        {
            return null;
        }

        var ids = text.Where(entry => entry.Key == IdKey).ToList();
        return ids is [{ Value: { Length: IdLength } value }]
            && value.All(b => char.IsAsciiHexDigit((char)b))
            && Guid.TryParseExact(Encoding.ASCII.GetString(value), "N", out var id)
                ? id
                : null;
    }

    private static uint ToNumber(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }
}
