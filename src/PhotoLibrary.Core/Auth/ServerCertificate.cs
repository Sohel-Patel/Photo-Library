using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;

namespace PhotoLibrary.Core.Auth;

/// <summary>
/// The server's HTTPS certificate (task 5.4b), self-signed and made at each start from the key in the library. A phone looks only at the
/// public key, so the name and the dates mean nothing and nothing ever expires.
/// <para>
/// Windows cannot use a key that is only in memory, so it keeps a copy in the profile of the account that runs the server: ONE saved key with
/// a fixed name, a different one for each library folder (<see cref="WindowsKeyName"/>). It is overwritten at each start, so a killed server
/// never leaves a second copy, and it is deleted when the server stops. A server on another library has another name, so it can never
/// overwrite or use this one. A second server on the SAME folder gets no certificate and never touches the key of the first.
/// </para>
/// </summary>
public sealed class ServerCertificate : IDisposable
{
    private static readonly DateTimeOffset FirstDay = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LastDay = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);

    private readonly IDisposable? _windowsKey;

    private ServerCertificate(X509Certificate2 certificate, IDisposable? windowsKey)
    {
        Certificate = certificate;
        _windowsKey = windowsKey;
    }

    public X509Certificate2 Certificate { get; }

    /// <summary>The name of Windows' saved key for this library folder. Made from the folder's full path, so a copy of a library has its own.</summary>
    public static string WindowsKeyName(string libraryFolder)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryFolder)).ToUpperInvariant(); // Windows' folders ignore case
        return "PhotoLibrary-https-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32];
    }

    /// <summary>Makes the certificate, or null when another running server already serves HTTPS from this library folder.</summary>
    /// <exception cref="CryptographicException">The certificate cannot be made.</exception>
    public static ServerCertificate? TryCreate(ECDsa serverKey, string libraryFolder)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new ServerCertificate(SelfSign(serverKey), windowsKey: null);
        }

        var windowsKey = WindowsKey.TryCreate(serverKey, WindowsKeyName(libraryFolder));
        if (windowsKey is null)
        {
            return null;
        }

        try
        {
            using var signer = new ECDsaCng(windowsKey.Key);
            return new ServerCertificate(SelfSign(signer), windowsKey);
        }
        catch
        {
            windowsKey.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Certificate.Dispose();
        _windowsKey?.Dispose();
    }

    private static X509Certificate2 SelfSign(ECDsa key) =>
        new CertificateRequest("CN=PhotoLibrary", key, HashAlgorithmName.SHA256).CreateSelfSigned(FirstDay, LastDay);

    /// <summary>The saved key, and the claim that says "a running server uses it" (it goes away by itself when the process ends).</summary>
    [SupportedOSPlatform("windows")]
    private sealed class WindowsKey : IDisposable
    {
        private readonly Mutex _claim;

        private WindowsKey(CngKey key, Mutex claim)
        {
            Key = key;
            _claim = claim;
        }

        public CngKey Key { get; }

        public static WindowsKey? TryCreate(ECDsa serverKey, string name)
        {
            // Keys belong to one Windows account, so the claim does too.
            using var identity = WindowsIdentity.GetCurrent();
            var claim = new Mutex(initiallyOwned: false, $@"Global\{name}-{identity.User?.Value}", out var isFirst);
            if (!isFirst)
            {
                claim.Dispose();
                return null;
            }

            var secret = PrivateBlob(serverKey);
            try
            {
                var parameters = new CngKeyCreationParameters
                {
                    Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
                    KeyCreationOptions = CngKeyCreationOptions.OverwriteExistingKey,
                };
                parameters.Parameters.Add(new CngProperty(CngKeyBlobFormat.EccPrivateBlob.Format, secret, CngPropertyOptions.None));
                return new WindowsKey(CngKey.Create(CngAlgorithm.ECDsaP256, name, parameters), claim);
            }
            catch
            {
                claim.Dispose();
                throw;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }

        /// <summary>
        /// Windows' own form of a P-256 private key (BCRYPT_ECCKEY_BLOB): "ECS2", the length 32, then X, Y and the private number.
        /// A named key cannot be made from the PKCS#8 form the file has (Windows says "not supported").
        /// </summary>
        private static byte[] PrivateBlob(ECDsa key)
        {
            var parts = key.ExportParameters(includePrivateParameters: true);
            var blob = new byte[8 + 3 * 32];
            BinaryPrimitives.WriteUInt32LittleEndian(blob, 0x32534345);
            BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4), 32);
            parts.Q.X!.CopyTo(blob, 8);
            parts.Q.Y!.CopyTo(blob, 40);
            parts.D!.CopyTo(blob, 72);
            CryptographicOperations.ZeroMemory(parts.D);
            return blob;
        }

        public void Dispose()
        {
            try
            {
                Key.Delete(); // also closes it
            }
            catch (CryptographicException)
            {
                Key.Dispose(); // it stays until the next start overwrites it
            }

            _claim.Dispose();
        }
    }
}
