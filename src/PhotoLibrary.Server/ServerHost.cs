using PhotoLibrary.Server.Api;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Database;
using PhotoLibrary.Server.Logging;
using PhotoLibrary.Server.Networking;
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
/// Builds the server in one of two modes:
/// <list type="bullet">
/// <item>setup mode (no StorageRoot yet): the web app and the storage step of the setup wizard only;</item>
/// <item>normal mode: everything (storage, database, login, uploads, jobs).</item>
/// </list>
/// </summary>
public static class ServerHost
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(WindowsServiceSetup.CreateOptions(args));
        builder.UsePhotoLibraryWindowsService(); // does nothing unless the Windows service manager started this process

        builder.AddPhotoLibraryConfiguration(args);
        var mode = ServerMode.From(builder.Configuration);
        builder.Services.AddPhotoLibrarySetupBasics(mode);
        builder.Services.AddPhotoLibraryNetworking();

        // Checks request bodies against their [Required] / [MaxLength] rules before an endpoint runs.
        // Called once only: the source generator behind it fails when it is called in two places.
        builder.Services.AddValidation();

        if (mode.IsSetupMode)
        {
            builder.Services.AddPhotoLibrarySetupMode(builder.Configuration);
        }
        else
        {
            builder.Services.AddPhotoLibraryStorage();
            builder.Services.AddPhotoLibraryDatabase(); // after storage: needs the data folder
            builder.Services.AddPhotoLibrarySettings(); // after the database: reads the ServerSetting table
            builder.Services.AddPhotoLibraryAuth(builder.Configuration); // after storage: the signing key is in the data folder
            builder.Services.AddPhotoLibraryApi();
            builder.Services.AddPhotoLibraryUploads();
            builder.Services.AddPhotoLibraryStartupCheck(); // after uploads, before thumbnails: runs before the thumbnail job
            builder.Services.AddPhotoLibraryTrash(); // after the startup check: its first purge sees the repaired library
            builder.Services.AddPhotoLibraryThumbnails();
        }

        builder.Services.AddPhotoLibraryLogging();
        builder.Services.AddPhotoLibraryErrorHandling(); // every unexpected exception: a 500 AND an error line with the exception

        var app = builder.Build();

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

        if (mode.IsSetupMode)
        {
            SetupModeEndpoints.Map(app);
        }
        else
        {
            app.UseAuthentication(); // reads the access token, if there is one
            app.UseAuthorization();  // refuses requests that need a login but have no valid token
            app.UseRateLimiter(); // only POST /devices/pair and POST /auth/login have a limit (RequireRateLimiting)
            app.MapPhotoLibraryApi();
        }

        app.MapPhotoLibraryWebApp(mode); // after the API: "/" and every other non-API address load the web app
        app.LogStartupInfo(mode);
        return app;
    }
}
