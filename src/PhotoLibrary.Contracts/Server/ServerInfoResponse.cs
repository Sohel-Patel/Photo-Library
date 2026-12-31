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
/// <param name="ServerId">
/// A random id, made once when the server first starts with a storage folder and kept in its database (so it moves with
/// the library). The phone app saves it: with it, it knows that an address still belongs to the same server (a new address
/// keeps the login), and that it does NOT (then no token is sent there). Null in setup mode (no storage folder yet).
/// </param>
/// <param name="HttpsPort">
/// The port for encrypted connections (task 5.4), on the same address. Null when the server has none running (switched off, the port
/// is taken, no usable key, setup mode). Older phones ignore it.
/// </param>
/// <param name="HttpsOnly">
/// True for every server since version 0.6.0: from the network it takes private requests only over an encrypted connection. The app then never
/// sends a password, a code or a login to it over plain HTTP, also while the encrypted port does not work. False or missing: an older server.
/// </param>
public sealed record ServerInfoResponse(
    string Name, string Version, bool SetupDone, bool StorageReady = true, string? ServerName = null, Guid? ServerId = null,
    int? HttpsPort = null, bool HttpsOnly = false);
