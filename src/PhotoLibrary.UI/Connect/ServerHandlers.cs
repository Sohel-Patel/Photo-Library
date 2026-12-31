using System.Net;
using System.Text;
using System.Text.Json;

namespace PhotoLibrary.UI.Connect;

/// <summary>Plain http to an address outside the home network was stopped BEFORE anything was sent.</summary>
public sealed class PlainHttpNotAllowedException() : HttpRequestException(HomeNetwork.PlainHttpMessage);

/// <summary>
/// Puts the chosen server's address in front of every request. The pages and <see cref="Auth.AuthSession"/> keep using
/// short paths like <c>api/v1/auth/login</c> (as on the web); their HttpClient has the made-up base address
/// <see cref="PlaceholderBase"/>, and this handler swaps it for the real server, read again at every request.
/// A request to any OTHER host is refused: the access token is added to everything these clients send, so they must
/// never talk to a place the person did not choose.
/// </summary>
public sealed class ServerAddressHandler(ServerConnection connection) : DelegatingHandler
{
    /// <summary>The <c>BaseAddress</c> of the app's HttpClients. Never reaches the network.</summary>
    public static readonly Uri PlaceholderBase = new("http://server.invalid/");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // One look at the saved server for the whole request: its address and the key it must show belong together.
        var saved = connection.Current ?? throw new HttpRequestException("No server has been chosen yet.");
        var address = saved.Address;
        var uri = request.RequestUri ?? throw new HttpRequestException("The request has no address.");

        if (uri.IsAbsoluteUri && uri.Host == PlaceholderBase.Host)
        {
            request.RequestUri = new Uri(address, uri.PathAndQuery.TrimStart('/'));
            request.Options.Set(MeantFor, saved.ServerId);
        }
        else if (TryAimAtEncrypted(request, saved))
        {
            // The app moved to the encrypted address of the same server between the first and the second try of this request (task 5.4d).
        }
        else if (!uri.IsAbsoluteUri || uri.GetLeftPart(UriPartial.Authority) != address.GetLeftPart(UriPartial.Authority))
        {
            // A second try of a request (see AuthorizingHandler) already carries the real address: that is fine.
            throw new HttpRequestException("This client only talks to the server that was chosen.");
        }

        ServerKeyRouter.UsePin(request, saved.Pin);
        return base.SendAsync(request, cancellationToken);
    }

    /// <summary>The id of the server that a request was made for. Only this class writes it, so an address from anywhere else never has one.</summary>
    private static readonly HttpRequestOptionsKey<Guid> MeantFor = new("PhotoLibrary.MeantFor");

    /// <summary>
    /// A request that this class aimed at the plain address of a server, and the app has moved to the encrypted address of the SAME server meanwhile:
    /// aim it there, with the key check. Only in this direction, and never for another server. False: nothing was changed.
    /// </summary>
    internal static bool TryAimAtEncrypted(HttpRequestMessage request, SavedServer now)
    {
        if (!now.Encrypted
            || now.Pin is not { } key
            || request.RequestUri is not { IsAbsoluteUri: true } uri
            || uri.Scheme != Uri.UriSchemeHttp
            || !request.Options.TryGetValue(MeantFor, out var id)
            || id != now.ServerId)
        {
            return false;
        }

        request.RequestUri = new Uri(now.Address, uri.PathAndQuery.TrimStart('/'));
        ServerKeyRouter.UsePin(request, key);
        return true;
    }
}

/// <summary>
/// Android allows plain http for the whole app or not at all. This handler is our own rule on top of it
/// (<see cref="HomeNetwork"/>): plain http only to the home network. It stops the request before anything is sent, so a
/// token can never go to an internet address over plain http.
/// </summary>
public sealed class HomeNetworkOnlyHandler(HomeNetwork home) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new HttpRequestException("The request has no address.");
        switch (await home.CheckAsync(uri, cancellationToken))
        {
            case HomeNetworkAnswer.NotHomeNetwork:
                throw new PlainHttpNotAllowedException();
            case HomeNetworkAnswer.CannotFindName:
                throw new HttpRequestException($"The name {uri.DnsSafeHost} was not found.");
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (IsRedirect(response.StatusCode))
        {
            // The handler that really sends does not follow redirects (the phone app sets AllowAutoRedirect = false). A redirect
            // would be a way around this rule: "go to http://some-internet-address". Our own API never redirects.
            response.Dispose();
            throw new HttpRequestException("The server sent the app to another address. The app does not follow that.");
        }

        return response;
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}

/// <summary>
/// Before anything leaves the app (a password, an access token, a refresh token, even a request for a photo), asks the server
/// who it is and compares its id: see <see cref="ServerTrust"/>. Another server: nothing is sent and the request fails with
/// <see cref="DifferentServerException"/>. A request that fails because the server cannot be reached makes the next request
/// ask again. A server that accepts only encrypted connections gets nothing over plain HTTP (<see cref="ServerTrust.PlainRefused"/>).
/// </summary>
public sealed class ServerIdentityHandler(ServerTrust trust, ServerConnection connection) : DelegatingHandler
{
    /// <summary>What the person reads when the server wants encryption and this phone cannot make it.</summary>
    public const string PlainRefusedText =
        "This server accepts only encrypted connections, and this phone cannot make one. Check the server PC and its firewall.";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await trust.EnsureVerifiedAsync(cancellationToken);

