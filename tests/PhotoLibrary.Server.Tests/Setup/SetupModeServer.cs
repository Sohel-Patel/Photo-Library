using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Contracts.Setup;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Setup;

namespace PhotoLibrary.Server.Tests.Setup;

/// <summary>
/// A test server WITHOUT StorageRoot, so it starts in setup mode. Everything it may write is inside one temp
/// folder: <see cref="ConfigFile"/> (its own config file) and <see cref="StorageFolder"/> (a folder to choose).
/// The drives are fake: the temp folder's drive is a big, normal disk (not the system drive), unless a test
/// gives other drives.
/// </summary>
internal sealed class SetupModeServer : IAsyncDisposable
{
    private const long Gb = 1024L * 1024 * 1024;

    public SetupModeServer(
        IDictionary<string, string?>? extraSettings = null,
        StorageDriveKind tempDriveKind = StorageDriveKind.Fixed,
        string? configFile = null)
    {
        Directory.CreateDirectory(Root);
        ConfigFile = configFile ?? Path.Combine(Root, "config", "config.json");

        var settings = new Dictionary<string, string?> { ["ConfigFile"] = ConfigFile };
        foreach (var (key, value) in extraSettings ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        // The temp folder's drive, as a fake disk with lots of space. The "system drive" is one that does not exist,
        // so the system drive warning never shows up by accident.
        var tempDrive = new DriveFacts(Path.GetPathRoot(Root)!, tempDriveKind, true, 1000 * Gb, 800 * Gb);
        var fakeSystemRoot = OperatingSystem.IsWindows() ? @"Z:\" : "/mnt/not-here";
        Drives = new DriveSource(() => [tempDrive], fakeSystemRoot);

        Factory = TestServerFactory.Create(settings, services => services.AddSingleton(Drives));
        Client = Factory.CreateClient(); // starts the server
    }

    /// <summary>One temp folder for everything this test may write.</summary>
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

    public string ConfigFile { get; }

    /// <summary>A folder that does not exist yet: a good choice for the storage folder.</summary>
    public string StorageFolder => Path.Combine(Root, "storage");

    public DriveSource Drives { get; }

    public WebApplicationFactory<Program> Factory { get; }

    public HttpClient Client { get; }

    public ServerRestart Restart => Factory.Services.GetRequiredService<ServerRestart>();

    public Task<HttpResponseMessage> CheckFolderAsync(string path) =>
        Client.PostAsJsonAsync("/api/v1/setup/check-folder", new FolderCheckRequest { Path = path });

    public Task<HttpResponseMessage> ChooseStorageAsync(string path, bool confirmWarnings = false) =>
        Client.PostAsJsonAsync("/api/v1/setup/storage", new ChooseStorageRequest { Path = path, ConfirmWarnings = confirmWarnings });

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
        SqliteConnection.ClearAllPools(); // a normal-mode server made from our config may have opened the database
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
