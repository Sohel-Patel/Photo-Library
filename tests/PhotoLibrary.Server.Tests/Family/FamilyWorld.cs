using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Core.Tests;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Devices;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Devices;
using PhotoLibrary.Server.Thumbnails;
using static PhotoLibrary.Server.Tests.Thumbnails.ThumbnailTestData;

namespace PhotoLibrary.Server.Tests.Family;

/// <summary>
/// A small family for the tests of task 4.6d: the admin, the member "member" with one real photo (thumbnails made), and a
/// second member "other" with one photo. The server has a home network address, so pairing codes and invites can be made.
/// </summary>
internal sealed class FamilyWorld : IAsyncDisposable
{
    public const string OtherName = "other";
    public const string OtherPassword = "another long password";

    private FamilyWorld(ApiTestServer server) => Server = server;

    public ApiTestServer Server { get; }

    public TokenResponse Admin { get; private set; } = null!;

    public TokenResponse Member { get; private set; } = null!;

    public TokenResponse Other { get; private set; } = null!;

    public Guid MemberId { get; private set; }

    public Guid OtherId { get; private set; }

    /// <summary>The member's photo: its id, its file name and its signed links (made by the real API, as the web page gets them).</summary>
    public Guid MemberPhotoId { get; private set; }

    public string MemberPhotoName { get; } = "SecretBirthday.jpg";

    public AssetUrls MemberUrls { get; private set; } = null!;

    public Guid OtherPhotoId { get; private set; }

    public static async Task<FamilyWorld> StartAsync(IDictionary<string, string?>? settings = null)
    {
        var family = new FamilyWorld(PairingTestKit.NewServer(settings));
        var server = family.Server;
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync()).StatusCode);
        family.Admin = await server.LoginAdminOkAsync();
        family.MemberId = await server.EnsureMemberAsync();
        family.Member = await server.LoginOkAsync();
        family.OtherId = await server.CreateUserAsync(OtherName, OtherPassword);
        family.Other = await LoginAsync(server, OtherName, OtherPassword);

        family.MemberPhotoId = await AddAssetAsync(server, TestImages.Jpeg(800, 600), relativePath: $"library/member/2026/12/{family.MemberPhotoName}");
        family.OtherPhotoId = await AddAssetAsync(server, TestImages.Jpeg(640, 480), relativePath: $"library/{OtherName}/2026/12/OtherHoliday.jpg", ownerName: OtherName);
        await server.WithDatabaseAsync((_, services) =>
            services.GetRequiredService<ThumbnailService>().ProcessBatchAsync(CancellationToken.None));
        family.MemberUrls = await family.LoadMemberUrlsAsync(family.Member);
        return family;
    }

    public static async Task<TokenResponse> LoginAsync(ApiTestServer server, string name, string password, string client = LoginClients.Web)
    {
        var response = await server.Client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest { UserName = name, Password = password, DeviceName = "Test phone", Client = client });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    /// <summary>What the member's web page does: asks for the month and gets signed links.</summary>
    public async Task<AssetUrls> LoadMemberUrlsAsync(TokenResponse token)
    {
        var month = DateTime.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var response = await Server.GetAsync($"/api/v1/assets?month={month}", token.AccessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = (await response.Content.ReadFromJsonAsync<AssetPageResponse>())!;
        return page.Items.Single(i => i.Id == MemberPhotoId).Urls;
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, TokenResponse? token, object? body = null) =>
        PairingTestKit.SendAsync(Server, method, path, token?.AccessToken, body);

    /// <summary>The service that turns accounts off and signs phones out (the same one the admin's pages will call).</summary>
    public Task<T> WithAccountsAsync<T>(Func<AccountStateService, Task<T>> action) =>
        Server.WithDatabaseAsync((_, services) => action(services.GetRequiredService<AccountStateService>()));

    public static async Task<string?> ReasonAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.TryGetProperty(AuthReasons.FieldName, out var reason) ? reason.GetString() : null;
    }

    public ValueTask DisposeAsync() => Server.DisposeAsync();
}
