using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Makaretu.Dns;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// Announces a FAKE server on the real home network (check 4.9 Part B), like a stranger on the Wi-Fi could: the right service type, any server id it
/// likes, and an address and port. It says so every second until it is closed, and then says goodbye, so no phone remembers it.
/// </summary>
public sealed class PretendAnnouncer : IAsyncDisposable
{
    private static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);

    private readonly CancellationTokenSource _closed = new();
    private readonly Socket _socket;
    private readonly Task _loop;
    private readonly byte[] _goodbye;

    /// <param name="ownAddress">This PC's address on the home network: the packets go out there.</param>
    public PretendAnnouncer(IPAddress ownAddress, string name, Guid serverId, int port, int? tlsPort = null)
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = false };
        _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _socket.Bind(new IPEndPoint(ownAddress, Group.Port)); // mDNS programs believe only packets that come from port 5353
        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.HostToNetworkOrder(IndexOf(ownAddress)));
        _goodbye = Build(name, serverId, ownAddress, port, TimeSpan.Zero, tlsPort);
        _loop = SayEverySecondAsync(Build(name, serverId, ownAddress, port, TimeSpan.FromSeconds(20), tlsPort));
    }

    /// <param name="tlsPort">The announced encrypted port, or none.</param>
    public static byte[] Build(string name, Guid serverId, IPAddress address, int port, TimeSpan lifetime, int? tlsPort = null)
    {
        var instance = $"{name}.{MdnsListener.ServiceType}";
        var host = $"{name.ToLowerInvariant()}.local";
        var single = (DnsClass)((ushort)DnsClass.IN | 0x8000); // "this replaces what you knew"
        var message = new Message { QR = true, AA = true };
        message.Answers.Add(new PTRRecord { Name = MdnsListener.ServiceType, DomainName = instance, TTL = lifetime });
        message.Answers.Add(new SRVRecord { Name = instance, Class = single, Port = (ushort)port, Target = host, TTL = lifetime });
        message.Answers.Add(new TXTRecord { Name = instance, Class = single, Strings = tlsPort is { } tls ? [$"id={serverId:N}", $"tls={tls}"] : [$"id={serverId:N}"], TTL = lifetime });
        message.Answers.Add(new ARecord { Name = host, Class = single, Address = address, TTL = lifetime });
        return message.ToByteArray();
    }

    private static int IndexOf(IPAddress ownAddress) =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Select(adapter => adapter.GetIPProperties())
            .First(properties => properties.UnicastAddresses.Any(unicast => unicast.Address.Equals(ownAddress)))
            .GetIPv4Properties().Index;

    private async Task SayEverySecondAsync(byte[] hello)
    {
        try
        {
            while (true)
            {
                await _socket.SendToAsync(hello, SocketFlags.None, Group, _closed.Token);
                await Task.Delay(TimeSpan.FromSeconds(1), _closed.Token);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException)
        {
            // Closed, or the network went away.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _closed.CancelAsync();
        await _loop;
        try
        {
            await _socket.SendToAsync(_goodbye, SocketFlags.None, Group);
            await Task.Delay(100);
            await _socket.SendToAsync(_goodbye, SocketFlags.None, Group); // twice: Wi-Fi may lose a packet
        }
        catch (SocketException)
        {
            // It runs out by itself after 20 s.
        }

        _socket.Dispose();
        _closed.Dispose();
    }
}
