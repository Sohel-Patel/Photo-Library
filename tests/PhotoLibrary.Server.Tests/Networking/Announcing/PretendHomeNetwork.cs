using System.Net;
using System.Net.Sockets;
using Makaretu.Dns;
using PhotoLibrary.Server.Networking.Announcing;

namespace PhotoLibrary.Server.Tests.Networking.Announcing;

/// <summary>One packet the server sent. <paramref name="To"/> null: to everybody on the network.</summary>
internal sealed record SentPacket(HomeNetwork Network, byte[] Bytes, IPEndPoint? To)
{
    public Message Message => (Message)new Message().Read(Bytes);

    /// <summary>All records have a lifetime of 0: "forget me".</summary>
    public bool IsGoodbye => Message.Answers.All(record => record.TTL == TimeSpan.Zero);
}

/// <summary>
/// The home network of a test: it says which networks are private ones, writes down every packet the server sends and can play a phone that asks.
/// Nothing reaches the real network of this computer.
/// </summary>
internal sealed class PretendHomeNetwork : IMdnsLinkFactory
{
    private readonly Lock _gate = new();
    private readonly List<SentPacket> _sent = [];
    private readonly List<Link> _links = [];

    public static readonly HomeNetwork Home = new(11, IPAddress.Parse("192.168.1.5"), 24);

    public static readonly IPEndPoint Phone = new(IPAddress.Parse("192.168.1.77"), ServerAnnouncement.MdnsPort);

    /// <summary>The private networks of now. A test changes it like a person changes Wi-Fi.</summary>
    public volatile IReadOnlyList<HomeNetwork> Networks = [Home];

    /// <summary>True: port 5353 cannot be opened.</summary>
    public volatile bool OpeningFails;

    public IReadOnlyList<SentPacket> Sent
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    /// <summary>The links that are open now.</summary>
    public IReadOnlyList<Link> OpenLinks
    {
        get
        {
            lock (_gate)
            {
                return [.. _links.Where(link => !link.IsClosed)];
            }
        }
    }

    public IMdnsLink Open(HomeNetwork network, Func<byte[], IPEndPoint, Task> onPacket)
    {
        if (OpeningFails)
        {
            throw new SocketException((int)SocketError.AddressAlreadyInUse);
        }

        var link = new Link(this, network, onPacket);
        lock (_gate)
        {
            _links.Add(link);
        }

        return link;
    }

    /// <summary>A question, as a phone (or anybody else) sends it.</summary>
    public static byte[] Question(string name, DnsType type, bool onlyToMe = false, ushort id = 0)
    {
        var message = new Message { Id = id };
        message.Questions.Add(new Question { Name = name, Type = type, Class = (DnsClass)(onlyToMe ? 0x8001 : 0x0001) });
        return message.ToByteArray();
    }

    /// <summary>"Which PhotoLibrary servers are here?"</summary>
    public static byte[] WhoIsThere(bool onlyToMe = false, ushort id = 0) => Question(ServerAnnouncement.ServiceType, DnsType.PTR, onlyToMe, id);

    internal sealed class Link(PretendHomeNetwork owner, HomeNetwork network, Func<byte[], IPEndPoint, Task> onPacket) : IMdnsLink
    {
        public HomeNetwork Network => network;

        public bool IsBroken { get; set; }

        public bool IsClosed { get; private set; }

        /// <summary>A packet arrives at the server; done when the server has handled it.</summary>
        public Task ReceiveAsync(byte[] packet, IPEndPoint sender) => onPacket(packet, sender);

        public Task SendAsync(byte[] packet, IPEndPoint? to, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(IsClosed, this);
            lock (owner._gate)
            {
                owner._sent.Add(new SentPacket(network, packet, to));
            }

            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsClosed = true;
            return ValueTask.CompletedTask;
        }
    }
}
