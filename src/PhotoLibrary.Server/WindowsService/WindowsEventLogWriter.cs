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
    public const int MaxMessageLength = 8000;

    public const int LibraryProblemEventId = 2;

    /// <summary>The admin password was reset on this PC (task 4.10d). Never the password.</summary>
    public const int AdminPasswordResetEventId = 3;

    /// <summary>
    /// Writes one entry. The real one is <see cref="EventLog.WriteEntry(string, string, EventLogEntryType, int)"/>; tests give a fake one,
    /// because the real one run by an Administrator CREATES the source when it is missing (gate 4.5a found the source back on the
    /// owner's PC after a test run).
    /// </summary>
    public delegate void WriteEntry(string source, string message, bool isError, int eventId);

    public static void TryWriteFatalStop(Exception exception) => TryWriteFatalStop(exception, RealWrite);

    public static void TryWriteFatalStop(Exception exception, WriteEntry write) =>
        TryWrite($"PhotoLibrary server stopped because of an error.{Environment.NewLine}{Environment.NewLine}{exception}",
            isError: true, FatalStopEventId, write);

    /// <summary>One line when the server did not open the library folder (task 4.2b): the disk is missing, or it is another library.</summary>
    public static void TryWriteLibraryProblem(string reason) => TryWriteLibraryProblem(reason, RealWrite);

    public static void TryWriteLibraryProblem(string reason, WriteEntry write) =>
        TryWrite($"PhotoLibrary did not open the library. The server is running and looks again by itself.{Environment.NewLine}{Environment.NewLine}{reason}",
            isError: false, LibraryProblemEventId, write);

    /// <summary>One line when the admin password was reset on this PC (task 4.10d).</summary>
    public static void TryWriteAdminPasswordReset(string message) => TryWriteAdminPasswordReset(message, RealWrite);

    public static void TryWriteAdminPasswordReset(string message, WriteEntry write) =>
        TryWrite(message, isError: false, AdminPasswordResetEventId, write);

    private static void RealWrite(string source, string message, bool isError, int eventId)
    {
        if (OperatingSystem.IsWindows())
        {
            EventLog.WriteEntry(source, message, isError ? EventLogEntryType.Error : EventLogEntryType.Warning, eventId);
        }
    }

    private static void TryWrite(string message, bool isError, int eventId, WriteEntry write)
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
            write(Source, message, isError, eventId);
        }
        catch (Exception)
        {
            // No such event source, or no right to write: the log file has the same information.
        }
    }
}
