using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using PhotoLibrary.Core.Assets;
using tusdotnet.Models;

namespace PhotoLibrary.Server.Uploads;

/// <summary>
/// The extra values the phone sends when it starts an upload (the tus "Upload-Metadata" header):
/// <list type="bullet">
/// <item><c>filename</c> (required): the name on the phone, e.g. IMG_0001.jpg. Only used as the file name, never for the folder.</item>
/// <item><c>sha256</c> (required): the file's hash, 64 hex characters.</item>
/// <item><c>lastModified</c> (optional): the file's modified date on the phone, in milliseconds since 1 January 1970 UTC.</item>
/// </list>
/// </summary>
public sealed record UploadMetadata(string FileName, string Sha256, DateTime? LastModifiedUtc)
{
    public const string FileNameKey = "filename";
    public const string Sha256Key = "sha256";
    public const string LastModifiedKey = "lastModified";

    /// <summary>Same limit as the OriginalFileName column in the database.</summary>
    private const int MaxFileNameLength = 255;

    /// <summary>Reads and checks the values. If something is wrong, <paramref name="error"/> says what.</summary>
    public static bool TryParse(
        IReadOnlyDictionary<string, Metadata> metadata,
        [NotNullWhen(true)] out UploadMetadata? result,
        out string error)
    {
        result = null;

        var fileName = GetText(metadata, FileNameKey)?.Trim();
        if (string.IsNullOrEmpty(fileName) || fileName.Length > MaxFileNameLength)
        {
            error = $"'{FileNameKey}' is required and can have at most {MaxFileNameLength} characters.";
            return false;
        }

        if (!Sha256Hash.TryNormalize(GetText(metadata, Sha256Key), out var sha256))
        {
            error = $"'{Sha256Key}' is required and must be a SHA-256 hash (64 hex characters).";
            return false;
        }

        DateTime? lastModifiedUtc = null;
        var lastModifiedText = GetText(metadata, LastModifiedKey);
        if (lastModifiedText is not null)
        {
            if (!long.TryParse(lastModifiedText, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds)
                || milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                error = $"'{LastModifiedKey}' must be a whole number of milliseconds since 1 January 1970 UTC.";
                return false;
            }

            lastModifiedUtc = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime;
        }

        result = new UploadMetadata(fileName, sha256, lastModifiedUtc);
        error = "";
        return true;
    }

    private static string? GetText(IReadOnlyDictionary<string, Metadata> metadata, string key) =>
        metadata.TryGetValue(key, out var value) ? value.GetString(Encoding.UTF8) : null;
}
