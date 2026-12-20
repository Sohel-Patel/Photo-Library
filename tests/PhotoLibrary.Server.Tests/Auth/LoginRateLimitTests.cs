using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;

namespace PhotoLibrary.Server.Tests.Auth;

/// <summary>
/// POST /auth/login has a limit on the number of tries per network address (task 3.5e), next to the lockout of the account.
/// Same rules as the limit on POST /devices/pair.
/// </summary>
public sealed class LoginRateLimitTests
{
    private const string WrongPassword = "this is not the password";

    private static Dictionary<string, string?> Limit(int attemptsPerMinute) =>
        new() { ["Auth:LoginAttemptsPerMinute"] = attemptsPerMinute.ToString() };

    /// <summary>A wrong try for a user that does not exist, so the account lockout never gets in the way of these tests.</summary>
    private static Task<HttpResponseMessage> WrongTryAsync(ApiTestServer server) =>
        server.LoginAsync("nobody", WrongPassword);

    private static async Task<string?> TitleOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("title").GetString();

    [Fact]
    public async Task TooManyTries_InAShortTime_Get429()
    {
        await using var server = new ApiTestServer(extraSettings: Limit(3));
        await server.SetupAsync();

        var answers = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++)
        {
            answers.Add(await WrongTryAsync(server));
        }

        Assert.All(answers.Take(3), a => Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode)); // answered as usual
        Assert.All(answers.Skip(3), a => Assert.Equal(HttpStatusCode.TooManyRequests, a.StatusCode));
    }

    [Fact]
    public async Task The429_SaysHowLongToWait_AndWhy()
    {
        await using var server = new ApiTestServer(extraSettings: Limit(1));
        await server.SetupAsync();
        await WrongTryAsync(server);

        var refused = await WrongTryAsync(server);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var seconds = int.Parse(refused.Headers.GetValues("Retry-After").Single());
        Assert.InRange(seconds, 1, 60);
        Assert.Equal("Too many tries. Wait a minute and try again.", await TitleOfAsync(refused));
    }

    [Fact]
    public async Task WhileLimited_EvenTheRightPassword_IsRefused_AndNoDeviceIsMade()
    {
        await using var server = new ApiTestServer(extraSettings: Limit(1));
        await server.SetupAsync();
        await WrongTryAsync(server);

        var refused = await server.LoginAsync(); // the right user name and password

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var devices = await server.WithDatabaseAsync((db, _) => Task.FromResult(db.Devices.Count()));
        Assert.Equal(0, devices);
    }

    [Fact]
    public async Task TheLimit_ComesFromTheSetting()
    {
        await using var server = new ApiTestServer(extraSettings: Limit(6));
        await server.SetupAsync();

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 8; i++)
        {
            codes.Add((await WrongTryAsync(server)).StatusCode);
        }

        Assert.Equal(6, codes.Count(c => c == HttpStatusCode.Unauthorized));
        Assert.Equal(2, codes.Count(c => c == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task TheDefaultLimit_IsTwentyTriesAMinute()
    {
        // A server with no special setting uses appsettings.json.
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 21; i++)
        {
            codes.Add((await WrongTryAsync(server)).StatusCode);
        }

        Assert.Equal(20, codes.Count(c => c == HttpStatusCode.Unauthorized));
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[20]);
    }

    [Fact]
    public async Task TheLimit_IsOnlyOnLogin_RefreshAndTheApiStillWork()
    {
        await using var server = new ApiTestServer(extraSettings: Limit(1));
        await server.SetupAsync();
        var tokens = await server.LoginAdminOkAsync(); // the one try
        Assert.Equal(HttpStatusCode.TooManyRequests, (await server.LoginAsync()).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await server.GetMeAsync(tokens.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.RefreshAsync(tokens.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task LoginAndPairing_HaveSeparateCounters()
    {
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?>
        {
            ["Auth:LoginAttemptsPerMinute"] = "1",
            ["Auth:PairAttemptsPerMinute"] = "1",
        });
        await server.SetupAsync();
        await WrongTryAsync(server);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await WrongTryAsync(server)).StatusCode); // login is used up

        var pair = await server.Client.PostAsJsonAsync(
            "/api/v1/devices/pair", new PairRequest { Code = "AAAAAAAAAAAAAAAAAAAAAA", DeviceName = "Phone" });

        Assert.Equal(HttpStatusCode.Unauthorized, pair.StatusCode); // pairing still has its own first try
    }

    [Fact]
    public async Task TheAccountLockout_StillWorks_UnderTheLimit()
    {
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?>
        {
            ["Auth:LoginAttemptsPerMinute"] = "1000",
            ["Auth:MaxFailedLogins"] = "3",
        });
        await server.SetupAsync();
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await server.LoginAsync(password: WrongPassword)).StatusCode);
        }

        var locked = await server.LoginAsync(); // the right password, but the account is locked

        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode); // 401, not 429: the lockout is its own rule
    }

    [Fact]
    public async Task ATooManyTriesRefusal_IsLogged_WithoutThePassword()
    {
        await using var server = new ApiTestServer(extraSettings: Limit(1));
        await server.SetupAsync();
        await server.LoginAsync("nobody", "FIRST-password-1");
        await server.LoginAsync("nobody", "SECOND-password-2");

        var log = await server.ReadLogAsync();

        Assert.Contains("Login refused: too many tries", log);
        Assert.DoesNotContain("FIRST-password-1", log);
        Assert.DoesNotContain("SECOND-password-2", log);
    }
}
