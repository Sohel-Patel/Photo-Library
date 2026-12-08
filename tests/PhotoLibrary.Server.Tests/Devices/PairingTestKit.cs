using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Server.Devices;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Devices;

/// <summary>Short helpers so each pairing test reads like a list of steps.</summary>
internal static class PairingTestKit
{
    public static readonly NetworkAdapterInfo WiFi = new("Wi-Fi", true, false, true, [IPAddress.Parse("192.168.1.20")]);

    /// <summary>A pretend network (the test server finds the addresses on it, as it would on a real computer).</summary>
    public static Action<IServiceCollection> FakeNetwork(params NetworkAdapterInfo[] adapters) =>
        services => services.AddSingleton<Func<IReadOnlyList<NetworkAdapterInfo>>>(() => adapters);

    /// <summary>A server with a home network (192.168.1.20) and a pretend name lookup.</summary>
    public static ApiTestServer NewServer(
        IDictionary<string, string?>? extraSettings = null,
        Dictionary<string, IPAddress[]>? names = null,
        params NetworkAdapterInfo[] adapters) =>
        new(extraSettings: WithHighPairLimit(extraSettings), configureServices: services =>
        {
            FakeNetwork(adapters.Length > 0 ? adapters : [WiFi])(services);
            services.AddSingleton<IHostNameResolver>(new FakeResolver(names));
        });

    /// <summary>
    /// Most tests send many pair requests to one server, so they run with a high limit; the tests of the limit itself set their own.
    /// </summary>
    private static Dictionary<string, string?> WithHighPairLimit(IDictionary<string, string?>? settings)
    {
        var all = new Dictionary<string, string?>(settings ?? new Dictionary<string, string?>());
        all.TryAdd("Auth:PairAttemptsPerMinute", "1000");
        return all;
    }

    public static Task<HttpResponseMessage> SendAsync(
        ApiTestServer server, HttpMethod method, string path, string? accessToken = null, object? body = null, string? host = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType());
        }
        if (host is not null)
        {
            request.Headers.Host = host; // "the address the web page was opened with"
        }
        return server.Client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> CreateCodeAsync(ApiTestServer server, TokenResponse tokens, string? host = null) =>
        SendAsync(server, HttpMethod.Post, "/api/v1/devices/pairing-codes", tokens.AccessToken, host: host);

    /// <summary>Makes a code and fails the test if the server refuses.</summary>
    public static async Task<PairingCodeResponse> MakeCodeAsync(ApiTestServer server, TokenResponse tokens, string? host = null)
    {
        var response = await CreateCodeAsync(server, tokens, host);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PairingCodeResponse>())!;
    }

    /// <summary>The secret part of the QR text: the value after "code=".</summary>
    public static string CodeOf(PairingCodeResponse made)
    {
        const string marker = "&code=";
        var start = made.PairingLink.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var end = made.PairingLink.IndexOf('&', start);
        return end < 0 ? made.PairingLink[start..] : made.PairingLink[start..end];
    }

    public static Task<HttpResponseMessage> PairAsync(ApiTestServer server, string code, string deviceName = "Galaxy S21 FE") =>
        SendAsync(server, HttpMethod.Post, "/api/v1/devices/pair", body: new PairRequest { Code = code, DeviceName = deviceName });

    /// <summary>Pairs a phone and fails the test if the server refuses.</summary>
    public static async Task<PairResponse> PairOkAsync(ApiTestServer server, string code, string deviceName = "Galaxy S21 FE")
    {
        var response = await PairAsync(server, code, deviceName);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PairResponse>())!;
    }

    public static async Task<PairingCodeStatusResponse> StatusAsync(ApiTestServer server, TokenResponse tokens, Guid codeId)
    {
        var response = await SendAsync(server, HttpMethod.Get, $"/api/v1/devices/pairing-codes/{codeId}", tokens.AccessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PairingCodeStatusResponse>())!;
    }

    /// <summary>The text of a problem answer (the "title" of the 401 / 409 answers).</summary>
    public static async Task<string?> ProblemTitleAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("title").GetString();

    /// <summary>A made-up name lookup: names that are not in the list are not known.</summary>
    private sealed class FakeResolver(Dictionary<string, IPAddress[]>? names) : IHostNameResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(names is not null && names.TryGetValue(host, out var found) ? found : []);
    }
}
