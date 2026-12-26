using System.Diagnostics;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Part C of check 3.5 (decision Q6; extended in tasks 3.7d and 3.8b): the Release app must have NO trace of the Debug-only scan file, the Debug-only engine page and its host, or the Debug-only media test page and its host (scan, pending item, read without the original, media audit). Since task 3.8b the Release app DOES contain the backup project (the real Backup screens use it): that is now a positive check. The text test of <c>dotnet test</c> reads
/// the source files; it cannot see what the compiler made. So this part builds the app with <c>-c Release</c> (build only, nothing is installed on
/// any phone, so no uninstall is needed) and reads the compiled assemblies with <c>System.Reflection.Metadata</c>
/// (<see cref="AssemblyScan"/>): no type <c>DebugScanFile</c>, no string literal and no name <c>pairing-scan</c>, in every app assembly
/// (<c>PhotoLibrary.*.dll</c>), in the build output and in the trimmed ("linked") copies that go into the APK. The same reader is then
/// run on the Debug build, which MUST show both: otherwise the reader could be looking at the wrong thing and "nothing found" would mean nothing.
/// </summary>
public sealed partial class PairingCheck
{
    // Everything that exists in the Debug app only (the three-part list: what it is, its type name, a text that is in its code). Task 3.7d added the engine page,
    // task 3.8b the media test page. The backup engine itself is NOT in this list any more: since 3.8b the real app uses it (the Backup project is in every build).
    private static readonly (string What, string TypeName, string Text)[] DebugOnlyThings =
    [
        ("scan file", "DebugScanFile", "pairing-scan"),
        ("engine page", "DebugEnginePage", "engine-test"),
        ("engine host", "DebugEngineHost", "engine-test"),
        ("media page", "DebugMediaPage", "media-command-result"),
        ("media host", "DebugMediaHost", "pending-create"),
        ("media receiver", "DebugMediaReceiver", "PLMEDIA"),
        ("backup host", "DebugBackupHost", "stop-time-limit"),
        ("backup receiver", "DebugBackupReceiver", "PLBACKUP"),
        ("web view pretend", "DebugWebViewPretend", "webview-pretend"),
        ("pretend announcements", "DebugAnnouncementFile", "pretend-announcements"),
    ];

    private async Task PartCAsync(string repoRoot, CancellationToken token)
    {
        var run = _run;
        run.Note("Part C: the Release build has no Debug-only code (scan file, engine page, media test page) and does contain the real backup project");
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
            // Since task 3.8b the backup project is in every build (the real Backup screens use it); only the Debug-only pages are Debug-only.
            var debugBackup = Directory.EnumerateFiles(Path.Combine(mobileFolder, "bin", "Debug"), "PhotoLibrary.Backup.dll", SearchOption.AllDirectories).FirstOrDefault();
            run.Check(debugBackup is not null, "[C] The DEBUG build contains PhotoLibrary.Backup.dll (the backup project)");

            foreach (var (what, typeName, text) in DebugOnlyThings)
            {
                var file = debugMobile; // every Debug-only thing lives in the app's own assembly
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

        // The Release app DOES contain the backup project (task 3.8b: the real Backup screens use it), in the build and in the trimmed copies that go into the APK.
        var backupFiles = Directory.Exists(Path.Combine(mobileFolder, "bin", "Release")) || Directory.Exists(Path.Combine(mobileFolder, "obj", "Release"))
            ? new[] { Path.Combine(mobileFolder, "bin", "Release"), Path.Combine(mobileFolder, "obj", "Release") }
                .Where(Directory.Exists)
                .SelectMany(folder => Directory.EnumerateFiles(folder, "PhotoLibrary.Backup*", SearchOption.AllDirectories))
                .ToList()
            : [];
        run.Check(backupFiles.Any(file => Path.GetFileName(file) == "PhotoLibrary.Backup.dll"), $"[C] The Release app contains PhotoLibrary.Backup.dll (the real backup; {backupFiles.Count(file => Path.GetFileName(file) == "PhotoLibrary.Backup.dll")} copy/copies: {string.Join(", ", backupFiles.Where(file => Path.GetFileName(file) == "PhotoLibrary.Backup.dll").Select(file => Path.GetRelativePath(mobileFolder, file)).Take(3))})");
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
