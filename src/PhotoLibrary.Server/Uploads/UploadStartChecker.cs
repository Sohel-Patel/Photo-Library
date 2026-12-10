using System.Net;
using PhotoLibrary.Server.Assets;
using tusdotnet.Models;

namespace PhotoLibrary.Server.Uploads;

/// <summary>Why an upload was refused: the HTTP status code and a message for the user.</summary>
public sealed record UploadRefusal(HttpStatusCode StatusCode, string Message);

/// <summary>
/// The checks before an upload starts, so a phone never sends a file the server will not keep.
/// The same checks run again when the upload is finished (step 5c), because things can change meanwhile.
/// </summary>
public sealed class UploadStartChecker(AssetCheckService assetCheck, UploadLimitService limits)
{
    /// <returns>Null if the upload may start, otherwise why not.</returns>
    public async Task<UploadRefusal?> CheckAsync(
        Guid ownerId,
        long uploadLength,
        IReadOnlyDictionary<string, Metadata> metadata,
        CancellationToken cancellationToken)
    {
        // 400: the request itself is wrong.
        if (!UploadMetadata.TryParse(metadata, out var upload, out var error))
        {
            return new UploadRefusal(HttpStatusCode.BadRequest, error);
        }

        if (uploadLength <= 0)
        {
            return new UploadRefusal(HttpStatusCode.BadRequest, "The file is empty.");
        }

        // 409: the user already has this exact file. The phone can mark it as backed up.
        // Also 409: the user deleted this exact file forever on the server. A client that skips assets/check
        // cannot bring it back (task 3.6).
        var check = await assetCheck.CheckAsync(ownerId, [upload.Sha256], cancellationToken);
        if (check.DeletedOnServer.Count > 0)
        {
            return new UploadRefusal(
                HttpStatusCode.Conflict, "You deleted this file forever on the server. It is not backed up again.");
        }

        if (check.Missing.Count == 0)
        {
            return new UploadRefusal(HttpStatusCode.Conflict, "You already have this file.");
        }

        // 507: no space (quota, server limit or disk). The phone should stop the backup and tell the user.
        // A file that is too big is refused earlier by tusdotnet itself, with 413.
        var (allowed, reason) = await limits.CheckAsync(ownerId, uploadLength, cancellationToken);
        if (!allowed)
        {
            return new UploadRefusal(HttpStatusCode.InsufficientStorage, reason);
        }

        return null;
    }
}
