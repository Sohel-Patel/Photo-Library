using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Networking;

/// <summary>
/// Task 5.4, HTTPS only: what plain HTTP still answers from the network. <b>Guard tests:</b> a new endpoint must be refused by default, and only the
/// two questions of the allow list are open.
/// </summary>
public sealed class PlainHttpGuardTests
{
    private const string Phone = "192.168.1.77";
    private const string HelpHeading = "This address is not encrypted";

    private static async Task<HttpResponseMessage> SendAsync(
        ApiTestServer server, HttpMethod method, string path, string from = Phone, bool https = false, string? token = null, object? body = null,
        string? host = null)
    {
        var request = new HttpRequestMessage(method, $"{(https ? "https" : "http")}://localhost{path}");
        request.Headers.Add(FromAddress.Header, from);
        request.Headers.Host = host;
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        request.Content = body is null ? null : JsonContent.Create(body);
        return await server.Client.SendAsync(request);
    }

    private static async Task<bool> IsRefusedAsync(HttpResponseMessage answer) =>
        answer.StatusCode == HttpStatusCode.ServiceUnavailable
        && (await answer.Content.ReadAsStringAsync()).Contains("this server accepts only encrypted connections", StringComparison.Ordinal);

    [Fact]
    public void TheAllowList_IsExactlyTheTwoQuestions() =>
        Assert.Equal([("GET", "/api/v1/server/info"), ("POST", "/api/v1/server/prove")], PlainHttpGuard.AllowedFromTheNetwork);

    [Fact]
    public async Task EveryEndpoint_IsRefusedOverPlainHttpFromTheNetwork_ExceptTheAllowList()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();
        var endpoints = server.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var open = new List<string>();
        var tried = 0;

