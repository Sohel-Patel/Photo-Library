using System.Net;
using System.Net.Sockets;

namespace PhotoLibrary.Contracts.Networking;

/// <summary>
/// The rule "which IP addresses are on the home network", in ONE place that the server and the apps both use
/// (the server decides which addresses go into a pairing QR code, the app decides where it may send plain http).
/// Pure code, no network access.
/// </summary>
public static class HomeAddressRules
{
    /// <summary>
    /// True for the addresses of a home network: 10.x, 172.16-31.x, 192.168.x, link-local (169.254.x, fe80::),
    /// this computer itself (127.x, ::1) and private IPv6 (fc00::/7).
    /// NOT home: 100.64.0.0/10. Internet providers use it for CGNAT, and the owner decided so (2026-12-07).
    /// </summary>
    public static bool IsHomeAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4(); // ::ffff:192.168.1.20 is the same address as 192.168.1.20
        }

        var bytes = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork =>
                bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254)
                || bytes[0] == 127,
            AddressFamily.InterNetworkV6 =>
                IPAddress.IsLoopback(address)
                || (bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80) // fe80::/10 link-local
                || (bytes[0] & 0xfe) == 0xfc, // fc00::/7 private
            _ => false,
        };
    }

    /// <summary>True for 127.x and ::1 (also when written as ::ffff:127.0.0.1): an address that only reaches the same computer.</summary>
    public static bool IsLoopbackAddress(IPAddress address) =>
        IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
}
