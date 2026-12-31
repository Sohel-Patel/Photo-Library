using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Tests.Video;
using PhotoLibrary.Core.Video;

namespace PhotoLibrary.Server.Tests;

/// <summary>
/// Creates an in-memory test server with the given settings.
/// Uses the "Testing" environment, so appsettings.Development.json (the dev StorageRoot) is not loaded.
/// <paramref name="configureServices"/> can replace services, e.g. the clock.
/// <para>
/// Config file: every test server gets its own temp config file path (<c>ConfigFile</c> setting), unless the
/// test gives one. So tests NEVER read or write the real %ProgramData%\PhotoLibrary\config.json.
/// </para>
/// </summary>
internal static class TestServerFactory
{
    /// <summary>A new temp config file path (the file and its folder do not exist yet).</summary>
    public static string NewConfigFilePath() =>
        Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", "config-" + Guid.NewGuid().ToString("N"), "config.json");

    public static WebApplicationFactory<Program> Create(
        IDictionary<string, string?> settings,
        Action<IServiceCollection>? configureServices = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            // Find the web app's files (index.html) in the build output, as "dotnet run" does in Development.
            builder.UseStaticWebAssets();

            // UseSetting (not ConfigureAppConfiguration): these values reach Program as command line arguments,
            // so they are known BEFORE the host is built. The server needs that to choose setup or normal mode.
            if (!settings.ContainsKey(ConfigFileLocator.SettingName))
            {
                builder.UseSetting(ConfigFileLocator.SettingName, NewConfigFilePath());
            }

            // Program.cs really runs in tests. After a "choose storage" test it would start a second, REAL server
            // (Kestrel on a real port) inside the test process. Never: the test makes its own normal-mode server.
            builder.UseSetting(nameof(PhotoLibraryOptions.RestartInProcess), "false");

            // No test server may announce itself on the real network of this computer (a test of the announcement gives a pretend network).
            builder.UseSetting(nameof(PhotoLibraryOptions.AnnounceOnNetwork), "false");

            // No test server may take the HTTPS port of a real server on this computer (a test of HTTPS gives its own free port).
            builder.UseSetting(nameof(PhotoLibraryOptions.HttpsPort), "0");

            foreach (var (key, value) in settings)
            {
                if (value is not null)
                {
                    builder.UseSetting(key, value);
                }
            }

            // No test may depend on FFmpeg being installed on this computer: FFmpeg is "not found" unless the
            // test gives its own FfmpegPath, and the program is a pretend one (FakeVideoFrameReader).
            if (!settings.ContainsKey(nameof(PhotoLibraryOptions.FfmpegPath)))
            {
                builder.UseSetting(nameof(PhotoLibraryOptions.FfmpegPath), Path.Combine(Path.GetTempPath(), "PhotoLibraryTests", "no-ffmpeg-here"));
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IStartupFilter, FromAddress>(); // without it every request would be "from the network"
                services.AddSingleton<IVideoFrameReader>(new FakeVideoFrameReader());
                configureServices?.Invoke(services);
            });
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
