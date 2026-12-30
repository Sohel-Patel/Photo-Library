using System.Net;
using System.Net.Http.Headers;

namespace PhotoLibrary.UI.Auth;

/// <summary>
/// Sits in front of the HttpClient that the pages use: adds the access token to every request.
/// If the server still answers 401 (for example the PC's clock is wrong), it gets a new pair once and
/// sends the request again. A second 401 is given back as it is: no endless loop.
/// </summary>
public sealed class AuthorizingHandler(AuthSession session) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var accessToken = await session.GetAccessTokenAsync(cancellationToken);
        if (accessToken is null)
        {
            return await base.SendAsync(request, cancellationToken); // not logged in: the server decides (401 or ok)
        }

        // A request can be sent only once. Keep a copy of its body for a possible second try.
        var body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return response;
        }

        // Read to its end now (it is a short text): over plain HTTP the request counts as running until then, and the refresh may have to wait for the
        // move to the encrypted address (task 5.4d), which waits for running requests.
        await response.Content.LoadIntoBufferAsync(MaxRefusalBytes, cancellationToken);

        var newAccessToken = await session.RefreshAsync(accessToken, cancellationToken);
        if (newAccessToken is null)
        {
            return response; // logged out now: the page goes to the login page
        }

        response.Dispose();
        using var secondTry = Copy(request, body);
        secondTry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", newAccessToken);
        return await base.SendAsync(secondTry, cancellationToken);
    }

    private const long MaxRefusalBytes = 64 * 1024;

    private static HttpRequestMessage Copy(HttpRequestMessage request, byte[]? body)
    {
        var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version };
        foreach (var (name, values) in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(name, values);
        }

        // Which server the request was made for (see ServerAddressHandler): the second try may need it.
        foreach (var (name, value) in request.Options)
        {
            ((IDictionary<string, object?>)copy.Options)[name] = value;
        }

        if (body is not null && request.Content is not null)
        {
            copy.Content = new ByteArrayContent(body);
            foreach (var (name, values) in request.Content.Headers)
            {
                copy.Content.Headers.TryAddWithoutValidation(name, values);
            }
        }

        return copy;
    }
}
