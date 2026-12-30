using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PhotoLibrary.Core.Auth;

namespace PhotoLibrary.Server.Tests.Networking;

/// <summary>
/// Task 5.4a (trial): a certificate made from the server's key file works with the real web server (Kestrel) on this computer, and a client
/// that looks only at the public key accepts it and refuses every other key. The real classes come in 5.4b and 5.4c; until then the few lines
/// that make and check the certificate are here in the test. Each server is on a free port of this computer only.
/// </summary>
public sealed class ServerKeyCertificateTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("PhotoLibraryTests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task SavedKey_IsAccepted_AlthoughTheNameDoesNotMatch()
    {
        using var key = await LoadKeyAsync("library");
        await using var server = await TlsServer.StartAsync(key);

        Assert.Equal("hello", await server.AskAsync(PublicKeyOf(key)));
    }

    [Fact]
    public async Task SavedKey_IsAccepted_AlthoughTheCertificateIsTooOld()
    {
        using var key = await LoadKeyAsync("library");
        await using var server = await TlsServer.StartAsync(key, lastDay: new DateTimeOffset(2002, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal("hello", await server.AskAsync(PublicKeyOf(key)));
    }

    [Fact]
    public async Task OtherKey_IsRefused_AndTheServerGetsNoRequest()
    {
        using var saved = await LoadKeyAsync("library");
        using var stranger = await LoadKeyAsync("stranger");
        await using var server = await TlsServer.StartAsync(stranger);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => server.AskAsync(PublicKeyOf(saved)));

        Assert.IsType<AuthenticationException>(error.InnerException);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task CopiedLibrary_ShowsTheSameKey_SoThePhoneStillConnects()
    {
        using var original = await LoadKeyAsync("library");
        Directory.CreateDirectory(Path.Combine(_folder, "copy"));
        File.Copy(KeyFile("library"), KeyFile("copy"));

        using var copied = await LoadKeyAsync("copy");
        await using var server = await TlsServer.StartAsync(copied);

        Assert.Equal("hello", await server.AskAsync(PublicKeyOf(original)));
    }

    [Fact]
    public async Task KeyThatIsOnlyInMemory_CannotBeUsedOnWindows()
    {
        // The reason for question H7: Windows needs its own copy of the key. When this test fails one day, .NET or Windows can do it without.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var key = await LoadKeyAsync("library");
        await using var server = await TlsServer.StartAsync(key, onlyInMemory: true);

        await Assert.ThrowsAsync<HttpRequestException>(() => server.AskAsync(PublicKeyOf(key)));
    }

    private string KeyFile(string library) => Path.Combine(_folder, library, "server-identity.key");

    private async Task<ECDsa> LoadKeyAsync(string library)
    {
        Directory.CreateDirectory(Path.Combine(_folder, library));
        return (await ServerKeyStore.LoadOrCreateAsync(KeyFile(library), CancellationToken.None)).Key;
    }

    private static byte[] PublicKeyOf(ECDsa key) => key.ExportSubjectPublicKeyInfo();

    private sealed class TlsServer(WebApplication app, X509Certificate2 certificate) : IAsyncDisposable
    {
        private int _requests;

        public int Requests => _requests;

        public static async Task<TlsServer> StartAsync(ECDsa key, DateTimeOffset? lastDay = null, bool onlyInMemory = false)
        {
            var request = new CertificateRequest("CN=PhotoLibrary", key, HashAlgorithmName.SHA256);
            var certificate = request.CreateSelfSigned(
                new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero), lastDay ?? new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero));
            if (!onlyInMemory)
            {
                // Export and load again: Windows then keeps a copy of the key in the account's profile until the certificate is disposed.
                using var first = certificate;
                certificate = X509CertificateLoader.LoadPkcs12(first.Export(X509ContentType.Pfx), password: null);
            }

            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrelHttpsConfiguration();
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));

            var server = new TlsServer(builder.Build(), certificate);
            server.App.Run(context =>
            {
                Interlocked.Increment(ref server._requests);
                return context.Response.WriteAsync("hello");
            });
            await server.App.StartAsync();
            return server;
        }

        private WebApplication App => app;

        /// <summary>One request from a client that decides by the public key alone.</summary>
        public async Task<string> AskAsync(byte[] savedPublicKey)
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, shown, _, _) =>
                    shown is not null && CryptographicOperations.FixedTimeEquals(shown.PublicKey.ExportSubjectPublicKeyInfo(), savedPublicKey),
            });
            return await client.GetStringAsync(new Uri(address));
        }

        public async ValueTask DisposeAsync()
        {
            await app.DisposeAsync();
            certificate.Dispose();
        }
    }
}
