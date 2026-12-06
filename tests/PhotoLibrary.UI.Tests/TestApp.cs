using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Tests;

/// <summary>Keeps the tokens in memory, like localStorage does in the browser.</summary>
internal sealed class MemoryTokenStore : ITokenStore
{
    public StoredTokens? Tokens { get; set; }

    public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Tokens);

    public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken)
    {
        Tokens = tokens;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        Tokens = null;
        return Task.CompletedTask;
    }
}

/// <summary>
/// One "app" for a test: a fake clock, the fake server, the token store, a session, and the API client
/// that pages would use. Short helpers keep each test a list of steps.
/// </summary>
internal sealed class TestApp : IDisposable
{
    public TestApp()
    {
        Server = new FakeServer(Clock);
        Session = NewSession();
        Api = Server.CreateClient(new AuthorizingHandler(Session) { InnerHandler = Server });
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));

    public FakeServer Server { get; }

    public MemoryTokenStore Store { get; } = new();

    public AuthSession Session { get; }

    /// <summary>The HttpClient pages use: with <see cref="AuthorizingHandler"/> in front.</summary>
    public HttpClient Api { get; }

    /// <summary>
    /// A second session on the same store and server: like a second browser tab.
    /// <paramref name="random"/> is the number that spreads the refresh timers; 0 (no extra waiting) unless a test says otherwise.
    /// </summary>
    public AuthSession NewSession(Func<double>? random = null) =>
        new(Server.CreateClient(), Store, new NoCrossTabLock(), Clock, random ?? (() => 0));

    public async Task LoginAsync()
    {
        var result = await Session.LoginAsync(FakeServer.UserName, FakeServer.Password, "Test browser", CancellationToken.None);
        Assert.True(result.Succeeded, result.ErrorMessage);
    }

    /// <summary>Waits a little for work that a timer started in the background.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "The expected change did not happen within 2 seconds.");
    }

    public void Dispose()
    {
        Session.Dispose();
        Api.Dispose();
        Server.Dispose();
    }
}
