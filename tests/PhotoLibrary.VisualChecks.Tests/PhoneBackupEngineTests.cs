using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 3.7 (the backup engine on the phone): the parts that need no phone.</summary>
public sealed class PhoneBackupEngineTests
{
    // ---------- numbers from the phone's text answers ----------

    [Fact]
    public void CpuSeconds_AddsUserAndSystemTime()
    {
        // utime = field 14, stime = field 15 (in ticks of 1/100 s).
        const string stat = "4242 (photos) S 1 2 3 4 5 6 7 8 9 10 1200 300 0 0 20 0 1 0 100 0 0";

        Assert.Equal(15.0, BackupCheckRules.CpuSeconds(stat));
    }

    [Fact]
    public void CpuSeconds_WorksWhenTheProcessNameHasSpacesAndBrackets()
    {
        const string stat = "77 (my app (x) y) R 1 2 3 4 5 6 7 8 9 10 500 100 0 0 20 0 1 0 100 0 0";

        Assert.Equal(6.0, BackupCheckRules.CpuSeconds(stat));
    }

    [Fact]
    public void CpuSeconds_GivesNullForTextThatIsNotAStatLine()
    {
        Assert.Null(BackupCheckRules.CpuSeconds("cat: /proc/1/stat: No such file"));
        Assert.Null(BackupCheckRules.CpuSeconds("1 (x) S 1 2"));
    }

    [Fact]
    public void BatteryTemperature_ReadsTenthsOfADegree()
    {
        const string dump = "Current Battery Service state:\n  AC powered: false\n  level: 100\n  temperature: 331\n  technology: Li-ion\n";

        Assert.Equal(33.1, BackupCheckRules.BatteryTemperature(dump));
        Assert.Null(BackupCheckRules.BatteryTemperature("no battery here"));
    }

    [Fact]
    public void FreeKilobytes_ReadsTheAvailableColumn()
    {
        const string df = "Filesystem       1K-blocks      Used Available Use% Mounted on\n/dev/block/dm-47 225000000 135000000  89430000  61% /data\n";

        Assert.Equal(89430000, BackupCheckRules.FreeKilobytes(df));
        Assert.Null(BackupCheckRules.FreeKilobytes("df: /data: Permission denied"));
    }

    // ---------- the server's log ----------

    [Fact]
    public void Requests_ReadsMethodPathAndStatusFromTheRequestLines()
    {
        string[] log =
        [
            "[13:00:01 INF] HTTP POST /api/v1/uploads responded 201 in 12.3456 ms",
            "[13:00:02 INF] Something else happened",
            "[13:00:03 INF] HTTP PATCH /api/v1/uploads/abc responded 204 in 99.0 ms",
            "[13:00:04 INF] HTTP GET /api/v1/server/info responded 200 in 1.0 ms",
        ];

        var requests = BackupCheckRules.Requests(log);

        Assert.Equal(3, requests.Count);
        Assert.Equal(new LoggedRequest("PATCH", "/api/v1/uploads/abc", 204), requests[1]);
    }

    [Fact]
    public void Count_MatchesTheMethodAndTheStartOfThePath()
    {
        var requests = BackupCheckRules.Requests(
        [
            "HTTP POST /api/v1/uploads responded 201 in 1 ms",
            "HTTP PATCH /api/v1/uploads/x responded 204 in 1 ms",
            "HTTP HEAD /api/v1/uploads/x responded 200 in 1 ms",
            "HTTP POST /api/v1/assets/check responded 200 in 1 ms",
        ]);

        Assert.Equal(1, BackupCheckRules.Count(requests, "POST", "/api/v1/uploads"));
        Assert.Equal(1, BackupCheckRules.Count(requests, "HEAD", "/api/v1/uploads/"));
        Assert.Equal(0, BackupCheckRules.Count(requests, "DELETE", "/api/v1/uploads"));
    }

    // ---------- the engine page's own log ----------

