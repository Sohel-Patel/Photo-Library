namespace PhotoLibrary.Backup.Remote;

/// <summary>
/// What went wrong with a call to the server, in the words the engine needs. The engine decides what each one means for
/// an item (a try, "server off", "full", ...); this class only sorts the answer.
/// </summary>
public enum ServerProblem
{
    /// <summary>Nothing went wrong.</summary>
    None,

    /// <summary>No answer: the network failed, the connection was cut, or the server did not answer in time.</summary>
    CannotReach,

    /// <summary>401: the login ended and the app could not renew it (the app's chain already tried the refresh token).</summary>
    LoginEnded,

    /// <summary>5xx, 408 or 429: the server is off, busy or broken. The same as "cannot reach" for the engine: wait and ask again.</summary>
    ServerError,

    /// <summary>404 or 410: the thing asked for is not there (for example an upload that expired).</summary>
    NotFound,

    /// <summary>409: for an upload start, "you already have this file" or "you deleted it forever". Ask <c>assets/check</c> which one.</summary>
    Conflict,

    /// <summary>413: the file is larger than the server accepts.</summary>
    TooBig,

    /// <summary>507: the server has no room. <see cref="ServerResult.Message"/> holds the server's own words.</summary>
    NoRoom,

    /// <summary>Any other 4xx (for example 400): the server will not take this. Counts as one try.</summary>
    Refused,

    /// <summary>The server answered 201 but its upload address is not a plain <c>/api/v1/uploads/&lt;id&gt;</c> path. Nothing was saved.</summary>
    UnsafeAddress,

    /// <summary>The server has another number of bytes than the app thought (a 409 on a piece). Ask HEAD, then go on from there.</summary>
    OffsetChanged,

    /// <summary>
    /// 423: the server is still busy with an earlier request for this upload (a cut connection it has not noticed yet: Wi-Fi that went off in the
    /// middle of a piece). The upload is fine. Wait a few seconds and ask again; never a try, never a reason to start the file over.
    /// </summary>
    Locked,

    /// <summary>The phone's own file could not be opened or read. Not the server's fault, not a network failure.</summary>
    LocalFile,
}

/// <summary>The answer to one call, without any HTTP in it. Never thrown: the engine reads <see cref="Problem"/>.</summary>
public class ServerResult
{
    public ServerProblem Problem { get; init; }

    /// <summary>The HTTP status code, or 0 when there was no answer.</summary>
    public int StatusCode { get; init; }

    /// <summary>A sentence from the server (for 409, 413, 507 and others) or from this class. Null when everything is fine.</summary>
    public string? Message { get; init; }

    /// <summary>True when <see cref="Problem"/> is <see cref="ServerProblem.CannotReach"/> because a request made no progress for too long.</summary>
    public bool NoProgress { get; init; }

    public bool Ok => Problem == ServerProblem.None;

    /// <summary>True for the problems that mean "the server (or the way to it) is not there right now".</summary>
    public bool ServerIsOff => Problem is ServerProblem.CannotReach or ServerProblem.ServerError;

    public static ServerResult Success(int statusCode) => new() { StatusCode = statusCode };

    public static ServerResult Failure(ServerProblem problem, int statusCode, string? message, bool noProgress = false) =>
        new() { Problem = problem, StatusCode = statusCode, Message = message, NoProgress = noProgress };

    /// <summary>The problem that belongs to an HTTP status code. 2xx is <see cref="ServerProblem.None"/>.</summary>
    public static ServerProblem ProblemFor(int statusCode) => statusCode switch
    {
        >= 200 and < 300 => ServerProblem.None,
        401 => ServerProblem.LoginEnded,
        404 or 410 => ServerProblem.NotFound,
        409 => ServerProblem.Conflict,
        413 => ServerProblem.TooBig,
        507 => ServerProblem.NoRoom,
        423 => ServerProblem.Locked, // the upload is busy with an earlier request: wait and ask again
        408 or 429 => ServerProblem.ServerError, // "try later", not "the server will not take it"
        >= 500 => ServerProblem.ServerError,
        _ => ServerProblem.Refused,
    };
}

/// <summary>A <see cref="ServerResult"/> with the value the server sent.</summary>
public sealed class ServerResult<T> : ServerResult
{
    public T? Value { get; init; }

    public static ServerResult<T> Success(int statusCode, T value) => new() { StatusCode = statusCode, Value = value };

    public static new ServerResult<T> Failure(ServerProblem problem, int statusCode, string? message, bool noProgress = false) =>
        new() { Problem = problem, StatusCode = statusCode, Message = message, NoProgress = noProgress };

    /// <summary>The same problem without the value (to hand a failure on as another type).</summary>
    public static ServerResult<T> From(ServerResult failed) =>
        Failure(failed.Problem, failed.StatusCode, failed.Message, failed.NoProgress);
}
