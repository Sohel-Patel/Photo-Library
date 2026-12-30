using Java.Security.Cert;
using Javax.Net.Ssl;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Android's own network handler for ONE server key (task 5.4c, "way B" of the plan, section 12). It has one socket factory of its own for its whole
/// life, so Android uses an open connection again (with .NET's certificate callback it would make a new one for every request).
/// <para>
/// Three rules. (1) Only the FIRST certificate counts: that is the server's own, the others are only what the server sends along. (2) An open connection
/// is not checked again, so this handler never changes its question: another key gets another handler (<see cref="ServerKeyRouter"/>). (3) The name
/// check is switched off here and nowhere else: the key was already checked, and the certificate has no name of the server.
/// </para>
/// </summary>
public sealed class PinnedServerHandler : Xamarin.Android.Net.AndroidMessageHandler
{
    private readonly SSLSocketFactory _factory;

    /// <param name="isMyServer">Gets the key of the server's own certificate (SubjectPublicKeyInfo).</param>
    public PinnedServerHandler(Func<byte[]?, bool> isMyServer)
    {
        var context = SSLContext.GetInstance("TLS") ?? throw new InvalidOperationException("Android has no TLS.");
        context.Init(null, [new OnlyMyServer(isMyServer)], null);
        _factory = context.SocketFactory ?? throw new InvalidOperationException("Android made no socket factory.");
    }

    protected override SSLSocketFactory? ConfigureCustomSSLSocketFactory(HttpsURLConnection connection) => _factory;

    protected override IHostnameVerifier? GetSSLHostnameVerifier(HttpsURLConnection connection) => AnyName.Instance;

    private sealed class AnyName : Java.Lang.Object, IHostnameVerifier
    {
        public static readonly AnyName Instance = new();

        public bool Verify(string? hostname, ISSLSession? session) => true; // OnlyMyServer has already checked the key
    }

    private sealed class OnlyMyServer(Func<byte[]?, bool> isMyServer) : Java.Lang.Object, IX509TrustManager
    {
        public void CheckClientTrusted(X509Certificate[]? chain, string? authType) => throw new CertificateException("This app is not a server.");

        public void CheckServerTrusted(X509Certificate[]? chain, string? authType)
        {
            if (!isMyServer(chain is { Length: > 0 } ? chain[0].PublicKey?.GetEncoded() : null))
            {
                throw new CertificateException(ServerKeyPin.WrongKeyText);
            }
        }

        public X509Certificate[] GetAcceptedIssuers() => [];
    }
}
