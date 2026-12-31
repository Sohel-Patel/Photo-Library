using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Api;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Database;
using PhotoLibrary.Server.Library;
using PhotoLibrary.Server.Logging;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Networking.Announcing;
using PhotoLibrary.Server.Security;
using PhotoLibrary.Server.Settings;
using PhotoLibrary.Server.Setup;
using PhotoLibrary.Server.StartupCheck;
using PhotoLibrary.Server.Storage;
using PhotoLibrary.Server.Thumbnails;
using PhotoLibrary.Server.Trash;
using PhotoLibrary.Server.Uploads;
using PhotoLibrary.Server.WebApp;
using PhotoLibrary.Server.WindowsService;
using Serilog;

namespace PhotoLibrary.Server;

/// <summary>
/// Builds the server in one of three modes:
/// <list type="bullet">
/// <item>setup mode (no StorageRoot yet): the web app and the storage step of the setup wizard only;</item>
/// <item>"library not found" mode (task 4.2b): a StorageRoot is set but the folder is not the right library: the web app and
/// <c>server/info</c> (503) only, nothing is opened or made in the folder, it looks again by itself;</item>
/// <item>normal mode: everything (storage, database, login, uploads, jobs).</item>
/// </list>
/// </summary>
public static class ServerHost
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(WindowsServiceSetup.CreateOptions(args));
        builder.UsePhotoLibraryWindowsService(); // does nothing unless the Windows service manager started this process

        var configFile = builder.AddPhotoLibraryConfiguration(args);
        var mode = ServerMode.From(builder.Configuration);

        // Task 4.2b: before ANYTHING is made in the storage folder, ask whether it is the right library.
        var libraryProblem = mode.IsSetupMode ? null : CheckLibrary(builder, configFile);
        if (libraryProblem is not null)
        {
            mode = mode with { IsLibraryNotFound = true };
        }

        builder.Services.AddPhotoLibrarySetupBasics(mode);
        builder.Services.AddPhotoLibraryNetworking();

        // Checks request bodies against their [Required] / [MaxLength] rules before an endpoint runs.
        // Called once only: the source generator behind it fails when it is called in two places.
        builder.Services.AddValidation();

        if (mode.IsSetupMode)
        {
            builder.Services.AddPhotoLibrarySetupMode(builder.Configuration);
        }
        else if (libraryProblem is not null)
        {
            builder.Services.AddPhotoLibraryLibraryNotFoundMode(libraryProblem); // no storage, no database, no logs folder
        }
        else
        {
            builder.Services.AddPhotoLibraryStorage();
            builder.Services.AddPhotoLibraryDatabase(); // after storage: needs the data folder
            builder.Services.AddPhotoLibrarySettings(); // after the database: reads the ServerSetting table
            builder.Services.AddPhotoLibraryHttps(); // the second port (task 5.4b); its certificate comes from the key that Auth loads
            builder.Services.AddPhotoLibraryAuth(builder.Configuration); // after storage: the signing key is in the data folder
            builder.Services.AddPhotoLibraryApi();
            builder.Services.AddPhotoLibraryUploads();
            builder.Services.AddPhotoLibraryStartupCheck(); // after uploads, before thumbnails: runs before the thumbnail job
            builder.Services.AddPhotoLibraryTrash(); // after the startup check: its first purge sees the repaired library
            builder.Services.AddPhotoLibraryThumbnails();
            builder.Services.AddPhotoLibraryAnnouncing(); // last: hosted services stop in the opposite order, so the goodbye goes out first
        }

        builder.Services.AddPhotoLibraryLogging();
        builder.Services.AddPhotoLibraryErrorHandling(); // every unexpected exception: a 500 AND an error line with the exception

        var app = builder.Build();

        app.UsePhotoLibrarySecurityHeaders(); // task 4.3a: the first middleware, so every answer has the browser safety headers

        // One log line per HTTP request. Use the host's logger (console + file), not the
        // static start-up logger, which writes to the console only.
        app.UseSerilogRequestLogging(options =>
        {
            options.Logger = app.Services.GetRequiredService<Serilog.ILogger>();
            options.GetLevel = RequestLogLevel.Choose; // web app files at Debug level, API requests at Information

            // The same line as Serilog's own, plus "{UploadNote}": the offset of an upload request (empty for every other request).
            options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms{UploadNote}";
            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) => diagnosticContext.Set("UploadNote", UploadLogNote.For(httpContext));
        });

        // Inside the request log: the request line shows the real answer (500, or 499 when the client gave up), the handler logs the exception.
        app.UsePhotoLibraryErrorHandling();

        // HTTPS only (task 5.4): before the login check and before every endpoint, in all three modes.
        app.UsePlainHttpGuard(mode);

        if (mode.IsSetupMode)
        {
            SetupModeEndpoints.Map(app);
        }
        else if (mode.IsLibraryNotFound)
        {
            LibraryNotFoundMode.Map(app);
        }
        else
        {
            app.UseAuthentication(); // reads the access token, if there is one
            app.UseAuthorization();  // refuses requests that need a login but have no valid token
            app.UseRateLimiter(); // only the endpoints that need no login and are named in AuthRateLimits have a limit (RequireRateLimiting)
            app.MapPhotoLibraryApi();
        }

        app.MapPhotoLibraryWebApp(mode); // after the API: "/" and every other non-API address load the web app
        app.LogStartupInfo(mode);
        return app;
    }

    /// <summary>
    /// Reads the folder (writes nothing for a refusal) and decides. Null: open the library normally. A state: stay in
    /// "library not found" mode. The settings are not validated yet at this point: when one is wrong, the check is skipped
    /// and the options validator stops the start with its own clear message.
    /// </summary>
    private static LibraryProblemState? CheckLibrary(WebApplicationBuilder builder, ConfigFileInfo configFile)
    {
        var storageRoot = ConfigurationSetup.ResolveStorageRoot(
            builder.Configuration[nameof(PhotoLibraryOptions.StorageRoot)] ?? "", builder.Environment);
        var configuredId = builder.Configuration[nameof(PhotoLibraryOptions.LibraryId)];
        var recheckSeconds = builder.Configuration.GetValue<int>(nameof(PhotoLibraryOptions.LibraryRecheckSeconds));

        var settingsAreValid = Path.IsPathFullyQualified(storageRoot)
            && (string.IsNullOrEmpty(configuredId) || LibraryMarker.IsValidId(configuredId))
            && recheckSeconds is >= 1 and <= 3600;
        if (!settingsAreValid)
        {
            return null;
        }

        // Only small reads and writes of files: waiting for them here is fine (there is no UI thread to block).
        var result = LibraryStartCheck
            .RunAsync(storageRoot, configuredId, configFile.Path, TimeProvider.System, Log.Logger, CancellationToken.None)
            .GetAwaiter().GetResult();

        return result.Decision.IsRefusal ? new LibraryProblemState(storageRoot, configuredId, recheckSeconds, result) : null;
    }
}
