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
    /// <exception cref="LibraryNotFoundException">The server runs, but its library folder is not there (task 4.2b).</exception>
    /// <exception cref="HttpRequestException">The server cannot be reached, or answered with an error.</exception>
    public async Task<ServerInfoResponse> GetServerInfoAsync(CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync("api/v1/server/info", cancellationToken);
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new LibraryNotFoundException(await ReadLibraryNotFoundAsync(response, cancellationToken));
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ServerInfoResponse>(cancellationToken)
            ?? throw new HttpRequestException("The server sent an empty answer.");
    }

    // The 503 of the "library not found" mode has the reason in its body. Any other 503 (a proxy, a server that is
    // stopping) has none: then the answer is the plain "server not reachable" error.
    private static async Task<LibraryNotFoundResponse?> ReadLibraryNotFoundAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<LibraryNotFoundResponse>(cancellationToken);
            return body is { Reason.Length: > 0, Headline.Length: > 0 } ? body : null;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            return null;
        }
    }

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
