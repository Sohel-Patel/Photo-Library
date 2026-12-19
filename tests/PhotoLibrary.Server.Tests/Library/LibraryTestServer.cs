using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Setup;

namespace PhotoLibrary.Server.Tests.Library;

/// <summary>
/// A test server with a StorageRoot (so it is NOT in setup mode), for the library check of task 4.2b. Everything it may
/// touch is inside one temp folder: its own config file and the storage folder. Never the real config, never .devdata.
/// The server looks at the library every second (instead of every 30) so the "disk comes back" tests are quick.
/// </summary>
internal sealed class LibraryTestServer : IAsyncDisposable
{
    public LibraryTestServer(string? libraryId = null, bool writeConfigFile = true, string? storageFolder = null)
    {
        Directory.CreateDirectory(Root);
        StorageFolder = storageFolder ?? Path.Combine(Root, "storage");
        ConfigFile = Path.Combine(Root, "config", "config.json");

        // The config file is made by the test, like an installed server's file: StorageRoot (and maybe LibraryId) in it.
        if (writeConfigFile)
        {
            var config = new JsonObject { ["StorageRoot"] = StorageFolder };
            if (libraryId is not null)
            {
                config["LibraryId"] = libraryId;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(ConfigFile)!);
            File.WriteAllText(ConfigFile, config.ToJsonString());
        }
    }

    /// <summary>One temp folder for everything this test may write.</summary>
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

    public string StorageFolder { get; }

    public string ConfigFile { get; }

    public WebApplicationFactory<Program>? Factory { get; private set; }

    public HttpClient Client { get; private set; } = null!;

    /// <summary>Taken once at the start: after the server stopped itself its services are disposed.</summary>
    public ServerRestart Restart { get; private set; } = null!;

    public StorageLayout Layout => new(StorageFolder);

    /// <summary>Starts the server (it reads the config file now).</summary>
    public void Start()
    {
        Factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["ConfigFile"] = ConfigFile,
            ["LibraryRecheckSeconds"] = "1",
        });
        Client = Factory.CreateClient();
        Restart = Factory.Services.GetRequiredService<ServerRestart>();
    }

    /// <summary>Stops the server, like a service stop. The folders and the config stay.</summary>
    public async Task StopAsync()
    {
        Client?.Dispose();
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
            Factory = null;
        }

        SqliteConnection.ClearAllPools();
    }

    /// <summary>Makes a folder that holds a library with this id (a marker file), as if it had been used before.</summary>
    public static async Task MakeLibraryFolderAsync(string folder, string libraryId)
    {
        Directory.CreateDirectory(folder);
        await LibraryMarker.CreateAsync(new StorageLayout(folder), libraryId, DateTime.UtcNow, CancellationToken.None);
    }

    public string? ConfigValue(string key) =>
        File.Exists(ConfigFile) ? (string?)JsonNode.Parse(File.ReadAllText(ConfigFile))![key] : null;

    /// <summary>Every file and folder under <paramref name="folder"/> with its size, to prove nothing changed.</summary>
    public static string Snapshot(string folder) =>
        !Directory.Exists(folder)
            ? "(no folder)"
            : string.Join("\n", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(path => $"{Path.GetRelativePath(folder, path)}|{(File.Exists(path) ? new FileInfo(path).Length : -1)}"));

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
