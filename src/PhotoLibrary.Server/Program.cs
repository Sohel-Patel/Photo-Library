using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Database;
using PhotoLibrary.Server.Logging;
using PhotoLibrary.Server.Storage;
using Serilog;

Log.Logger = LoggingSetup.CreateStartupLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.AddPhotoLibraryConfiguration(args);
    builder.Services.AddPhotoLibraryStorage();
    builder.Services.AddPhotoLibraryDatabase(); // after storage: needs the data folder
    builder.Services.AddPhotoLibraryLogging();

    var app = builder.Build();

    // One log line per HTTP request. Use the host's logger (console + file), not the
    // static start-up logger, which writes to the console only.
    app.UseSerilogRequestLogging(options => options.Logger = app.Services.GetRequiredService<Serilog.ILogger>());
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