    [Fact]
    public void PageLog_ReadsTheStageTheFileAndTheBytes()
    {
        var log = BackupCheckRules.PageLog(["12:59:57 Uploading 1/1 my clip.mp4 201392128/536870912 sent=201392128", "12:59:58 not a stage line"]);

        var line = Assert.Single(log);
        Assert.Equal("Uploading", line.Stage);
        Assert.Equal("my clip.mp4", line.FileName);
        Assert.Equal(201392128, line.BytesDone);
        Assert.Equal(536870912, line.BytesTotal);
    }

    [Fact]
    public void PageLog_ReadsALineThatHasNoFileName()
    {
        var log = BackupCheckRules.PageLog(["12:41:18 Checking 0/0  0/0 sent=0"]);

        var line = Assert.Single(log);
        Assert.Equal("Checking", line.Stage);
        Assert.Equal("", line.FileName);
    }

    [Fact]
    public void FirstUploadingAfter_GivesTheFirstLineAfterTheLastBreak()
    {
        var log = BackupCheckRules.PageLog(
        [
            "12:59:36 Uploading 1/1 a.mp4 100/1000 sent=100",
            "12:59:37 Paused 1/1 a.mp4 176/1000 sent=176",
            "12:59:58 Uploading 1/1 a.mp4 176/1000 sent=176",
            "13:00:00 Uploading 1/1 a.mp4 201/1000 sent=201",
        ]);

        var first = BackupCheckRules.FirstUploadingAfter(log, "Paused");

        Assert.Equal(176, first?.BytesDone);
    }

    [Fact]
    public void FirstUploadingAfter_UsesTheLastBreak_AndGivesNullWithoutOne()
    {
        var log = BackupCheckRules.PageLog(
        [
            "12:00:00 WaitingForServer 1/1 a.mp4 10/1000 sent=10",
            "12:00:05 Uploading 1/1 a.mp4 10/1000 sent=10",
            "12:00:09 WaitingForServer 1/1 a.mp4 50/1000 sent=50",
            "12:00:15 Uploading 1/1 a.mp4 50/1000 sent=50",
        ]);

        Assert.Equal(50, BackupCheckRules.FirstUploadingAfter(log, "WaitingForServer")?.BytesDone);
        Assert.Null(BackupCheckRules.FirstUploadingAfter(log, "Paused"));
    }

    [Fact]
    public void MegabytesPerSecond_DividesBytesByTime()
    {
        Assert.Equal(512.0, BackupCheckRules.MegabytesPerSecond(1024L * 1024 * 1024, 2000));
        Assert.Equal(0, BackupCheckRules.MegabytesPerSecond(100, 0));
    }

    // ---------- reading the page ----------

    [Fact]
    public void EngineView_ReadsTheNumbersTheItemsAndTheLog()
    {
        const string json = """
            {
              "status": { "running": "false", "stage": "Uploading", "bytesDone": "1048576", "runsEnded": "2" },
              "result": { "kind": "Complete", "uploaded": "12", "bytesSent": "45000000" },
              "summary": { "backedUp": "12", "tooBig": "1" },
              "io": { "filesOpened": "3", "itemsRead": "a.jpg|b.jpg" },
              "command": { "count": "7", "busy": "false", "text": "done" },
              "items": [ { "name": "a.jpg", "state": "Confirmed", "tries": "0", "offset": "0", "size": "10", "sha": "ab", "sent": "true", "gone": "false", "reason": "", "problem": "" } ],
              "log": "12:00:00 first\n12:00:01 second"
            }
            """;
        using var document = JsonDocument.Parse(json);

        var view = new EngineView(document.RootElement.Clone());

        Assert.False(view.Running);
        Assert.Equal("Uploading", view.Stage);
        Assert.Equal(1048576, view.BytesDone);
        Assert.Equal(2, view.RunsEnded);
        Assert.Equal("Complete", view.Kind);
        Assert.Equal(12, view.BackedUp);
        Assert.Equal(1, view.TooBig);
        Assert.Equal(["a.jpg", "b.jpg"], view.ItemsRead);
        Assert.Equal(7, view.CommandCount);
        Assert.Equal("Confirmed", view.Item("a.jpg")?.State);
        Assert.Equal(2, view.LogLines.Count);
    }

