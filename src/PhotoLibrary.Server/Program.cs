using PhotoLibrary.Server.Api;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Database;
using PhotoLibrary.Server.Logging;
using PhotoLibrary.Server.StartupCheck;
using PhotoLibrary.Server.Storage;
using PhotoLibrary.Server.Thumbnails;
using PhotoLibrary.Server.Uploads;
using PhotoLibrary.Server.WebApp;
using Serilog;

Log.Logger = LoggingSetup.CreateStartupLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.AddPhotoLibraryConfiguration(args);
    builder.Services.AddPhotoLibraryStorage();
    builder.Services.AddPhotoLibraryDatabase(); // after storage: needs the data folder
    builder.Services.AddPhotoLibraryAuth(builder.Configuration); // after storage: the signing key is in the data folder
    builder.Services.AddPhotoLibraryApi();
    builder.Services.AddPhotoLibraryUploads();
    builder.Services.AddPhotoLibraryStartupCheck(); // after uploads, before thumbnails: runs before the thumbnail job
    builder.Services.AddPhotoLibraryThumbnails();
    builder.Services.AddPhotoLibraryLogging();

    var app = builder.Build();

    // One log line per HTTP request. Use the host's logger (console + file), not the
    // static start-up logger, which writes to the console only.
    app.UseSerilogRequestLogging(options =>
    {
        options.Logger = app.Services.GetRequiredService<Serilog.ILogger>();
        options.GetLevel = RequestLogLevel.Choose; // web app files at Debug level, API requests at Information
    });
    app.UseAuthentication(); // reads the access token, if there is one
    app.UseAuthorization();  // refuses requests that need a login but have no valid token
    app.MapPhotoLibraryApi();
    app.MapPhotoLibraryWebApp(); // after the API: "/" and every other non-API address load the web app
    app.LogStartupInfo();

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException) // HostAbortedException is normal in tests
{
    Log.Fatal(ex, "PhotoLibrary server stopped because of an error");
    throw; // keep the error: non-zero exit code for Windows Service / systemd, and tests can see it
}
finally
{
    await Log.CloseAndFlushAsync();
}

// Makes the Program class visible to the test project (WebApplicationFactory<Program>).
public partial class Program;
