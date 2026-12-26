using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PhotoLibrary.Contracts.Networking;

namespace PhotoLibrary.Server.Networking.Announcing;

/// <summary>What Windows calls a network ("Private network" / "Public network" in the Settings app).</summary>
public enum NetworkCategory
{
    /// <summary>Not known: Windows did not say, or this is not Windows.</summary>
    Unknown,
    Public,
    Private,
    Domain,
}

/// <summary>What we need to know about one network adapter to decide whether the server may announce itself there.</summary>
public sealed record AdapterFacts(
    int Index, bool IsUp, bool IsLoopbackOrTunnel, bool HasIPv4Gateway, NetworkCategory Category, IReadOnlyList<(IPAddress Address, int PrefixLength)> Addresses);

/// <summary>One home network where the server announces itself: the adapter and the server's own IPv4 address on it.</summary>
public sealed record HomeNetwork(int AdapterIndex, IPAddress Address, int PrefixLength)
{
    /// <summary>True when the address is in the same subnet: a neighbour on this home network, not somebody from outside.</summary>
    public bool Contains(IPAddress other)
    {
        if (other.IsIPv4MappedToIPv6)
        {
            other = other.MapToIPv4();
        }

        return other.AddressFamily == AddressFamily.InterNetwork && new IPNetwork(BaseAddress(), PrefixLength).Contains(other);
    }

    private IPAddress BaseAddress()
    {
        var bytes = Address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var bits = Math.Clamp(PrefixLength - (i * 8), 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - bits));
        }

        return new IPAddress(bytes);
    }
}

/// <summary>Finds the networks where the server may announce itself (task 4.9c, rule S4): PRIVATE ones only.</summary>
public static class HomeNetworks
{
    /// <summary>
    /// Only adapters that are up, have a router, and are called Private. "Not known" counts as no. One entry per adapter: its first
    /// IPv4 address of a home network (never a public or a 169.254 address).
    /// </summary>
    public static IReadOnlyList<HomeNetwork> Choose(IEnumerable<AdapterFacts> adapters) =>
        adapters
            .Where(adapter => adapter.IsUp && !adapter.IsLoopbackOrTunnel && adapter.HasIPv4Gateway && adapter.Category == NetworkCategory.Private)
            .Select(adapter => adapter.Addresses
                .Where(entry => IsHomeIPv4(entry.Address) && entry.PrefixLength is >= 8 and <= 30)
                .Select(entry => new HomeNetwork(adapter.Index, entry.Address, entry.PrefixLength))
                .FirstOrDefault())
            .OfType<HomeNetwork>()
            .ToList();

    /// <summary>Reads the real networks of this computer.</summary>
    public static IReadOnlyList<HomeNetwork> Read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return []; // nothing here says which network is a private one, so the server does not announce itself
        }

        var categories = WindowsNetworkCategories.Read();
        var facts = new List<AdapterFacts>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                var properties = adapter.GetIPProperties();
                facts.Add(new AdapterFacts(
                    properties.GetIPv4Properties().Index,
                    IsUp: adapter.OperationalStatus == OperationalStatus.Up,
                    IsLoopbackOrTunnel: adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel,
                    HasIPv4Gateway: properties.GatewayAddresses.Any(gateway =>
                        gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)),
                    Category: Guid.TryParse(adapter.Id, out var id) ? categories.GetValueOrDefault(id) : NetworkCategory.Unknown,
                    Addresses: [.. properties.UnicastAddresses.Select(unicast => (unicast.Address, unicast.PrefixLength))]));
            }
            catch (NetworkInformationException)
            {
                // This adapter has no IPv4 or cannot be read now: skip it.
            }
        }

        return Choose(facts);
    }

    private static bool IsHomeIPv4(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork
        && HomeAddressRules.IsHomeAddress(address)
        && !HomeAddressRules.IsLoopbackAddress(address)
        && address.GetAddressBytes() is not [169, 254, ..];
}
