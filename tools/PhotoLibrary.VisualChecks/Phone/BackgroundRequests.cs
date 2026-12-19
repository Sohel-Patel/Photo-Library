namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Which lines of the server's request log are the app's OWN background calls, not a result of what the check just did on the phone.
/// Check 3.5 Part B asks "did the scan send anything?": a scan of a text that is not a pairing code must send nothing. But the logged-in app
/// asks <c>server/info</c> every 30 seconds (the "Server is on" chip) and renews its login (<c>auth/refresh</c>) when its access token ends, at any moment.
/// Gate 4.3 caught the second one inside a scan window (17:03:02, "POST /api/v1/auth/refresh"). Neither can carry a pairing code.
/// </summary>
public static class BackgroundRequests
{
    public static bool IsBackground(string logLine)
    {
        ArgumentNullException.ThrowIfNull(logLine);
        return logLine.Contains("HTTP GET /api/v1/server/", StringComparison.Ordinal)
            || logLine.Contains("HTTP POST /api/v1/auth/refresh", StringComparison.Ordinal);
    }
}
