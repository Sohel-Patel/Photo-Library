using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Server.Settings;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Tests.Uploads;

namespace PhotoLibrary.Server.Tests.Settings;

/// <summary>The wizard's server name and storage limit: sent with the admin account, saved with it, used by the server.</summary>
public sealed class SetupChoicesTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Fact]
    public async Task Setup_SavesServerNameAndStorageLimit()
    {
        await using var server = new ApiTestServer();

        var response = await server.SetupAsync(serverName: "  Family photos ", maxStorageGb: 250);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var saved = await ReadSettingsAsync(server);
        Assert.Equal("Family photos", saved[ServerSettingKeys.ServerName]); // spaces around the name are removed
        Assert.Equal("250", saved[ServerSettingKeys.MaxStorageGb]);
    }

    [Fact]
    public async Task Setup_WithoutServerName_UsesComputerName()
    {
        await using var server = new ApiTestServer();

        await server.SetupAsync(serverName: null);

        var saved = await ReadSettingsAsync(server);
        Assert.Equal(Environment.MachineName, saved[ServerSettingKeys.ServerName]);
    }

    [Fact]
    public async Task Setup_WithoutStorageLimit_SavesNoLimit()
    {
        await using var server = new ApiTestServer();

        await server.SetupAsync(maxStorageGb: null);

        var saved = await ReadSettingsAsync(server);
        Assert.False(saved.ContainsKey(ServerSettingKeys.MaxStorageGb));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Line one\nLine two")] // a line break would break the top bar and the log
    public async Task Setup_EmptyOrBadServerName_IsRefused(string name)
    {
        await using var server = new ApiTestServer();

        var response = await server.SetupAsync(serverName: name);

        await AssertRefusedAndNothingSavedAsync(server, response, field: "serverName");
    }

    [Fact]
    public async Task Setup_TooLongServerName_IsRefused()
    {
        await using var server = new ApiTestServer();

        var response = await server.SetupAsync(serverName: new string('x', 51)); // the limit is 50

        await AssertRefusedAndNothingSavedAsync(server, response, field: "serverName");
    }

    [Fact]
    public async Task Setup_ServerNameOf50Characters_IsAccepted()
    {
        await using var server = new ApiTestServer();

        var response = await server.SetupAsync(serverName: new string('x', 50));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Setup_StorageLimitBelowOne_IsRefused(int gigabytes)
    {
        await using var server = new ApiTestServer();

        var response = await server.SetupAsync(maxStorageGb: gigabytes);

        await AssertRefusedAndNothingSavedAsync(server, response, field: "maxStorageGb");
    }

    [Fact]
    public async Task Setup_WithBadNameAndGoodPassword_CanBeRetried()
    {
        // A refused wizard choice must not use up the one-time setup.
        await using var server = new ApiTestServer();
        await server.SetupAsync(serverName: "");

        var retry = await server.SetupAsync(serverName: "Home");

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
    }

    [Fact]
    public async Task StorageLimitInConfig_CannotBeChangedByWizard()
    {
        // The config file (here: a setting) decides. A value sent by the wizard would never be used, so it is refused.
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?> { ["MaxStorageGb"] = "100" });

        var response = await server.SetupAsync(maxStorageGb: 5);

        var error = await AssertRefusedAndNothingSavedAsync(server, response, field: "maxStorageGb");
        Assert.Contains("config file", error);
    }

    [Fact]
    public async Task StorageLimitInConfig_StillApplies_WhenWizardSendsNoLimit()
    {
        await using var server = new ApiTestServer(extraSettings: new Dictionary<string, string?> { ["MaxStorageGb"] = "100" });
        await server.SetupAsync(maxStorageGb: null);

        var effective = await GetEffectiveLimitAsync(server);

        Assert.Equal(100, effective);
    }

    [Fact]
    public async Task StorageLimitFromWizard_IsUsedByTheServer()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync(maxStorageGb: 250);

        Assert.Equal(250, await GetEffectiveLimitAsync(server));
    }

    [Fact]
    public async Task StorageLimitFromWizard_StopsUploadsWhenFull()
    {
        await using var server = new ApiTestServer();
        Assert.Equal(HttpStatusCode.Created, (await server.SetupAsync(maxStorageGb: 1)).StatusCode);
        var tokens = await server.LoginOkAsync();
        var otherUserId = await server.CreateUserAsync("other");
        await server.AddAssetAsync(otherUserId, new string('a', 64), sizeBytes: Gb); // 1 GB stored: the limit is reached
        var tus = new TusTestClient(server.Client, tokens.AccessToken);

        var response = await tus.CreateForAsync(RandomNumberGenerator.GetBytes(300 * 1024));

        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
        Assert.Contains("server is full", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ServerInfo_ShowsServerNameAfterSetup()
    {
        await using var server = new ApiTestServer();
        var before = await server.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");
        await server.SetupAsync(serverName: "Family photos");

        var after = await server.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");

        Assert.Null(before!.ServerName); // nobody has named it yet
        Assert.Equal("Family photos", after!.ServerName);
        Assert.Equal("PhotoLibrary", after.Name); // the app's own name does not change
    }

    [Fact]
    public async Task ServerName_IsKeptAfterRestart()
    {
        // The name lives in the database inside the storage folder, so it moves with the library.
        await using var first = new ApiTestServer();
        await first.SetupAsync(serverName: "Family photos");
        string? nameAfterRestart;

        await using (var second = new ApiTestServer(storageRoot: first.StorageRoot))
        {
            nameAfterRestart = (await second.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info"))!.ServerName;
        }

        Assert.Equal("Family photos", nameAfterRestart);
    }

    // ----- Helpers -----

    private static Task<Dictionary<string, string>> ReadSettingsAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((db, _) => db.ServerSettings.ToDictionaryAsync(s => s.Key, s => s.Value));

    private static Task<int?> GetEffectiveLimitAsync(ApiTestServer server) =>
        server.WithDatabaseAsync((_, services) =>
            ((ServerSettingsService)services.GetService(typeof(ServerSettingsService))!)
                .GetEffectiveMaxStorageGbAsync(CancellationToken.None));

    /// <summary>400 with an error for the field, and neither the account nor any setting was saved. Returns the error text.</summary>
    private static async Task<string> AssertRefusedAndNothingSavedAsync(ApiTestServer server, HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains(field, problem!.Errors.Keys);
        Assert.Equal(0, await server.WithDatabaseAsync((db, _) => db.Users.CountAsync()));
        // None of the wizard's choices was saved. The server's own id and its key's fingerprint are not among them: they are saved at start-up, before setup.
        var saved = await ReadSettingsAsync(server);
        Assert.DoesNotContain(saved.Keys, key => key != ServerSettingKeys.ServerId && key != ServerSettingKeys.KeyFingerprint);
        return string.Join(" ", problem.Errors[field]);
    }
}
