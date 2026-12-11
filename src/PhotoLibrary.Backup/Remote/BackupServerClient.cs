using System.Net.Http.Json;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.Contracts.Server;

namespace PhotoLibrary.Backup.Remote;

/// <summary>
/// The small calls of the backup: who is the server, what may I upload, which fingerprints does it have, and "forget" (back up
/// again). The <see cref="HttpClient"/> is given: in the app it is the guarded chain (address, token, home network, server
/// identity), so this class never sees a token or a server address. Paths are short ones, like the app's other clients use.
/// Nothing here throws for a network problem: see <see cref="ServerResult"/>.
/// </summary>
public sealed class BackupServerClient(HttpClient http, RemoteOptions? options = null)
{
    private readonly RemoteOptions _options = options ?? new RemoteOptions();

    /// <summary><c>GET server/info</c> (no login needed): is the server there, and which server is it? Used to wait for a server that is off.</summary>
    public Task<ServerResult<ServerInfoResponse>> GetInfoAsync(CancellationToken cancellationToken) =>
        GetAsync<ServerInfoResponse>("api/v1/server/info", cancellationToken);

    /// <summary><c>GET server/status</c>: room, whether uploads are accepted, the largest file, the batch size, the accepted types.</summary>
    public Task<ServerResult<ServerStatusResponse>> GetStatusAsync(CancellationToken cancellationToken) =>
        GetAsync<ServerStatusResponse>("api/v1/server/status", cancellationToken);

    /// <summary>
    /// <c>POST assets/check</c> for ONE batch (at most <c>MaxHashesPerCheck</c> hashes; the server answers 400 for more). Use
    /// <see cref="CheckInBatchesAsync"/> for a longer list.
    /// </summary>
    public Task<ServerResult<AssetCheckOutcome>> CheckAsync(IReadOnlyList<string> hashes, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/assets/check")
        {
            Content = JsonContent.Create(new AssetCheckRequest { Hashes = [.. hashes] }),
        };

        return ServerCall.SendAsync(
            http, _options, request,
            async (response, token) =>
            {
                var answer = await response.Content.ReadFromJsonAsync<AssetCheckResponse>(token)
                    ?? throw new System.Text.Json.JsonException("The answer was empty.");
                return ServerResult<AssetCheckOutcome>.Success(
                    (int)response.StatusCode,
                    new AssetCheckOutcome(
                        new HashSet<string>(answer.Missing, StringComparer.OrdinalIgnoreCase),
                        new HashSet<string>(answer.DeletedOnServer ?? [], StringComparer.OrdinalIgnoreCase)));
            },
            cancellationToken);
    }

    /// <summary>
    /// Asks about any number of fingerprints, <paramref name="batchSize"/> at a time (the server's <c>MaxHashesPerCheck</c>), one
    /// request after the other. The same fingerprint twice is asked once. The first problem ends it: a half answer is no answer.
    /// </summary>
    public async Task<ServerResult<AssetCheckOutcome>> CheckInBatchesAsync(
        IReadOnlyList<string> hashes, int batchSize, CancellationToken cancellationToken)
    {
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var status = 200;

        foreach (var batch in Batches(hashes, batchSize))
        {
            var result = await CheckAsync(batch, cancellationToken);
            if (!result.Ok)
            {
                return result;
            }

            status = result.StatusCode;
            missing.UnionWith(result.Value!.Missing);
            deleted.UnionWith(result.Value.DeletedOnServer);
        }

        return ServerResult<AssetCheckOutcome>.Success(status, new AssetCheckOutcome(missing, deleted));
    }

    /// <summary>
    /// <c>POST assets/deleted/forget</c>: the server forgets that these photos were deleted forever, so they can be uploaded again.
    /// Batches like the check. The value is how many fingerprints the server really removed.
    /// </summary>
    public async Task<ServerResult<int>> ForgetAsync(IReadOnlyList<string> hashes, int batchSize, CancellationToken cancellationToken)
    {
        var forgotten = 0;
        var status = 200;

        foreach (var batch in Batches(hashes, batchSize))
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/assets/deleted/forget")
            {
                Content = JsonContent.Create(new AssetForgetRequest { Hashes = [.. batch] }),
            };

            var result = await ServerCall.SendAsync(
                http, _options, request,
                async (response, token) =>
                {
                    var answer = await response.Content.ReadFromJsonAsync<AssetForgetResponse>(token)
                        ?? throw new System.Text.Json.JsonException("The answer was empty.");
                    return ServerResult<int>.Success((int)response.StatusCode, answer.Forgotten);
                },
                cancellationToken);

            if (!result.Ok)
            {
                return result;
            }

            status = result.StatusCode;
            forgotten += result.Value;
        }

        return ServerResult<int>.Success(status, forgotten);
    }

    /// <summary>The list cut into pieces of at most <paramref name="batchSize"/>, each fingerprint once, in the order given.</summary>
    internal static IEnumerable<IReadOnlyList<string>> Batches(IReadOnlyList<string> hashes, int batchSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batch = new List<string>(Math.Min(batchSize, hashes.Count));

        foreach (var hash in hashes)
        {
            if (!seen.Add(hash))
            {
                continue;
            }

            batch.Add(hash);
            if (batch.Count == batchSize)
            {
                yield return batch;
                batch = new List<string>(batchSize);
            }
        }

        if (batch.Count > 0)
        {
            yield return batch;
        }
    }

    private Task<ServerResult<T>> GetAsync<T>(string path, CancellationToken cancellationToken) =>
        ServerCall.SendAsync(
            http, _options, new HttpRequestMessage(HttpMethod.Get, path),
            async (response, token) =>
            {
                var value = await response.Content.ReadFromJsonAsync<T>(token)
                    ?? throw new System.Text.Json.JsonException("The answer was empty.");
                return ServerResult<T>.Success((int)response.StatusCode, value);
            },
            cancellationToken);
}
