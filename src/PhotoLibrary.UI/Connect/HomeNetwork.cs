using System.Net;
using System.Net.Sockets;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// Finds the IP addresses of a host name. Tests give a made-up one; the phone app gives the real DNS lookup (it lives in
/// the Mobile project: <c>Dns</c> is not available in a browser, and this project is also built for the web app).
/// </summary>
public interface IHostResolver
{
    /// <summary>The addresses of the name. An empty list when the name is not known.</summary>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken);
}

/// <summary>What the home-network rule says about an address.</summary>
public enum HomeNetworkAnswer
{
    /// <summary>https (to any address), or http to the home network.</summary>
    Allowed,

    /// <summary>Plain http to an address that is not on the home network.</summary>
    NotHomeNetwork,

    /// <summary>Plain http to a name that points nowhere (so nothing can be said about it).</summary>
    CannotFindName,
}

/// <summary>
/// The rule "plain http only on the home network". Android only knows "plain http: yes or no" for the whole app, so this is
/// our own rule on top of it (see docs/tasks/3.2-connect-and-login.md, point 3):
/// <list type="bullet">
/// <item><c>https</c> is allowed to any address;</item>
/// <item><c>http</c> only to the home network: 10.x, 172.16-31.x, 192.168.x, link-local (169.254.x, fe80::), this phone itself
/// (127.x, ::1) and private IPv6 (fc00::/7);</item>
/// <item><c>http</c> to a NAME only if every address the name points to is on the home network;</item>
/// <item>NOT home: 100.64.0.0/10. Internet providers use it for CGNAT, and the owner decided so (2026-12-07).</item>
/// </list>
/// A name can change its answer between this check and the real request. That is fine here: the rule stops mistakes
/// (typing an internet address), it is not a defence against someone who controls the home network's name lookup.
/// </summary>
public sealed class HomeNetwork(IHostResolver resolver)
{
    public const string PlainHttpMessage =
        "Plain http only works on your home network. For an address on the internet, use https://.";

    public async Task<HomeNetworkAnswer> CheckAsync(Uri address, CancellationToken cancellationToken)
    {
        if (address.Scheme == Uri.UriSchemeHttps)
        {
            return HomeNetworkAnswer.Allowed;
        }

        // A number address needs no lookup.
        if (address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 && IPAddress.TryParse(address.DnsSafeHost, out var literal))
        {
            return IsHomeAddress(literal) ? HomeNetworkAnswer.Allowed : HomeNetworkAnswer.NotHomeNetwork;
        }

        var addresses = await resolver.ResolveAsync(address.DnsSafeHost, cancellationToken);
        if (addresses.Count == 0)
        {
            return HomeNetworkAnswer.CannotFindName;
        }

        // One address outside the home network is enough to refuse: the request could go there.
        return addresses.All(IsHomeAddress) ? HomeNetworkAnswer.Allowed : HomeNetworkAnswer.NotHomeNetwork;
    }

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
}
