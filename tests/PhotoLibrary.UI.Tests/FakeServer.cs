using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.UI.Tests;

/// <summary>
/// A pretend server in memory. It answers login, refresh, logout, me and one test endpoint like the
/// real server does: a refresh token works once, access tokens end after <see cref="AccessTokenLifetime"/>,
/// and every token answer has a Date header with the server's clock.
/// </summary>
internal sealed class FakeServer(FakeTimeProvider deviceClock) : HttpMessageHandler
{
    public const string UserName = "admin";
    public const string Password = "right password";
    public const string WrongPasswordMessage = "Wrong user name or password, or the account is locked for a while.";

    private readonly Dictionary<string, DateTimeOffset> _accessTokens = [];
    private string? _validRefreshToken;
    private int _issued;

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How far the server's clock is ahead of the device's clock (negative: behind).</summary>
    public TimeSpan ServerClockAhead { get; set; } = TimeSpan.Zero;

    /// <summary>True: every request fails as if the server was switched off.</summary>
    public bool IsDown { get; set; }

    /// <summary>The test endpoint answers 401 this many more times, even with a valid token.</summary>
    public int RejectNextTestRequests { get; set; }

    /// <summary>When set, a refresh waits until the test completes it (to test two requests at the same time).</summary>
    public TaskCompletionSource? RefreshGate { get; set; }

    public int RefreshCalls { get; private set; }

    public int LogoutCalls { get; private set; }

    public int TestCalls { get; private set; }

    public DateTimeOffset ServerNow => deviceClock.GetUtcNow() + ServerClockAhead;

    /// <summary>An HttpClient that talks to this server (as the app's own HttpClient does).</summary>
    public HttpClient CreateClient(HttpMessageHandler? handlerInFront = null) =>
        new(handlerInFront ?? this, disposeHandler: false) { BaseAddress = new Uri("http://server/") };

    /// <summary>The server forgets all refresh tokens, as after "log out all devices".</summary>
    public void RevokeRefreshToken() => _validRefreshToken = null;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsDown)
        {
            throw new HttpRequestException("The fake server is down.");
        }

        switch (request.RequestUri!.AbsolutePath)
        {
            case "/api/v1/auth/login":
                var login = await request.Content!.ReadFromJsonAsync<LoginRequest>(cancellationToken);
                return login!.Password == Password ? IssueTokens() : Problem(WrongPasswordMessage);

            case "/api/v1/auth/refresh":
                RefreshCalls++;
                if (RefreshGate is not null)
                {
                    await RefreshGate.Task;
                }

                var refresh = await request.Content!.ReadFromJsonAsync<RefreshRequest>(cancellationToken);
                return refresh!.RefreshToken == _validRefreshToken ? IssueTokens() : Problem("The refresh token is not valid. Please log in again.");

            case "/api/v1/auth/logout":
                LogoutCalls++;
                if (!IsAuthorized(request))
                {
                    return Problem("Not logged in.");
                }

                _validRefreshToken = null;
                return new HttpResponseMessage(HttpStatusCode.NoContent);

            case "/api/v1/auth/me":
                return IsAuthorized(request)
                    ? Json(new CurrentUserResponse(Guid.NewGuid(), UserName, Roles.Admin, Guid.NewGuid()))
                    : Problem("Not logged in.");

            case "/api/v1/test":
                TestCalls++;
                if (!IsAuthorized(request) || RejectNextTestRequests-- > 0)
                {
                    return Problem("Not logged in.");
                }

                var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"ok:{body}") };

            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private bool IsAuthorized(HttpRequestMessage request) =>
        request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } token }
        && _accessTokens.TryGetValue(token, out var expires)
        && ServerNow < expires;

    private HttpResponseMessage IssueTokens()
    {
        _issued++;
        var access = $"access-{_issued}";
        _validRefreshToken = $"refresh-{_issued}";
        _accessTokens[access] = ServerNow + AccessTokenLifetime;

        var response = Json(new TokenResponse(access, ServerNow + AccessTokenLifetime, _validRefreshToken, ServerNow.AddDays(90)));
        response.Headers.Date = ServerNow;
        return response;
    }

    private static HttpResponseMessage Json<T>(T value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static HttpResponseMessage Problem(string title) =>
        new(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent($$"""{"title":"{{title}}","status":401}""", new MediaTypeHeaderValue("application/problem+json")),
        };
}
