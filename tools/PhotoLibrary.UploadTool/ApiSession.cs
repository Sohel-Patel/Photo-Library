using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using PhotoLibrary.Contracts.Auth;

namespace PhotoLibrary.UploadTool;

/// <summary>A problem the user must fix (wrong password, server answers strangely). Shown without a stack trace.</summary>
public sealed class UploadToolException(string message) : Exception(message);

/// <summary>
/// Logs in and sends requests with the access token.
/// The access token works only 15 minutes, and a big backup takes longer. So when the server answers
/// 401, we get new tokens with the refresh token and send the request once more.
/// </summary>
public sealed class ApiSession(HttpClient http)
{
    private TokenResponse? _tokens;

    public Uri BaseAddress => http.BaseAddress ?? throw new InvalidOperationException("The HttpClient has no BaseAddress.");

    public async Task LoginAsync(string userName, string password, string deviceName, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(
            "api/v1/auth/login",
            new LoginRequest { UserName = userName, Password = password, DeviceName = deviceName },
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new UploadToolException(
                $"Login failed ({(int)response.StatusCode}): {await ReadErrorAsync(response, cancellationToken)}");
        }

        _tokens = await ReadTokensAsync(response, cancellationToken);
    }

    /// <summary>
    /// Sends a request with the access token. <paramref name="createRequest"/> must make a NEW request
    /// each time it is called: a request can be sent only once, and we may need to send it twice.
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> createRequest, CancellationToken cancellationToken)
    {
        var response = await SendWithTokenAsync(createRequest(), cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return response;
        }

        response.Dispose();
        await RefreshAsync(cancellationToken);
        return await SendWithTokenAsync(createRequest(), cancellationToken);
    }

    /// <summary>A short error text from the server's answer, for messages to the user.</summary>
    public static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
        if (text.Length == 0)
        {
            return response.ReasonPhrase ?? "no details";
        }

        return text.Length > 300 ? text[..300] + "..." : text;
    }

    private Task<HttpResponseMessage> SendWithTokenAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var tokens = _tokens ?? throw new InvalidOperationException("Log in first.");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return http.SendAsync(request, cancellationToken);
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var tokens = _tokens ?? throw new InvalidOperationException("Log in first.");
        using var response = await http.PostAsJsonAsync(
            "api/v1/auth/refresh", new RefreshRequest { RefreshToken = tokens.RefreshToken }, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new UploadToolException(
                $"The login expired and could not be renewed ({(int)response.StatusCode}). Run the tool again.");
        }

        // A refresh token works only once: always keep the newest one.
        _tokens = await ReadTokensAsync(response, cancellationToken);
    }

    private static async Task<TokenResponse> ReadTokensAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
        ?? throw new UploadToolException("The server sent an empty login answer.");
}
