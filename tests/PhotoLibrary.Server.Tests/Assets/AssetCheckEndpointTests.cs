using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Server.Tests.Auth;

namespace PhotoLibrary.Server.Tests.Assets;

public sealed class AssetCheckEndpointTests
{
    // Two made-up SHA-256 hashes (64 hex characters each).
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);

    [Fact]
    public async Task Check_without_a_token_returns_401()
    {
        await using var server = new ApiTestServer();

        var response = await server.CheckAssetsAsync(accessToken: null, HashA);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task New_hashes_are_all_missing()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();

        var missing = await CheckOkAsync(server, tokens.AccessToken, HashA, HashB);

        Assert.Equal([HashA, HashB], missing);
    }

    [Fact]
    public async Task Hash_of_a_photo_the_user_has_is_not_missing()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        await server.AddAssetAsync(await MemberIdAsync(server), HashA);

        var missing = await CheckOkAsync(server, tokens.AccessToken, HashA, HashB);

        Assert.Equal([HashB], missing);
    }

    [Fact]
    public async Task Photo_of_another_user_does_not_count()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        var otherUserId = await server.CreateUserAsync("other");
        await server.AddAssetAsync(otherUserId, HashA);

        var missing = await CheckOkAsync(server, tokens.AccessToken, HashA);

        Assert.Equal([HashA], missing); // the admin does not have it, even if "other" does
    }

    [Fact]
    public async Task Photo_in_the_trash_is_not_missing()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        await server.AddAssetAsync(await MemberIdAsync(server), HashA, inTrash: true);

        var missing = await CheckOkAsync(server, tokens.AccessToken, HashA);

        Assert.Empty(missing);
    }

    [Fact]
    public async Task Upper_case_hash_matches_a_stored_photo()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();
        await server.AddAssetAsync(await MemberIdAsync(server), HashA);

        var missing = await CheckOkAsync(server, tokens.AccessToken, HashA.ToUpperInvariant(), HashB.ToUpperInvariant());

        Assert.Equal([HashB], missing); // answered in lower case
    }

    [Fact]
    public async Task Same_hash_twice_is_answered_once()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();

        var missing = await CheckOkAsync(server, tokens.AccessToken, HashA, HashA.ToUpperInvariant(), HashB);

        Assert.Equal([HashA, HashB], missing);
    }

    [Fact]
    public async Task Bad_hash_returns_400()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();

        var response = await server.CheckAssetsAsync(tokens.AccessToken, HashA, "not-a-hash");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("not-a-hash", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Empty_list_returns_400()
    {
        await using var server = new ApiTestServer();
        var tokens = await server.SetupAndLoginAsync();

        var response = await server.CheckAssetsAsync(tokens.AccessToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Too_many_hashes_returns_400()
    {
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?>
        {
            ["MaxHashesPerCheck"] = "2",
        });
        var tokens = await server.SetupAndLoginAsync();

        var response = await server.CheckAssetsAsync(tokens.AccessToken, HashA, HashB, new string('c', 64));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("at most 2", await response.Content.ReadAsStringAsync());
    }

    // ----- Helpers -----

    private static async Task<IReadOnlyList<string>> CheckOkAsync(ApiTestServer server, string accessToken, params string[] hashes)
    {
        var response = await server.CheckAssetsAsync(accessToken, hashes);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AssetCheckResponse>())!.Missing;
    }

    private static Task<Guid> MemberIdAsync(ApiTestServer server) => server.GetUserIdAsync(ApiTestServer.MemberName);
}
