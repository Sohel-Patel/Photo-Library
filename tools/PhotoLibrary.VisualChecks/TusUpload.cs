using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// Uploads one small file with the tus protocol (https://tus.io), like the phone will: POST says how big the file is
/// and sends its name, hash and modified date; one PATCH sends all the bytes. The file is saved (hash, date, move into
/// the library, database row) inside that last PATCH, so when this returns the item is in the library.
/// For made-up test clips only: no resume, no retries.
/// </summary>
public static class TusUpload
{
    private const string UploadsPath = "api/v1/uploads";

    /// <param name="http">Has the server as its address and the login header (see <see cref="DevApi.LoginAsync"/>).</param>
    /// <param name="lastModifiedUtc">The file's "modified" date as the phone would send it (the date of the item if the file has none).</param>
    /// <exception cref="VisualCheckException">The server refused the upload.</exception>
    public static async Task UploadAsync(HttpClient http, string file, DateTime lastModifiedUtc, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(file, cancellationToken);
        var metadata = new Dictionary<string, string>
        {
            ["filename"] = Path.GetFileName(file),
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            ["lastModified"] = new DateTimeOffset(lastModifiedUtc, TimeSpan.Zero).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
        };

        using var create = new HttpRequestMessage(HttpMethod.Post, UploadsPath);
        create.Headers.Add("Tus-Resumable", "1.0.0");
        create.Headers.Add("Upload-Length", bytes.Length.ToString(CultureInfo.InvariantCulture));
        create.Headers.Add("Upload-Metadata", string.Join(",", metadata.Select(m => $"{m.Key} {Convert.ToBase64String(Encoding.UTF8.GetBytes(m.Value))}")));
        using var created = await http.SendAsync(create, cancellationToken);
        if (created.StatusCode != HttpStatusCode.Created || created.Headers.Location is null)
        {
            throw new VisualCheckException($"The server refused the upload of {Path.GetFileName(file)} ({(int)created.StatusCode}).");
        }

        using var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri(http.BaseAddress!, created.Headers.Location));
        patch.Headers.Add("Tus-Resumable", "1.0.0");
        patch.Headers.Add("Upload-Offset", "0");
        patch.Content = new ByteArrayContent(bytes);
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        using var sent = await http.SendAsync(patch, cancellationToken);
        if (sent.StatusCode != HttpStatusCode.NoContent)
        {
            throw new VisualCheckException($"Sending the bytes of {Path.GetFileName(file)} failed ({(int)sent.StatusCode}).");
        }
    }

    /// <summary>
    /// Only the first request of an upload (POST), the one that can be refused (task 3.6b: 409 for a photo that was
    /// deleted forever). Nothing is sent after it; an upload that was created is left to expire.
    /// </summary>
    public static async Task<HttpStatusCode> StartOnlyAsync(HttpClient http, byte[] bytes, string fileName, DateTime lastModifiedUtc, CancellationToken cancellationToken)
    {
        var metadata = new Dictionary<string, string>
        {
            ["filename"] = fileName,
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            ["lastModified"] = new DateTimeOffset(lastModifiedUtc, TimeSpan.Zero).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
        };

        using var create = new HttpRequestMessage(HttpMethod.Post, UploadsPath);
        create.Headers.Add("Tus-Resumable", "1.0.0");
        create.Headers.Add("Upload-Length", bytes.Length.ToString(CultureInfo.InvariantCulture));
        create.Headers.Add("Upload-Metadata", string.Join(",", metadata.Select(m => $"{m.Key} {Convert.ToBase64String(Encoding.UTF8.GetBytes(m.Value))}")));
        using var created = await http.SendAsync(create, cancellationToken);
        return created.StatusCode;
    }
}
