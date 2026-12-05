using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Tests;

public sealed class ServerStartupTests : IDisposable
{
    private readonly string _storageRoot = Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_storageRoot))
        {
            Directory.Delete(_storageRoot, recursive: true);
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

        // No endpoints exist yet in Phase 0, so any path gives 404.
        // A 404 still proves that the host started and handled the request.
        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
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
        Assert.Equal(5, options.MinFreeSpaceGb);   // from appsettings.json
        Assert.Equal(100, options.MaxStorageGb);   // overridden by the test
    }

    [Fact]
    public async Task Server_does_not_start_without_storage_root()
    {
        await using var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = "",
        });

        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("StorageRoot is not set", error.Message);
    }

    [Fact]
    public async Task Server_does_not_start_with_invalid_port()
    {
        await using var factory = TestServerFactory.Create(new Dictionary<string, string?>
        {
            ["StorageRoot"] = _storageRoot,
            ["Port"] = "70000",
        });

        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("Port must be between 1 and 65535", error.Message);
    }
}
