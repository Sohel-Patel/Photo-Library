using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace PhotoLibrary.UI.Setup;

/// <summary>
/// What came back from an API call, in a form the pages can use without knowing HTTP:
/// it worked (with a value), or it did not (a message, and the errors per field when the server sent them).
/// </summary>
public class ApiOutcome
{
    /// <summary>The server could not be reached at all.</summary>
    public const int NotReached = 0;

    public bool Ok { get; init; }

    /// <summary>The HTTP status code, or <see cref="NotReached"/>.</summary>
    public int StatusCode { get; init; }

    /// <summary>The problem in one sentence ("title" of the answer). Null when the call worked.</summary>
    public string? Message { get; init; }

    /// <summary>Messages per field name (case does not matter), from a "400 validation problem" answer.</summary>
    public IReadOnlyDictionary<string, string[]> FieldErrors { get; init; } = new Dictionary<string, string[]>();

    public bool CannotReach => StatusCode == NotReached;

    public bool IsConflict => StatusCode == (int)HttpStatusCode.Conflict;

    /// <summary>The first message for a field, or null.</summary>
    public string? ErrorFor(string field) =>
        FieldErrors.TryGetValue(field, out var messages) && messages.Length > 0 ? messages[0] : null;

    public static ApiOutcome<T> Unreachable<T>(string message) =>
        new() { Ok = false, StatusCode = NotReached, Message = message };

    /// <summary>
    /// Sends a request and reads the answer. A request that cannot reach the server does not throw: it gives
    /// <see cref="Unreachable{T}"/>. Shared by the clients of the setup wizard and the timeline.
    /// </summary>
    internal static async Task<ApiOutcome<T>> SendAsync<T>(Func<Task<HttpResponseMessage>> send, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await send();
            return await FromAsync<T>(response, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return Unreachable<T>(Auth.AuthSession.CannotReachServer);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The HttpClient's own time limit (100 s by default), not the caller giving up: a server that went quiet. Before T20 this came out
            // as an exception that the grids did not expect (only their own cancel is), so the page broke instead of saying "cannot reach".
            return Unreachable<T>(Auth.AuthSession.CannotReachServer);
        }
    }

    /// <summary>Reads any answer. A 2xx answer gives the value (unless <typeparamref name="T"/> is <see cref="Unit"/>).</summary>
    internal static async Task<ApiOutcome<T>> FromAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        if (response.IsSuccessStatusCode)
        {
            var isJson = response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true;
            var value = typeof(T) != typeof(Unit) && isJson
                ? await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                : default;
            return new ApiOutcome<T> { Ok = true, StatusCode = status, Value = value };
        }

        var (message, errors) = await ReadProblemAsync(response, cancellationToken);
        return new ApiOutcome<T>
        {
            Ok = false,
            StatusCode = status,
            Message = message ?? $"The server answered {status}.",
            FieldErrors = errors,
        };
    }

    // Reads "title" and "errors" of a problem+json answer. Anything else: no message, no field errors.
    private static async Task<(string? Message, Dictionary<string, string[]> Errors)> ReadProblemAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, errors);
            }

            if (json.RootElement.TryGetProperty("errors", out var errorList) && errorList.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in errorList.EnumerateObject().Where(f => f.Value.ValueKind == JsonValueKind.Array))
                {
                    errors[field.Name] = [.. field.Value.EnumerateArray().Select(m => m.GetString() ?? "")];
                }
            }

            var title = json.RootElement.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            return (title, errors);
        }
        catch (JsonException)
        {
            return (null, errors);
        }
    }
}

/// <summary><see cref="ApiOutcome"/> with the value of the answer.</summary>
public sealed class ApiOutcome<T> : ApiOutcome
{
    public T? Value { get; init; }

    /// <summary>The same outcome with the value changed by <paramref name="change"/> (a failed call has no value and stays as it is).</summary>
    public ApiOutcome<T> WithValue(Func<T, T> change) => new()
    {
        Ok = Ok,
        StatusCode = StatusCode,
        Message = Message,
        FieldErrors = FieldErrors,
        Value = Value is null ? default : change(Value),
    };
}

/// <summary>"No value": for calls whose answer has no body.</summary>
public readonly struct Unit;
