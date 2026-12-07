using System.Net.Http.Json;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Setup;

namespace PhotoLibrary.Server.Tests.Settings;

/// <summary>
/// The server's random id in <c>server/info</c>. The phone app keeps it, to know that an address still belongs to the
/// same server (and that it does not, when another server answers there).
/// </summary>
public sealed class ServerIdTests
{
    [Fact]
    public async Task ServerInfo_HasAServerId()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var info = await GetInfoAsync(server);

        Assert.NotNull(info.ServerId);
        Assert.NotEqual(Guid.Empty, info.ServerId);
    }

    [Fact]
    public async Task ServerId_IsThereBeforeSetup_AndDoesNotChangeWhenSetupIsDone()
    {
        // It is made at start-up, not at the first request or at setup.
        await using var server = new ApiTestServer();
        var before = await GetInfoAsync(server);

        await server.SetupAsync();
        var after = await GetInfoAsync(server);

        Assert.NotNull(before.ServerId);
        Assert.Equal(before.ServerId, after.ServerId);
    }

    [Fact]
    public async Task ServerId_StaysTheSameAfterARestart()
    {
        // The id lives in the database inside the storage folder, so it moves with the library.
        await using var first = new ApiTestServer();
        await first.SetupAsync();
        var idBefore = (await GetInfoAsync(first)).ServerId;
        Guid? idAfter;

        await using (var second = new ApiTestServer(storageRoot: first.StorageRoot))
        {
            idAfter = (await GetInfoAsync(second)).ServerId;
        }

        Assert.NotNull(idBefore);
        Assert.Equal(idBefore, idAfter);
    }

    [Fact]
    public async Task TwoNewLibraries_HaveDifferentServerIds()
    {
        await using var one = new ApiTestServer();
        await using var other = new ApiTestServer();

        var idOne = (await GetInfoAsync(one)).ServerId;
        var idOther = (await GetInfoAsync(other)).ServerId;

        Assert.NotNull(idOne);
        Assert.NotNull(idOther);
        Assert.NotEqual(idOne, idOther);
    }

    [Fact]
    public async Task ServerInfoInSetupMode_HasNoServerId()
    {
        // No storage folder yet means no database, so there is nowhere to keep an id.
        await using var server = new SetupModeServer();

        var info = await GetInfoAsync(server.Client);

        Assert.Null(info.ServerId);
    }

    [Fact]
    public async Task ServerName_InServerInfo_IsTheSameAsTheProductNameInContracts()
    {
        // The apps compare it with ProductInfo.Name to see "this is a PhotoLibrary server".
        await using var server = new ApiTestServer();

        var info = await GetInfoAsync(server);

        Assert.Equal(ProductInfo.Name, info.Name);
    }

    private static Task<ServerInfoResponse> GetInfoAsync(ApiTestServer server) => GetInfoAsync(server.Client);

    private static async Task<ServerInfoResponse> GetInfoAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info"))!;
}
