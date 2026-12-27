namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>One console message of the app's page at the level "error" or "warning", and when it came.</summary>
public sealed record ConsoleProblem(DateTime TimeUtc, string Type, string Text)
{
    public string Line => $"{Type}: {Text}";
}

/// <summary>
/// Check 4.9 Part B: when did the check stop the server on purpose? Only in that time one console line is normal: a picture that the app asked for
/// cannot come, and the WebView writes exactly <see cref="PictureFailed"/>. Every other line, and this line at any other time, is a failure.
/// </summary>
public sealed class ServerStops
{
    public const string PictureFailed = "error: Failed to load resource: the server responded with a status of 502 (Cannot reach the server)";

    private readonly List<(DateTime From, DateTime To)> _stops = [];

    /// <summary>The check stops the server now.</summary>
    public void Stopped(DateTime nowUtc)
    {
        if (_stops.Count == 0 || _stops[^1].To != DateTime.MaxValue)
        {
            _stops.Add((nowUtc, DateTime.MaxValue));
        }
    }

    /// <summary>The server answers again at the place where the phone looks for it.</summary>
    public void BackAgain(DateTime nowUtc)
    {
        if (_stops.Count > 0 && _stops[^1].To == DateTime.MaxValue)
        {
            _stops[^1] = (_stops[^1].From, nowUtc);
        }
    }

    public bool IsExpected(ConsoleProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return problem.Line == PictureFailed && _stops.Any(stop => problem.TimeUtc >= stop.From && problem.TimeUtc <= stop.To);
    }
}
