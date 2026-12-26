using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Server.Networking.Announcing;
using static PhotoLibrary.Server.Tests.Networking.Announcing.PretendHomeNetwork;

namespace PhotoLibrary.Server.Tests.Networking.Announcing;

/// <summary>When the server says hello and goodbye, and how much it answers (task 4.9c), on a pretend network.</summary>
public sealed class ServerAnnouncerTests
{
    private static readonly HomeNetwork Wifi = new(12, IPAddress.Parse("192.168.1.6"), 24);
    private static readonly HomeNetwork HomeAtANewAddress = Home with { Address = IPAddress.Parse("192.168.1.9") };

    private readonly PretendHomeNetwork _network = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly ServerAnnouncer _announcer;

    public ServerAnnouncerTests() =>
        _announcer = new ServerAnnouncer(
            new ServerAnnouncement(Guid.NewGuid(), 5090), () => _network.Networks, _network, _clock, NullLogger.Instance);

    private Task LookAsync(bool openAgain = false) => _announcer.RefreshAsync(openAgain, CancellationToken.None);

    [Fact]
    public async Task Hello_IsSaidTwice_ThenTheServerIsQuiet()
    {
        for (var i = 0; i < 5; i++)
        {
            await LookAsync();
        }

        Assert.Equal(2, _network.Sent.Count);
        Assert.All(_network.Sent, packet => Assert.True(packet is { IsGoodbye: false, To: null }));
    }

    [Fact]
    public async Task NetworkThatTurnsPublic_GetsAGoodbye()
    {
        await LookAsync();
        _network.Networks = [];
        await LookAsync();

        Assert.True(_network.Sent[^1].IsGoodbye);
        Assert.True(_network.Sent[^2].IsGoodbye); // said twice: Wi-Fi may lose one
        Assert.Equal(Home, _network.Sent[^1].Network);
    }

    [Fact]
    public async Task NetworkThatTurnsPublic_IsTakenBack()
    {
        _network.Networks = [Home, Wifi];
        await LookAsync();
        _network.Networks = [Wifi];
        await LookAsync();

        Assert.Equal(Wifi, Assert.Single(_network.OpenLinks).Network); // the other one goes on
    }

    [Fact]
    public async Task NewAddress_GoodbyeAtTheOldOne_ThenHelloAtTheNewOne()
    {
        await LookAsync();
        _network.Networks = [HomeAtANewAddress];
        await LookAsync();

        Assert.True(_network.Sent[^2].IsGoodbye);
        Assert.Equal(Home, _network.Sent[^2].Network);
        Assert.False(_network.Sent[^1].IsGoodbye);
        Assert.Equal(HomeAtANewAddress.Address, _network.Sent[^1].Message.Answers.OfType<Makaretu.Dns.ARecord>().Single().Address);
        Assert.Single(_network.OpenLinks);
    }

    [Fact]
    public async Task AddressChangedInWindows_OrABrokenLink_OpensTheNetworkAgain()
    {
        await LookAsync();
        var first = Assert.Single(_network.OpenLinks);
        await LookAsync(openAgain: true);
        var second = Assert.Single(_network.OpenLinks);
        second.IsBroken = true;
        await LookAsync();
        var third = Assert.Single(_network.OpenLinks);

        Assert.True(first.IsClosed);
        Assert.True(second.IsClosed);
        Assert.NotSame(second, third);
        Assert.DoesNotContain(_network.Sent, packet => packet.IsGoodbye); // the server did not go away
    }

    [Fact]
    public async Task Stop_SaysGoodbyeEverywhere_AndClosesEverything()
    {
        _network.Networks = [Home, Wifi];
        await LookAsync();
        await _announcer.StopAsync(CancellationToken.None);

        Assert.Equal(2, _network.Sent.Count(packet => packet.IsGoodbye && packet.Network == Home));
        Assert.Equal(2, _network.Sent.Count(packet => packet.IsGoodbye && packet.Network == Wifi));
        Assert.Empty(_network.OpenLinks);
    }

    [Fact]
    public async Task OneNetworkThatFails_DoesNotStopTheNextTry()
    {
        _network.OpeningFails = true;
        await LookAsync();
        Assert.Empty(_network.Sent);

        _network.OpeningFails = false;
        await LookAsync();
        Assert.Single(_network.Sent);
    }

    [Fact]
    public async Task FloodOfQuestions_GetsNoFloodOfAnswers()
    {
        await LookAsync();
        var link = Assert.Single(_network.OpenLinks);
        async Task<int> AnswersToAsync(byte[] question)
        {
            var before = _network.Sent.Count;
            for (var i = 0; i < 200; i++)
            {
                await link.ReceiveAsync(question, Phone);
            }

            return _network.Sent.Count - before;
        }

        Assert.Equal(1, await AnswersToAsync(WhoIsThere())); // everybody hears that one answer
        Assert.Equal(20, await AnswersToAsync(WhoIsThere(onlyToMe: true)));

        _clock.Advance(TimeSpan.FromSeconds(1)); // a second later the next phone gets its answer
        Assert.Equal(1, await AnswersToAsync(WhoIsThere()));
        Assert.Equal(20, await AnswersToAsync(WhoIsThere(onlyToMe: true)));
    }

    [Fact]
    public async Task PrivateAnswer_GoesOnlyToThePhoneThatAsked()
    {
        await LookAsync();
        await Assert.Single(_network.OpenLinks).ReceiveAsync(WhoIsThere(onlyToMe: true), Phone);

        Assert.Equal(Phone, _network.Sent[^1].To);
    }
}
