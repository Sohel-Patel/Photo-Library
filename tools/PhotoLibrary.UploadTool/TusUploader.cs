using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace PhotoLibrary.UploadTool;

/// <summary>A photo or video found in the folder, with its SHA-256 hash.</summary>
public sealed record LocalFile(string FullPath, string RelativePath, long SizeBytes, string Sha256);

/// <summary>What happened to one upload.</summary>
public enum TusOutcome
{
    /// <summary>All bytes were sent. (Whether the server KEPT the file is checked afterwards with assets/check.)</summary>
    Sent,

    /// <summary>The server says it already has this file.</summary>
    AlreadyOnServer,

    /// <summary>The server refused the upload, or the connection failed too often. See the reason.</summary>
    NotSent,
}

public sealed record TusResult(TusOutcome Outcome, string Reason = "");

/// <summary>
/// Uploads one file with the tus protocol (https://tus.io), like the phone app will:
/// <list type="number">
/// <item>POST: say how big the file is, and send its name, hash and modified date.</item>
/// <item>PATCH: send the bytes, one piece at a time.</item>
/// <item>After a network error: HEAD asks how many bytes the server has, and we go on from there.</item>
/// </list>
/// </summary>
public sealed class TusUploader(ApiSession session, int chunkSizeBytes, TextWriter log)
{
    private const string UploadsPath = "api/v1/uploads";

    /// <summary>How often one file may hit a network error before we give up on it.</summary>
    private const int MaxFailuresPerFile = 5;

    public async Task<TusResult> UploadAsync(LocalFile file, CancellationToken cancellationToken)
    {
        // 1. Start the upload.
        using var create = await session.SendAsync(() => NewCreateRequest(file), cancellationToken);
        if (create.StatusCode == HttpStatusCode.Conflict)
        {
            return new TusResult(TusOutcome.AlreadyOnServer);
        }

        if (create.StatusCode != HttpStatusCode.Created || create.Headers.Location is null)
        {
            return new TusResult(TusOutcome.NotSent,
                $"refused by the server ({(int)create.StatusCode}): {await ApiSession.ReadErrorAsync(create, cancellationToken)}");
        }

        var uploadUrl = new Uri(session.BaseAddress, create.Headers.Location);

        // 2. Send the bytes, piece by piece.
        await using var stream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var buffer = new byte[(int)Math.Min(chunkSizeBytes, Math.Max(file.SizeBytes, 1))];
        long offset = 0;
        var failures = 0;

        while (offset < file.SizeBytes)
        {
            var count = (int)Math.Min(buffer.Length, file.SizeBytes - offset);
            stream.Position = offset;
            await stream.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken);

            string problem;
            try
            {
                using var patch = await session.SendAsync(() => NewPatchRequest(uploadUrl, offset, buffer, count), cancellationToken);
                if (patch.StatusCode == HttpStatusCode.NoContent)
                {
                    offset = GetOffset(patch);
                    continue;
                }

                // 409 = the server has a different number of bytes than we thought; 5xx = server trouble.
                // Both can be fixed by asking for the offset and trying again. Other answers cannot.
                if (patch.StatusCode != HttpStatusCode.Conflict && (int)patch.StatusCode < 500)
                {
                    return new TusResult(TusOutcome.NotSent,
                        $"refused by the server ({(int)patch.StatusCode}): {await ApiSession.ReadErrorAsync(patch, cancellationToken)}");
                }

                problem = $"server answered {(int)patch.StatusCode}";
            }
            catch (HttpRequestException ex)
            {
                problem = ex.Message;
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                problem = "no answer in time";
            }

            // 3. Something went wrong: wait a little, ask where to go on, and try again.
            failures++;
            if (failures >= MaxFailuresPerFile)
            {
                return new TusResult(TusOutcome.NotSent, $"too many connection problems (last: {problem})");
            }

            log.WriteLine($"    problem ({problem}), trying again ...");
            await Task.Delay(TimeSpan.FromSeconds(failures), cancellationToken);
            offset = await TryGetOffsetAsync(uploadUrl, cancellationToken) ?? offset;
        }

        return new TusResult(TusOutcome.Sent);
    }

    private static HttpRequestMessage NewCreateRequest(LocalFile file)
    {
        var lastModified = new DateTimeOffset(File.GetLastWriteTimeUtc(file.FullPath)).ToUnixTimeMilliseconds();
        var metadata = new Dictionary<string, string>
        {
            ["filename"] = Path.GetFileName(file.FullPath),
            ["sha256"] = file.Sha256,
            ["lastModified"] = lastModified.ToString(CultureInfo.InvariantCulture),
        };

        var request = NewTusRequest(HttpMethod.Post, new Uri(UploadsPath, UriKind.Relative));
        request.Headers.Add("Upload-Length", file.SizeBytes.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("Upload-Metadata", string.Join(",",
            metadata.Select(m => $"{m.Key} {Convert.ToBase64String(Encoding.UTF8.GetBytes(m.Value))}")));
        return request;
    }

    private static HttpRequestMessage NewPatchRequest(Uri uploadUrl, long offset, byte[] buffer, int count)
    {
        var request = NewTusRequest(HttpMethod.Patch, uploadUrl);
        request.Headers.Add("Upload-Offset", offset.ToString(CultureInfo.InvariantCulture));
        request.Content = new ByteArrayContent(buffer, 0, count);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        return request;
    }

    /// <summary>HEAD: how many bytes does the server have? Null when that question fails too.</summary>
    private async Task<long?> TryGetOffsetAsync(Uri uploadUrl, CancellationToken cancellationToken)
    {
        try
        {
            using var head = await session.SendAsync(() => NewTusRequest(HttpMethod.Head, uploadUrl), cancellationToken);
            return head.IsSuccessStatusCode ? GetOffset(head) : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Every tus request carries the protocol version.</summary>
    private static HttpRequestMessage NewTusRequest(HttpMethod method, Uri url)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Tus-Resumable", "1.0.0");
        return request;
    }

    private static long GetOffset(HttpResponseMessage response) =>
        long.Parse(response.Headers.GetValues("Upload-Offset").Single(), CultureInfo.InvariantCulture);
}
