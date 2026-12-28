using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server;
using PhotoLibrary.Server.Configuration;
using PhotoLibrary.Server.Logging;
using PhotoLibrary.Server.Setup;
using PhotoLibrary.Server.WindowsService;
using Serilog;

// Task 4.10d: "PhotoLibrary.Server.exe reset-admin-password" resets the forgotten admin password on this PC and ends. No web server,
// no port, no start-up log: it is a small program of its own that only shares the server's code.
if (args.Length > 0 && args[0] == PhotoLibrary.Server.Maintenance.AdminPasswordReset.Command)
{
    Environment.ExitCode = await PhotoLibrary.Server.Maintenance.AdminPasswordReset.RunAsync(args);
    return;
}

var runningAsService = WindowsServiceSetup.IsRunningAsService;

// The installed Windows service also writes a small start-up log in %ProgramData%\PhotoLibrary\logs (task 4.1a).
// Not for "dotnet run" and the tests: they must never write into the real ProgramData folder.
Log.Logger = LoggingSetup.CreateStartupLogger(runningAsService ? ConfigFileLocator.GetStartupLogFolder() : null);

try
{
    // Normally this runs once. After the setup wizard chose the storage folder, the setup-mode host stops
    // and a new host starts in normal mode: same process, same port, the config file read again.
    // Note: in tests this code really runs too (WebApplicationFactory); tests set RestartInProcess to false,
    // so they never get a second, real server.
    while (true)
    {
        var app = ServerHost.Build(args);
        // Read before RunAsync: it disposes the services at the end.
        var restart = app.Services.GetRequiredService<ServerRestart>();
        var restartInProcess = app.Services.GetRequiredService<IOptions<PhotoLibraryOptions>>().Value.RestartInProcess;
        Log.Information(
            "PhotoLibrary {Version} is starting. Windows service: {IsService}. Config file: {ConfigFile}",
            AppVersion.Full, runningAsService, app.Services.GetRequiredService<ConfigFileInfo>().Path);
        await app.RunAsync();

        if (!restart.Requested)
        {
            Log.Information("PhotoLibrary server stopped");
            break;
        }

        if (runningAsService)
        {
            // A Windows service cannot run a second host in this process (the service manager saw the first one
            // stop). The service reported "stopped with an error", so its recovery settings start it again.
            Log.Information("A restart was asked for (storage folder chosen, or the library is back). As a Windows service the server stops now, and the service manager starts it again");
            break;
        }

        if (!restartInProcess)
        {
            Log.Information("A restart was asked for (storage folder chosen, or the library is back). RestartInProcess is false: the server stops now and must be started again");
            break;
        }

        Log.Information("Restarting: the storage folder was chosen in the setup wizard, or the library is back");
    }
}
catch (Exception ex) when (ex is not HostAbortedException) // HostAbortedException is normal in tests
{
    Log.Fatal(ex, "PhotoLibrary server stopped because of an error");
    if (runningAsService)
    {
        WindowsEventLogWriter.TryWriteFatalStop(ex);
    }

    throw; // keep the error: non-zero exit code for Windows Service / systemd, and tests can see it
}
finally
{
    await Log.CloseAndFlushAsync();
}

// Makes the Program class visible to the test project (WebApplicationFactory<Program>).
public partial class Program;
