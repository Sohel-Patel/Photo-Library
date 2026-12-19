using System.Net;
using System.Text.Json.Nodes;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Server.Tests.Setup;

/// <summary>
/// Task 4.2a: the setup wizard's storage step makes the library marker and writes the same library id into the config
/// file, together with StorageRoot. Every test uses its own temp folders (see <see cref="SetupModeServer"/>).
/// </summary>
public class SetupLibraryMarkerTests
{
    private const string ExistingId = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task ChooseStorage_NewFolder_GetsAMarker_AndTheConfigGetsTheSameId()
    {
        await using var server = new SetupModeServer();

        var response = await server.ChooseStorageAsync(server.StorageFolder);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var marker = await LibraryMarker.ReadAsync(new StorageLayout(server.StorageFolder), CancellationToken.None);
        Assert.Equal(MarkerState.Found, marker.State);
        Assert.True(LibraryMarker.IsValidId(marker.Marker!.LibraryId));

        var config = JsonNode.Parse(await File.ReadAllTextAsync(server.ConfigFile))!;
        Assert.Equal(server.StorageFolder, (string?)config["StorageRoot"]);
        Assert.Equal(marker.Marker.LibraryId, (string?)config["LibraryId"]);
    }

    [Fact]
    public async Task ChooseStorage_FolderWithAMarker_KeepsItsOwnId()
    {
        // An existing library (for example a copied one) is chosen: it must keep its id, never get a second one.
        await using var server = new SetupModeServer();
        var layout = new StorageLayout(server.StorageFolder);
        Directory.CreateDirectory(layout.Data);
        await File.WriteAllTextAsync(layout.DatabaseFile, "pretend database");
        await LibraryMarker.CreateAsync(layout, ExistingId, DateTime.UtcNow, CancellationToken.None);
        var before = await File.ReadAllTextAsync(layout.MarkerFile);

        var response = await server.ChooseStorageAsync(server.StorageFolder, confirmWarnings: true);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(before, await File.ReadAllTextAsync(layout.MarkerFile));
        var config = JsonNode.Parse(await File.ReadAllTextAsync(server.ConfigFile))!;
        Assert.Equal(ExistingId, (string?)config["LibraryId"]);
    }

    [Fact]
    public async Task ChooseStorage_OldLibraryWithoutMarker_GetsOne()
    {
        // A library from before task 4.2 (like .devdata; here only a temp folder that looks like it).
        await using var server = new SetupModeServer();
        var layout = new StorageLayout(server.StorageFolder);
        Directory.CreateDirectory(layout.Data);
        await File.WriteAllTextAsync(layout.DatabaseFile, "pretend database");

        var response = await server.ChooseStorageAsync(server.StorageFolder, confirmWarnings: true);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var marker = await LibraryMarker.ReadAsync(layout, CancellationToken.None);
        var config = JsonNode.Parse(await File.ReadAllTextAsync(server.ConfigFile))!;
        Assert.Equal(marker.Marker!.LibraryId, (string?)config["LibraryId"]);
        Assert.Equal("pretend database", await File.ReadAllTextAsync(layout.DatabaseFile)); // the library itself is untouched
    }

    [Fact]
    public async Task ChooseStorage_BrokenMarker_IsRefused_AndNothingIsMadeOrWritten()
    {
        await using var server = new SetupModeServer();
        var layout = new StorageLayout(server.StorageFolder);
        Directory.CreateDirectory(layout.Root);
        await File.WriteAllTextAsync(layout.MarkerFile, "{ broken");

        var response = await server.ChooseStorageAsync(server.StorageFolder, confirmWarnings: true);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("library marker file", await response.Content.ReadAsStringAsync());
        Assert.Equal("{ broken", await File.ReadAllTextAsync(layout.MarkerFile)); // never replaced by a new id
        Assert.Equal([layout.MarkerFile], Directory.GetFileSystemEntries(layout.Root)); // no library folders made
        Assert.False(File.Exists(server.ConfigFile));
        Assert.False(server.Restart.Requested);
    }

    [Fact]
    public async Task ChooseStorage_WhenLibraryIdComesFromElsewhere_IsRefused()
    {
        // LibraryId on the command line wins over the config file: the wizard's id would never be read, so it says so.
        await using var server = new SetupModeServer(new Dictionary<string, string?> { ["LibraryId"] = "" });

        var response = await server.ChooseStorageAsync(server.StorageFolder);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("LibraryId is set by the command line", await response.Content.ReadAsStringAsync());
        Assert.False(Directory.Exists(server.StorageFolder));
        Assert.False(File.Exists(server.ConfigFile));
    }
}
