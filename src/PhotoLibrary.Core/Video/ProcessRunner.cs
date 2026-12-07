using System.Diagnostics;
using System.Text;

namespace PhotoLibrary.Core.Video;

/// <summary>What a finished program said. Only the first and the last lines are kept, so a program that talks a lot cannot fill the memory.</summary>
internal sealed record ProcessOutput(int ExitCode, bool TimedOut, string FirstLine, string LastLines);

/// <summary>
/// Runs a program and waits for it. The arguments are given one by one (<c>ArgumentList</c>) and no shell is
/// used, so a file name can never be read as a command.
/// </summary>
internal static class ProcessRunner
{
    private const int LastLinesKept = 6;

    /// <summary>
    /// Runs the program. After <paramref name="timeLimit"/>, or when <paramref name="cancellationToken"/> is cancelled,
    /// the program and everything it started are stopped.
    /// </summary>
    /// <exception cref="OperationCanceledException">The token was cancelled (the server is stopping).</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">The program cannot be started.</exception>
    public static async Task<ProcessOutput> RunAsync(
        string program, IEnumerable<string> arguments, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        process.StandardInput.Close(); // the program never waits for a key

        // Both streams must be read all the time, or the program stops when a pipe is full.
        var output = ReadAsync(process.StandardOutput);
        var errors = ReadAsync(process.StandardError);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeLimit);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            await Task.WhenAll(output, errors); // the pipes close when the program is gone
            cancellationToken.ThrowIfCancellationRequested(); // the server is stopping: not a time-limit problem
            timedOut = true;
        }

        var (firstLine, _) = await output;
        var (_, lastLines) = await errors;
        return new ProcessOutput(timedOut ? -1 : process.ExitCode, timedOut, firstLine, lastLines);
    }

    private static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended by itself just now: nothing to stop.
        }
    }

    /// <returns>The first line, and the last few lines joined with " | ".</returns>
    private static async Task<(string First, string Last)> ReadAsync(StreamReader reader)
    {
        var first = "";
        var last = new Queue<string>();
        var count = 0;

        while (await reader.ReadLineAsync() is { } line)
        {
            if (count++ == 0)
            {
                first = line;
            }

            if (line.Length > 0)
            {
                last.Enqueue(line);
                if (last.Count > LastLinesKept)
                {
                    last.Dequeue();
                }
            }
        }

        return (first, string.Join(" | ", last));
    }
}
