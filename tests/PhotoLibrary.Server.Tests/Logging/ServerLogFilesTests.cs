using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Logging;

/// <summary>A test that reads the server's log must also work when the server started a new log file at midnight.</summary>
public sealed class ServerLogFilesTests
{
    [Fact]
    public async Task ReadingTheLog_Works_WhenANewFileWasStartedAtMidnight()
    {
        await using var server = new ApiTestServer();
        // The file of the day before, as if this test had started just before midnight.
        var yesterday = Path.Combine(server.StorageRoot, "logs", $"photolibrary-{DateTime.Now.AddDays(-1):yyyyMMdd}.log");
        await File.WriteAllTextAsync(yesterday, "written before midnight" + Environment.NewLine);

        var log = await server.ReadLogAsync();

        var before = log.IndexOf("written before midnight", StringComparison.Ordinal);
        var after = log.IndexOf("started. StorageRoot:", StringComparison.Ordinal);
        Assert.True(before >= 0, "The file from before midnight was not read.");
        Assert.True(after > before, "The newer file must come after the older one."); // tests look for the LAST line of a kind
    }
}
