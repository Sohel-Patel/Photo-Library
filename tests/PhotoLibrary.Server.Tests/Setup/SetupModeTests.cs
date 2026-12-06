using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Contracts.Setup;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Setup;
using PhotoLibrary.Server.Tests.Auth;
using PhotoLibrary.Server.Thumbnails;

namespace PhotoLibrary.Server.Tests.Setup;

/// <summary>
/// Setup mode: the server starts without StorageRoot, and the setup wizard's first step chooses the folder.
/// Every test uses its own temp config file and temp folders (see <see cref="SetupModeServer"/>).
/// </summary>
public sealed class SetupModeTests
{
    [Fact]
    public async Task NoStorageRoot_StartsInSetupMode()
    {
        await using var server = new SetupModeServer();

        var info = await server.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");

        Assert.NotNull(info);
        Assert.False(info.SetupDone);
        Assert.False(info.StorageReady);
        Assert.Equal("PhotoLibrary", info.Name);
    }

    [Fact]
    public async Task SetupMode_ServesTheWebApp()
    {
        await using var server = new SetupModeServer();

        var response = await server.Client.GetAsync("/setup");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<div id=\"app\">", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SetupMode_OtherApiCalls_Answer503()
    {
        await using var server = new SetupModeServer();

        var login = await server.Client.PostAsJsonAsync("/api/v1/auth/login", new { UserName = "a", Password = "b" });
        var assets = await server.Client.GetAsync("/api/v1/assets");
        var setup = await server.Client.PostAsJsonAsync("/api/v1/setup", new { UserName = "a", Password = "b" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, login.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, assets.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, setup.StatusCode); // the admin comes after the storage folder
        Assert.Contains("choose a storage folder first", await login.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SetupMode_State_HasNoFolderYet()
    {
        await using var server = new SetupModeServer();

        var state = await server.Client.GetFromJsonAsync<SetupStateResponse>("/api/v1/setup/state");

        Assert.NotNull(state);
        Assert.Null(state.StorageRoot);
        Assert.Null(state.Storage);
        Assert.Equal(8, state.MinPasswordLength); // from appsettings.json
        Assert.Equal(Environment.MachineName, state.SuggestedServerName);
    }

    [Fact]
    public async Task SetupMode_Drives_AreListedWithASuggestedFolder()
    {
        await using var server = new SetupModeServer();

        var drives = await server.Client.GetFromJsonAsync<DrivesResponse>("/api/v1/setup/drives");

        var drive = Assert.Single(drives!.Drives);
        Assert.True(drive.IsRecommended);
        Assert.Equal("Fixed", drive.Kind);
        Assert.EndsWith("PhotoLibrary", drive.SuggestedFolder);
    }

    [Fact]
    public async Task SetupMode_CheckFolder_WritesNothing()
    {
        await using var server = new SetupModeServer();

        var response = await server.CheckFolderAsync(server.StorageFolder);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var check = await response.Content.ReadFromJsonAsync<FolderCheckResponse>();
        Assert.True(check!.CanUse);
        Assert.False(check.NeedsConfirmation);
        Assert.Equal(800L * 1024 * 1024 * 1024, check.FreeBytes);
        Assert.False(Directory.Exists(server.StorageFolder));
        Assert.False(File.Exists(server.ConfigFile));
    }

    [Fact]
    public async Task SetupMode_CheckFolder_GivesWarningsInPlainWords()
    {
        await using var server = new SetupModeServer(tempDriveKind: StorageDriveKind.Removable);

        var check = await (await server.CheckFolderAsync(server.StorageFolder)).Content.ReadFromJsonAsync<FolderCheckResponse>();

        Assert.True(check!.NeedsConfirmation);
        var issue = Assert.Single(check.Issues);
        Assert.Equal("RemovableDrive", issue.Code);
        Assert.Equal("Warning", issue.Severity);
        Assert.Contains("USB", issue.Message);
    }

    [Fact]
    public async Task ChooseStorage_MakesFoldersWritesConfigAndAsksForRestart()
    {
        await using var server = new SetupModeServer();
        // Taken before the request: after the restart, the test host throws its services away.
        var stopping = server.Factory.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        var restart = server.Restart;

        var response = await server.ChooseStorageAsync(server.StorageFolder);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var chosen = await response.Content.ReadFromJsonAsync<FolderCheckResponse>();
        Assert.Equal(server.StorageFolder, chosen!.Path);

        // The storage folders exist, and the config file points to the folder.
        var layout = new StorageLayout(server.StorageFolder);
        Assert.All(layout.RequiredFolders, folder => Assert.True(Directory.Exists(folder), $"Missing: {folder}"));
        var config = JsonNode.Parse(await File.ReadAllTextAsync(server.ConfigFile))!;
        Assert.Equal(server.StorageFolder, (string?)config["StorageRoot"]);

        // The host stops after the answer, and Program.cs knows it is a restart (not an end).
        Assert.True(restart.Requested);
        await WaitUntilAsync(() => stopping.IsCancellationRequested);
    }

    [Fact]
    public async Task ChooseStorage_InTests_NeverStartsASecondRealServer()
    {
        // Program.cs runs in tests too. With RestartInProcess=false (set by TestServerFactory) it must end after
        // the stop. A second (normal-mode) server would write its log file into the chosen storage folder.
        await using var server = new SetupModeServer();
        var stopping = server.Factory.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

        Assert.Equal(HttpStatusCode.Accepted, (await server.ChooseStorageAsync(server.StorageFolder)).StatusCode);
        await WaitUntilAsync(() => stopping.IsCancellationRequested);
        await Task.Delay(TimeSpan.FromSeconds(2)); // a second server would have started and logged by now

        Assert.Empty(Directory.GetFiles(new StorageLayout(server.StorageFolder).Logs));
    }

    [Fact]
    public async Task TestServers_NeverRestartInProcess_ButRealServersDo()
    {
        await using var server = new ApiTestServer();
        var options = server.Factory.Services.GetRequiredService<IOptions<PhotoLibraryOptions>>().Value;

        Assert.False(options.RestartInProcess); // set by TestServerFactory

        // The real default, in appsettings.json next to the server.
        var appSettings = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "appsettings.json")))!;
        Assert.True((bool)appSettings["RestartInProcess"]!);
    }

    [Fact]
    public async Task ChooseStorage_BadFolder_WritesNothing()
    {
        await using var server = new SetupModeServer();

        var response = await server.ChooseStorageAsync("photos"); // not a full path

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("full folder path", await ReadPathErrorAsync(response));
        Assert.False(File.Exists(server.ConfigFile));
        Assert.False(server.Restart.Requested);
    }

    [Fact]
    public async Task ChooseStorage_WarningsNotConfirmed_WritesNothing()
    {
        await using var server = new SetupModeServer(tempDriveKind: StorageDriveKind.Removable);

        var response = await server.ChooseStorageAsync(server.StorageFolder, confirmWarnings: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Use this folder anyway", await ReadPathErrorAsync(response));
        Assert.False(Directory.Exists(server.StorageFolder));
        Assert.False(File.Exists(server.ConfigFile));
    }

    [Fact]
    public async Task ChooseStorage_WarningsConfirmed_IsAccepted()
    {
        await using var server = new SetupModeServer(tempDriveKind: StorageDriveKind.Removable);

        var response = await server.ChooseStorageAsync(server.StorageFolder, confirmWarnings: true);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True(File.Exists(server.ConfigFile));
    }

    [Fact]
    public async Task ChooseStorage_WhenStorageRootComesFromElsewhere_IsRefused()
    {
        // StorageRoot is set (to nothing) on the command line, which wins over the config file:
        // writing the config file would not change anything, so the server must say so.
        await using var server = new SetupModeServer(new Dictionary<string, string?> { ["StorageRoot"] = "" });

        var response = await server.ChooseStorageAsync(server.StorageFolder);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("command line", await response.Content.ReadAsStringAsync());
        Assert.False(Directory.Exists(server.StorageFolder));
        Assert.False(File.Exists(server.ConfigFile));
    }

    [Fact]
    public async Task ChooseStorage_ConfigFileNotWritable_Answers500()
    {
        // A file sits where the config folder should be, so the config file cannot be written.
        var blocked = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(blocked)!);
        await File.WriteAllTextAsync(blocked, "not a folder");
        try
        {
            await using var server = new SetupModeServer(configFile: Path.Combine(blocked, "config.json"));

            var response = await server.ChooseStorageAsync(server.StorageFolder);

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Contains("cannot write its config file", await response.Content.ReadAsStringAsync());
            Assert.False(server.Restart.Requested);
        }
        finally
        {
            File.Delete(blocked);
        }
    }

    [Fact]
    public async Task ChooseStorage_SecondTime_IsRefused()
    {
        // A second browser presses "Use this folder" before the restart. Called on the service directly:
        // only the endpoint stops the host, so the server is still there for the second call.
        await using var server = new SetupModeServer();
        var storage = server.Factory.Services.GetRequiredService<StorageChoiceService>();
        var other = Path.Combine(server.Root, "other");

        var first = await storage.ChooseAsync(new ChooseStorageRequest { Path = server.StorageFolder }, CancellationToken.None);
        var second = await storage.ChooseAsync(new ChooseStorageRequest { Path = other }, CancellationToken.None);

        Assert.Equal(StorageChoiceOutcome.Chosen, first.Outcome);
        Assert.Equal(StorageChoiceOutcome.AlreadyChosen, second.Outcome);
        Assert.False(Directory.Exists(other));
        var config = JsonNode.Parse(await File.ReadAllTextAsync(server.ConfigFile))!;
        Assert.Equal(server.StorageFolder, (string?)config["StorageRoot"]); // the first choice stays
    }

    [Fact]
    public async Task AfterRestart_ServerStartsInNormalMode()
    {
        await using var server = new SetupModeServer();
        Assert.Equal(HttpStatusCode.Accepted, (await server.ChooseStorageAsync(server.StorageFolder)).StatusCode);

        // What Program.cs does after the restart: a new host, which reads the config file written by the wizard.
        // (Without the thumbnail job: it could still hold the database open when the test deletes the folder.)
        await using (var normal = TestServerFactory.Create(
            new Dictionary<string, string?> { ["ConfigFile"] = server.ConfigFile },
            services => services.Remove(services.Single(s => s.ImplementationType == typeof(ThumbnailHostedService)))))
        {
            using var client = normal.CreateClient();

            var info = await client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");
            var state = await client.GetFromJsonAsync<SetupStateResponse>("/api/v1/setup/state");

            Assert.True(info!.StorageReady);
            Assert.False(info.SetupDone); // the admin account is the next step
            Assert.Equal(server.StorageFolder, state!.StorageRoot);
            Assert.True(File.Exists(new StorageLayout(server.StorageFolder).DatabaseFile));
        }
    }

    [Fact]
    public async Task NormalMode_StorageEndpoints_Answer409()
    {
        await using var server = new ApiTestServer();

        var drives = await server.Client.GetAsync("/api/v1/setup/drives");
        var check = await server.Client.PostAsJsonAsync("/api/v1/setup/check-folder", new FolderCheckRequest { Path = server.StorageRoot });
        var choose = await server.Client.PostAsJsonAsync("/api/v1/setup/storage", new ChooseStorageRequest { Path = server.StorageRoot });

        Assert.Equal(HttpStatusCode.Conflict, drives.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, check.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, choose.StatusCode);
        Assert.Contains("already chosen", await choose.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SetupState_BeforeSetup_ShowsFolderAndFreeSpace()
    {
        await using var server = new ApiTestServer();

        var state = await server.Client.GetFromJsonAsync<SetupStateResponse>("/api/v1/setup/state");

        Assert.Equal(server.StorageRoot, state!.StorageRoot);
        Assert.NotNull(state.Storage);
        Assert.True(state.Storage.FreeBytes > 0);
        Assert.True(state.Storage.IsExistingLibrary); // the server made its database there at start
    }

    [Fact]
    public async Task SetupState_AfterSetup_Answers409()
    {
        await using var server = new ApiTestServer();
        await server.SetupAsync();

        var response = await server.Client.GetAsync("/api/v1/setup/state");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Tests_NeverReadTheRealConfigFile()
    {
        // Normal-mode and setup-mode test servers both use a temp config file, never the real one of this computer.
        await using var normal = new ApiTestServer();
        await using var setup = new SetupModeServer();

        var normalPath = normal.Factory.Services.GetRequiredService<ConfigFileInfo>().Path;
        var setupPath = setup.Factory.Services.GetRequiredService<ConfigFileInfo>().Path;

        foreach (var path in new[] { normalPath, setupPath })
        {
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), "PhotoLibraryTests"), path);
            Assert.NotEqual(RealConfigFileGuard.RealConfigFile, path, StringComparer.OrdinalIgnoreCase);
        }

        // The second safety net is in place too.
        Assert.Equal(RealConfigFileGuard.NeverUsedConfigFile, Environment.GetEnvironmentVariable("PHOTOLIBRARY_CONFIG_FILE"));
    }

    private static async Task<string> ReadPathErrorAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("errors").GetProperty("path")[0].GetString() ?? "";
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "Timed out waiting.");
            await Task.Delay(20);
        }
    }
}
