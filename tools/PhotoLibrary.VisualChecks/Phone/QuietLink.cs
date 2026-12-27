namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Check 3.8 B4: when the app pauses, data that it sent before may still wait in the buffers of the phone, adb and the slow link. This waits until
/// that data has drained, so the measurement after it counts only what the app sends while it is paused. An app that goes on sending never becomes
/// quiet: the wait has a limit, and the check fails then.
/// </summary>
public static class QuietLink
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    /// <summary>Less than this in one <see cref="Window"/> is quiet (a small "are you there?" question of the app is not an upload).</summary>
    public const long QuietBytes = 10_000;

    /// <param name="bytesSoFar">The bytes that reached the server so far.</param>
    /// <param name="wait">Waits this long (a test moves its own clock).</param>
    /// <returns>Did the link become quiet, and how many bytes and windows did that take?</returns>
    public static async Task<(bool Quiet, long Drained, int Windows)> WaitAsync(Func<long> bytesSoFar, Func<TimeSpan, Task> wait)
    {
        ArgumentNullException.ThrowIfNull(bytesSoFar);
        ArgumentNullException.ThrowIfNull(wait);

        var start = bytesSoFar();
        var last = start;
        var most = (int)(Limit / Window);
        for (var window = 1; window <= most; window++)
        {
            await wait(Window);
            var now = bytesSoFar();
            if (now - last < QuietBytes)
            {
                return (true, now - start, window);
            }

            last = now;
        }

        return (false, last - start, most);
    }
}
