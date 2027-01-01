using Makaretu.Dns;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 4.9 Part A next to other servers of this PC (the installed one, a dev server).</summary>
public sealed class MdnsNeighbourTests
{
    private static Message Announcement(string id)
    {
        var message = new Message { QR = true };
        message.Answers.Add(new PTRRecord { Name = MdnsListener.ServiceType, DomainName = $"PhotoLibrary-{id}.{MdnsListener.ServiceType}" });
        return message;
    }

    private static readonly HashSet<string> Neighbours = new(StringComparer.OrdinalIgnoreCase) { "11112222" };

    [Fact]
    public void ANeighboursAnnouncement_IsLeftOut() => Assert.True(MdnsListener.IsOnlyAbout(Announcement("11112222"), Neighbours));

    [Fact]
    public void AnyOtherServer_IsStillHeard() => Assert.False(MdnsListener.IsOnlyAbout(Announcement("33334444"), Neighbours));

    [Fact]
    public void APacketThatNamesNoServer_IsStillHeard() => Assert.False(MdnsListener.IsOnlyAbout(new Message(), Neighbours));
}
