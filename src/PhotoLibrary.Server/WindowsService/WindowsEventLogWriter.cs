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

    public static void TryWriteFatalStop(Exception exception)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var message = $"PhotoLibrary server stopped because of an error.{Environment.NewLine}{Environment.NewLine}{exception}";
        if (message.Length > MaxMessageLength)
        {
            message = message[..MaxMessageLength];
        }

        try
        {
            EventLog.WriteEntry(Source, message, EventLogEntryType.Error, FatalStopEventId);
        }
        catch (Exception)
        {
            // No such event source, or no right to write: the log file has the same information.
        }
    }
}
