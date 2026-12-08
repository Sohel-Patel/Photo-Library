using PhotoLibrary.Contracts.Server;
using PhotoLibrary.UI.Setup;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// <c>GET /api/v1/server/status</c> (login needed): how much more this user can upload and the upload limits. The call
/// does not throw when the server cannot be reached: it gives an <see cref="ApiOutcome"/> (the Settings page shows the free
/// space only while the server is on).
/// </summary>
public sealed class ServerStatusClient(HttpClient http)
{
    public Task<ApiOutcome<ServerStatusResponse>> GetAsync(CancellationToken cancellationToken) =>
        ApiOutcome.SendAsync<ServerStatusResponse>(() => http.GetAsync("api/v1/server/status", cancellationToken), cancellationToken);
}