    [Fact]
    public void EngineView_ForAPageThatIsNotThere_SaysSo()
    {
        using var document = JsonDocument.Parse("""{ "status": null }""");

        Assert.False(new EngineView(document.RootElement.Clone()).Present);
    }

    // ---------- the check itself ----------

    [Fact]
    public void BackupEngineCheck_IsListed_NeedsNoLoginAtStart_AndHasItsOwnTempFolderPrefix()
    {
        var check = Assert.Single(CheckList.All, c => c.Name == "3.7");

        Assert.False(check.NeedsLogin); // it makes its own server and its own account
        Assert.Contains(StorageCopy.PrefixOfCheck37, StorageCopy.KnownPrefixes);
    }

    // ---------- the go-between that cuts the link ----------

    [Fact]
    public async Task LinkProxy_PassesBytesBothWaysToTheTarget()
    {
        using var echo = new EchoServer();
        await using var proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = echo.Port };
        proxy.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("hello"));
        var buffer = new byte[5];
        await stream.ReadExactlyAsync(buffer);

        Assert.Equal("hello", Encoding.ASCII.GetString(buffer));
        Assert.Equal(5, proxy.BytesToServer);
        Assert.Equal(5, proxy.BytesFromServer);
    }

    [Fact]
    public async Task LinkProxy_Cut_ResetsAnOpenConnection_AndRefusesNewOnes()
    {
        using var echo = new EchoServer();
        await using var proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = echo.Port };
        proxy.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("a"));
        await stream.ReadExactlyAsync(new byte[1]);

        proxy.Cut();

        // The open connection breaks (a reset or an end), the next read cannot give bytes.
        var read = await Task.Run(() =>
        {
            try
            {
                return stream.Read(new byte[1]);
            }
            catch (IOException)
            {
                return 0;
            }
        });
        Assert.Equal(0, read);
        Assert.False(proxy.IsListening);
        using var later = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => later.ConnectAsync(IPAddress.Loopback, proxy.Port));
    }

    [Fact]
    public async Task LinkProxy_Restore_ListensAgainOnTheSamePort_AndFollowsANewTarget()
    {
        using var first = new EchoServer();
        using var second = new EchoServer();
        await using var proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = first.Port };
        proxy.Start();
        proxy.Cut();

        proxy.Target = second.Port; // the server was started again on another port
        proxy.Restore();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("x"));
        await client.GetStream().ReadExactlyAsync(new byte[1]);

        Assert.True(proxy.IsListening);
        Assert.Equal(0, first.Connections);
        Assert.Equal(1, second.Connections);
    }

    [Fact]
    public async Task LinkProxy_WhenTheTargetIsOff_TheConnectionEndsAtOnce()
    {
        await using var proxy = new LinkProxy(LinkProxy.FindFreePort()) { Target = LinkProxy.FindFreePort() }; // nothing listens there
        proxy.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port);
        var read = await Task.Run(() =>
        {
            try
            {
                client.ReceiveTimeout = 5000;
                return client.GetStream().Read(new byte[1]);
            }
            catch (IOException)
            {
                return 0;
            }
        });

        Assert.Equal(0, read);
    }

    /// <summary>A tiny server that sends back what it gets.</summary>
    private sealed class EchoServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private int _connections;

        public EchoServer()
        {
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public int Connections => Volatile.Read(ref _connections);

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref _connections);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            try
                            {
                                var stream = client.GetStream();
                                var buffer = new byte[1024];
                                int read;
                                while ((read = await stream.ReadAsync(buffer)) > 0)
                                {
                                    await stream.WriteAsync(buffer.AsMemory(0, read));
                                }
                            }
                            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
                            {
                            }
                        }
                    });
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
            }
        }

        public void Dispose() => _listener.Stop();
    }
}
