namespace PhotoLibrary.Contracts.Server;

/// <summary>
/// Answer of <c>GET /api/v1/server/info</c>. Works without a login: the apps call it first, to see that
/// the server is online and whether setup is still needed.
/// </summary>
/// <param name="Name">The app's name, to show in the title bar.</param>
/// <param name="Version">The server version, for example "1.0.0".</param>
/// <param name="SetupDone">False while the server has no account yet: then the app shows the setup page.</param>
/// <param name="StorageReady">
/// False while the server runs in setup mode (no storage folder chosen yet). The setup wizard waits for
/// true after it chose the folder, because the server then restarts.
/// </param>
/// <param name="ServerName">The name the owner gave this server in the setup wizard. Null before setup is done.</param>
public sealed record ServerInfoResponse(
    string Name, string Version, bool SetupDone, bool StorageReady = true, string? ServerName = null);
