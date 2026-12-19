using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Server.Tests.Library;

/// <summary>
/// Task 4.2b: the server asks "is this folder the right library?" before it opens anything. Good answers start normally
/// (and write the marker and the id when they must); every refusal puts the server into "library not found" mode, which
/// creates nothing. All folders are temp folders (see <see cref="LibraryTestServer"/>).
/// </summary>
public class LibraryStartTests
{
    private const string IdX = "0123456789abcdef0123456789abcdef";
    private const string IdY = "fedcba9876543210fedcba9876543210";

    // ---- good answers: start normally ----

    [Fact]
    public async Task NewFolder_NoId_StartsNormally_AndGetsAMarker_AndTheConfigGetsTheSameId()
    {
        await using var test = new LibraryTestServer();

        test.Start();

        var info = await test.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");
        Assert.True(info!.StorageReady);
        Assert.NotNull(info.ServerId);
        var marker = await LibraryMarker.ReadAsync(test.Layout, CancellationToken.None);
        Assert.Equal(MarkerState.Found, marker.State);
        Assert.Equal(marker.Marker!.LibraryId, test.ConfigValue("LibraryId"));
        Assert.Equal(test.StorageFolder, test.ConfigValue("StorageRoot")); // the other settings stay
    }

    [Fact]
    public async Task RightLibrary_MarkerAndConfigAgree_StartsNormally_AndNothingIsChanged()
    {
        await using var test = new LibraryTestServer();
        test.Start();
        await test.StopAsync();
        var markerBefore = await File.ReadAllTextAsync(test.Layout.MarkerFile);
        var configBefore = await File.ReadAllTextAsync(test.ConfigFile);

        test.Start();

        var info = await test.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");
        Assert.True(info!.StorageReady);
        Assert.Equal(markerBefore, await File.ReadAllTextAsync(test.Layout.MarkerFile));
        Assert.Equal(configBefore, await File.ReadAllTextAsync(test.ConfigFile));
    }

    [Fact]
    public async Task FolderWithAMarker_ConfigHasNoId_AdoptsTheId_AndStartsNormally()
    {
        await using var test = new LibraryTestServer();
        test.Start();
        await test.StopAsync();
        var folderId = (await LibraryMarker.ReadAsync(test.Layout, CancellationToken.None)).Marker!.LibraryId;
        File.WriteAllText(test.ConfigFile, $$"""{ "StorageRoot": "{{test.StorageFolder.Replace("\\", "\\\\")}}" }"""); // the id is gone

        test.Start();

        var info = await test.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");
        Assert.True(info!.StorageReady);
        Assert.Equal(folderId, test.ConfigValue("LibraryId"));
    }

    [Fact]
    public async Task OldLibraryWithoutMarker_ConfigHasNoId_GetsAMarker_AndTheId_AndStartsNormally()
    {
        await using var test = new LibraryTestServer();
        test.Start();
        await test.StopAsync();
        File.Delete(test.Layout.MarkerFile); // a library from before markers: it has its database but no marker
        File.WriteAllText(test.ConfigFile, $$"""{ "StorageRoot": "{{test.StorageFolder.Replace("\\", "\\\\")}}" }""");
        var databaseBefore = new FileInfo(test.Layout.DatabaseFile).Length > 0;

        test.Start();

        var info = await test.Client.GetFromJsonAsync<ServerInfoResponse>("/api/v1/server/info");
        Assert.True(info!.StorageReady);
        Assert.True(databaseBefore);
        var marker = await LibraryMarker.ReadAsync(test.Layout, CancellationToken.None);
        Assert.Equal(MarkerState.Found, marker.State);
        Assert.Equal(marker.Marker!.LibraryId, test.ConfigValue("LibraryId"));
    }

    // ---- refusals: "library not found" mode ----

