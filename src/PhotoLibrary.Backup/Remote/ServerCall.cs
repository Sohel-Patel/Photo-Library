using System.Net;
using System.Text.Json;

namespace PhotoLibrary.Backup.Remote;

/// <summary>
/// Sends one small request and turns EVERYTHING that can happen into a <see cref="ServerResult{T}"/>: an answer, a refusal, a
/// cut connection, a server that never answers (the limit of <see cref="RemoteOptions.CallLimit"/>). The only thing that is
/// thrown is the caller's own cancel (Stop or Pause).
/// </summary>
internal static class ServerCall
{
    public static async Task<ServerResult<T>> SendAsync<T>(
        HttpClient http,
        RemoteOptions options,
        HttpRequestMessage request,
        Func<HttpResponseMessage, CancellationToken, Task<ServerResult<T>>> readSuccess,
        CancellationToken cancellationToken)
    {
        using var ownedRequest = request;
        using var limit = new CancellationTokenSource(options.CallLimit, options.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            var status = (int)response.StatusCode;
            var problem = ServerResult.ProblemFor(status);
            if (problem == ServerProblem.None)
            {
                return await readSuccess(response, linked.Token);
            }

            return ServerResult<T>.Failure(problem, status, await ReadMessageAsync(response, linked.Token));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ServerResult<T>.Failure(ServerProblem.CannotReach, 0, "The server did not answer in time.", noProgress: true);
        }
        catch (Exception exception) when (IsNetworkFailure(exception))
        {
            return ServerResult<T>.Failure(ServerProblem.CannotReach, 0, exception.Message);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return ServerResult<T>.Failure(ServerProblem.ServerError, 0, "The server's answer was not understood.");
        }
    }

    /// <summary>A request whose success answer has no value we need (DELETE, for example).</summary>
    public static async Task<ServerResult> SendAsync(
        HttpClient http, RemoteOptions options, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var result = await SendAsync<bool>(
            http, options, request,
            (response, _) => Task.FromResult(ServerResult<bool>.Success((int)response.StatusCode, true)),
            cancellationToken);
        return result;
    }

    /// <summary>
    /// True for what a broken network looks like. <see cref="HttpRequestException"/> covers the chain's own failures too (a
    /// different server, plain http to the internet), and an <see cref="IOException"/> is a cut stream.
    /// </summary>
    public static bool IsNetworkFailure(Exception exception) =>
        exception is HttpRequestException or IOException or System.Net.Sockets.SocketException or ObjectDisposedException;

    /// <summary>The server's own words: a plain text body (tus) or the "detail" / "title" of a problem answer. At most 300 characters.</summary>
    public static async Task<string?> ReadMessageAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string text;
        try
        {
            text = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
        }
        catch (Exception exception) when (IsNetworkFailure(exception))
        {
            return Reason(response);
        }

        if (text.Length == 0)
        {
            return Reason(response);
        }

        if (text[0] == '{')
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                foreach (var name in new[] { "detail", "title" })
                {
                    if (document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty(name, out var value)
                        && value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        return Shorten(value.GetString()!);
                    }
                }
            }
            catch (JsonException)
            {
                // Not JSON after all: show it as it is.
            }
        }

        return Shorten(text);
    }

    private static string? Reason(HttpResponseMessage response) =>
        string.IsNullOrWhiteSpace(response.ReasonPhrase) ? ((HttpStatusCode)(int)response.StatusCode).ToString() : response.ReasonPhrase;

    private static string Shorten(string text) => text.Length > 300 ? text[..300] + "..." : text;
}
