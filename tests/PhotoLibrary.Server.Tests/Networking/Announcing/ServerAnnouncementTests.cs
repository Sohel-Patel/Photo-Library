using System.Net;
using Makaretu.Dns;
using PhotoLibrary.Server.Networking.Announcing;
using static PhotoLibrary.Server.Tests.Networking.Announcing.PretendHomeNetwork;

namespace PhotoLibrary.Server.Tests.Networking.Announcing;

/// <summary>The words of the announcement and who gets an answer (task 4.9c). Pure code, no network.</summary>
public sealed class ServerAnnouncementTests
{
    private const string Instance = "PhotoLibrary-01234567._photolibrary._tcp.local";
    private const string Host = "photolibrary-01234567.local";

    private static readonly Guid ServerId = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");

    private readonly ServerAnnouncement _announcement = new(ServerId, 5090);

    private static Message Read(byte[] packet) => (Message)new Message().Read(packet);

    [Fact]
    public void Announcement_HasOnlyTypeIdAndPort()
    {
        var message = Read(_announcement.Hello(Home.Address));

        Assert.True(message.IsResponse);
        Assert.Equal(4, message.Answers.Count);
        Assert.Empty(message.Questions);
        Assert.Empty(message.AuthorityRecords);
        Assert.Empty(message.AdditionalRecords);

        var pointer = Assert.Single(message.Answers.OfType<PTRRecord>());
        Assert.Equal("_photolibrary._tcp.local", pointer.Name.ToString());
        Assert.Equal(Instance, pointer.DomainName.ToString());
        var service = Assert.Single(message.Answers.OfType<SRVRecord>());
        Assert.Equal(Instance, service.Name.ToString());
        Assert.Equal(5090, service.Port);
        Assert.Equal(Host, service.Target.ToString());
        var text = Assert.Single(message.Answers.OfType<TXTRecord>());
        Assert.Equal(["id=0123456789abcdef0123456789abcdef"], text.Strings);
        var address = Assert.Single(message.Answers.OfType<ARecord>());
        Assert.Equal(Host, address.Name.ToString());
        Assert.Equal(Home.Address, address.Address);
    }

    [Fact]
    public void Goodbye_IsTheSameAnnouncement_WithALifetimeOfZero()
    {
        var hello = Read(_announcement.Hello(Home.Address));
        var goodbye = Read(_announcement.Goodbye(Home.Address));

        Assert.All(hello.Answers, record => Assert.Equal(TimeSpan.FromMinutes(2), record.TTL));
        Assert.All(goodbye.Answers, record => Assert.Equal(TimeSpan.Zero, record.TTL));
        Assert.Equal(hello.Answers.Select(record => (record.Name, record.Type)), goodbye.Answers.Select(record => (record.Name, record.Type)));
    }

    [Theory]
    [InlineData("_photolibrary._tcp.local", DnsType.PTR)]
    [InlineData("_PhotoLibrary._TCP.local", DnsType.PTR)] // names have no capital letters rule
    [InlineData(Instance, DnsType.SRV)]
    [InlineData(Instance, DnsType.TXT)]
    [InlineData(Host, DnsType.A)]
    [InlineData(Host, DnsType.ANY)]
    public void QuestionAboutTheServer_GetsTheWholeAnnouncement(string name, DnsType type)
    {
        var answer = _announcement.Answer(Question(name, type), Phone, Home);

        Assert.NotNull(answer);
        Assert.False(answer.OnlyToSender);
        Assert.Equal(_announcement.Hello(Home.Address), answer.Packet);
    }

    [Fact]
    public void QuestionThatWantsAPrivateAnswer_GetsIt()
    {
        Assert.True(_announcement.Answer(WhoIsThere(onlyToMe: true), Phone, Home)!.OnlyToSender);
    }

    [Fact]
    public void SimpleDnsProgram_GetsItsOwnQuestionAndNumberBack_AndAShortLifetime()
    {
        var answer = _announcement.Answer(WhoIsThere(id: 4711), new IPEndPoint(Phone.Address, 50000), Home);

        Assert.NotNull(answer);
        Assert.True(answer.OnlyToSender);
        var message = Read(answer.Packet);
        Assert.Equal(4711, message.Id);
        Assert.Single(message.Questions);
        Assert.Equal(4, message.Answers.Count);
        Assert.All(message.Answers, record => Assert.Equal(TimeSpan.FromSeconds(10), record.TTL));
    }

    [Theory]
    [InlineData("_googlecast._tcp.local", DnsType.PTR)]
    [InlineData("_services._dns-sd._udp.local", DnsType.PTR)]
    [InlineData("PhotoLibrary-ffffffff._photolibrary._tcp.local", DnsType.SRV)] // another server
    [InlineData(Host, DnsType.TXT)]
    public void QuestionAboutSomethingElse_GetsNoAnswer(string name, DnsType type)
    {
        Assert.Null(_announcement.Answer(Question(name, type), Phone, Home));
    }

    [Theory]
    [InlineData("192.168.2.77")] // another home network
    [InlineData("8.8.8.8")]
    [InlineData("127.0.0.1")]
    [InlineData("fe80::1")]
    public void QuestionFromOutsideTheSubnet_GetsNoAnswer(string sender)
    {
        foreach (var port in new[] { ServerAnnouncement.MdnsPort, 50000 })
        {
            Assert.Null(_announcement.Answer(WhoIsThere(), new IPEndPoint(IPAddress.Parse(sender), port), Home));
            Assert.Null(_announcement.Answer(WhoIsThere(onlyToMe: true), new IPEndPoint(IPAddress.Parse(sender), port), Home));
        }
    }

    [Fact]
    public void AnnouncementOfAnotherServer_GetsNoAnswer()
    {
        // Two servers that answer each other's answers would never stop.
        Assert.Null(_announcement.Answer(_announcement.Hello(Home.Address), Phone, Home));
    }

    [Fact]
    public void BrokenPackets_AreIgnored()
    {
        byte[] nameThatPointsAtItself = [0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0xC0, 12, 0, 12, 0, 1];
        byte[] manyQuestionsPromised = [0, 0, 0, 0, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0];
        Assert.Null(_announcement.Answer([], Phone, Home));
        Assert.Null(_announcement.Answer(nameThatPointsAtItself, Phone, Home));
        Assert.Null(_announcement.Answer(manyQuestionsPromised, Phone, Home));

        var question = WhoIsThere();
        for (var length = 0; length < question.Length; length++)
        {
            Assert.Null(_announcement.Answer(question[..length], Phone, Home)); // cut off in the middle
        }
    }

    [Fact]
    public void RandomPackets_NeverCauseAnError()
    {
        var random = new Random(49); // always the same "random" packets
        var question = WhoIsThere();
        for (var i = 0; i < 20_000; i++)
        {
            var packet = i % 2 == 0 ? new byte[random.Next(0, 200)] : (byte[])question.Clone();
            if (i % 2 == 0)
            {
                random.NextBytes(packet);
            }
            else
            {
                packet[random.Next(packet.Length)] = (byte)random.Next(256); // a real question with one wrong byte
                packet[random.Next(packet.Length)] = (byte)random.Next(256);
            }

            var answer = _announcement.Answer(packet, Phone, Home);
            Assert.True(answer is null || answer.Packet.Length < 512); // nobody can make the server send something big
        }
    }
}
