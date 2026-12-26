using System.Net;
using System.Security.Cryptography;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Storage;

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

    internal void Load(ECDsa key)
    {
        _key = key;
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
    StorageLayout layout, ServerIdentityKey identityKey, ILogger<ServerIdentityKeyHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var loaded = await ServerKeyStore.LoadOrCreateAsync(layout.ServerKeyFile, cancellationToken);
            identityKey.Load(loaded.Key);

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
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