        // Counted until its answer was read, so the app never moves to the encrypted address while a plain request is on its way (task 5.4d).
        if (ServerKeyRouter.PinOf(request) is not null)
        {
            return await SendAsync(request, null, cancellationToken);
        }

        // Not even the refused request goes out: it would carry the password or the token in the open. Move first.
        if (trust.PlainRefused && request.RequestUri!.Scheme == Uri.UriSchemeHttp)
        {
            if (trust.MoveNow is { } move)
            {
                await move().WaitAsync(cancellationToken);
            }

            if (connection.Current is not { } now || !ServerAddressHandler.TryAimAtEncrypted(request, now))
            {
                return Refused(request);
            }

            await trust.EnsureVerifiedAsync(cancellationToken); // the yes above was about the plain address
            return await SendAsync(request, null, cancellationToken);
        }

        var plain = await connection.BeginPlainRequestAsync(cancellationToken);
        var answered = false;
        try
        {
            if (connection.Current is { } moved && ServerAddressHandler.TryAimAtEncrypted(request, moved))
            {
                plain.Dispose(); // it is not a plain request any more
                await trust.EnsureVerifiedAsync(cancellationToken); // the yes above was about the plain address
                return await SendAsync(request, null, cancellationToken);
            }

            var response = await SendAsync(request, plain, cancellationToken);
            PlainRequestBody.Watch(response, plain);
            answered = true; // the body lets go of it
            return response;
        }
        finally
        {
            if (!answered)
            {
                plain.Dispose();
            }
        }
    }

    /// <summary>The same kind of answer as the server's own "not now" (503): the app waits and keeps its login.</summary>
    private static HttpResponseMessage Refused(HttpRequestMessage request) => new(HttpStatusCode.ServiceUnavailable)
    {
        RequestMessage = request,
        Content = new StringContent(
            JsonSerializer.Serialize(new { title = PlainRefusedText, detail = PlainRefusedText, status = 503 }),
            Encoding.UTF8,
            "application/problem+json"),
    };

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, PlainRequest? plain, CancellationToken cancellationToken)
    {
        // The saved address can change while a request is on its way through this chain (task 4.9d: the app found its server at a new address).
        // The yes above is then about the NEW address, and this request still carries the old one: another computer may be there now. The same question
        // also keeps a request with a plain address, or with another key check, away from a server that is encrypted now (task 5.4c).
        if (connection.Current is not { } now || !EncryptedOnlyRule.MaySend(now, request.RequestUri!, ServerKeyRouter.PinOf(request)))
        {
            throw new HttpRequestException("The server's address changed. The request was not sent.");
        }

        using var cut = plain is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, plain.Cut);
        try
        {
            return await base.SendAsync(request, cut?.Token ?? cancellationToken);
        }
        catch (Exception exception) when (plain is { Cut.IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested)
        {
            // The app moved to the encrypted address and did not wait. For the caller the network failed: it tries again, over the new address.
            throw new HttpRequestException("The app uses the encrypted connection now. The plain request was ended.", exception);
        }
        catch (HttpRequestException)
        {
            trust.NoteRequestFailed(); // unreachable now: after the next success, the server may be a different one
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            trust.NoteRequestFailed(); // a time limit, not the caller giving up
            throw;
        }
    }
}

/// <summary>
/// Sits right above the handler that really sends. On Android that handler does not always throw an <see cref="HttpRequestException"/>
/// when the network fails: a cut connection ("unexpected end of stream") comes out as a Java IOException. The rest of the app
/// (connect, login, the start decision) only knows <see cref="HttpRequestException"/> as "the server cannot be reached", so any
/// other failure of the network is turned into one here. A caller giving up (cancel) or the time limit is NOT a network failure
/// and passes through unchanged.
/// </summary>
public sealed class NetworkFailureHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is not (HttpRequestException or OperationCanceledException))
        {
            throw new HttpRequestException("The network failed: " + exception.Message, exception);
        }
    }
}

/// <summary>Builds the chain of handlers that the app's HttpClients use.</summary>
public static class ServerHandlers
{
    /// <summary>
    /// The address handler, then the home-network rule, then the identity check, then <paramref name="network"/> (the handler
    /// that really sends). In the phone app that one must NOT follow redirects by itself (<c>AllowAutoRedirect = false</c>): a
    /// redirect to an internet address would skip the rule. The chain refuses a redirect answer as well.
    /// </summary>
    public static HttpMessageHandler Create(ServerConnection connection, HomeNetwork home, ServerTrust trust, HttpMessageHandler network) =>
        new ServerAddressHandler(connection)
        {
            InnerHandler = new HomeNetworkOnlyHandler(home)
            {
                InnerHandler = new ServerIdentityHandler(trust, connection) { InnerHandler = network },
            },
        };
}
