using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Settings;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Networking;

/// <summary>
/// Task 5.4g: the switch "Only encrypted connections for phones". The pretend server has no real connections, so a test says from which
/// address a request comes (<see cref="FromAddress"/>), in place of the network. Everything after that is the real server.
/// </summary>
public sealed class EncryptedOnlyTests
{
    private const string Phone = "192.168.1.77";
    private const string ThisPc = "127.0.0.1";
    private const string Browser = "Web: Chrome on Windows";

    private static ApiTestServer Start(string? storageRoot = null) =>
        new(storageRoot, configureServices: services => services.AddSingleton<IStartupFilter>(new FromAddress()));

    private static async Task<HttpResponseMessage> SendAsync(
        ApiTestServer server, HttpMethod method, string path, string from, bool https = false, string? token = null, object? body = null, string? host = null)
    {
        var request = new HttpRequestMessage(method, $"{(https ? "https" : "http")}://localhost{path}");
        request.Headers.Add(FromAddress.Header, from);
        request.Headers.Host = host;
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        request.Content = body is null ? null : JsonContent.Create(body);
        return await server.Client.SendAsync(request);
    }

    private static async Task<TokenResponse> LoginAsync(ApiTestServer server, string from, bool https, string device)
    {
        await server.EnsureMemberAsync();
        using var login = await SendAsync(server, HttpMethod.Post, "/api/v1/auth/login", from, https, body: new LoginRequest
        {
            UserName = ApiTestServer.MemberName, Password = ApiTestServer.MemberPassword, DeviceName = device,
        });
        login.EnsureSuccessStatusCode();
        return (await login.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    private static Task<HttpResponseMessage> RefreshAsync(ApiTestServer server, string refreshToken, bool https) =>
        SendAsync(server, HttpMethod.Post, "/api/v1/auth/refresh", Phone, https, body: new RefreshRequest { RefreshToken = refreshToken });

    private static EncryptedOnlySwitch SwitchOf(ApiTestServer server) => server.Factory.Services.GetRequiredService<EncryptedOnlySwitch>();

    [Fact]
    public async Task SwitchOn_PlainPhoneIsRefused_ButKeepsItsLogin()
    {
        await using var server = Start();
        await server.SetupAsync();
        var tokens = await LoginAsync(server, Phone, https: false, "Old phone");
        SwitchOf(server).IsOn = true;

        using var refused = await RefreshAsync(server, tokens.RefreshToken, https: false);
        Assert.Equal(503, (int)refused.StatusCode);
        Assert.Contains("Update the PhotoLibrary app", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var afterTheUpdate = await RefreshAsync(server, tokens.RefreshToken, https: true); // the same login, now encrypted
        Assert.Equal(HttpStatusCode.OK, afterTheUpdate.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/v1/auth/me")]
    [InlineData("POST", "/api/v1/auth/refresh")]
    [InlineData("POST", "/api/v1/assets/check")]
    [InlineData("POST", "/api/v1/uploads")]
    [InlineData("GET", "/api/v1/server/status")]
    public async Task SwitchOn_TheOldAppGetsNo401(string method, string path)
    {
        await using var server = Start();
        await server.SetupAsync();
        SwitchOf(server).IsOn = true;

        using var answer = await SendAsync(server, new HttpMethod(method), path, Phone);

        // 401 would delete the login on the phone, another 4xx would mark photos as "not accepted". 5xx means "wait".
        Assert.Equal(503, (int)answer.StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task SwitchOn_LocalhostStillWorks(string address)
    {
        await using var server = Start();
        await server.SetupAsync();
        SwitchOf(server).IsOn = true;

        using var answer = await SendAsync(server, HttpMethod.Get, "/api/v1/auth/me", address);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode); // it reached the login check: not refused
    }

    [Fact]
    public async Task SwitchOn_TheHostHeaderDecidesNothing()
    {
        await using var server = Start();
        await server.SetupAsync();
        SwitchOf(server).IsOn = true;

        using var pretender = await SendAsync(server, HttpMethod.Get, "/api/v1/auth/me", Phone, host: "localhost");
        using var forwarded = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        forwarded.Headers.Add(FromAddress.Header, Phone);
        forwarded.Headers.Add("X-Forwarded-For", ThisPc);
        forwarded.Headers.Add("X-Forwarded-Proto", "https");
        using var throughAProxy = await server.Client.SendAsync(forwarded);
        using var realPc = await SendAsync(server, HttpMethod.Get, "/api/v1/auth/me", ThisPc, host: "192.168.1.20");

        Assert.Equal(503, (int)pretender.StatusCode);
        Assert.Equal(503, (int)throughAProxy.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, realPc.StatusCode);
    }

    [Fact]
    public void AnUnknownAddress_IsNotThisComputer() => Assert.False(EncryptedOnlyRule.IsFromThisComputer(null));

    [Fact]
    public async Task SwitchOn_APhoneCanStillAskWhoTheServerIs()
    {
        await using var server = Start();
        await server.SetupAsync();
        SwitchOf(server).IsOn = true;

        using var info = await SendAsync(server, HttpMethod.Get, "/api/v1/server/info", Phone);
        using var similar = await SendAsync(server, HttpMethod.Get, "/api/v1/server/info/more", Phone);

        Assert.Equal(HttpStatusCode.OK, info.StatusCode);
        Assert.Equal(503, (int)similar.StatusCode); // exactly this address, not everything that starts with it
    }

    [Fact]
    public async Task SwitchOn_TheWebPageOpensOnlyOnTheServerPc()
    {
        await using var server = Start();
        await server.SetupAsync();
        SwitchOf(server).IsOn = true;

        foreach (var https in new[] { false, true })
        {
            using var elsewhere = await SendAsync(server, HttpMethod.Get, "/", Phone, https);
            Assert.Equal(HttpStatusCode.Forbidden, elsewhere.StatusCode);
            Assert.Contains("This page opens only on the server PC", await elsewhere.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using var here = await SendAsync(server, HttpMethod.Get, "/", ThisPc);
        Assert.NotEqual(HttpStatusCode.Forbidden, here.StatusCode);
    }

    [Fact]
    public async Task SwitchCannotBeTurnedOn_WhileHttpsIsNotRunning()
    {
        await using var server = Start(); // the pretend server has no encrypted port
        var admin = await server.SetupAndLoginAdminAsync();

        using var answer = await SendAsync(
            server, HttpMethod.Put, "/api/v1/admin/encryption", ThisPc, token: admin.AccessToken, body: new SetEncryptedOnlyRequest { OnlyEncrypted = true });

        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.False(SwitchOf(server).IsOn);
    }

    [Fact]
    public async Task AnUpdateNeverTurnsTheSwitchOn_AndARestartKeepsTheAdminsChoice()
    {
        var root = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));
        try
        {
            await using (var server = Start(root))
            {
                await server.SetupAsync();
                Assert.False(SwitchOf(server).IsOn);
            }

            await using (var server = Start(root)) // a library that never had the setting, as after an update
            {
                Assert.False(SwitchOf(server).IsOn);
                await server.WithDatabaseAsync(async (_, services) =>
                {
                    await services.GetRequiredService<ServerSettingsService>().SetEncryptedOnlyAsync(true, CancellationToken.None);
                    return true;
                });
            }

            await using (var server = Start(root))
            {
                Assert.True(SwitchOf(server).IsOn);

                // Turning it off always works on the server PC, also while HTTPS is not running (as here).
                using var login = await SendAsync(server, HttpMethod.Post, "/api/v1/auth/login", ThisPc, body: new LoginRequest
                {
                    UserName = ApiTestServer.AdminName, Password = ApiTestServer.AdminPassword, DeviceName = "Server PC",
                });
                var tokens = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;
                using var off = await SendAsync(
                    server, HttpMethod.Put, "/api/v1/admin/encryption", ThisPc, token: tokens.AccessToken, body: new SetEncryptedOnlyRequest());
                Assert.Equal(HttpStatusCode.NoContent, off.StatusCode);
                Assert.False(SwitchOf(server).IsOn);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ThePageKnowsWhichPhonesAreEncrypted()
    {
        await using var server = Start();
        var admin = await server.SetupAndLoginAdminAsync(Browser);
        await LoginAsync(server, Phone, https: false, "Plain phone");
        var moved = await LoginAsync(server, Phone, https: false, "Moved phone");
        server.Clock.Advance(TimeSpan.FromMinutes(1));
        using var renewed = await RefreshAsync(server, moved.RefreshToken, https: true);
        renewed.EnsureSuccessStatusCode();

        async Task<Dictionary<string, bool>> PhonesAsync()
        {
            using var answer = await SendAsync(server, HttpMethod.Get, "/api/v1/admin/encryption", ThisPc, token: admin.AccessToken);
            var now = (await answer.Content.ReadFromJsonAsync<EncryptionResponse>())!;
            return now.Phones.ToDictionary(p => p.PhoneName, p => p.IsEncrypted);
        }

        Assert.Equal(new Dictionary<string, bool> { ["Plain phone"] = false, ["Moved phone"] = true }, await PhonesAsync()); // no browser

        // A phone that went back to plain HTTP (an old app was installed again) is "not encrypted" again.
        var next = (await renewed.Content.ReadFromJsonAsync<TokenResponse>())!;
        server.Clock.Advance(TimeSpan.FromMinutes(1));
        using var plainAgain = await RefreshAsync(server, next.RefreshToken, https: false);
        plainAgain.EnsureSuccessStatusCode();
        Assert.False((await PhonesAsync())["Moved phone"]);
    }

    /// <summary>Gives a request the address that the test names. Without a name the address stays unknown.</summary>
    private sealed class FromAddress : IStartupFilter
    {
        public const string Header = "X-Test-From";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextStep) =>
            {
                if (context.Request.Headers.TryGetValue(Header, out var from))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(from.ToString());
                }

                await nextStep(context);
            });
            next(app);
        };
    }
}
