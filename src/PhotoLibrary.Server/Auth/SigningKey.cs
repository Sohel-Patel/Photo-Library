using Microsoft.IdentityModel.Tokens;
using PhotoLibrary.Core.Auth;
using PhotoLibrary.Core.Storage;

namespace PhotoLibrary.Server.Auth;

/// <summary>
/// Holds the token signing key in memory. It is loaded once at start-up by
/// <see cref="SigningKeyHostedService"/> and then used to make and check every access token.
/// </summary>
public sealed class SigningKey
{
    private const string NotLoaded = "The signing key is not loaded yet. It is loaded when the server starts.";

    private SymmetricSecurityKey? _key;
    private byte[]? _fileUrlKey;

    public SymmetricSecurityKey SecurityKey => _key ?? throw new InvalidOperationException(NotLoaded);

    /// <summary>The key for signed file links. Made from the same secret, but different (see <see cref="FileUrlSigner"/>).</summary>
    public byte[] FileUrlKey => _fileUrlKey ?? throw new InvalidOperationException(NotLoaded);

    internal void Load(byte[] keyBytes)
    {
        _key = new SymmetricSecurityKey(keyBytes);
        _fileUrlKey = FileUrlSigner.DeriveKey(keyBytes);
    }
}

/// <summary>
/// Runs once at start-up: loads the key file, or makes it on the first run.
/// It is registered after the storage set-up, so the data folder already exists.
/// </summary>
internal sealed class SigningKeyHostedService(StorageLayout layout, SigningKey signingKey) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken) =>
        signingKey.Load(await SigningKeyStore.LoadOrCreateAsync(layout.SigningKeyFile, cancellationToken));

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
