using System.Security.Authentication;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// The "handshake" in front of the pretend server: which key does the computer at this address show (<see cref="FakeServer.EncryptedAt"/>), and does the
/// app want it? Only after a yes does the request reach the pretend server, like on a real phone.
/// </summary>
internal sealed class PretendTls(FakeServer server, Func<byte[]?, bool> isMyServer) : HttpMessageHandler
{
    private readonly HttpMessageInvoker _server = new(server, disposeHandler: false);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var host = request.RequestUri!.Authority;
        if (server.IsDown || server.UnreachableHosts.Contains(host) || !server.EncryptedAt.TryGetValue(host, out var key))
        {
            throw new HttpRequestException("Nobody answers at " + host);
        }

        server.Handshakes.Add(host);
        return isMyServer(key)
            ? _server.SendAsync(request, cancellationToken)
            : throw new HttpRequestException("The SSL connection could not be established.", new AuthenticationException(ServerKeyPin.WrongKeyText));
    }
}
