using System.Diagnostics;
using System.Text.RegularExpressions;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>
/// Task 4.8c: the installer and the release bring our own FFmpeg. The scripts are read as text; only the small script that
/// checks an FFmpeg folder is really run, on a made-up folder. The installer itself is tried by check 4.1 Part B.
/// </summary>
public sealed class InstallerFfmpegTests
{
    private static string Publish() => RepoFiles.Read("deploy", "windows", "publish.ps1");

    private static string Iss() => RepoFiles.Read("deploy", "windows", "PhotoLibrary.iss");

    private static string Assertion() => RepoFiles.Read("deploy", "windows", "assert-ffmpeg-folder.ps1");

    private static int At(string script, string text)
    {
        var at = script.IndexOf(text, StringComparison.Ordinal);
        Assert.True(at >= 0, $"\"{text}\" is missing");
        return at;
    }

    [Fact]
    public void Publish_BuildsFfmpeg_BeforeTheServer_AndChecksWhatItCopied()
    {
        var script = Publish();

        Assert.True(At(script, "'build-ffmpeg.ps1')") < At(script, "dotnet publish (Join-Path"));
        Assert.True(At(script, "$ffmpeg = Join-Path $Output 'ffmpeg'") > At(script, "dotnet publish (Join-Path"));
        Assert.True(At(script, "'assert-ffmpeg-folder.ps1') -Folder $ffmpeg") > At(script, "Copy-Item (Join-Path $built 'ffmpeg.exe') $ffmpeg"));
    }

    [Fact]
    public void Publish_PutsProgramSourceBuildScriptLicencesAndNoticeInTheFfmpegFolder()
    {
        var script = Publish();

        Assert.Contains("Copy-Item (Join-Path $built 'ffmpeg.exe') $ffmpeg", script);
        Assert.Contains("Copy-Item (Join-Path $built 'licenses') $ffmpeg -Recurse", script);
        Assert.Contains("\"source\\ffmpeg-$($pins.version).tar.xz\"", script);
        Assert.Contains(@"Copy-Item (Join-Path $repo 'deploy\ffmpeg\build.sh') (Join-Path $ffmpeg 'source')", script);
        Assert.Contains(@"Copy-Item (Join-Path $repo 'deploy\ffmpeg\NOTICE.txt') $ffmpeg", script);
    }

    [Fact]
    public void InstallerBuild_ChecksTheFfmpegFolder_BeforeItPacks()
    {
        var script = RepoFiles.Read("deploy", "windows", "build-installer.ps1");

        Assert.True(At(script, "'assert-ffmpeg-folder.ps1') -Folder (Join-Path $Source 'ffmpeg')") < At(script, "& $compiler"));
    }

    [Fact]
    public void Installer_PacksEverySubfolder_SoTheFfmpegFolderGoesIntoTheProgramFolder()
    {
        var line = Assert.Single(Iss().Split('\n'), l => l.StartsWith("Source: \"{#SourceDir}", StringComparison.Ordinal));

        Assert.Contains(@"""{#SourceDir}\*""; DestDir: ""{app}""", line);
        Assert.Contains("recursesubdirs", line);
        Assert.DoesNotContain("Excludes", line);
        Assert.DoesNotContain("onlyifdoesntexist", line); // an update brings the new FFmpeg
        Assert.DoesNotContain("uninsneveruninstall", line); // uninstall removes it with the program
    }

    [Fact]
    public void Update_DeletesOnlyTheOldFfmpegSourceAndLicences()
    {
        var iss = Iss().Replace("\r\n", "\n");
        var section = iss[At(iss, "[InstallDelete]")..At(iss, "[Dirs]")];
        var names = Regex.Matches(section, "Name: \"([^\"]*)\"").Select(match => match.Groups[1].Value);

        Assert.Equal([@"{app}\ffmpeg\source", @"{app}\ffmpeg\licenses"], names);
    }

    [Fact]
    public void Release_RunsCheck41PartA_OnThePublishedServer_BeforeTheInstaller_AndStopsWhenItFails()
    {
        var script = RepoFiles.Read("deploy", "windows", "build-release.ps1");
        var check = At(script, "--check 4.1");

        Assert.True(check > At(script, "publish.ps1')"));
        Assert.True(check < At(script, "build-installer.ps1')"));
        Assert.True(At(script, "$env:PL_CHECK_41_OWNER_PRESENT = ''") < check); // never Part B (the real installer)
        Assert.Contains("Check 4.1 Part A failed on the published server", script);
    }

    [Fact]
    public void FolderCheck_NamesEveryLicenceThatTheBuildCollects()
    {
        var build = RepoFiles.Read("deploy", "ffmpeg", "build.sh");
        var collected = Regex.Matches(build, "\\$here/out/licenses/([A-Za-z0-9._-]+)\"").Select(match => match.Groups[1].Value)
            .Concat(["LICENSE.md", "COPYING.LGPLv2.1"])
            .ToList();

        Assert.True(collected.Count >= 6, $"only {collected.Count} licence files found in build.sh");
        Assert.All(collected, name => Assert.Contains($"'licenses\\{name}'", Assertion()));
    }

    [Fact]
    public void FolderCheck_StopsWhenSomethingIsMissing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the script is for Windows PowerShell
        }

        using var folder = new MadeUpFfmpegFolder();
        File.Delete(Path.Combine(folder.Path, "licenses", "COPYING.LGPLv2.1"));

        var (exitCode, text) = folder.RunCheck();

        Assert.NotEqual(0, exitCode);
        Assert.Contains("FFMPEG CHECK FAILED", text);
        Assert.Contains("COPYING.LGPLv2.1", text);
    }

    [Fact]
    public void FolderCheck_StopsWhenFfmpegExeHasAnotherChecksum()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new MadeUpFfmpegFolder(); // complete, but its ffmpeg.exe is not the pinned program

        var (exitCode, text) = folder.RunCheck();

        Assert.NotEqual(0, exitCode);
        Assert.Contains("FFMPEG CHECK FAILED: ffmpeg.exe", text);
    }

    /// <summary>Every file the check asks for, with made-up content, in a temp folder.</summary>
    private sealed class MadeUpFfmpegFolder : IDisposable
    {
        public MadeUpFfmpegFolder()
        {
            var names = Regex.Matches(Assertion(), "^    '([^']+)',?\\r?$", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
                .Append($@"source\ffmpeg-{Version()}.tar.xz"); // the one name in the script that holds the version
            foreach (var name in names)
            {
                var file = System.IO.Path.Combine(Path, name);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "made up");
            }
        }

        public string Path { get; } = Directory.CreateTempSubdirectory("pl-ffmpeg-check-").FullName;

        public (int ExitCode, string Text) RunCheck()
        {
            var start = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in new[]
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                System.IO.Path.Combine(RepoFiles.Root(), "deploy", "windows", "assert-ffmpeg-folder.ps1"), "-Folder", Path,
            })
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            Assert.True(process.WaitForExit(60_000), "the script did not end");

            // PowerShell breaks a long error into lines of the window width: join them before looking for words.
            return (process.ExitCode, Regex.Replace(output + error.Result, @"\r?\n", ""));
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);

        private static string Version() =>
            System.Text.Json.JsonDocument.Parse(RepoFiles.Read("deploy", "ffmpeg", "ffmpeg.json")).RootElement.GetProperty("version").GetString()!;
    }
}
