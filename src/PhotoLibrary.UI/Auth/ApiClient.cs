using System.Net;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.UI.Auth;

/// <summary>
/// The API calls the pages use. Its HttpClient goes through <see cref="AuthorizingHandler"/>,
/// so the access token is added and refreshed without the pages knowing about it.
/// </summary>
public sealed class ApiClient(HttpClient http)
{
    /// <summary>Name, version and whether setup is done. Needs no login.</summary>
    /// <exception cref="HttpRequestException">The server cannot be reached.</exception>
    public async Task<ServerInfoResponse> GetServerInfoAsync(CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<ServerInfoResponse>("api/v1/server/info", cancellationToken)
        ?? throw new HttpRequestException("The server sent an empty answer.");

    /// <summary>The logged-in person, or null when nobody is logged in (401).</summary>
    /// <exception cref="HttpRequestException">The server cannot be reached.</exception>
    public async Task<CurrentUserResponse?> GetCurrentUserAsync(CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync("api/v1/auth/me", cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CurrentUserResponse>(cancellationToken);
    }
}
