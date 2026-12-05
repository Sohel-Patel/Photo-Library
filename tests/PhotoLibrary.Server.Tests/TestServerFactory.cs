using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace PhotoLibrary.Server.Tests;

/// <summary>
/// Creates an in-memory test server with the given settings.
/// Uses the "Testing" environment, so appsettings.Development.json (the dev StorageRoot) is not loaded.
/// </summary>
internal static class TestServerFactory
{
    public static WebApplicationFactory<Program> Create(IDictionary<string, string?> settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        });
}
