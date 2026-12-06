using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace PhotoLibrary.Server.Tests;

/// <summary>
/// Creates an in-memory test server with the given settings.
/// Uses the "Testing" environment, so appsettings.Development.json (the dev StorageRoot) is not loaded.
/// <paramref name="configureServices"/> can replace services, e.g. the clock.
/// </summary>
internal static class TestServerFactory
{
    public static WebApplicationFactory<Program> Create(
        IDictionary<string, string?> settings,
        Action<IServiceCollection>? configureServices = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            // Find the web app's files (index.html) in the build output, as "dotnet run" does in Development.
            builder.UseStaticWebAssets();
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
            builder.ConfigureTestServices(services => configureServices?.Invoke(services));
        });

    /// <summary>
    /// Starts a server that must NOT start, and returns the error it stopped with.
    /// <para>
    /// Why the retry: when start-up fails very fast, the server is sometimes already disposed
    /// before the test tool (WebApplicationFactory) looks at it. The tool then throws
    /// ObjectDisposedException and the real error is lost. This is a timing problem in the
    /// test tool (about 1 run in 50), not in our code, so we simply try again.
    /// </para>
    /// </summary>
    public static TException AssertStartFails<TException>(IDictionary<string, string?> settings)
        where TException : Exception
    {
        const int maxAttempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            using var factory = Create(settings);
            try
            {
                factory.CreateClient().Dispose();
            }
            catch (ObjectDisposedException) when (attempt < maxAttempts)
            {
                continue; // the timing problem described above
            }
            catch (Exception ex)
            {
                return Assert.IsType<TException>(ex);
            }

            Assert.Fail("The server started, but it should have stopped with an error.");
        }
    }
}
