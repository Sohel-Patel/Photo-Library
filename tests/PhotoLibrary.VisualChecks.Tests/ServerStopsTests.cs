using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 4.9 Part B: which console lines are normal, and only while the check has stopped the server on purpose.</summary>
public sealed class ServerStopsTests
{
    private const string Picture502 = "Failed to load resource: the server responded with a status of 502 (Cannot reach the server)";
    private static readonly DateTime Noon = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

    private static ServerStops StoppedFromNoonForTenSeconds()
    {
        var stops = new ServerStops();
        stops.Stopped(Noon);
        stops.BackAgain(Noon.AddSeconds(10));
        return stops;
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void TheMissingPicture_IsAllowedOnlyWhileTheServerIsStopped(int secondsAfterNoon, bool expected)
    {
        Assert.Equal(expected, StoppedFromNoonForTenSeconds().IsExpected(new ConsoleProblem(Noon.AddSeconds(secondsAfterNoon), "error", Picture502)));
    }

    [Theory]
    [InlineData("error", "Failed to load resource: the server responded with a status of 502 (Bad Gateway)")]
    [InlineData("error", "Failed to load resource: the server responded with a status of 404 (Not Found)")]
    [InlineData("error", Picture502 + " and more")]
    [InlineData("warning", Picture502)]
    [InlineData("error", "Unhandled exception rendering component")]
    public void AnyOtherLine_FailsAlsoWhileTheServerIsStopped(string type, string text)
    {
        Assert.False(StoppedFromNoonForTenSeconds().IsExpected(new ConsoleProblem(Noon.AddSeconds(5), type, text)));
    }

    [Fact]
    public void WithoutAStop_NothingIsAllowed()
    {
        Assert.False(new ServerStops().IsExpected(new ConsoleProblem(Noon, "error", Picture502)));
    }

    [Fact]
    public void ASecondStop_IsAllowedToo_ButNotTheTimeBetween()
    {
        var stops = StoppedFromNoonForTenSeconds();
        stops.Stopped(Noon.AddSeconds(60));

        Assert.False(stops.IsExpected(new ConsoleProblem(Noon.AddSeconds(30), "error", Picture502)));
        Assert.True(stops.IsExpected(new ConsoleProblem(Noon.AddSeconds(61), "error", Picture502)));
    }
}
