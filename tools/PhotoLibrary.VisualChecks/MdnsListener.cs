using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Makaretu.Dns;

namespace PhotoLibrary.VisualChecks;

/// <summary>One PhotoLibrary announcement that was heard. <paramref name="At"/>: when, in UTC.</summary>
public sealed record HeardAnnouncement(DateTime At, IPEndPoint From, byte[] Bytes, Message Message)
{
    /// <summary>All records have a lifetime of 0: "forget me".</summary>
    public bool IsGoodbye => Message.Answers.Count > 0 && Message.Answers.All(record => record.TTL == TimeSpan.Zero);
}

/// <summary>
/// Plays the phone on this PC (check 4.9 and check 4.1 Part B): listens to mDNS (UDP 5353) and asks "which PhotoLibrary servers are here?".
/// It keeps only answers about PhotoLibrary that THIS PC sent, so another server at home does not disturb the check.
/// </summary>
public sealed class MdnsListener : IAsyncDisposable
{
    public const string ServiceType = "_photolibrary._tcp.local";

    private static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);

    private readonly CancellationTokenSource _closed = new();
    private readonly List<HeardAnnouncement> _heard = [];
    private readonly HashSet<string> _neighbours = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<(IPAddress Address, int Index)> _own;
    private readonly Socket _socket;
    private readonly Task _listening;

    public MdnsListener()
    {
        _own = OwnAddresses();
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = false };
        _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); // Windows and Chrome use the port too
        _socket.Bind(new IPEndPoint(IPAddress.Any, Group.Port));
        foreach (var index in _own.Select(own => own.Index).Distinct())
        {
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group.Address, index));
        }

        _listening = Task.Run(ListenAsync);
    }

    /// <summary>This PC's IPv4 addresses on networks with a router.</summary>
    public IReadOnlyList<IPAddress> OwnIPv4 => [.. _own.Select(own => own.Address)];

    /// <summary>Everything heard since a moment.</summary>
    public IReadOnlyList<HeardAnnouncement> HeardSince(DateTime since)
    {
        lock (_heard)
        {
            return [.. _heard.Where(heard => heard.At >= since && !IsOnlyAbout(heard.Message, _neighbours))];
        }
    }

    /// <summary>
    /// Other PhotoLibrary servers may run on this PC (the installed one, a dev server) and announce themselves too. Call this BEFORE the check
    /// starts its own server: whoever answers now is left out from then on. Only those: a server started later is always heard.
    /// </summary>
    public async Task<int> LeaveOutWhoIsAlreadyThereAsync(CancellationToken cancellationToken)
    {
        var since = DateTime.UtcNow;
        for (var i = 0; i < 2; i++)
        {
            await AskAsync(cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }

        lock (_heard)
        {
            _neighbours.UnionWith(_heard.Where(heard => heard.At >= since).SelectMany(heard => ServerIdsIn(heard.Message)));
            return _neighbours.Count;
        }
    }

    /// <summary>The short server ids in the names of a packet ("PhotoLibrary-1a2b3c4d", "photolibrary-1a2b3c4d.local").</summary>
    public static IReadOnlyList<string> ServerIdsIn(Message message) =>
        [.. message.Answers.Concat(message.AdditionalRecords)
            .SelectMany(record => new[] { record.Name.ToString(), (record as PTRRecord)?.DomainName.ToString(), (record as SRVRecord)?.Target.ToString() })
            .SelectMany(name => System.Text.RegularExpressions.Regex.Matches(name ?? "", "photolibrary-([0-9a-f]{8})(?![0-9a-f])", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Select(match => match.Groups[1].Value.ToLowerInvariant())
            .Distinct()];

    /// <summary>True when the packet names servers, and every one of them is in the set.</summary>
    public static bool IsOnlyAbout(Message message, IReadOnlySet<string> servers)
    {
        var ids = ServerIdsIn(message);
        return ids.Count > 0 && ids.All(servers.Contains);
    }

    /// <summary>Waits for an announcement that fits; null when none came in time.</summary>
    public async Task<HeardAnnouncement?> WaitForAsync(DateTime since, Func<HeardAnnouncement, bool> fits, TimeSpan limit, CancellationToken cancellationToken)
    {
        var giveUpAt = DateTime.UtcNow + limit;
        while (true)
        {
            if (HeardSince(since).FirstOrDefault(fits) is { } heard)
            {
                return heard;
            }

            if (DateTime.UtcNow > giveUpAt)
            {
                return null;
            }

            await Task.Delay(50, cancellationToken);
        }
    }

    /// <summary>Asks everybody on each network, like a phone. The answers go to everybody too, so this listener hears them.</summary>
    public async Task AskAsync(CancellationToken cancellationToken)
    {
        foreach (var (_, index) in _own)
        {
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.HostToNetworkOrder(index));
            await _socket.SendToAsync(BuildQuestion(0), SocketFlags.None, Group, cancellationToken);
        }
    }

    /// <summary>Asks like a simple DNS program (from any port) and returns the answer that came straight back, or null.</summary>
    public async Task<Message?> AskDirectlyAsync(ushort id, CancellationToken cancellationToken)
    {
        foreach (var (address, index) in _own)
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(address, 0));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.HostToNetworkOrder(index));
            await socket.SendToAsync(BuildQuestion(id), SocketFlags.None, Group, cancellationToken);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var buffer = new byte[9000];
                while (true)
                {
                    var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), limit.Token);
                    if (Read(buffer[..received.ReceivedBytes]) is { } message && !IsOnlyAbout(message, _neighbours))
                    {
                        return message;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Nobody answered on this network.
            }
        }

        return null;
    }

    public static byte[] BuildQuestion(ushort id)
    {
        var message = new Message { Id = id };
        message.Questions.Add(new Question { Name = ServiceType, Type = DnsType.PTR });
        return message.ToByteArray();
    }

    /// <summary>The words in <paramref name="secrets"/> that can be read in the packet (capital letters do not matter).</summary>
    public static IReadOnlyList<string> WordsFoundIn(byte[] packet, IEnumerable<string> secrets)
    {
        var text = Encoding.Latin1.GetString(packet);
        return [.. secrets.Where(secret => text.Contains(secret, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>What is not right in an announcement, in plain words. Empty: it says the type, the id and the port (and the address), and the port for encrypted connections when the server has one (tlsPort), nothing else.</summary>
    public static IReadOnlyList<string> Problems(Message message, Guid serverId, int port, IReadOnlyList<IPAddress> ownAddresses, int? tlsPort = null)
    {
        var id = serverId.ToString("N");
        string[] expectedText = tlsPort is { } tls ? [$"id={id}", $"tls={tls}"] : [$"id={id}"];
        var instance = $"PhotoLibrary-{id[..8]}.{ServiceType}";
        var host = $"photolibrary-{id[..8]}.local";
        var problems = new List<string>();
        void Must(bool ok, string what)
        {
            if (!ok)
            {
                problems.Add(what);
            }
        }

        Must(message.Answers.Count == 4 && message.AdditionalRecords.Count == 0 && message.AuthorityRecords.Count == 0, "not exactly 4 records");
        Must(message.Answers.OfType<PTRRecord>().SingleOrDefault() is { } type && type.Name.ToString() == ServiceType && type.DomainName.ToString() == instance, "wrong type or name");
        Must(message.Answers.OfType<SRVRecord>().SingleOrDefault() is { } service && service.Name.ToString() == instance && service.Port == port && service.Target.ToString() == host, "wrong port or host name");
        Must(message.Answers.OfType<TXTRecord>().SingleOrDefault() is { } text && text.Strings.SequenceEqual(expectedText), "the text is not exactly the server id (and the port for encrypted connections)");
        Must(message.Answers.OfType<ARecord>().SingleOrDefault() is { } address && address.Name.ToString() == host && ownAddresses.Contains(address.Address), "wrong address");
        return problems;
    }

    private static Message? Read(byte[] packet)
    {
        try
        {
            return (Message)new Message().Read(packet);
        }
        catch (Exception)
        {
            return null; // not a packet we understand: other programs use mDNS too
        }
    }

    /// <summary>This PC's IPv4 addresses on networks with a router.</summary>
    public static IReadOnlyList<IPAddress> OwnIPv4Addresses() => [.. OwnAddresses().Select(own => own.Address)];

    private static List<(IPAddress Address, int Index)> OwnAddresses() =>
        [.. NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && adapter.Supports(NetworkInterfaceComponent.IPv4))
            .Select(adapter => adapter.GetIPProperties())
            .Where(properties => properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork))
            .SelectMany(properties => properties.UnicastAddresses
                .Where(unicast => unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(unicast => (unicast.Address, properties.GetIPv4Properties().Index)))];

    private async Task ListenAsync()
    {
        var buffer = new byte[9000];
        while (!_closed.IsCancellationRequested)
        {
            try
            {
                var received = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _closed.Token);
                var from = (IPEndPoint)received.RemoteEndPoint;
                var bytes = buffer[..received.ReceivedBytes];
                if (_own.Any(own => own.Address.Equals(from.Address))
                    && WordsFoundIn(bytes, ["photolibrary"]).Count > 0
                    && Read(bytes) is { IsResponse: true } message)
                {
                    lock (_heard)
                    {
                        _heard.Add(new HeardAnnouncement(DateTime.UtcNow, from, bytes, message));
                    }
                }
            }
            catch (SocketException)
            {
                // One bad packet: go on.
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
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