        foreach (var endpoint in endpoints)
        {
            var path = "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(segment =>
                string.Concat(segment.Parts.Select(part =>
                    part is Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart literal ? literal.Content
                    : part is Microsoft.AspNetCore.Routing.Patterns.RoutePatternSeparatorPart separator ? separator.Content
                    : "0e0e0e0e0e0e0e0e0e0e0e0e0e0e0e0e"))));
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } named
                ? named
                : ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];
            foreach (var method in methods)
            {
                tried++;
                using var answer = await SendAsync(server, new HttpMethod(method), path);
                var text = await answer.Content.ReadAsStringAsync();
                var isApi = path.StartsWith("/api", StringComparison.OrdinalIgnoreCase);
                var held = await IsRefusedAsync(answer) || (!isApi && method is "GET" or "HEAD" && answer.StatusCode == HttpStatusCode.OK
                    && (method == "HEAD" || text.Contains(HelpHeading, StringComparison.Ordinal)));
                if (method == "HEAD" && isApi)
                {
                    held = answer.StatusCode == HttpStatusCode.ServiceUnavailable; // a HEAD answer has no body to read
                }

                if (!held)
                {
                    open.Add($"{method} {path}");
                }
            }
        }

        Assert.True(tried > 60, $"Only {tried} requests: the list of endpoints looks wrong.");
        Assert.Equal(["GET /api/v1/server/info", "POST /api/v1/server/prove"], open.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("POST", "/api/v1/auth/login")]
    [InlineData("POST", "/api/v1/auth/refresh")]
    [InlineData("POST", "/api/v1/devices/pair")]
    [InlineData("POST", "/api/v1/invites/accept")]
    [InlineData("POST", "/api/v1/uploads")]
    [InlineData("PATCH", "/api/v1/uploads/abc")]
    [InlineData("GET", "/api/v1/admin/users")]
    [InlineData("GET", "/api/v1/server/info/more")]
    [InlineData("GET", "/api/something-new")]
    [InlineData("DELETE", "/")]
    public async Task AnOldApp_GetsTheWords_NeverA401(string method, string path)
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        using var answer = await SendAsync(server, new HttpMethod(method), path);

        // 401 would delete the login on the phone, another 4xx would mark photos as "not accepted". 5xx means "wait".
        Assert.True(await IsRefusedAsync(answer), $"{(int)answer.StatusCode}");
    }

    [Fact]
    public async Task TheBodyOfARefusedRequest_IsNotRead()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();
        var body = new WatchedContent();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = body };
        request.Headers.Add(FromAddress.Header, Phone);

        using var answer = await server.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        Assert.DoesNotContain("password", await answer.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedOldPhone_KeepsItsLogin_AndGoesOnEncrypted()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();
        await server.EnsureMemberAsync();
        using var login = await SendAsync(server, HttpMethod.Post, "/api/v1/auth/login", "127.0.0.1", body: new LoginRequest
        {
            UserName = ApiTestServer.MemberName, Password = ApiTestServer.MemberPassword, DeviceName = "Old phone",
        });
        var tokens = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;

        using var refused = await SendAsync(server, HttpMethod.Post, "/api/v1/auth/refresh", body: new RefreshRequest { RefreshToken = tokens.RefreshToken });
        using var afterTheUpdate = await SendAsync(
            server, HttpMethod.Post, "/api/v1/auth/refresh", https: true, body: new RefreshRequest { RefreshToken = tokens.RefreshToken });

        Assert.True(await IsRefusedAsync(refused));
        Assert.Equal(HttpStatusCode.OK, afterTheUpdate.StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task OnTheServerPc_PlainHttpWorksAsBefore(string address)
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        using var answer = await SendAsync(server, HttpMethod.Get, "/api/v1/auth/me", address);

        Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode); // it reached the login check: not refused
    }

    [Fact]
    public async Task TheHostHeaderAndForwardedHeaders_DecideNothing()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        using var pretender = await SendAsync(server, HttpMethod.Get, "/api/v1/auth/me", host: "localhost");
        using var forwarded = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        forwarded.Headers.Add(FromAddress.Header, Phone);
        forwarded.Headers.Add("X-Forwarded-For", "127.0.0.1");
        forwarded.Headers.Add("X-Forwarded-Proto", "https");
        using var throughAProxy = await server.Client.SendAsync(forwarded);
        using var realPc = await SendAsync(server, HttpMethod.Get, "/api/v1/auth/me", "127.0.0.1", host: "192.168.1.20");

        Assert.True(await IsRefusedAsync(pretender));
        Assert.True(await IsRefusedAsync(throughAProxy));
        Assert.Equal(HttpStatusCode.Unauthorized, realPc.StatusCode);
    }

    [Fact]
    public void AnUnknownAddress_IsNotThisComputer() => Assert.False(PlainHttpGuard.IsFromThisComputer(null));

    [Fact]
    public async Task ServerInfo_IsOpen_AndSaysHttpsOnly()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        using var answer = await SendAsync(server, HttpMethod.Get, "/api/v1/server/info");

        Assert.True((await answer.Content.ReadFromJsonAsync<ServerInfoResponse>())!.HttpsOnly);
    }

    [Fact]
    public async Task Encrypted_EverythingWorksFromTheNetwork_AlsoTheWebPage()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        using var page = await SendAsync(server, HttpMethod.Get, "/", https: true);
        using var me = await SendAsync(server, HttpMethod.Get, "/api/v1/auth/me", https: true);

        Assert.DoesNotContain(HelpHeading, await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/pair")]
    [InlineData("/invite")]
    [InlineData("/login")]
    public async Task APlainBrowser_GetsTheHelpPage(string path)
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        using var answer = await SendAsync(server, HttpMethod.Get, path);
        var text = await answer.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains(HelpHeading, text, StringComparison.Ordinal);
        Assert.Contains("scan the code with the app, not with the camera", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheHelpPage_NamesTheSecureAddress_TheWarning_AndWhy()
    {
        var page = PlainHttpGuard.HelpPage(IPAddress.Parse("192.168.1.20").MapToIPv6(), httpsPort: 5443, httpPort: 5090, setupDone: true);

        Assert.Contains("href=\"https://192.168.1.20:5443/\"", page, StringComparison.Ordinal);
        Assert.Contains("Your browser will show a warning", page, StringComparison.Ordinal);
        Assert.Contains("makes its own", page, StringComparison.Ordinal);
        Assert.Contains("only at home, on your own Wi-Fi", page, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutEncryptedConnections_TheHelpPageSendsThePersonToTheServerPc()
    {
        var page = PlainHttpGuard.HelpPage(IPAddress.Parse("192.168.1.20"), httpsPort: null, httpPort: 5090, setupDone: true);

        Assert.DoesNotContain("https://", page, StringComparison.Ordinal);
        Assert.Contains("open http://localhost:5090 there to see why", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InSetupMode_NothingCanBeSetUpFromTheNetwork()
    {
        using var factory = TestServerFactory.Create(new Dictionary<string, string?> { ["StorageRoot"] = "" });
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/setup/storage") { Content = JsonContent.Create(new { }) };
        request.Headers.Add(FromAddress.Header, Phone);
        using var page = new HttpRequestMessage(HttpMethod.Get, "/setup");
        page.Headers.Add(FromAddress.Header, Phone);

        using var refused = await client.SendAsync(request);
        using var help = await client.SendAsync(page);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Contains("not ready yet", await help.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>A body with a password in it: the refusal must not echo it (the server never read it).</summary>
    private sealed class WatchedContent : HttpContent
    {
        public WatchedContent() => Headers.ContentType = new MediaTypeHeaderValue("application/json");

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync("{\"userName\":\"a\",\"password\":\"secret-password\"}"u8.ToArray()).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
