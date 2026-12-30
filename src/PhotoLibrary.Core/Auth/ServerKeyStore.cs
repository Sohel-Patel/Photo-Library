using System.Security.Cryptography;

namespace PhotoLibrary.Core.Auth;

/// <summary>The server's key pair, and what the check of the file's rights found.</summary>
public sealed record LoadedServerKey(ECDsa Key, PrivateFileRights Rights, bool JustMade = false);

/// <summary>
/// The key pair (ECDSA P-256) with which the server proves to a phone that it is the same server as before (task 4.9). It is made once and
/// kept in <c>StorageRoot/data</c>, so it stays the same after a restart, an update and a reinstall over the same library.
/// <para>
/// Whoever has this file can pretend to be the server. So only the account that runs the server may use it (<see cref="PrivateFile"/>),
/// and an existing file is NEVER replaced by a new key: every phone would have to connect again.
/// </para>
/// </summary>
public static class ServerKeyStore
{
    private const int KeySizeBits = 256;
    private const int MaxReadAttempts = 40;
    private static readonly TimeSpan WaitBetweenReads = TimeSpan.FromMilliseconds(50);

    /// <exception cref="InvalidOperationException">The file is damaged. It is left as it is.</exception>
    /// <exception cref="IOException">The file cannot be read or made.</exception>
    /// <exception cref="UnauthorizedAccessException">This account may not read the file.</exception>
    public static async Task<LoadedServerKey> LoadOrCreateAsync(string keyFile, CancellationToken cancellationToken)
    {
        var justMade = !File.Exists(keyFile);
        if (justMade)
        {
            await CreateAsync(keyFile, cancellationToken);
        }

        var rights = PrivateFile.CheckAndPutRight(keyFile);
        var text = await ReadAsync(keyFile, cancellationToken);

        var key = ECDsa.Create();
        try
        {
            key.ImportPkcs8PrivateKey(Convert.FromBase64String(text.Trim()), out _);
            if (key.KeySize != KeySizeBits)
            {
                throw new CryptographicException("Not a P-256 key.");
            }

            return new LoadedServerKey(key, rights, justMade);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            key.Dispose();
            throw new InvalidOperationException($"The server key file '{keyFile}' is damaged.", ex);
        }
    }

    /// <summary>
    /// Reads the key file. On Windows a file that is renamed stays open with the right to delete it for a moment after its new name is
    /// visible. When another start has just made the key, opening it can fail in that moment with "used by another process". So ONLY that
    /// error is tried again, for about 2 seconds; the last try gives Windows' own error. Nothing is ever written here.
    /// </summary>
    private static async Task<string> ReadAsync(string keyFile, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await File.ReadAllTextAsync(keyFile, cancellationToken);
            }
            catch (IOException ex) when (attempt < MaxReadAttempts && IsInUse(ex))
            {
                await Task.Delay(WaitBetweenReads, cancellationToken);
            }
        }
    }

    /// <summary>Windows' ERROR_SHARING_VIOLATION (32) and ERROR_LOCK_VIOLATION (33). "Access denied" is another error and is not one of them.</summary>
    private static bool IsInUse(IOException exception) =>
        OperatingSystem.IsWindows() && (exception.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021));

    private static async Task CreateAsync(string keyFile, CancellationToken cancellationToken)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var text = Convert.ToBase64String(key.ExportPkcs8PrivateKey());

        // Write to a temp file first, then rename (the rights go with it). A crash in the middle never leaves a half-written key.
        // The temp name is new every time: an old temp file would keep its old rights.
        var tempFile = $"{keyFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var writer = new StreamWriter(PrivateFile.Create(tempFile)))
            {
                await writer.WriteAsync(text.AsMemory(), cancellationToken);
            }

            File.Move(tempFile, keyFile, overwrite: false);
        }
        catch (IOException) when (File.Exists(keyFile))
        {
            // Another start made the key at the same moment. Keep that one.
        }
        finally
        {
            File.Delete(tempFile); // does nothing after the rename
        }
    }
}
