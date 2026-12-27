using System.Diagnostics;

namespace PhotoLibrary.Server.Tests.WindowsService;

/// <summary>A release must not hold files that are for developers only (0.3.0 carried the ID of the developer's test library).</summary>
public sealed class ReleaseHasNoDeveloperFilesTests
{
    private static string Script(string name) => RepoFiles.Read("deploy", "windows", name);

    [Fact]
    public void Publish_RemovesTheTestLibraryId_AndThenChecksTheFolder()
    {
        var script = Script("publish.ps1");
        var remove = script.IndexOf("'config.development.json')", StringComparison.Ordinal);
        var check = script.IndexOf("'assert-no-dev-files.ps1') -Folder $Output", StringComparison.Ordinal);

        Assert.True(remove > script.IndexOf("dotnet publish (Join-Path", StringComparison.Ordinal));
        Assert.True(check > remove);
    }

    [Fact]
    public void InstallerBuild_ChecksForDeveloperFiles_BeforeItPacks()
    {
        var script = Script("build-installer.ps1");
        var check = script.IndexOf("'assert-no-dev-files.ps1') -Folder $Source", StringComparison.Ordinal);

        Assert.True(check > 0 && check < script.IndexOf("& $compiler", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("config.development.json", false)]
    [InlineData("appsettings.Development.json", false)]
    [InlineData("appsettings.json", true)]
    public async Task TheCheck_StopsOnlyForADeveloperFile(string fileName, bool passes)
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the release is built on Windows only
        }

        var folder = Directory.CreateTempSubdirectory("pl-no-dev-files-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "inside"));
            File.WriteAllText(Path.Combine(folder, "inside", fileName), "{}");
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(RepoFiles.Root(), "deploy", "windows", "assert-no-dev-files.ps1"), "-Folder", folder })
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = await process.StandardOutput.ReadToEndAsync();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await process.WaitForExitAsync(limit.Token);

            Assert.Equal(passes, process.ExitCode == 0);
            Assert.Equal(!passes, (output + await error).Contains("Developer files", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
