using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>The words of the "Server is on / off" chip. The server is off most of the time, so the words are calm and friendly.</summary>
public sealed class ServerStatusTextsTests
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    // "Now" is Tuesday 8 December 2026, 20:00, in the phone's time zone (UTC here).
    private static FakeTimeProvider PhoneClock() => new(new DateTimeOffset(2026, 12, 8, 20, 0, 0, TimeSpan.Zero));

    private static DateTimeOffset At(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void ServerOn_SaysServerIsOn() =>
        Assert.Equal("Server is on", ServerStatusTexts.For(ServerStatus.On, At(8, 18, 42), PhoneClock(), Culture));

    [Fact]
    public void BeforeTheFirstAnswer_SaysChecking() =>
        Assert.Equal("Checking…", ServerStatusTexts.For(ServerStatus.Unknown, null, PhoneClock(), Culture));

    [Fact]
    public void LastSeen_Text_TodayYesterdayOlder()
    {
        var clock = PhoneClock();

        Assert.Equal("Server is off · last seen 18:42", ServerStatusTexts.Off(At(8, 18, 42), clock, Culture));
        Assert.Equal("Server is off · last seen yesterday 18:42", ServerStatusTexts.Off(At(7, 18, 42), clock, Culture));
        Assert.Equal("Server is off · last seen 5 Dec 18:42", ServerStatusTexts.Off(At(5, 18, 42), clock, Culture));
    }

    [Fact]
    public void LastSeenInAnotherYear_ShowsTheYear()
    {
        var lastYear = new DateTimeOffset(2025, 12, 5, 18, 42, 0, TimeSpan.Zero);

        Assert.Equal("Server is off · last seen 5 Dec 2025 18:42", ServerStatusTexts.Off(lastYear, PhoneClock(), Culture));
        Assert.Equal("5 Dec 18:42", ServerStatusTexts.LastSeen(At(5, 18, 42), PhoneClock(), Culture)); // this year: no year
    }

    [Fact]
    public void YesterdayAcrossNewYear_IsStillYesterday_WithoutTheYear()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 9, 0, 0, TimeSpan.Zero));

        Assert.Equal("yesterday 22:15", ServerStatusTexts.LastSeen(new DateTimeOffset(2026, 12, 31, 22, 15, 0, TimeSpan.Zero), clock, Culture));
        Assert.Equal("30 Dec 2026 22:15", ServerStatusTexts.LastSeen(new DateTimeOffset(2026, 12, 30, 22, 15, 0, TimeSpan.Zero), clock, Culture));
    }

    private static ServerStatusResponse Status(long roomBytes, long maxUploadBytes, bool accepted = true, string? reason = null) =>
        new(roomBytes, "Disk", accepted, reason, 0, null, maxUploadBytes, 1000, ["image/jpeg"]);

    private const long Gb = 1024L * 1024 * 1024;
    private const long Mb = 1024L * 1024;

    [Fact]
    public void Room_SaysFreeSpaceAndLargestFile() =>
        Assert.Equal("120 GB free for your photos · largest file 4,096 MB", ServerStatusTexts.Room(Status(120 * Gb, 4096 * Mb)));

    [Theory]
    [InlineData(8.3, "8.3 GB")]
    [InlineData(1.5, "1.5 GB")]
    [InlineData(0.5, "512 MB")]
    [InlineData(0, "0 MB")]
    public void Room_SmallerSizes_AreShownInTheirOwnUnit(double gigabytes, string expected) =>
        Assert.Equal($"{expected} free for your photos · largest file 200 MB", ServerStatusTexts.Room(Status((long)(gigabytes * Gb), 200 * Mb)));

    [Fact]
    public void Room_WhenUploadsAreNotAccepted_GivesTheServersReason() =>
        Assert.Equal(
            "The server's disk is almost full: 5.1 GB free, and 5 GB must stay free.",
            ServerStatusTexts.Room(Status(0, 4096 * Mb, accepted: false, reason: "The server's disk is almost full: 5.1 GB free, and 5 GB must stay free.")));

    [Fact]
    public void Room_WhenUploadsAreNotAcceptedAndNoReason_StillSaysSomething() =>
        Assert.Equal("Your server cannot take more photos right now.", ServerStatusTexts.Room(Status(0, 4096 * Mb, accepted: false)));

    [Fact]
    public void NeverSeen_SaysOnlyThatTheServerIsOff() =>
        Assert.Equal("Server is off", ServerStatusTexts.Off(null, PhoneClock(), Culture));

    [Fact]
    public void YesterdayJustAfterMidnight_IsStillYesterday()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 0, 10, 0, TimeSpan.Zero));

        Assert.Equal("yesterday 23:55", ServerStatusTexts.LastSeen(At(7, 23, 55), clock, Culture));
    }

    [Fact]
    public void TheDayIsTheDayOnThePhone_NotInUtc()
    {
        // The phone is two hours ahead of UTC: it is 03:00 on the 8th there. 23:30 UTC on the 7th is 01:30 on the 8th: today.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("phone", TimeSpan.FromHours(2), "phone", "phone"));

        Assert.Equal("01:30", ServerStatusTexts.LastSeen(At(7, 23, 30), clock, Culture));
    }

    [Fact]
    public void ATimeInTheFuture_BecausePhoneClockWasChanged_CountsAsToday() =>
        Assert.Equal("23:00", ServerStatusTexts.LastSeen(At(9, 23, 0), PhoneClock(), Culture));

    [Fact]
    public void TheTime_UsesThePhonesOwnShortTimeFormat() =>
        Assert.Equal("6:42 PM", ServerStatusTexts.LastSeen(At(8, 18, 42), PhoneClock(), new CultureInfo("en-US")));
}
