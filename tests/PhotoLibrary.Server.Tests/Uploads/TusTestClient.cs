using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace PhotoLibrary.Server.Tests.Uploads;

/// <summary>
/// Sends tus requests the same way a phone will. tus is plain HTTP with a few special headers:
/// <list type="bullet">
/// <item><c>Tus-Resumable: 1.0.0</c> on every request (the protocol version).</item>
/// <item><c>Upload-Length</c>: the file size, sent when the upload is created.</item>
/// <item><c>Upload-Metadata</c>: "key base64value,key base64value".</item>
/// <item><c>Upload-Offset</c>: where the bytes in this PATCH start.</item>
/// </list>
/// </summary>
internal sealed class TusTestClient(HttpClient client, string? accessToken)
{
    public const string UploadsUrl = "/api/v1/uploads";

    /// <summary>POST: starts an upload. On success the answer is 201 with the upload's URL in "Location".</summary>
    public Task<HttpResponseMessage> CreateAsync(long uploadLength, IDictionary<string, string> metadata)
    {
        var request = NewRequest(HttpMethod.Post, UploadsUrl);
        request.Headers.Add("Upload-Length", uploadLength.ToString());
        request.Headers.Add("Upload-Metadata", string.Join(",",
            metadata.Select(m => $"{m.Key} {Convert.ToBase64String(Encoding.UTF8.GetBytes(m.Value))}")));
        return client.SendAsync(request);
    }

    /// <summary>Starts an upload for these bytes with correct metadata, as a phone would.</summary>
    public Task<HttpResponseMessage> CreateForAsync(byte[] file, string fileName = "IMG_0001.jpg") =>
        CreateAsync(file.Length, MetadataFor(file, fileName));

    /// <summary>PATCH: sends bytes, starting at <paramref name="offset"/>.</summary>
    public Task<HttpResponseMessage> PatchAsync(Uri uploadUrl, long offset, byte[] bytes)
    {
        var request = NewRequest(HttpMethod.Patch, uploadUrl.ToString());
        request.Headers.Add("Upload-Offset", offset.ToString());
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        return client.SendAsync(request);
    }

    /// <summary>HEAD: asks how many bytes the server already has (the answer is in "Upload-Offset").</summary>
    public Task<HttpResponseMessage> HeadAsync(Uri uploadUrl) =>
        client.SendAsync(NewRequest(HttpMethod.Head, uploadUrl.ToString()));

    /// <summary>The metadata a phone sends: file name, SHA-256 and modified date.</summary>
    public static Dictionary<string, string> MetadataFor(byte[] file, string fileName = "IMG_0001.jpg") => new()
    {
        ["filename"] = fileName,
        ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(file)),
        ["lastModified"] = "1720000000000", // 3 July 2024
    };

    public static long GetOffset(HttpResponseMessage response) =>
        long.Parse(response.Headers.GetValues("Upload-Offset").Single());

    private HttpRequestMessage NewRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Tus-Resumable", "1.0.0");
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }
        return request;
    }
}
