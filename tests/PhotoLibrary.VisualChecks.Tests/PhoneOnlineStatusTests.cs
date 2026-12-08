using System.Net.Sockets;
using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The small pieces of the phone check 3.4 that need no phone: reading the app's texts, the console rule, the silent server.</summary>
public sealed class PhoneOnlineStatusTests
{
    [Fact]
    public void CheckList_Has34_AndItNeedsNoDevServer()
    {
        var check = Assert.Single(CheckList.All, check => check.Name == "3.4");

        Assert.False(check.NeedsLogin); // it has its own small library and never opens .devdata
    }

    [Fact]
    public void TheFolderOfCheck34_IsOneOfOurTempFolders()
    {
        Assert.Contains(StorageCopy.PrefixOfCheck34, StorageCopy.KnownPrefixes);
    }

    [Theory]
    [InlineData("Failed to load resource: the server responded with a status of 502 ()", true)]
    [InlineData("Failed to load resource: the server responded with a status of 404 ()", false)]
    [InlineData("Uncaught TypeError: x is not a function", false)]
    [InlineData("Unhandled exception rendering component", false)]
    public void OnlyTheFailedPicture502_IsExpectedWhileOff(string consoleText, bool expected)
    {
        Assert.Equal(expected, OnlineStatusRules.IsExpectedWhileOff(consoleText));
    }

    [Theory]
    [InlineData("Server is off · last seen 18:42", true)]
    [InlineData("Server is off · last seen 4:03 pm", true)]
    [InlineData("Server is off · last seen 4:03 pm", true)] // newer Android writes a narrow no-break space
    [InlineData("Server is off · last seen yesterday 18:42", false)]
    [InlineData("Server is off · last seen 5 Dec 18:42", false)]
    [InlineData("Server is off", false)]
    [InlineData("Server is on", false)]
    public void OffText_WithATimeOfToday_IsRecognised(string text, bool expected)
    {
        Assert.Equal(expected, OnlineStatusRules.IsOffTextWithTimeToday(text));
    }

    [Theory]
    [InlineData("Last seen 18:42", 18, 42)]
    [InlineData("Server is off · last seen 4:03 pm", 16, 3)]
    [InlineData("Server is off · last seen 12:05 am", 0, 5)]
    [InlineData("Server is off · last seen 12:30 pm", 12, 30)]
    [InlineData("Server is off · last seen 9:15 AM", 9, 15)]
    public void TheClockTime_IsReadFromThePhonesText(string text, int hour, int minute)
    {
        Assert.Equal(new TimeSpan(hour, minute, 0), OnlineStatusRules.ClockIn(text));
    }

    [Theory]
    [InlineData("Server is on")]
    [InlineData("Last seen yesterday")]
    [InlineData("Last seen 25:99")]
    public void ATextWithoutARealTime_HasNoClock(string text)
    {
        Assert.Null(OnlineStatusRules.ClockIn(text));
    }

    [Fact]
    public void ClockIsNear_WhenTheTimesAreCloseEvenRoundMidnight()
    {
        var now = new DateTime(2026, 12, 8, 23, 59, 0);

        Assert.True(OnlineStatusRules.ClockIsNear("Last seen 23:58", now, 3));
        Assert.True(OnlineStatusRules.ClockIsNear("Last seen 12:01 am", now, 3)); // two minutes later, after midnight
        Assert.False(OnlineStatusRules.ClockIsNear("Last seen 23:50", now, 3));
        Assert.False(OnlineStatusRules.ClockIsNear("Last seen yesterday", now, 3));
    }

    [Theory]
    [InlineData("286 GB free for your photos · largest file 4,096 MB", 286.0, 4096)]
    [InlineData("4.5 GB free for your photos · largest file 100 MB", 4.5, 100)]
    [InlineData("512 MB free for your photos · largest file 100 MB", 0.5, 100)]
    public void TheFreeSpaceLine_IsRead(string text, double gb, long largestMb)
    {
        var room = OnlineStatusRules.ReadRoom(text);

        Assert.NotNull(room);
        Assert.Equal(gb, room.Value.FreeGb, 3);
        Assert.Equal(largestMb, room.Value.LargestFileMb);
    }

    [Fact]
    public void AnotherFreeSpaceText_IsNotRead()
    {
        Assert.Null(OnlineStatusRules.ReadRoom("Your server is not accepting uploads now"));
    }

    [Fact]
    public void OnlyServerInfoRequests_AreCounted()
    {
        string[] log =
        [
            "[10:00:00 INF] HTTP GET /api/v1/server/info responded 200 in 1.2 ms",
            "[10:00:01 INF] HTTP GET /api/v1/timeline/buckets responded 200 in 3.0 ms",
            "[10:00:30 INF] HTTP GET /api/v1/server/info responded 200 in 0.9 ms",
            "[10:00:31 INF] HTTP GET /api/v1/server/status responded 200 in 0.9 ms",
        ];

        Assert.Equal(2, OnlineStatusRules.CountInfoRequests(log));
    }

    [Fact]
    public void EveryMadeUpPicture_HasItsOwnColour()
    {
        var colours = Enumerable.Range(0, 2000).Select(OnlineStatusRules.PictureColor).ToList();

        Assert.Equal(colours.Count, colours.Distinct().Count()); // a different colour = a different file = no duplicate on upload
    }

    [Fact]
    public async Task SilentServer_AcceptsAConnection_AndNeverAnswers()
    {
        await using var silent = SilentServer.Start();
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", silent.Port);
        await client.GetStream().WriteAsync("GET / HTTP/1.1\r\nHost: x\r\n\r\n"u8.ToArray());

        using var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
        var buffer = new byte[16];
        var read = client.GetStream().ReadAsync(buffer, wait.Token).AsTask();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read); // nothing came back
        var connection = Assert.Single(silent.Connections);
        Assert.Null(connection.Closed); // still open: the listener never closes it
    }

    [Fact]
    public async Task SilentServer_NotesWhenTheOtherSideGivesUp()
    {
        await using var silent = SilentServer.Start();
        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", silent.Port);
            await Task.Delay(300);
        } // the client closes the connection, like the app does after its 3 s limit

        var stopAt = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < stopAt && silent.Connections.All(c => c.Closed is null))
        {
            await Task.Delay(50);
        }

        var connection = Assert.Single(silent.Connections);
        Assert.NotNull(connection.Closed);
        Assert.True(connection.Closed >= connection.Accepted.AddMilliseconds(200)); // it was open for about the time the client waited
    }

    [Fact]
    public async Task SilentServer_StopsListening_WhenItIsDisposed()
    {
        var silent = SilentServer.Start();
        var port = silent.Port;
        await silent.DisposeAsync();

        using var client = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => client.ConnectAsync("127.0.0.1", port));
    }
}
