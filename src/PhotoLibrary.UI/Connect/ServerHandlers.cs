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
        var address = connection.Address ?? throw new HttpRequestException("No server has been chosen yet.");
        var uri = request.RequestUri ?? throw new HttpRequestException("The request has no address.");

        if (uri.IsAbsoluteUri && uri.Host == PlaceholderBase.Host)
        {
            request.RequestUri = new Uri(address, uri.PathAndQuery.TrimStart('/'));
        }
        else if (!uri.IsAbsoluteUri || uri.GetLeftPart(UriPartial.Authority) != address.GetLeftPart(UriPartial.Authority))
        {
            // A second try of a request (see AuthorizingHandler) already carries the real address: that is fine.
            throw new HttpRequestException("This client only talks to the server that was chosen.");
        }

        return base.SendAsync(request, cancellationToken);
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

        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>Builds the chain of handlers that the app's HttpClients use.</summary>
public static class ServerHandlers
{
    /// <summary>
    /// The address handler, then the home-network rule, then <paramref name="network"/> (the handler that really sends).
    /// In the phone app that one must NOT follow redirects by itself (<c>AllowAutoRedirect = false</c>): a redirect to an
    /// internet address would skip the rule.
    /// </summary>
    public static HttpMessageHandler Create(ServerConnection connection, HomeNetwork home, HttpMessageHandler network) =>
        new ServerAddressHandler(connection)
        {
            InnerHandler = new HomeNetworkOnlyHandler(home) { InnerHandler = network },
        };
}
