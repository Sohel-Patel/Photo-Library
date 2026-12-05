namespace PhotoLibrary.Contracts.Server;

/// <summary>
/// Answer of <c>GET /api/v1/server/info</c>. Works without a login: the apps call it first, to see that
/// the server is online and whether setup is still needed.
/// </summary>
/// <param name="Name">The app's name, to show in the title bar.</param>
/// <param name="Version">The server version, for example "1.0.0".</param>
/// <param name="SetupDone">False while the server has no account yet: then the app shows the setup page.</param>
public sealed record ServerInfoResponse(string Name, string Version, bool SetupDone);
