using System.Security.Cryptography;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Checks the server's proof with .NET's own ECDSA code (task 4.9d): P-256, SHA-256, a signature of 64 bytes (r then s), the same as the server makes.
/// Plain .NET, so the tests compile this very file. It lives here because the shared UI project is also built for the browser, which has no ECDSA.
/// </summary>
public sealed class EcdsaProofChecker : IServerProofChecker
{
    private const string P256 = "1.2.840.10045.3.1.7";

    public bool IsUsableKey(byte[] publicKey)
    {
        using var key = Read(publicKey);
        return key is not null;
    }

    public bool IsSignedBy(byte[] publicKey, byte[] message, byte[] signature)
    {
        try
        {
            using var key = Read(publicKey);
            return key is not null && key.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static ECDsa? Read(byte[] publicKey)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(publicKey, out var read);
            if (read == publicKey.Length && key.ExportParameters(includePrivateParameters: false).Curve.Oid.Value == P256)
            {
                return key;
            }
        }
        catch (CryptographicException)
        {
            // Not a key.
        }

        key.Dispose();
        return null;
    }
}
