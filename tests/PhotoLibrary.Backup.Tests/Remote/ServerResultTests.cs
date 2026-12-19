using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Backup.Remote;

namespace PhotoLibrary.Backup.Tests.Remote;

/// <summary>How the answers of a server (or the lack of one) are sorted, without any real server.</summary>
public sealed class ServerResultTests
{
    [Theory]
    [InlineData(200, ServerProblem.None)]
    [InlineData(201, ServerProblem.None)]
    [InlineData(204, ServerProblem.None)]
    [InlineData(401, ServerProblem.LoginEnded)]
    [InlineData(404, ServerProblem.NotFound)]
    [InlineData(410, ServerProblem.NotFound)]
    [InlineData(409, ServerProblem.Conflict)]
    [InlineData(413, ServerProblem.TooBig)]
    [InlineData(507, ServerProblem.NoRoom)]
    [InlineData(400, ServerProblem.Refused)]
    [InlineData(403, ServerProblem.Refused)]
    [InlineData(500, ServerProblem.ServerError)]
    [InlineData(502, ServerProblem.ServerError)]
    [InlineData(503, ServerProblem.ServerError)]
    [InlineData(423, ServerProblem.Locked)]
    [InlineData(408, ServerProblem.ServerError)]
    [InlineData(429, ServerProblem.ServerError)]
    public void EveryStatusCode_HasOneClearMeaning(int status, ServerProblem expected)
    {
        Assert.Equal(expected, ServerResult.ProblemFor(status));
    }

    [Fact]
    public async Task ServerAnswers502_ItIsTheServerBeingOff_NotAnException()
    {
        var client = new BackupServerClient(StubHandler.Always(HttpStatusCode.BadGateway).ToClient());

        var result = await client.GetStatusAsync(CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ServerProblem.ServerError, result.Problem);
        Assert.True(result.ServerIsOff);
    }

    [Fact]
    public async Task NetworkFails_ItIsCannotReach_NotAnException()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("No route to host"));
        var client = new BackupServerClient(handler.ToClient());

        var result = await client.GetInfoAsync(CancellationToken.None);

        Assert.Equal(ServerProblem.CannotReach, result.Problem);
        Assert.Equal(0, result.StatusCode);
        Assert.True(result.ServerIsOff);
    }

    [Fact]
    public async Task AnotherJavaStyleIOException_IsAlsoCannotReach()
    {
        var handler = new StubHandler((_, _) => throw new IOException("unexpected end of stream"));
        var client = new BackupServerClient(handler.ToClient());

        var result = await client.GetInfoAsync(CancellationToken.None);

        Assert.Equal(ServerProblem.CannotReach, result.Problem);
    }

    [Fact]
    public async Task ServerReadsAsRefused_SaysItsOwnWords()
    {
        var handler = StubHandler.Always(
            HttpStatusCode.InsufficientStorage, "The server's disk is almost full: 5.1 GB free, and 5 GB must stay free.");
        var client = new TusClient(handler.ToClient());

        var result = await client.CreateAsync(new TusNewUpload(1000, "IMG.jpg", new string('a', 64), null), CancellationToken.None);

        Assert.Equal(ServerProblem.NoRoom, result.Problem);
        Assert.Equal("The server's disk is almost full: 5.1 GB free, and 5 GB must stay free.", result.Message);
    }

    [Fact]
    public async Task ProblemAnswerAsJson_UsesTheDetailOrTheTitle()
    {
        var handler = StubHandler.Always(HttpStatusCode.BadRequest, """{"title":"One or more validation errors occurred.","status":400}""", "application/problem+json");
        var client = new BackupServerClient(handler.ToClient());

        var result = await client.CheckAsync(["a"], CancellationToken.None);

        Assert.Equal(ServerProblem.Refused, result.Problem);
        Assert.Equal("One or more validation errors occurred.", result.Message);
    }

    [Fact]
    public async Task AnswerThatIsNotJson_IsAServerProblem_NotACrash()
    {
        var handler = StubHandler.Always(HttpStatusCode.OK, "<html>captive portal</html>", "text/html");
        var client = new BackupServerClient(handler.ToClient());

        var result = await client.GetStatusAsync(CancellationToken.None);

        Assert.Equal(ServerProblem.ServerError, result.Problem);
    }

    [Fact]
    public async Task ServerThatNeverAnswers_IsGivenUpAfterTheCallLimit()
    {
        var time = new FakeTimeProvider();
        var asked = new TaskCompletionSource();
        var handler = new StubHandler(async (_, token) =>
        {
            asked.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        });
        var client = new BackupServerClient(handler.ToClient(), new RemoteOptions { Time = time, CallLimit = TimeSpan.FromSeconds(60) });

        var call = client.GetStatusAsync(CancellationToken.None);
        await asked.Task;
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.False(call.IsCompleted); // not yet
        time.Advance(TimeSpan.FromSeconds(2));
        var result = await call;

        Assert.Equal(ServerProblem.CannotReach, result.Problem);
        Assert.True(result.NoProgress);
    }

    [Fact]
    public async Task CallerCancels_TheCancelIsThrown_NotHiddenAsAProblem()
    {
        var asked = new TaskCompletionSource();
        var handler = new StubHandler(async (_, token) =>
        {
            asked.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage();
        });
        var client = new BackupServerClient(handler.ToClient());
        using var cancel = new CancellationTokenSource();

        var call = client.GetStatusAsync(cancel.Token);
        await asked.Task;
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }
}
