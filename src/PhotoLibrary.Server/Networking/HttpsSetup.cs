using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Server.Auth;

namespace PhotoLibrary.Server.Networking;

/// <summary>
/// The second port, for encrypted connections (task 5.4): the only way for phones and other devices. HTTPS is only "on" when the port could
/// be taken AND a certificate could be made from the library's key; in every other case the server runs without it and says why.
/// Plain HTTP is not opened to the network then (see <see cref="PlainHttpGuard"/>).
/// </summary>
public sealed class HttpsEndpoint(IOptions<PhotoLibraryOptions> options, ILogger<HttpsEndpoint> logger) : IDisposable
{
    private ServerCertificate? _certificate;
    private int? _listeningPort;

    /// <summary>The port that answers encrypted connections now, or null. Phones are told only this.</summary>
    public int? Port => _certificate is null ? null : _listeningPort;

    public X509Certificate2? Certificate => _certificate?.Certificate;

    /// <summary>The library's key and the port, in the form for a QR code (task 5.4e). Null when HTTPS is not on.</summary>
    public string? KeyAddress =>
        Port is { } port && Certificate is { } certificate
            ? Contracts.Server.ServerKeyInLink.BuildAddress(certificate.PublicKey.ExportSubjectPublicKeyInfo(), port)
            : null;

    /// <summary>Why HTTPS is off, and how to put it right, in words for the admin. Null when it is on.</summary>
    public string? Problem { get; private set; }

    /// <summary>Called while Kestrel is set up, before the key is loaded. False: nothing is listened on.</summary>
    internal bool TryReservePort()
    {
        var settings = options.Value;
        if (settings.HttpsPort == 0)
        {
            Problem = NoPhones("Encrypted connections are switched off (HttpsPort is 0 in the config file). Remove that line");
            logger.LogWarning("HttpsPort is 0: encrypted connections are off, so no phone and no browser on another device can connect");
            return false;
        }

        // A server that already used this number for its normal port before the update must still start.
        if (settings.HttpsPort == settings.Port)
        {
            Problem = NoPhones($"HttpsPort and Port are both {settings.HttpsPort} in the config file. Choose another number for HttpsPort");
            logger.LogError(
                "HttpsPort and Port are both {Port}. The server runs without encrypted connections. Choose another HttpsPort in the config file",
                settings.HttpsPort);
            return false;
        }

        // Kestrel would stop the whole server for a port that another program uses, so it is tried first.
        if (IsTaken(settings.HttpsPort, settings.ListenOnNetwork))
        {
            Problem = NoPhones($"Another program uses port {settings.HttpsPort}. Close that program, or choose another HttpsPort in the config file");
            logger.LogError(
                "Port {Port} (HttpsPort) is used by another program. The server runs without encrypted connections",
                settings.HttpsPort);
            return false;
        }

        _listeningPort = settings.HttpsPort;
        return true;
    }

    /// <summary>Called once the library's key is loaded, before the server takes connections.</summary>
    internal void UseKey(Func<ServerCertificate?> makeCertificate)
    {
        if (_listeningPort is null)
        {
            return;
        }

        try
        {
            _certificate = makeCertificate();
        }
        catch (CryptographicException ex)
        {
            logger.LogError(ex, "The certificate for encrypted connections cannot be made. The server runs without them");
            Problem = NoPhones("The certificate for encrypted connections cannot be made (the server's log says why). Put that right");
            return;
        }

        if (_certificate is null)
        {
            Problem = NoPhones("Another PhotoLibrary server is already running on this library. Stop it");
            logger.LogError("Another server already uses this library for encrypted connections. This one runs without them");
        }
        else
        {
            logger.LogInformation("Encrypted connections (HTTPS) are on port {Port}", _listeningPort);
        }
    }

    /// <summary>The key file cannot be used (the key service logs the details).</summary>
    internal void NoKey()
    {
        if (_listeningPort is not null)
        {
            Problem = NoPhones(@"The server's security key file cannot be used. Copy data\server-identity.key back from your copy of the library");
        }
    }

    /// <summary>Without HTTPS no phone can connect (plain HTTP is never opened again), so every reason says that first and ends with the way out.</summary>
    private static string NoPhones(string whyAndWhatToDo) => $"No phone can connect. {whyAndWhatToDo}, then restart the server PC.";

    public void Dispose() => _certificate?.Dispose();

    private static bool IsTaken(int port, bool onNetwork)
    {
        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(listener => listener.Port == port))
        {
            return true;
        }

        // Windows can also reserve whole ranges of ports without a listener: only trying shows that.
        IPAddress[] addresses = onNetwork ? [IPAddress.Any] : [IPAddress.Loopback];
        foreach (var address in addresses)
        {
            try
            {
                using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                socket.Bind(new IPEndPoint(address, port));
            }
            catch (SocketException)
            {
                return true;
            }
        }

        return false;
    }
}

public static class HttpsSetup
{
    /// <summary>NORMAL mode only: setup mode and "library not found" mode have no key, so they have no HTTPS.</summary>
    public static IServiceCollection AddPhotoLibraryHttps(this IServiceCollection services)
    {
        services.AddSingleton<HttpsEndpoint>();
        services.AddSingleton<AdminWarnings>();
        services.AddHttpContextAccessor();
        services.AddScoped<RequestConnection>();
        services.AddOptions<KestrelServerOptions>()
            .Configure<IOptions<PhotoLibraryOptions>, HttpsEndpoint>((kestrel, options, https) =>
            {
                if (!https.TryReservePort())
                {
                    return;
                }

                void Encrypted(Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions listen) => listen.UseHttps(new HttpsConnectionAdapterOptions
                {
                    // Asked for each connection: the key is loaded after this setup, but before the first connection.
                    ServerCertificateSelector = (_, _) => https.Certificate,
                    SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                });

                if (options.Value.ListenOnNetwork)
                {
                    kestrel.ListenAnyIP(options.Value.HttpsPort, Encrypted);
                }
                else
                {
                    kestrel.ListenLocalhost(options.Value.HttpsPort, Encrypted);
                }
            });
        return services;
    }
}

/// <summary>What the admin must be told about the security of this server (task 5.4b). The Users and Report pages show it (task 5.4g).</summary>
public sealed class AdminWarnings(HttpsEndpoint https, ServerIdentityKey identityKey)
{
    public const string NewKey = "This server has a new security key. Copy the old key file back, or connect every phone again.";

    /// <summary><see cref="NewKey"/> while it must be shown, else null. The admin can close it (<see cref="ServerIdentityKey.NewKeyIsKnown"/>).</summary>
    public string? NewKeyWarning => identityKey is { IsReplaced: true, NewKeyIsKnown: false } ? NewKey : null;

    public IReadOnlyList<string> Read()
    {
        var warnings = new List<string>();
        if (https.Problem is { } problem)
        {
            warnings.Add(problem);
        }

        if (NewKeyWarning is { } newKey)
        {
            warnings.Add(newKey);
        }

        return warnings;
    }
}
