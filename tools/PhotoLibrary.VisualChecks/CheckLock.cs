using System.Globalization;
using System.Text;

namespace PhotoLibrary.VisualChecks;

/// <summary>
/// Only ONE visual check runs at a time on this computer (task 3.Rc-1). Two checks share the phone, the emulator, the free ports and the
/// folder of temp copies: in 3.Rb a second check that started deleted the library of a check that was still running.
/// <para>
/// The lock is a small file that the running check keeps OPEN for writing; nobody else may open it for writing while it is open. Windows
/// closes the file when the process ends in any way (Ctrl+C, a crash, the process killed), so a lock can never stay behind. The file holds
/// a line about who has it (process id, check, start time), so the second check can say who is running. The file itself may stay on disk:
/// only "open" means "locked".
/// </para>
/// </summary>
public sealed class CheckLock : IDisposable
{
    /// <summary>The lock file for every check of this user: one file in the temp folder, the same for every clone and worktree of the repo.</summary>
    public static string DefaultFile { get; } = Path.Combine(Path.GetTempPath(), "PhotoLibrary.VisualChecks.lock");

    private readonly FileStream _file;

    private CheckLock(FileStream file) => _file = file;

    /// <summary>
    /// Takes the lock for <paramref name="checkName"/>. Returns null when another check holds it; <paramref name="holder"/> then says who
    /// ("process 1234, check 3.R, since 2026-12-09 10:15:00Z"), or is empty when that cannot be read.
    /// </summary>
    public static CheckLock? TryTake(string file, string checkName, out string holder)
    {
        holder = "";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        FileStream stream;
        try
        {
            // FileShare.Read: others may READ who has it, but nobody may open it for writing while we hold it.
            stream = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        }
        catch (IOException)
        {
            holder = ReadHolder(file);
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            holder = ReadHolder(file);
            return null;
        }

        var line = string.Create(CultureInfo.InvariantCulture,
            $"process {Environment.ProcessId}, check {checkName}, since {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z");
        stream.SetLength(0);
        stream.Write(Encoding.UTF8.GetBytes(line));
        stream.Flush(flushToDisk: true);
        return new CheckLock(stream);
    }

    private static string ReadHolder(string file)
    {
        try
        {
            using var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var text = new StreamReader(reader, Encoding.UTF8);
            return text.ReadToEnd().Trim();
        }
        catch (IOException)
        {
            return "";
        }
        catch (UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>The words for the second check: what is running, and what to do.</summary>
    public static string RefusalMessage(string checkName, string holder) =>
        $"Check {checkName} did not start: another visual check is running ({(holder.Length > 0 ? holder : "who is not known")}). "
        + "Two checks must never run at the same time (they share the phone, the ports and the temp folders). Wait until it has finished, or stop it.";

    /// <summary>True while the lock file is held by a running process (for a test and for the message).</summary>
    public static bool IsHeld(string file)
    {
        if (!File.Exists(file))
        {
            return false;
        }

        try
        {
            using var probe = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    public void Dispose() => _file.Dispose();
}
