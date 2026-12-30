using System.Net;
using Makaretu.Dns;

namespace PhotoLibrary.Server.Networking.Announcing;

/// <summary>An answer to one question. <paramref name="OnlyToSender"/> false: it goes to everybody on the home network.</summary>
public sealed record MdnsAnswer(byte[] Packet, bool OnlyToSender);

/// <summary>
/// The words of the announcement (mDNS / DNS-SD, task 4.9c), as packets. Pure code: no network here. It says only the service type, the server
/// id and the port (and, since task 5.4b, the port for encrypted connections), plus the IP address they are on. The names are made from the id: NEVER the PC's name, the server's name, a
/// user or the version (rule S4).
/// </summary>
public sealed class ServerAnnouncement
{
    public const string ServiceType = "_photolibrary._tcp.local";

    /// <summary>The port of mDNS, fixed by the standard (RFC 6762).</summary>
    public const int MdnsPort = 5353;

    /// <summary>The group address of mDNS, fixed by the standard. Routers do not pass it on to other networks.</summary>
    public static readonly IPAddress Group = new([224, 0, 0, 251]);

    /// <summary>A phone forgets the server after this time without news. Short, for a server that crashed and could not say goodbye.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    /// <summary>For an asker that is not a full mDNS program (RFC 6762, 6.7): it must not keep the answer for long.</summary>
    private static readonly TimeSpan ShortLifetime = TimeSpan.FromSeconds(10);

    private const int MaxQuestions = 32;

    private const ushort TopBit = 0x8000; // in a question: "answer only to me"; in an answer: "this replaces what you knew"

    private readonly string _instance;
    private readonly string _host;
    private readonly string _id;
    private readonly ushort _port;
    private readonly ushort? _tlsPort;

    public ServerAnnouncement(Guid serverId, int port, int? tlsPort = null)
    {
        _id = serverId.ToString("N");
        _port = checked((ushort)port);
        _tlsPort = tlsPort is { } tls ? checked((ushort)tls) : null;
        _instance = $"PhotoLibrary-{_id[..8]}.{ServiceType}";
        _host = $"photolibrary-{_id[..8]}.local";
    }

    /// <summary>"Here I am": sent without a question when the server starts or its address changed.</summary>
    public byte[] Hello(IPAddress address) => ForEverybody(address, Lifetime);

    /// <summary>"I am going": the same words with a lifetime of 0, so phones forget the server at once.</summary>
    public byte[] Goodbye(IPAddress address) => ForEverybody(address, TimeSpan.Zero);

    /// <summary>
    /// The answer to a packet, or null when it is not a question for us: broken, from outside the subnet, an answer, or about something else.
    /// </summary>
    public MdnsAnswer? Answer(byte[] packet, IPEndPoint sender, HomeNetwork network)
    {
        if (!network.Contains(sender.Address) || Read(packet) is not { IsQuery: true, Opcode: MessageOperation.Query } question)
        {
            return null;
        }

        var ours = question.Questions.Take(MaxQuestions).Where(IsForUs).ToList();
        if (ours.Count == 0)
        {
            return null;
        }

        if (sender.Port != MdnsPort)
        {
            // A simple DNS program: it wants its own question and number back.
            var reply = Build(network.Address, ShortLifetime, replaces: false);
            reply.Id = question.Id;
            reply.Questions.AddRange(ours);
            return new MdnsAnswer(reply.ToByteArray(), OnlyToSender: true);
        }

        var onlyToSender = ours.All(q => ((ushort)q.Class & TopBit) != 0);
        return new MdnsAnswer(Hello(network.Address), onlyToSender);
    }

    // Anybody on the network can send anything here. The library throws many kinds of errors for broken bytes; none of them matters.
    private static Message? Read(byte[] packet)
    {
        try
        {
            return (Message)new Message().Read(packet);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private bool IsForUs(Question question)
    {
        var name = question.Name?.ToString();
        return (Same(name, ServiceType) && question.Type is DnsType.PTR or DnsType.ANY)
            || (Same(name, _instance) && question.Type is DnsType.SRV or DnsType.TXT or DnsType.ANY)
            || (Same(name, _host) && question.Type is DnsType.A or DnsType.ANY);
    }

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private byte[] ForEverybody(IPAddress address, TimeSpan lifetime) => Build(address, lifetime, replaces: true).ToByteArray();

    // Always all four records: whoever hears it needs no second question.
    private Message Build(IPAddress address, TimeSpan lifetime, bool replaces)
    {
        var single = replaces ? (DnsClass)((ushort)DnsClass.IN | TopBit) : DnsClass.IN; // not for PTR: other servers share that name
        var message = new Message { QR = true, AA = true };
        message.Answers.Add(new PTRRecord { Name = ServiceType, DomainName = _instance, TTL = lifetime });
        message.Answers.Add(new SRVRecord { Name = _instance, Class = single, Port = _port, Target = _host, TTL = lifetime });
        message.Answers.Add(new TXTRecord { Name = _instance, Class = single, Strings = _tlsPort is { } tls ? [$"id={_id}", $"tls={tls}"] : [$"id={_id}"], TTL = lifetime });
        message.Answers.Add(new ARecord { Name = _host, Class = single, Address = address, TTL = lifetime });
        return message;
    }
}
