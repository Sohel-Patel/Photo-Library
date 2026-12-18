using PhotoLibrary.Server.WindowsService;

namespace PhotoLibrary.Server.Setup;

/// <summary>
/// Says whether the server stopped to restart itself (after the setup wizard chose the storage folder)
/// or to end. Program.cs reads it after the host stopped: on a restart it builds a new host, which reads the
/// config file again and starts in normal mode, in the same process and on the same port.
/// (As a Windows service it cannot do that in the same process: see <see cref="WindowsServiceSetup.ReportRestartToServiceManager"/>.)
/// </summary>
public sealed class ServerRestart(IHostApplicationLifetime lifetime, IHostLifetime hostLifetime)
{
    private int _requested;

    public bool Requested => Volatile.Read(ref _requested) == 1;

    /// <summary>Marks the restart. Returns false if it was already marked (a second request at the same time).</summary>
    public bool TryMark() => Interlocked.Exchange(ref _requested, 1) == 0;

    /// <summary>Stops this host. Call it after the answer was sent, so the web app gets its 202 first.</summary>
    public void StopNow()
    {
        // As a Windows service the stop must tell the service manager "stopped with an error", so it starts us again.
        WindowsServiceSetup.ReportRestartToServiceManager(hostLifetime);
        lifetime.StopApplication();
    }
}

/// <summary>Which of the two modes this host runs in.</summary>
/// <param name="IsSetupMode">No StorageRoot yet: only the web app and the storage step of the wizard work.</param>
public sealed record ServerMode(bool IsSetupMode)
{
    /// <summary>Setup mode when no StorageRoot is set by any config source.</summary>
    public static ServerMode From(IConfiguration configuration) =>
        new(string.IsNullOrWhiteSpace(configuration[nameof(Core.Configuration.PhotoLibraryOptions.StorageRoot)]));
}
