using System.Diagnostics;
using Microsoft.Data.Sqlite;
using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Check 2.7 runs two servers, one after the other, on the SAME copy of the dev library. So a copy server must be able to
/// stop WITHOUT deleting the copy. Here a harmless "sleeping" program plays the server: no real server is started.
/// </summary>
public sealed class StopKeepingCopyTests : IDisposable
{
    private readonly string _testFolder = Path.Combine(Path.GetTempPath(), "pl-stopkeeping-tests-" + Guid.NewGuid().ToString("N"));

    private string Source => Path.Combine(_testFolder, "source");

    // Named like the real one, so StorageCopy agrees to delete folders in it.
    private string Parent => Path.Combine(_testFolder, StorageCopy.ParentFolderName);

    public StopKeepingCopyTests()
    {
        Directory.CreateDirectory(Path.Combine(Source, "data"));
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = Path.Combine(Source, "data", "library.db"), Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE Photos (Name TEXT); INSERT INTO Photos VALUES ('IMG_1.jpg')";
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task CopyServer_StopThatKeepsTheCopy_DoesNotDeleteIt()
    {
        var (server, _) = await StartPretendServerAsync();

        await server.StopKeepingCopyAsync();

        Assert.True(server.ProcessGone);
        Assert.True(server.PortFree);
        Assert.False(server.FolderDeleted);
        Assert.True(Directory.Exists(server.Copy.Folder));
        Assert.True(File.Exists(server.Copy.DatabaseFile));
    }

    [Fact]
    public async Task CopyServer_StopThatKeepsTheCopy_CanBeCalledTwice_AndDisposeStillDeletesTheCopy()
    {
        var (server, _) = await StartPretendServerAsync();

        await server.StopKeepingCopyAsync();
        await server.StopKeepingCopyAsync();
        Assert.True(Directory.Exists(server.Copy.Folder));

        await server.DisposeAsync();

        Assert.True(server.FolderDeleted);
        Assert.False(Directory.Exists(server.Copy.Folder));
    }

    [Fact]
    public async Task StorageCopy_TwoServersOnOneCopy_GetTwoLogFiles()
    {
        var copy = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck27, CancellationToken.None);

        Assert.Equal(copy.LogFile, copy.NextLogFile());
        File.WriteAllText(copy.LogFile, "first server");
        var second = copy.NextLogFile();
        File.WriteAllText(second, "second server");

        Assert.EndsWith("server-2.log", second);
        Assert.Equal("server-3.log", Path.GetFileName(copy.NextLogFile()));
        Assert.Equal("first server", File.ReadAllText(copy.LogFile));
    }

    [Fact]
    public async Task StorageCopy_Accepts2_7Prefix_AndDeletesItsLeftovers()
    {
        var copy = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck27, CancellationToken.None);

        Assert.StartsWith("2.7-", Path.GetFileName(copy.Folder));
        copy.LetGoAsIfTheRunEnded(); // a leftover of a run that crashed
        Assert.Equal([copy.Folder], StorageCopy.FindLeftovers(Parent));
        Assert.Equal(1, StorageCopy.DeleteLeftovers(Parent));
        Assert.False(Directory.Exists(copy.Folder));
    }

    // A program that only waits (it plays the server), and a CopyServer around it. Nothing listens on its "port".
    private async Task<(CopyServer Server, Process Process)> StartPretendServerAsync()
    {
        var copy = await StorageCopy.CreateAsync(Source, Parent, StorageCopy.PrefixOfCheck27, CancellationToken.None);
        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping") { ArgumentList = { "-n", "60", "127.0.0.1" } }
            : new ProcessStartInfo("sleep") { ArgumentList = { "60" } };
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardOutput = true;
        var process = Process.Start(startInfo)!;

        var logFile = copy.NextLogFile();
        var log = new StreamWriter(logFile) { AutoFlush = true };
        var port = PublishedServer.FindFreePort();
        return (new CopyServer(copy, new Uri($"http://localhost:{port}/"), process, log, logFile), process);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testFolder))
        {
            Directory.Delete(_testFolder, recursive: true);
        }
    }
}
