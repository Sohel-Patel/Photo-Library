using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data;
using PhotoLibrary.Server.Database;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Database;

/// <summary>The copy of the database that a running server makes once a day, next to the copies made at a start.</summary>
public sealed class DailyDatabaseCopyTests : IDisposable
{
    private static readonly DateTimeOffset FirstOfDecember = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));
    private readonly SettableClock _clock = new() { Now = FirstOfDecember };
    private readonly ListLogger _log = new();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        PhotoLibrary.Core.Tests.TempFolder.DeleteWithRetries(_root);
    }

    // ----- a real server -----

    [Fact]
    public async Task ServerThatRunsForADay_CopiesItsDatabase_ByItself()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        await PassHoursUntilTheLogSaysAsync(server, "Daily database copy made");

        var copy = Assert.Single(Directory.GetFiles(BackupsFolder(server), "daily-*.db"));
        Assert.Equal("ok", await FirstValueAsync(copy, "PRAGMA integrity_check"));
        Assert.Equal("1", await FirstValueAsync(copy, "SELECT COUNT(*) FROM AspNetUsers")); // the admin is in the copy
    }

    [Fact]
    public async Task FailedCopy_IsLogged_ServerGoesOn_AndALaterTryWorks()
    {
        await using var server = new ApiTestServer();
        var folder = BackupsFolder(server);
        Directory.Delete(folder, recursive: true);
        await File.WriteAllTextAsync(folder, "a file where the folder should be"); // now no copy can be made

        await PassHoursUntilTheLogSaysAsync(server, "The daily database copy failed");

        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("/api/v1/server/info")).StatusCode);
        File.Delete(folder);
        await PassHoursUntilTheLogSaysAsync(server, "Daily database copy made");
    }

    // ----- when a copy is due -----

    [Fact]
    public async Task CopyIsMadeOncePerDay_NotMoreOften()
    {
        var copier = NewCopier(LayoutWithADatabase());

        Assert.Null(await copier.CopyIfDueAsync(CancellationToken.None)); // the server just started
        _clock.Now += TimeSpan.FromHours(23);
        Assert.Null(await copier.CopyIfDueAsync(CancellationToken.None));
        _clock.Now += TimeSpan.FromHours(1);
        Assert.NotNull(await copier.CopyIfDueAsync(CancellationToken.None));
        Assert.Null(await copier.CopyIfDueAsync(CancellationToken.None));
        _clock.Now += TimeSpan.FromHours(24);
        Assert.NotNull(await copier.CopyIfDueAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ClockSetBack_DoesNotStopTheDailyCopies()
    {
        _clock.Now = FirstOfDecember.AddYears(4); // the computer's clock was wrong when the server started
        var copier = NewCopier(LayoutWithADatabase());

        _clock.Now = FirstOfDecember; // and was put right

        Assert.NotNull(await copier.CopyIfDueAsync(CancellationToken.None));
        Assert.Null(await copier.CopyIfDueAsync(CancellationToken.None)); // then once a day again
    }

    [Fact]
    public async Task MissingDatabaseFile_IsLoggedAsAFailure_AndNothingIsMade()
    {
        var copier = NewCopier(new StorageLayout(_root)); // no such folder, like a disk that was unplugged
        _clock.Now += TimeSpan.FromHours(24);

        Assert.Null(await copier.CopyIfDueAsync(CancellationToken.None));

        Assert.Contains("is not there", Assert.Single(_log.Lines));
        Assert.False(Directory.Exists(_root));
    }

    // ----- how many copies stay -----

    [Fact]
    public async Task OnlyTheNewestDailyCopiesStay_AndTheStartCopyIsLeftAlone()
    {
        var layout = LayoutWithADatabase();
        var start = FirstOfDecember.UtcDateTime;
        var startCopy = await DatabaseBackup.CreateAsync(layout, start, CancellationToken.None);

        for (var day = 1; day <= 10; day++)
        {
            await DatabaseBackup.CreateDailyAsync(layout, keepCount: 7, start.AddDays(day), CancellationToken.None);
        }

        var daily = Directory.GetFiles(layout.BackupsDb, "daily-*.db").Select(Path.GetFileName).Order().ToList();
        Assert.Equal(7, daily.Count);
        Assert.Equal("daily-20261205-080000.db", daily[0]); // 5 to 11 December stay
        Assert.Equal("daily-20261211-080000.db", daily[^1]);
        Assert.True(File.Exists(startCopy));
    }

    [Fact]
    public async Task ManyRestarts_DoNotPushOutTheDailyCopies()
    {
        var layout = LayoutWithADatabase();
        var start = FirstOfDecember.UtcDateTime;
        var daily = await DatabaseBackup.CreateDailyAsync(layout, keepCount: 7, start, CancellationToken.None);

        for (var restart = 1; restart <= 10; restart++)
        {
            await DatabaseBackup.CreateAsync(layout, start.AddMinutes(restart), CancellationToken.None);
        }

        Assert.True(File.Exists(daily));
        Assert.Equal(7, Directory.GetFiles(layout.BackupsDb, "library-*.db").Length);
    }

    // ----- helpers -----

    private DailyDatabaseCopier NewCopier(StorageLayout layout) =>
        new(layout, _clock, Options.Create(new PhotoLibraryOptions { DatabaseCopyIntervalHours = 24, DatabaseDailyCopiesToKeep = 7 }), _log);

    private StorageLayout LayoutWithADatabase()
    {
        var layout = new StorageLayout(_root);
        Directory.CreateDirectory(layout.Data);
        File.Copy(OldDatabaseMaker.CheckedInFile, layout.DatabaseFile);
        return layout;
    }

    private static string BackupsFolder(ApiTestServer server) =>
        server.Factory.Services.GetRequiredService<StorageLayout>().BackupsDb;

    /// <summary>
    /// Lets the server's clock pass hour by hour (the server looks once an hour) until the log has these words. The log line is
    /// written after the copy is finished, so the test never opens half a copy.
    /// </summary>
    private static async Task PassHoursUntilTheLogSaysAsync(ApiTestServer server, string words)
    {
        for (var hour = 0; hour < 200; hour++)
        {
            if ((await server.ReadLogAsync()).Contains(words, StringComparison.Ordinal))
            {
                return;
            }

            server.Clock.Advance(TimeSpan.FromHours(1));
            await Task.Delay(50); // real time, for the background service to do its work
        }

        Assert.Fail($"The log never said '{words}' in 200 hours of the server's clock.");
    }

    private static async Task<string> FirstValueAsync(string file, string sql)
    {
        await using var connection = new SqliteConnection(OldDatabaseMaker.ConnectionString(file));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private sealed class SettableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ListLogger : ILogger<DailyDatabaseCopier>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }
}
