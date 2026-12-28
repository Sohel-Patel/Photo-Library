using System.Diagnostics;
using PhotoLibrary.VisualChecks.Windows;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 4.10e, steps B12r (after the upgrade) and B13r (after the uninstall) of check 4.1 Part B, on the PC WITHOUT the family's server:
/// the Start menu entry "PhotoLibrary \ Reset the admin password" exists, points at the installed program with the word
/// <c>reset-admin-password</c>, and goes away with the uninstall. The reset itself only takes a password typed in a real window
/// (owner's answer Q10: never from a pipe), so the typed reset on the installed service is the owner's hand step (plan 4.10, section 7);
/// here the check proves that even an Administrator cannot hand it a password through a pipe, and that this changes nothing.
/// </summary>
public sealed partial class InstalledServiceCheck
{
    /// <summary>The Start menu entry the installer makes (all users).</summary>
    public static string ResetShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "PhotoLibrary", "Reset the admin password.lnk");

    private sealed partial class PartB
    {
        private async Task ResetEntryAsync()
        {
            run.Check(File.Exists(ResetShortcut), $"B12r the Start menu has \"PhotoLibrary \\ Reset the admin password\" ({ResetShortcut})");
            var (code, output) = await WindowsMachine.RunAsync("powershell.exe",
                ["-NoProfile", "-Command", $"$s = (New-Object -ComObject WScript.Shell).CreateShortcut('{ResetShortcut.Replace("'", "''", StringComparison.Ordinal)}'); $s.TargetPath; $s.Arguments"],
                cancellationToken);
            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            run.Check(code == 0 && lines.Length >= 2
                      && string.Equals(lines[0], InstalledNames.ProgramExe, StringComparison.OrdinalIgnoreCase) && lines[1] == "reset-admin-password",
                $"B12r the entry starts \"{InstalledNames.ProgramExe}\" with \"reset-admin-password\" (got {string.Join(" | ", lines)})");

            // An Administrator (this process) gives the password through a pipe: refused, nothing changes, the service keeps running.
            var configBefore = File.ReadAllBytes(InstalledNames.ConfigFile);
            var databaseBefore = new FileInfo(Path.Combine(library, "data", "library.db")).LastWriteTimeUtc;
            var pidBefore = (await WindowsMachine.QueryServiceAsync(cancellationToken)).ProcessId;
            var reset = await RunPipedResetAsync(["a long new password", "a long new password"]);
            run.Check(reset.ExitCode == 1 && reset.Output.Contains("Run this in a window", StringComparison.Ordinal),
                $"B12r the installed reset refuses a password from a pipe, even as Administrator (exit {reset.ExitCode})");
            var status = await WindowsMachine.QueryServiceAsync(cancellationToken);
            run.Check(File.ReadAllBytes(InstalledNames.ConfigFile).AsSpan().SequenceEqual(configBefore)
                      && status.State == ServiceStatus.Running && status.ProcessId == pidBefore,
                "B12r nothing changed: the same config file, the service still runs (same process)");
            run.Note($"B12r the database file was last written {(new FileInfo(Path.Combine(library, "data", "library.db")).LastWriteTimeUtc == databaseBefore ? "before" : "after")} the refused reset (the running service may write it itself)");
            run.Note("B12r the TYPED reset on this installed service (running, stopped, library missing) is the owner's hand step: docs/tasks/4.10-forgot-admin-password.md, section 7");
        }

        private void ResetEntryGone() =>
            run.Check(!File.Exists(ResetShortcut) && !Directory.Exists(Path.GetDirectoryName(ResetShortcut)),
                "B13r the uninstall removed the Start menu entry and its PhotoLibrary folder");

        private async Task<(int ExitCode, string Output)> RunPipedResetAsync(string[] typed)
        {
            var start = new ProcessStartInfo(InstalledNames.ProgramExe)
            {
                WorkingDirectory = InstalledNames.ProgramFolder,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("reset-admin-password");
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            foreach (var line in typed)
            {
                await process.StandardInput.WriteLineAsync(line);
            }

            process.StandardInput.Close();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromMinutes(2));
            await process.WaitForExitAsync(limit.Token);
            return (process.ExitCode, await output + await errors);
        }
    }
}
