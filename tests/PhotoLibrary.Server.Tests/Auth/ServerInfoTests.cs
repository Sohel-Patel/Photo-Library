using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.Server.Tests.Auth;

/// <summary>GET /api/v1/server/info: the first thing the apps ask, also before login and before setup.</summary>
public sealed class ServerInfoTests
{
    [Fact]
    public async Task ServerInfo_BeforeSetup_SaysSetupIsNotDone()
    {
        await using var server = new ApiTestServer();

        var info = await server.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");

        Assert.False(info!.SetupDone);
        Assert.True(info.StorageReady); // normal mode: the storage folder is known
    }

    [Fact]
    public async Task ServerInfo_AfterSetup_SaysSetupIsDone()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var info = await server.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");

        Assert.True(info!.SetupDone);
    }

    [Fact]
    public async Task ServerInfo_WorksWithoutLogin_AndGivesNameAndShortVersion()
    {
        await using var server = new ApiTestServer();

        var response = await server.GetAsync("/api/v1/server/info", accessToken: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var info = await response.Content.ReadFromJsonAsync<ServerInfoResponse>();
        Assert.Equal("PhotoLibrary", info!.Name);
        Assert.NotEmpty(info.Version);
        Assert.DoesNotContain("+", info.Version); // no git commit in the version the apps see
    }
}
