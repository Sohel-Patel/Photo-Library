using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Admin;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Networking;

/// <summary>The setup wizard's last page asks the server where to open it on the phone (a fake network is used).</summary>
public sealed class PhoneAddressEndpointTests
{
    private const string Path = "/api/v1/admin/phone-addresses";

    private static readonly NetworkAdapterInfo WiFi = new("Wi-Fi", true, false, true, [IPAddress.Parse("192.168.1.20")]);
    private static readonly NetworkAdapterInfo Cable = new("Ethernet", true, false, true, [IPAddress.Parse("10.0.0.7")]);
    private static readonly NetworkAdapterInfo HyperV = new("vEthernet", true, false, false, [IPAddress.Parse("172.20.0.1")]);

    private static Action<IServiceCollection> FakeNetwork(params NetworkAdapterInfo[] adapters) =>
        services => services.AddSingleton<Func<IReadOnlyList<NetworkAdapterInfo>>>(() => adapters);

    [Fact]
    public async Task PhoneAddresses_NeedALogin()
    {
        await using var server = new ApiTestServer(configureServices: FakeNetwork(WiFi));

        var response = await server.GetAsync(Path, accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PhoneAddresses_NeedAdmin()
    {
        await using var server = new ApiTestServer(configureServices: FakeNetwork(WiFi));
        await server.CreateUserAsync("other", "another long password");
        var login = await server.LoginAsync("other", "another long password");
        var tokens = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;

        var response = await server.GetAsync(Path, tokens.AccessToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PhoneAddresses_ShowNetworkLinks()
    {
        await using var server = new ApiTestServer(configureServices: FakeNetwork(WiFi, Cable, HyperV));
        var tokens = await server.SetupAndLoginAdminAsync();

        var answer = await GetAddressesAsync(server, tokens);

        Assert.Equal(["http://192.168.1.20:5080", "http://10.0.0.7:5080"], answer.Addresses); // the virtual adapter is skipped
        Assert.True(answer.ListenOnNetwork);
        Assert.Equal(5080, answer.Port);
    }

    [Fact]
    public async Task PhoneAddresses_WithoutNetwork_AreEmpty()
    {
        await using var server = new ApiTestServer(configureServices: FakeNetwork());
        var tokens = await server.SetupAndLoginAdminAsync();

        var answer = await GetAddressesAsync(server, tokens);

        Assert.Empty(answer.Addresses);
        Assert.True(answer.ListenOnNetwork); // the server would listen, but there is no home network to listen on
    }

    [Fact]
    public async Task PhoneAddresses_ListenOnNetworkFalse_SaysThisComputerOnly()
    {
        await using var server = new ApiTestServer(
            extraSettings: new Dictionary<string, string?> { ["ListenOnNetwork"] = "false" },
            configureServices: FakeNetwork(WiFi));
        var tokens = await server.SetupAndLoginAdminAsync();

        var answer = await GetAddressesAsync(server, tokens);

        Assert.Empty(answer.Addresses); // a phone cannot open the server, so no address is offered
        Assert.False(answer.ListenOnNetwork);
    }

    private static async Task<PhoneAddressesResponse> GetAddressesAsync(ApiTestServer server, TokenResponse tokens)
    {
        var response = await server.GetAsync(Path, tokens.AccessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PhoneAddressesResponse>())!;
    }
}