    [Fact]
    public async Task MissingFolder_WithAnId_IsRefused_AndNothingIsCreated()
    {
        await using var test = new LibraryTestServer(IdX);
        var configBefore = await File.ReadAllTextAsync(test.ConfigFile);

        test.Start();

        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.NotFound);
        Assert.False(Directory.Exists(test.StorageFolder)); // not even the folder itself
        Assert.Equal(configBefore, await File.ReadAllTextAsync(test.ConfigFile));
    }

    [Fact]
    public async Task EmptyFolder_WithAnId_IsRefused_AndStaysEmpty()
    {
        await using var test = new LibraryTestServer(IdX);
        Directory.CreateDirectory(test.StorageFolder);

        test.Start();

        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.NotFound);
        Assert.Empty(Directory.EnumerateFileSystemEntries(test.StorageFolder));
    }

    [Fact]
    public async Task FolderWithOtherFiles_WithAnId_IsRefused_AndNothingIsAdded()
    {
        await using var test = new LibraryTestServer(IdX);
        Directory.CreateDirectory(test.StorageFolder);
        await File.WriteAllTextAsync(Path.Combine(test.StorageFolder, "holiday.txt"), "not a library");
        var before = LibraryTestServer.Snapshot(test.StorageFolder);

        test.Start();

        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.NotFound);
        Assert.Equal(before, LibraryTestServer.Snapshot(test.StorageFolder));
    }

    [Fact]
    public async Task AnotherLibrary_IsRefused_AndNothingInItChanges()
    {
        await using var test = new LibraryTestServer(IdX);
        await LibraryTestServer.MakeLibraryFolderAsync(test.StorageFolder, IdY);
        var before = LibraryTestServer.Snapshot(test.StorageFolder);
        var markerBefore = await File.ReadAllTextAsync(test.Layout.MarkerFile);

        test.Start();

        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.OtherLibrary);
        Assert.Equal(before, LibraryTestServer.Snapshot(test.StorageFolder));
        Assert.Equal(markerBefore, await File.ReadAllTextAsync(test.Layout.MarkerFile));
        Assert.Equal(IdX, test.ConfigValue("LibraryId")); // the config is not "fixed" to match the folder
    }

    [Theory]
    [InlineData(null)]
    [InlineData(IdX)]
    public async Task BrokenMarker_IsRefused_WithOrWithoutAnId_AndIsNeverReplaced(string? configuredId)
    {
        await using var test = new LibraryTestServer(configuredId);
        Directory.CreateDirectory(test.StorageFolder);
        await File.WriteAllTextAsync(test.Layout.MarkerFile, "{ this is not json");
        var before = LibraryTestServer.Snapshot(test.StorageFolder);

        test.Start();

        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.BrokenMarker);
        Assert.Equal(before, LibraryTestServer.Snapshot(test.StorageFolder));
        Assert.Equal("{ this is not json", await File.ReadAllTextAsync(test.Layout.MarkerFile));
        Assert.Equal(configuredId, test.ConfigValue("LibraryId")); // no id was made up
    }

    [Fact]
    public async Task InLibraryNotFoundMode_EveryOtherApiAddress_Answers503_ButTheWebPageLoads()
    {
        await using var test = new LibraryTestServer(IdX);
        test.Start();

        foreach (var address in new[] { "/api/v1/auth/me", "/api/v1/timeline/buckets", "/api/v1/server/status", "/api/v1/setup/state" })
        {
            var response = await test.Client.GetAsync(address);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }

        var page = await test.Client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("text/html", page.Content.Headers.ContentType!.ToString());
    }

    [Fact]
    public async Task InLibraryNotFoundMode_ServerInfo_Answers503_NeverA200WithoutAnId()
    {
        await using var test = new LibraryTestServer(IdX);
        test.Start();

        var response = await test.Client.GetAsync("/api/v1/server/info");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("1", response.Headers.GetValues("Retry-After").Single()); // the test's 1-second look-again time
    }

    // ---- the disk comes back ----

    [Fact]
    public async Task DiskComesBack_FolderMovedAwayAndBack_TheServerAsksForAStartByItself()
    {
        await using var test = new LibraryTestServer(IdX);
        var away = Path.Combine(test.Root, "away"); // the library, while the "disk" is not connected
        await LibraryTestServer.MakeLibraryFolderAsync(away, IdX);
        test.Start();
        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.NotFound);
        Assert.False(test.Restart.Requested);

        Directory.Move(away, test.StorageFolder); // the disk is plugged in

        await WaitUntilAsync(() => test.Restart.Requested);
        Assert.True(test.Restart.Requested);
    }

    [Fact]
    public async Task StillNotThere_TheServerKeepsLooking_AndDoesNotRestart()
    {
        await using var test = new LibraryTestServer(IdX);
        test.Start();

        await Task.Delay(TimeSpan.FromSeconds(3.5)); // three looks at one second each

        Assert.False(test.Restart.Requested);
        Assert.False(Directory.Exists(test.StorageFolder));
        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.NotFound);
    }

    [Fact]
    public async Task ReasonChanges_ThePageShowsTheNewReason()
    {
        await using var test = new LibraryTestServer(IdX);
        test.Start();
        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.NotFound);

        await LibraryTestServer.MakeLibraryFolderAsync(test.StorageFolder, IdY); // a disk arrives, but it is another library

        await WaitUntilAsync(async () => (await ReadProblemAsync(test)).Reason == LibraryProblemTexts.OtherLibrary);
        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.OtherLibrary);
    }

    [Fact]
    public async Task AnotherLibraryIsReplacedByTheRightOne_TheServerAsksForAStart()
    {
        await using var test = new LibraryTestServer(IdX);
        await LibraryTestServer.MakeLibraryFolderAsync(test.StorageFolder, IdY);
        test.Start();
        await AssertLibraryNotFoundAsync(test, LibraryProblemTexts.OtherLibrary);

        File.Delete(test.Layout.MarkerFile);
        await LibraryMarker.CreateAsync(test.Layout, IdX, DateTime.UtcNow, CancellationToken.None);

        await WaitUntilAsync(() => test.Restart.Requested);
        Assert.True(test.Restart.Requested);
    }

    // ---- settings that are wrong ----

    [Fact]
    public async Task BadLibraryId_InTheConfig_StopsTheStartWithTheClearMessage_NotWithTheLibraryNotFoundPage()
    {
        await using var test = new LibraryTestServer("not-a-real-id");
        Directory.CreateDirectory(test.StorageFolder);

        var error = TestServerFactory.AssertStartFails<Microsoft.Extensions.Options.OptionsValidationException>(
            new Dictionary<string, string?> { ["ConfigFile"] = test.ConfigFile });

        Assert.Contains("LibraryId", error.Message);
    }

    // ---- helpers ----

    private static async Task<LibraryNotFoundResponse> ReadProblemAsync(LibraryTestServer test)
    {
        var response = await test.Client.GetAsync("/api/v1/server/info");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LibraryNotFoundResponse>())!;
    }

    private static async Task AssertLibraryNotFoundAsync(LibraryTestServer test, string reason)
    {
        var problem = await ReadProblemAsync(test);
        Assert.Equal(reason, problem.Reason);
        Assert.Equal(test.StorageFolder, problem.StorageRoot);
        Assert.Contains(test.StorageFolder, problem.Explanation);
        Assert.NotEmpty(problem.Steps);
    }

    private static Task WaitUntilAsync(Func<bool> condition) => WaitUntilAsync(() => Task.FromResult(condition()));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < until && !await condition())
        {
            await Task.Delay(100);
        }
    }
}
