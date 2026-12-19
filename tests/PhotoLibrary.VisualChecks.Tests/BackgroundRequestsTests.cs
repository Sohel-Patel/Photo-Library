using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Gate 4.3: check 3.5 step 9 ("a scan of a web link sends nothing") counted the app's own login renewal as a request caused by the scan.</summary>
public class BackgroundRequestsTests
{
    [Theory]
    [InlineData("[17:03:02 INF] HTTP POST /api/v1/auth/refresh responded 200 in 49.2439 ms")] // the line that failed the gate
    [InlineData("[12:00:00 INF] HTTP GET /api/v1/server/info responded 200 in 5 ms")]
    [InlineData("[12:00:00 INF] HTTP GET /api/v1/server/status responded 200 in 5 ms")]
    public void TheAppsOwnBackgroundCalls_AreNotCausedByAScan(string line) => Assert.True(BackgroundRequests.IsBackground(line));

    [Theory]
    [InlineData("[17:03:02 INF] HTTP POST /api/v1/devices/pair responded 200 in 49 ms")]            // a pairing request IS what a scan must not send
    [InlineData("[17:03:02 INF] HTTP POST /api/v1/auth/login responded 200 in 49 ms")]
    [InlineData("[17:03:02 INF] HTTP GET /api/v1/assets responded 200 in 49 ms")]
    [InlineData("[17:03:02 INF] HTTP DELETE /api/v1/devices/abc responded 204 in 4 ms")]
    public void AnythingElse_CountsAsSentByTheScan(string line) => Assert.False(BackgroundRequests.IsBackground(line));
}
