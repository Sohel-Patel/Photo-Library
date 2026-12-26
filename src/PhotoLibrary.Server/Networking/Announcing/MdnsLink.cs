using System.Net;
using System.Net.Sockets;

namespace PhotoLibrary.Server.Networking.Announcing;

/// <summary>The connection to ONE home network: sends packets there and hands over what comes in. Tests use a pretend one.</summary>
public interface IMdnsLink : IAsyncDisposable
{
    /// <summary>True when it stopped listening because of an error. It must be opened again.</summary>
    bool IsBroken { get; }

    /// <param name="to">Null: to everybody on this network (the mDNS group).</param>
    Task SendAsync(byte[] packet, IPEndPoint? to, CancellationToken cancellationToken);
}

/// <summary>Opens an <see cref="IMdnsLink"/>. <c>onPacket</c> gets every packet that arrived on this network's adapter.</summary>
public interface IMdnsLinkFactory
{
    IMdnsLink Open(HomeNetwork network, Func<byte[], IPEndPoint, Task> onPacket);
}

internal sealed class MdnsLinkFactory : IMdnsLinkFactory
{
    public IMdnsLink Open(HomeNetwork network, Func<byte[], IPEndPoint, Task> onPacket) => new MdnsLink(network, onPacket);
}

/// <summary>
/// The real one: a UDP socket on port 5353, bound to the server's own address on this network and to this adapter only. The port is
/// shared with Windows itself and with other programs (Chrome, adb): that is normal for mDNS.
/// </summary>
internal sealed class MdnsLink : IMdnsLink
{
    /// <summary>A question for us is about 50 bytes. Bigger packets are thrown away by the socket.</summary>
    private const int MaxPacketBytes = 1500;

    private const int MaxErrorsInARow = 10;

    private readonly CancellationTokenSource _closed = new();
    private readonly Socket _socket;
    private readonly HomeNetwork _network;
    private readonly Func<byte[], IPEndPoint, Task> _onPacket;
    private readonly Task _listening;

    public MdnsLink(HomeNetwork network, Func<byte[], IPEndPoint, Task> onPacket)
    {
        _network = network;
        _onPacket = onPacket;
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _socket.ExclusiveAddressUse = false;
            _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true); // says on which adapter a packet arrived
            _socket.Bind(new IPEndPoint(network.Address, ServerAnnouncement.MdnsPort));
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.HostToNetworkOrder(network.AdapterIndex));
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255); // what the standard asks for; the group never leaves the network
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(ServerAnnouncement.Group, network.AdapterIndex));
        }
        catch
        {
            _socket.Dispose();
            throw;
        }

        _listening = Task.Run(ListenAsync);
    }

    public bool IsBroken { get; private set; }

    public async Task SendAsync(byte[] packet, IPEndPoint? to, CancellationToken cancellationToken) =>
        await _socket.SendToAsync(packet, SocketFlags.None, to ?? new IPEndPoint(ServerAnnouncement.Group, ServerAnnouncement.MdnsPort), cancellationToken);

    private async Task ListenAsync()
    {
        var buffer = new byte[MaxPacketBytes];
        var errors = 0;
        while (!_closed.IsCancellationRequested)
        {
            try
            {
                var received = await _socket.ReceiveMessageFromAsync(
                    buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _closed.Token);
                errors = 0;
                if (received.PacketInformation.Interface == _network.AdapterIndex)
                {
                    await _onPacket(buffer[..received.ReceivedBytes], (IPEndPoint)received.RemoteEndPoint);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // A packet that is too big, or an answer that nobody waited for ("connection reset"): go on. Many in a row: the network is gone.
                if (++errors >= MaxErrorsInARow)
                {
                    IsBroken = true;
                    return;
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _closed.CancelAsync();
        _socket.Dispose();
        await _listening;
        _closed.Dispose();
    }
}
