using System.Diagnostics;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Part C of check 3.5 (decision Q6; extended in task 3.7d): the Release app must have NO trace of the Debug-only scan file, the Debug-only engine page and its host, or the backup engine (the Release app does not even contain PhotoLibrary.Backup). The text test of <c>dotnet test</c> reads
/// the source files; it cannot see what the compiler made. So this part builds the app with <c>-c Release</c> (build only, nothing is installed on
/// any phone, so no uninstall is needed) and reads the compiled assemblies with <c>System.Reflection.Metadata</c>
/// (<see cref="AssemblyScan"/>): no type <c>DebugScanFile</c>, no string literal and no name <c>pairing-scan</c>, in every app assembly
/// (<c>PhotoLibrary.*.dll</c>), in the build output and in the trimmed ("linked") copies that go into the APK. The same reader is then
/// run on the Debug build, which MUST show both: otherwise the reader could be looking at the wrong thing and "nothing found" would mean nothing.
/// </summary>
public sealed partial class PairingCheck
{
    // Everything that exists in the Debug app only (the three-part list: what it is, its type name, a text that is in its code). Task 3.7d added the engine page.
    private static readonly (string What, string TypeName, string Text)[] DebugOnlyThings =
    [
        ("scan file", "DebugScanFile", "pairing-scan"),
        ("engine page", "DebugEnginePage", "engine-test"),
        ("engine host", "DebugEngineHost", "engine-test"),
        ("backup engine", "BackupEngine", "BackupStore"),
    ];

    private async Task PartCAsync(string repoRoot, CancellationToken token)
    {
        var run = _run;
        run.Note("Part C: the Release build has no Debug-only code (scan file, engine page, backup engine)");
        var mobile = Path.Combine("src", "PhotoLibrary.Mobile");
        var mobileFolder = Path.Combine(repoRoot, mobile);

        // The Debug build first (not installed; nothing to do when Part B just built it): its assemblies are the proof that the reader can see the code.
        var debug = await BuildAsync(repoRoot, ["build", mobile, "-nologo"], token);
        run.Check(debug.Ok, "[C] The Debug app builds (the reader's positive control)");
        if (!debug.Ok)
        {
            run.Note(debug.Tail);
        }

        var release = await BuildAsync(repoRoot, ["build", mobile, "-c", "Release", "-nologo"], token);
        run.Check(release.Ok, $"[C] The Release app builds with -c Release ({release.Seconds:0} s; build only, nothing installed)");
        if (!release.Ok)
        {
            run.Note(release.Tail);
            return;
        }

        // Debug: the reader MUST find every Debug-only thing (type names and texts).
        var debugMobile = Path.Combine(mobileFolder, "bin", "Debug", "net10.0-android", "PhotoLibrary.Mobile.dll");
        if (File.Exists(debugMobile))
        {
            // Task 3.7d: the Debug-only page needs the backup project, and the Debug app has it. The Release app must not even contain it.
            var debugBackup = Directory.EnumerateFiles(Path.Combine(mobileFolder, "bin", "Debug"), "PhotoLibrary.Backup.dll", SearchOption.AllDirectories).FirstOrDefault();
            run.Check(debugBackup is not null, "[C] Positive control: the DEBUG build contains PhotoLibrary.Backup.dll (the engine the Debug page runs)");

            foreach (var (what, typeName, text) in DebugOnlyThings)
            {
                // The backup engine's own type lives in PhotoLibrary.Backup.dll, not in the app's assembly.
                var file = what == "backup engine" && debugBackup is not null ? debugBackup : debugMobile;
                var hits = AssemblyScan.Inspect(file, typeName, text);
                run.Note($"{what}: {hits}");
                run.Check(hits.TypeNames.Count == 1, $"[C] Positive control: the DEBUG build has the type {typeName} ({what}; in {Path.GetFileName(file)}; found {string.Join(", ", hits.TypeNames)})");
                run.Check(hits.UserStrings.Any(s => s.Contains(text, StringComparison.Ordinal)) || hits.HeapNames.Any(s => s.Contains(text, StringComparison.Ordinal)), $"[C] Positive control: the DEBUG build has the text \"{text}\" ({what}; in {Path.GetFileName(file)})");
                run.Check(hits.RawBytesHits > 0, $"[C] Positive control: the raw bytes of the DEBUG build hold the name too ({what}; the second way of looking works)");
            }
        }
        else
        {
            run.Check(false, $"[C] The Debug assembly is not where it should be ({debugMobile})");
        }

        // Release: the reader must find nothing, in every app assembly of the build and of the trimmed copies.
        var releaseFiles = AssemblyScan.FindAppAssemblies(
            Path.Combine(mobileFolder, "bin", "Release"), Path.Combine(mobileFolder, "obj", "Release"));
        run.Check(releaseFiles.Any(file => Path.GetFileName(file) == "PhotoLibrary.Mobile.dll" && file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)),
            "[C] The Release build's PhotoLibrary.Mobile.dll is among the files read");
        run.Check(releaseFiles.Any(file => file.Contains($"{Path.DirectorySeparatorChar}linked{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && Path.GetFileName(file) == "PhotoLibrary.Mobile.dll"),
            "[C] The trimmed copy that goes into the APK (obj/Release/.../linked) is among the files read");

        var withTrace = new List<(string What, AssemblyHits Hits)>();
        foreach (var file in releaseFiles)
        {
            foreach (var (what, typeName, text) in DebugOnlyThings)
            {
                var hits = AssemblyScan.Inspect(file, typeName, text);
                if (hits.FoundAnything)
                {
                    withTrace.Add((what, hits));
                }
            }
        }

        run.Check(withTrace.Count == 0, $"[C] None of the {releaseFiles.Count} compiled Release assemblies has any of the {DebugOnlyThings.Length} Debug-only things ({string.Join("; ", DebugOnlyThings.Select(t => $"{t.TypeName} / \"{t.Text}\""))})");
        foreach (var (what, hits) in withTrace)
        {
            run.Note($"TRACE FOUND ({what}): {hits} (types: {string.Join(", ", hits.TypeNames)}; strings: {string.Join(", ", hits.UserStrings)})");
        }

        // The Release app has no backup engine at all (task 3.7d): no PhotoLibrary.Backup.dll in the build, in the trimmed copies or in the APK's folder.
        var backupFiles = Directory.Exists(Path.Combine(mobileFolder, "bin", "Release")) || Directory.Exists(Path.Combine(mobileFolder, "obj", "Release"))
            ? new[] { Path.Combine(mobileFolder, "bin", "Release"), Path.Combine(mobileFolder, "obj", "Release") }
                .Where(Directory.Exists)
                .SelectMany(folder => Directory.EnumerateFiles(folder, "PhotoLibrary.Backup*", SearchOption.AllDirectories))
                .ToList()
            : [];
        run.Check(backupFiles.Count == 0, $"[C] The Release app does not contain PhotoLibrary.Backup at all ({backupFiles.Count} file(s) named like it{(backupFiles.Count > 0 ? ": " + string.Join(", ", backupFiles.Take(3)) : "")})");
    }

    private static async Task<(bool Ok, string Tail, double Seconds)> BuildAsync(string repoRoot, IEnumerable<string> arguments, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ?? throw new VisualCheckException("Could not start dotnet.");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        var lines = (await output + await error).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (process.ExitCode == 0, string.Join(Environment.NewLine, lines.TakeLast(12)), clock.Elapsed.TotalSeconds);
    }
}
