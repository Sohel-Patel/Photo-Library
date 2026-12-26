using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Server.Tests;

public sealed class ServerStartupTests : IDisposable
{
    private readonly string _storageRoot = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        // SQLite keeps closed connections in a pool, which keeps the database file open.
        // Close them, or Windows will not let us delete the test folder.
        SqliteConnection.ClearAllPools();

        if (Directory.Exists(_storageRoot))
        {
            Directory.Delete(_storageRoot, recursive: true);
        }
        else if (File.Exists(_storageRoot))
        {
            File.Delete(_storageRoot);
        }
    }

    [Fact]
    public async Task Server_starts_with_valid_config()
    {
        await using var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
        });
        using var client = factory.CreateClient();

        // The simplest request that needs no login: an answer proves that the host started.
        var response = await client.GetAsync("/api/v1/server/info");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Settings_come_from_appsettings_and_can_be_overridden()
    {
        await using var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
            ["MaxStorageGb"] = "100",
        });

        var options = factory.Services.GetRequiredService<IOptions<PhotoLibraryOptions>>().Value;

        Assert.Equal(_storageRoot, options.StorageRoot);
        Assert.Equal(5080, options.Port);          // from appsettings.json
        Assert.True(options.ListenOnNetwork);      // from appsettings.json: phones can open the server
        Assert.False(options.AnnounceOnNetwork);   // TestServerFactory: no test server announces itself on the real network
        Assert.Equal(5, options.MinFreeSpaceGb);   // from appsettings.json
        Assert.Equal(500, options.MaxHashesPerCheck); // from appsettings.json
        Assert.Equal(4096, options.MaxUploadSizeMb); // from appsettings.json
        Assert.Equal(168, options.UploadExpirationHours); // from appsettings.json: 7 days
        Assert.Equal(60, options.UploadCleanupIntervalMinutes); // from appsettings.json
        Assert.Equal(400, options.ThumbnailSmallPx);  // from appsettings.json
        Assert.Equal(1920, options.ThumbnailPreviewPx); // from appsettings.json
        Assert.Equal(80, options.ThumbnailQuality);   // from appsettings.json
        Assert.Equal(512, options.ThumbnailMemoryLimitMb); // from appsettings.json
        Assert.Equal(2, options.ThumbnailWorkers);    // from appsettings.json
        Assert.Equal(50, options.ThumbnailBatchSize); // from appsettings.json
        Assert.Equal(10, options.ThumbnailCheckIntervalMinutes); // from appsettings.json
        Assert.Equal(30, options.TrashDays);       // from appsettings.json
        Assert.Equal(60, options.TrashPurgeIntervalMinutes); // from appsettings.json
        Assert.Equal(100, options.MaxStorageGb);   // overridden by the test
    }

    [Fact]
    public async Task Storage_folders_exist_after_start()
    {
        await using var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
        });

        factory.CreateClient().Dispose(); // starts the server

        var layout = factory.Services.GetRequiredService<StorageLayout>();
        Assert.Equal(_storageRoot, layout.Root);
        Assert.All(layout.RequiredFolders, folder => Assert.True(Directory.Exists(folder), $"Missing: {folder}"));
    }

    [Fact]
    public async Task Log_file_is_written_in_the_logs_folder()
    {
        var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
        });
        using (var client = factory.CreateClient())
        {
            await client.GetAsync("/api/v1/does-not-exist"); // an API address: other addresses load the web app
        }
        await factory.DisposeAsync(); // stops the server and closes the log file

        var logFile = Assert.Single(Directory.GetFiles(Path.Combine(_storageRoot, "logs"), "photolibrary-*.log"));
        // FileShare.ReadWrite: read the log even if the logger has not fully closed it yet
        // (this happened once on a slow test run), instead of failing with "file in use".
        await using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var text = await reader.ReadToEndAsync();
        Assert.Contains($"started. StorageRoot: {_storageRoot}, Port: 5080, Environment: Testing", text);
        Assert.Contains("HTTP GET /api/v1/does-not-exist responded 404", text); // request logging
    }

    [Fact]
    public async Task Server_does_not_start_when_storage_root_is_not_usable()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_storageRoot)!);
        await File.WriteAllTextAsync(_storageRoot, "a file where the storage folder should be");

        TestServerFactory.AssertStartFails<StorageInitializationException>(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
        });
    }

    [Fact]
    public void RelativeStorageRoot_StillStopsTheStart()
    {
        // No StorageRoot = setup mode (see SetupModeTests). But a relative one is a mistake: stop with a clear error.
        var error = TestServerFactory.AssertStartFails<OptionsValidationException>(new Dictionary<string, string?>
        {
            ["StorageRoot"] = "photos",
        });

        Assert.Contains("StorageRoot must be an absolute path", error.Message);
    }

    [Fact]
    public void Server_does_not_start_with_invalid_port()
    {
        var error = TestServerFactory.AssertStartFails<OptionsValidationException>(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
            ["Port"] = "70000",
        });

        Assert.Contains("Port must be between 1 and 65535", error.Message);
    }

    [Fact]
    public async Task Auth_settings_come_from_appsettings()
    {
        await using var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
        });

        var auth = factory.Services.GetRequiredService<IOptions<AuthOptions>>().Value;

        Assert.Equal(15, auth.AccessTokenMinutes);
        Assert.Equal(90, auth.RefreshTokenDays);
        Assert.Equal(5, auth.MaxFailedLogins);
        Assert.Equal(15, auth.LockoutMinutes);
        Assert.Equal(8, auth.MinPasswordLength);
        Assert.Equal(168, auth.ThumbnailUrlHours); // 7 days
        Assert.Equal(6, auth.OriginalUrlHours);
    }

    [Fact]
    public void Server_does_not_start_with_invalid_auth_settings()
    {
        var error = TestServerFactory.AssertStartFails<OptionsValidationException>(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
            ["Auth:AccessTokenMinutes"] = "0",
        });

        Assert.Contains("Auth:AccessTokenMinutes", error.Message);
    }
}
