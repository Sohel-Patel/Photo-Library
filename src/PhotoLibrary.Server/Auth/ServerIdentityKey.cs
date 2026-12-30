using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Data.Entities;
using PhotoLibrary.Server.Networking;
using PhotoLibrary.Server.Settings;

namespace PhotoLibrary.Server.Auth;

/// <summary>
/// Holds the server's key pair in memory and signs proofs with it (task 4.9). The private half never leaves this class: there is no way to
/// ask for it.
/// </summary>
public sealed class ServerIdentityKey : IDisposable
{
    private readonly Lock _gate = new(); // one ECDsa object may not be used by two requests at the same time
    private ECDsa? _key;

    /// <summary>Made new at each start of the server.</summary>
    public byte[] StartNumber { get; } = RandomNumberGenerator.GetBytes(ServerProof.StartNumberBytes);

    /// <summary>The public half (SubjectPublicKeyInfo). Null when the key file could not be used: then this server cannot prove who it is.</summary>
    public byte[]? PublicKey { get; private set; }

    /// <summary>The key file was not there at this start and was made new.</summary>
    public bool JustMade { get; private set; }

    /// <summary>True when this library had another key before: every phone that connected encrypted will refuse this one.</summary>
    public bool IsReplaced { get; internal set; }

    /// <summary>The admin closed the warning about this new key: they know that the phones must be connected again (task 5.4g).</summary>
    public bool NewKeyIsKnown { get; internal set; }

    /// <summary>SHA-256 of the public half, or null without a key.</summary>
    public string? Fingerprint => PublicKey is { } key ? Convert.ToHexStringLower(SHA256.HashData(key)) : null;

    /// <summary>The HTTPS certificate of this key. The private half stays in the server: it goes only into the certificate.</summary>
    internal ServerCertificate? CreateCertificate(string libraryFolder) =>
        _key is { } key ? ServerCertificate.TryCreate(key, libraryFolder) : null;

    internal void Load(ECDsa key, bool justMade = false)
    {
        _key = key;
        JustMade = justMade;
        PublicKey = key.ExportSubjectPublicKeyInfo();
    }

    /// <summary>Signs the answer to one question. Null when there is no key.</summary>
    /// <param name="random">The phone's random number.</param>
    /// <param name="serverId">This server's id.</param>
    /// <param name="address">The address where the request arrived, from the connection itself.</param>
    /// <param name="port">The port where the request arrived, from the connection itself.</param>
    public ServerProofResponse? Prove(byte[] random, Guid serverId, IPAddress address, int port)
    {
        if (_key is not { } key)
        {
            return null;
        }

        var message = ServerProof.BuildMessage(random, serverId, address, port, StartNumber);
        lock (_gate)
        {
            return new ServerProofResponse(key.SignData(message, HashAlgorithmName.SHA256), StartNumber);
        }
    }

    public void Dispose() => _key?.Dispose();
}

/// <summary>
/// Runs once at start-up: loads the key file, or makes it on the first run. A key that cannot be used never stops the server: photos and
/// backups matter more, and phones can still connect by typing the address. The file is left as it is, because a new key would make every
/// phone connect again.
/// </summary>
internal sealed class ServerIdentityKeyHostedService(
    StorageLayout layout, ServerIdentityKey identityKey, HttpsEndpoint https, ILogger<ServerIdentityKeyHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var loaded = await ServerKeyStore.LoadOrCreateAsync(layout.ServerKeyFile, cancellationToken);
            identityKey.Load(loaded.Key, loaded.JustMade);
            https.UseKey(() => identityKey.CreateCertificate(layout.Root));

            if (loaded.Rights == PrivateFileRights.PutRight)
            {
                logger.LogWarning("Other accounts of this computer could use the server key file {KeyFile}. This was put right.", layout.ServerKeyFile);
            }
            else if (loaded.Rights == PrivateFileRights.NotPrivate)
            {
                logger.LogWarning(
                    "Other accounts of this computer may be able to read the server key file {KeyFile}, and the server cannot change that.",
                    layout.ServerKeyFile);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or CryptographicException)
        {
            logger.LogError(ex,
                "The server key file {KeyFile} cannot be used. Everything else works, but phones cannot find this server by themselves at a new address.",
                layout.ServerKeyFile);
            https.NoKey();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// The program never makes a new key without a word (task 5.4b). The library remembers its key's fingerprint in the database, so a library
/// that was copied without the key file, or lost it, is noticed at every start until the old file is back.
/// </summary>
internal sealed class ServerKeyHistoryHostedService(
    IServiceScopeFactory scopeFactory, ServerIdentityKey identityKey, ILogger<ServerKeyHistoryHostedService> logger) : IHostedService
{
    /// <summary>Marks a fingerprint that replaced an older key.</summary>
    private const string New = "new:";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (identityKey.Fingerprint is not { } current)
        {
            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ServerSettingsService>();
        var stored = await settings.GetKeyFingerprintAsync(cancellationToken);
        var before = stored;

        if (identityKey.JustMade && await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().Users.AnyAsync(cancellationToken))
        {
            stored = New + current; // the library is in use, and its key file was not there
        }
        else if (stored is null || (stored.StartsWith(New, StringComparison.Ordinal) && stored != New + current))
        {
            stored = current; // the first start with this rule, or the old key file was copied back
        }

        if (stored != before)
        {
            await settings.SetKeyFingerprintAsync(stored, cancellationToken);
        }

        // Closed for one key only. Any other key at a start forgets that, so the warning is there again after every further change.
        var closedFor = await settings.GetNewKeyWarningClosedForAsync(cancellationToken);
        if (closedFor is { Length: > 0 } && closedFor != current)
        {
            await settings.SetNewKeyWarningClosedForAsync("", cancellationToken);
        }

        identityKey.IsReplaced = stored != current;
        identityKey.NewKeyIsKnown = closedFor == current;
        if (identityKey is { IsReplaced: true, NewKeyIsKnown: false })
        {
            logger.LogWarning(
                "This server has a new security key. Copy the old key file back (data/server-identity.key), or connect every phone again");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
