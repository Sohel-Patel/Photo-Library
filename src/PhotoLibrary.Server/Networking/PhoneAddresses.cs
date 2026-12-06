using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PhotoLibrary.Server.Networking;

/// <summary>One network adapter of this computer, as far as we need to know it.</summary>
/// <param name="IsLoopbackOrTunnel">The "adapter" that only talks to this computer (127.0.0.1), or a VPN-like tunnel.</param>
/// <param name="HasIPv4Gateway">
/// The adapter has a router (default gateway). Real home networks have one; virtual adapters
/// (Hyper-V, WSL, VirtualBox) usually do not, and a phone cannot reach them.
/// </param>
public sealed record NetworkAdapterInfo(string Name, bool IsUp, bool IsLoopbackOrTunnel, bool HasIPv4Gateway, IReadOnlyList<IPAddress> Addresses);

/// <summary>Finds the addresses a phone on the same home network can use to open the server, for the startup log.</summary>
public static class PhoneAddresses
{
    /// <summary>The web addresses to open on the phone, for example "http://192.168.1.20:5080". Empty if no home network was found.</summary>
    public static IReadOnlyList<string> Find(IEnumerable<NetworkAdapterInfo> adapters, int port) =>
        adapters
            .Where(adapter => adapter.IsUp && !adapter.IsLoopbackOrTunnel && adapter.HasIPv4Gateway)
            .SelectMany(adapter => adapter.Addresses)
            .Where(IsUsableByPhone)
            .Select(address => address.ToString())
            .Distinct()
            .Select(address => $"http://{address}:{port}")
            .ToList();

    /// <summary>The lines for the startup log: where to open the server, or why there is no address.</summary>
    public static IReadOnlyList<string> DescribeForLog(IEnumerable<NetworkAdapterInfo> adapters, int port, bool listenOnNetwork)
    {
        if (!listenOnNetwork)
        {
            return [$"ListenOnNetwork is false: the server can only be opened on this computer (http://localhost:{port})"];
        }

        var addresses = Find(adapters, port);
        return addresses.Count == 0
            ? [$"No home network found: the server can only be opened on this computer for now (http://localhost:{port})"]
            : [.. addresses.Select(address => $"Open {address} on your phone (same Wi-Fi as this computer)")];
    }

    /// <summary>Reads the real adapters of this computer. An adapter that cannot be read is left out.</summary>
    public static IReadOnlyList<NetworkAdapterInfo> ReadAdapters()
    {
        var result = new List<NetworkAdapterInfo>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    var properties = adapter.GetIPProperties();
                    result.Add(new NetworkAdapterInfo(
                        adapter.Name,
                        IsUp: adapter.OperationalStatus == OperationalStatus.Up,
                        IsLoopbackOrTunnel: adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel,
                        HasIPv4Gateway: properties.GatewayAddresses.Any(gateway =>
                            gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)),
                        Addresses: [.. properties.UnicastAddresses.Select(unicast => unicast.Address)]));
                }
                catch (NetworkInformationException)
                {
                    // This adapter cannot be read now: skip it.
                }
            }
        }
        catch (NetworkInformationException)
        {
            // No adapter list at all: the log then says that no home network was found.
        }

        return result;
    }

    /// <summary>IPv4 only (short enough to type on a phone), and not 127.x or 169.254.x (no real network behind it).</summary>
    private static bool IsUsableByPhone(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return !(bytes[0] == 169 && bytes[1] == 254);
    }
}
