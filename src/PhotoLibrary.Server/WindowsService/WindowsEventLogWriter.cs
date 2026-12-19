using System.Diagnostics;

namespace PhotoLibrary.Server.WindowsService;

/// <summary>
/// Writes ONE line into the Windows Event Log (Application) when the server stops because of an error, so
/// "why did the service not start?" has an answer in the place an administrator looks first.
/// Best effort: the event source "PhotoLibrary" is registered by the installer (task 4.1c); without it, or on a
/// system that is not Windows, nothing is written and nothing fails (the start-up log file has the same text).
/// </summary>
public static class WindowsEventLogWriter
{
    public const string Source = "PhotoLibrary";
    public const int FatalStopEventId = 1;

    // The Event Log refuses very long texts.
    private const int MaxMessageLength = 8000;

    public const int LibraryProblemEventId = 2;

    public static void TryWriteFatalStop(Exception exception) =>
        TryWrite($"PhotoLibrary server stopped because of an error.{Environment.NewLine}{Environment.NewLine}{exception}",
            isError: true, FatalStopEventId);

    /// <summary>One line when the server did not open the library folder (task 4.2b): the disk is missing, or it is another library.</summary>
    public static void TryWriteLibraryProblem(string reason) =>
        TryWrite($"PhotoLibrary did not open the library. The server is running and looks again by itself.{Environment.NewLine}{Environment.NewLine}{reason}",
            isError: false, LibraryProblemEventId);

    private static void TryWrite(string message, bool isError, int eventId)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (message.Length > MaxMessageLength)
        {
            message = message[..MaxMessageLength];
        }

        try
        {
            EventLog.WriteEntry(Source, message, isError ? EventLogEntryType.Error : EventLogEntryType.Warning, eventId);
        }
        catch (Exception)
        {
            // No such event source, or no right to write: the log file has the same information.
        }
    }
}
