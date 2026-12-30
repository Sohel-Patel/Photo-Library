using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// The handler that really sends the app's requests (the last one in the chain of <c>ServerHandlers</c>). A request to an encrypted server of ours goes
/// through a <see cref="PinnedServerHandler"/> that accepts only the saved key (task 5.4c); <see cref="ServerKeyRouter"/> chooses.
/// </summary>
public static class AppNetwork
{
    public static HttpMessageHandler CreateHandler() => new ServerKeyRouter(CreatePlainHandler(), CreatePinnedHandler);

    private static NetworkFailureHandler CreatePinnedHandler(Func<byte[]?, bool> isMyServer) =>
        new() { InnerHandler = new PinnedServerHandler(isMyServer) { AllowAutoRedirect = false, UseCookies = false } }; // the same two rules as below

    private static NetworkFailureHandler CreatePlainHandler() =>
        new NetworkFailureHandler // Android's handler throws a Java IOException when a connection is cut: make it an HttpRequestException
        {
            InnerHandler = new HttpClientHandler
            {
                // NO redirects: a home server could answer "go to http://some-internet-address", and a followed redirect would skip
                // the home-network rule. The chain in PhotoLibrary.UI also refuses a redirect answer. Our own API never redirects.
                AllowAutoRedirect = false,
                UseCookies = false,
            },
        };
}
