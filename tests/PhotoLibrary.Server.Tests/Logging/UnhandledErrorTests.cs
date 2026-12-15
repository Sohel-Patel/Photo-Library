using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Data;
using PhotoLibrary.Server.Logging;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Logging;

/// <summary>
/// Gate 3.9c (check 2.7 failed): right after a copy server started, its log had "[ERR] HTTP GET /api/v1/server/info responded 500" and no
/// reason. Found: the check asks "are you up?" with a 2 s limit while the server is still busy starting; it gives up, asks again, and the request
/// it gave up on was logged as a 500 with no exception. Now: a request the client gave up on is 499 (not an error), and every real 500 has an
/// error line WITH its exception.
/// </summary>
public sealed class UnhandledErrorTests
{
    // Holds every request for a moment before the server's own pipeline, like a server that is still busy starting.
    private sealed class SlowServer(int delayMs) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                await Task.Delay(delayMs);
                await nextMiddleware(context);
            });
            next(app);
        };
    }

    private static bool HasErrorLine(string log) => log.Contains("[ERR]", StringComparison.Ordinal);

    // Serilog writes on its own thread a moment later: wait until the line is there (at most 5 s).
    private static async Task<string> LogWithAsync(ApiTestServer server, string text)
    {
        var log = await server.ReadLogAsync();
        for (var i = 0; i < 50 && !log.Contains(text, StringComparison.Ordinal); i++)
        {
            await Task.Delay(100);
            log = await server.ReadLogAsync();
        }

        return log;
    }

    [Fact]
    public async Task ManyServerInfoRequestsAtOnce_OnAFreshlyStartedServer_AllGet200()
    {
        // A server with an account and the thumbnail job running, like the copy server of check 2.7, asked 50 times at the same moment
        // right after its start.
        await using var server = new ApiTestServer(thumbnailJob: true);
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync()).StatusCode);

        var answers = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => server.Client.GetAsync("/api/v1/server/info")));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        var log = await LogWithAsync(server, "server/info responded 200");
        Assert.False(HasErrorLine(log), log);
    }

    [Fact]
    public async Task RequestTheClientGaveUpOn_IsNotA500_AndNotAnErrorInTheLog()
    {
        await using var server = new ApiTestServer(configureServices: services => services.AddSingleton<IStartupFilter>(new SlowServer(500)));
        using var giveUp = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)); // like the check's 2 s limit, but shorter

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.Client.GetAsync("/api/v1/server/info", giveUp.Token));

        var log = await LogWithAsync(server, "server/info responded 499");
        Assert.Contains("HTTP GET /api/v1/server/info responded 499", log);
        Assert.DoesNotContain("responded 500", log);
        Assert.False(HasErrorLine(log), log);
    }

    [Fact]
    public async Task UnexpectedError_Gives500_AndTheLogHasTheErrorLineWithTheException()
    {
        await using var server = new ApiTestServer();
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync()).StatusCode);
        await BreakTheSettingsTableAsync(server); // server/info reads it: now it fails with an error nobody expected

        using var answer = await server.Client.GetAsync("/api/v1/server/info");

        Assert.Equal(HttpStatusCode.InternalServerError, answer.StatusCode);
        var problem = await answer.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(UnhandledErrorHandler.Title, problem?.Title); // no details of the error for the client
        Assert.DoesNotContain("no such table", await answer.Content.ReadAsStringAsync());

        var log = await LogWithAsync(server, "Unhandled error in GET /api/v1/server/info");
        Assert.Contains("[ERR] Unhandled error in GET /api/v1/server/info: answered 500", log);
        Assert.Contains("SqliteException", log); // the exception itself: its type ...
        Assert.Contains("no such table", log);   // ... its message ...
        Assert.Contains("   at ", log);          // ... and where it happened
        Assert.Contains("[ERR] HTTP GET /api/v1/server/info responded 500", log); // the request line as before
    }

    [Fact]
    public async Task EveryErrorLineOfA500_IsFollowedByItsException()
    {
        // The rule of check 2.7 from the other side: no 500 in the log without an exception next to it.
        await using var server = new ApiTestServer();
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync()).StatusCode);
        await BreakTheSettingsTableAsync(server);

        for (var i = 0; i < 3; i++)
        {
            using var _ = await server.Client.GetAsync("/api/v1/server/info");
        }

        var log = await LogWithAsync(server, "responded 500");
        var lines = log.Split('\n');
        var requestLines = lines.Count(line => line.Contains("responded 500", StringComparison.Ordinal));
        var exceptionLines = lines.Count(line => line.Contains("Unhandled error in", StringComparison.Ordinal));
        Assert.Equal(3, requestLines);
        Assert.Equal(3, exceptionLines);
    }

    private static async Task BreakTheSettingsTableAsync(ApiTestServer server)
    {
        using var scope = server.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PhotoLibraryDbContext>();
        var table = db.Model.FindEntityType(typeof(PhotoLibrary.Data.Entities.ServerSetting))!.GetTableName();
        Assert.Equal("ServerSettings", table); // a fixed name, so the SQL below is a plain text (no value from outside)
        await db.Database.ExecuteSqlRawAsync("DROP TABLE \"ServerSettings\"");
    }
}
