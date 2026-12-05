using System.Security.Cryptography;

namespace PhotoLibrary.Core.Auth;

/// <summary>
/// The secret key that signs access tokens. It is made on the first run and saved in
/// <c>StorageRoot/data</c>, so it is never in the repository and every install has its own key.
/// Later runs load the same key, so tokens stay valid after a restart.
/// Anyone with this file can make valid tokens: keep the data folder private.
/// </summary>
public static class SigningKeyStore
{
    /// <summary>512 bits: the size HMAC-SHA256 works best with.</summary>
    public const int KeySizeBytes = 64;

    public static async Task<byte[]> LoadOrCreateAsync(string keyFile, CancellationToken cancellationToken)
    {
        if (!File.Exists(keyFile))
        {
            await CreateAsync(keyFile, cancellationToken);
        }

        var text = await File.ReadAllTextAsync(keyFile, cancellationToken);
        byte[] key;
        try
        {
            key = Convert.FromBase64String(text.Trim());
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException(
                $"The signing key file '{keyFile}' is damaged. Delete it and restart the server (everyone will have to log in again).", ex);
        }

        if (key.Length < 32)
        {
            throw new InvalidOperationException(
                $"The signing key in '{keyFile}' is too short. Delete it and restart the server (everyone will have to log in again).");
        }

        return key;
    }

    private static async Task CreateAsync(string keyFile, CancellationToken cancellationToken)
    {
        var key = RandomNumberGenerator.GetBytes(KeySizeBytes);

        // Write to a temp file first, then rename. A crash in the middle never leaves a half-written key.
        var tempFile = keyFile + ".tmp";
        var fileOptions = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite; // only the owner can read it
        }

        await using (var writer = new StreamWriter(tempFile, fileOptions))
        {
            await writer.WriteAsync(Convert.ToBase64String(key).AsMemory(), cancellationToken);
        }

        try
        {
            File.Move(tempFile, keyFile, overwrite: false);
        }
        catch (IOException) when (File.Exists(keyFile))
        {
            // Another start made the key at the same moment. Keep that one.
            File.Delete(tempFile);
        }
    }
}
