using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Tests.Connect;

/// <summary>
/// Task 5.4c with REAL encryption on this computer: small TLS servers on free ports, and the app's own router in front of .NET's network handler. (On the
/// phone Android's handler takes that place: <c>PinnedServerHandler</c>, see <c>PinnedHandlerFileTests</c> and check 5.4.)
/// </summary>
public sealed class PinnedTlsTests : IDisposable
{
    private readonly ECDsa _mine = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly HttpClient _client = new(new ServerKeyRouter(NewNetHandler(null), NewNetHandler));

    public void Dispose()
    {
        _client.Dispose();
        _mine.Dispose();
        _other.Dispose();
    }

    [Fact]
    public async Task SavedKey_IsAccepted_WithARealServer()
    {
        using var server = new TlsServer(_mine);

        Assert.Equal("hello", await AskAsync(server, _mine));
    }

    [Fact]
    public async Task ExpiredCertificate_WithTheRightKey_IsAccepted()
    {
        using var server = new TlsServer(_mine, lastDay: new DateTimeOffset(2002, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal("hello", await AskAsync(server, _mine));
    }

    [Fact]
    public async Task WrongName_WithTheRightKey_IsAccepted()
    {
        using var server = new TlsServer(_mine, name: "CN=somebody-else.example");

        Assert.Equal("hello", await AskAsync(server, _mine));
    }

    [Fact]
    public async Task FakeServer_GetsNoRequest()
    {
        using var fake = new TlsServer(_other, name: "CN=PhotoLibrary"); // the same name as ours

        await Assert.ThrowsAsync<WrongServerKeyException>(() => AskAsync(fake, _mine));

        Assert.Equal(1, fake.Connections);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task OurCertificateSentByAStranger_IsRefused()
    {
        // The stranger's own certificate comes first, ours (everybody can copy it) behind it.
        using var ours = TlsServer.Certificate(_mine);
        using var fake = new TlsServer(_other, sentAlong: ours);

        await Assert.ThrowsAsync<WrongServerKeyException>(() => AskAsync(fake, _mine));

        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task ManyRequests_UseOneConnection()
    {
        using var server = new TlsServer(_mine);

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal("hello", await AskAsync(server, _mine));
        }

        Assert.Equal(20, server.Requests.Count);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task NewKey_NeverUsesAnOldConnection()
    {
        using var server = new TlsServer(_mine);
        await AskAsync(server, _mine); // this connection stays open

        // Now the phone expects another key at the same address. The open connection was checked for the OLD key: it must not be used.
        await Assert.ThrowsAsync<WrongServerKeyException>(() => AskAsync(server, _other));

        Assert.Equal(2, server.Connections);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task ReadingTheKey_SendsNoRequest()
    {
        using var server = new TlsServer(_mine);
        var shown = new ShownKey();
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Address + "secret-name");
        ServerKeyRouter.ReadKeyInto(request, shown);

        await Assert.ThrowsAsync<WrongServerKeyException>(() => _client.SendAsync(request));

        Assert.Equal(_mine.ExportSubjectPublicKeyInfo(), shown.Value);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task KeyCheck_WithAPlainAddress_IsRefusedBeforeSending()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:9/");
        ServerKeyRouter.UsePin(request, Text(_mine));

        var problem = await Assert.ThrowsAsync<HttpRequestException>(() => _client.SendAsync(request));

        Assert.Contains("needs an https address", problem.Message);
    }

    [Fact]
    public async Task HttpsWithoutASavedKey_IsStillCheckedByTheSystem()
    {
        using var server = new TlsServer(_mine);

        await Assert.ThrowsAsync<HttpRequestException>(() => _client.GetStringAsync(server.Address)); // nobody in the system knows this certificate

        Assert.Empty(server.Requests);
    }

    private async Task<string> AskAsync(TlsServer server, ECDsa saved)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Address);
        ServerKeyRouter.UsePin(request, Text(saved));
        using var response = await _client.SendAsync(request);
        return await response.Content.ReadAsStringAsync();
    }

    private static string Text(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    private static SocketsHttpHandler NewNetHandler(Func<byte[]?, bool>? isMyServer)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
        if (isMyServer is not null)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                isMyServer((certificate as X509Certificate2)?.PublicKey.ExportSubjectPublicKeyInfo())
                    ? true
                    : throw new AuthenticationException(ServerKeyPin.WrongKeyText);
        }

        return handler;
    }

    /// <summary>A tiny HTTPS server: it answers "hello" to every request and writes down the first line of each.</summary>
    private sealed class TlsServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly SslStreamCertificateContext _context;
        private readonly X509Certificate2 _certificate;
        private int _connections;

        public TlsServer(ECDsa key, string name = "CN=PhotoLibrary", DateTimeOffset? lastDay = null, X509Certificate2? sentAlong = null)
        {
            _certificate = Certificate(key, name, lastDay);
            _context = SslStreamCertificateContext.Create(_certificate, sentAlong is null ? null : [sentAlong], offline: true);
            _listener.Start();
            _ = AcceptAsync();
        }

        public string Address => $"https://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";

        public int Connections => _connections;

        public ConcurrentQueue<string> Requests { get; } = new();

        public static X509Certificate2 Certificate(ECDsa key, string name = "CN=PhotoLibrary", DateTimeOffset? lastDay = null)
        {
            using var signed = new CertificateRequest(name, key, HashAlgorithmName.SHA256).CreateSelfSigned(
                new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero), lastDay ?? new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero));

            // Windows cannot use a key that is only in memory (plan 5.4, section 12): load it once more. Windows' copy goes away with the certificate.
            return X509CertificateLoader.LoadPkcs12(signed.Export(X509ContentType.Pfx), password: null);
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _connections);
                    _ = ServeAsync(client);
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // The test is over.
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var connection = client;
            try
            {
                await using var stream = new SslStream(client.GetStream());
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = _context }, _stop.Token);
                using var reader = new StreamReader(stream, Encoding.ASCII);
                while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 } first)
                {
                    Requests.Enqueue(first);
                    while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 })
                    {
                        // The headers do not matter here.
                    }

                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 5\r\n\r\nhello"u8.ToArray(), _stop.Token);
                }
            }
            catch (Exception exception) when (exception is IOException or AuthenticationException or OperationCanceledException or ObjectDisposedException)
            {
                // The phone ended the connection.
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _certificate.Dispose();
            _stop.Dispose();
        }
    }
}
