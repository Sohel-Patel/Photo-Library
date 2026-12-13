using Microsoft.AspNetCore.Http;

namespace PhotoLibrary.Server.Logging;

/// <summary>
/// The small note at the end of the log line of a resumable-upload request (task 3.9a): "HTTP PATCH /api/v1/uploads/abc responded 204 in
/// 12.3 ms [Upload-Offset 1048576]". The upload id is already in the path; the note adds the offset, so the log shows whether an upload
/// went on from the place where it stopped (a HEAD, then a PATCH with an offset above 0) or started again (a new POST). The offset is a
/// number the client says, and never a file name or a secret. Every other request gets no note.
/// </summary>
public static class UploadLogNote
{
    private const string UploadsPath = "/api/v1/uploads";

    /// <summary>Empty for a request that is not an upload request. Called when the request has ended, so the answer's headers are there.</summary>
    public static string For(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments(UploadsPath, StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        // PATCH: the offset the client writes at (request header). HEAD: the offset the server already has (answer header).
        // POST: the size the client announces (Upload-Length), when it is a number.
        var offset = FirstNumber(context.Request.Headers["Upload-Offset"].ToString())
            ?? FirstNumber(context.Response.Headers["Upload-Offset"].ToString());
        if (offset is not null)
        {
            return $" [Upload-Offset {offset}]";
        }

        var length = FirstNumber(context.Request.Headers["Upload-Length"].ToString());
        return length is not null ? $" [Upload-Length {length}]" : "";
    }

    private static long? FirstNumber(string text) =>
        long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
}
