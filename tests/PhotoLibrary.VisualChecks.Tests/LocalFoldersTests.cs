using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Checks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Everything the visual checks write lives inside the repository, in the git-ignored folder <c>.local</c> (owner's rule, 2026-12-20).
/// Nothing is created on disk here.
/// </summary>
public sealed class LocalFoldersTests
{
    private static string Repo => TempServer.FindRepoRoot(AppContext.BaseDirectory, otherCheckout: null);

    private static string DotLocal => Path.Combine(Repo, ".local") + Path.DirectorySeparatorChar;

    [Fact]
    public void Screenshots_TempServers_TheLock_TheEmulatorLog_AndTheGateStorage_AreAllInsideTheDotLocalFolder()
    {
        Assert.StartsWith(DotLocal, LocalFolders.Shots + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(DotLocal, LocalFolders.LockFile, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(DotLocal, LocalFolders.GateStorage, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(DotLocal, CheckLock.DefaultFile, StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(StorageCopy.FolderVariable)))
        {
            Assert.StartsWith(DotLocal, StorageCopy.DefaultParent, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(DotLocal, LocalFolders.Temp, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(DotLocal, LocalFolders.EmulatorLog, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void TheTempFolder_IsInsideTheCheckFolder_SoTheCheckFolderNameStaysPhotoLibraryVisualChecks()
    {
        Assert.Equal(Path.Combine(StorageCopy.DefaultParent, "temp"), LocalFolders.Temp);
        Assert.Equal(Path.Combine(LocalFolders.Temp, "emulator.log"), LocalFolders.EmulatorLog);
    }

    [Fact]
    public void TheDotLocalFolder_IsIgnoredByGit()
    {
        var lines = File.ReadAllLines(Path.Combine(Repo, ".gitignore")).Select(line => line.Trim());

        Assert.Contains(".local/", lines);
    }

    [Fact]
    public void DefaultScreenshotFolder_IsDotLocalShots_PlusTheCheckName()
    {
        var ok = VisualCheckOptions.TryParse(["--server", "http://localhost:5080", "--check", "3.1"], ["3.1"], LocalFolders.Shots, out var options, out _);

        Assert.True(ok);
        Assert.Equal(Path.Combine(Repo, ".local", "shots", "3.1"), options!.OutputFolder, ignoreCase: true);
    }

    [Fact]
    public void TempServer_DeletesOnlyItsOwnFolder_DirectlyInTheTempFolder_WithItsPrefix()
    {
        var temp = Path.Combine(Path.GetTempPath(), "repo", ".local", "PhotoLibrary.VisualChecks", "temp");

        Assert.True(TempServer.IsSafeToDelete(Path.Combine(temp, "2.3-" + Guid.NewGuid().ToString("N")), temp, "2.3-"));
        Assert.False(TempServer.IsSafeToDelete(Path.Combine(temp, "4.2-abc"), temp, "2.3-"));                // another prefix
        Assert.False(TempServer.IsSafeToDelete(Path.Combine(temp, "2.3-"), temp, "2.3-"));                   // only the prefix
        Assert.False(TempServer.IsSafeToDelete(Path.Combine(temp, "x", "2.3-abc"), temp, "2.3-"));           // one folder deeper
        Assert.False(TempServer.IsSafeToDelete(Path.Combine(temp + "-other", "2.3-abc"), temp, "2.3-"));     // a look-alike folder
        Assert.False(TempServer.IsSafeToDelete(Path.Combine(temp, "..", "2.3-abc"), temp, "2.3-"));          // escapes with ..
        Assert.False(TempServer.IsSafeToDelete(temp, temp, "2.3-"));                                          // the temp folder itself
    }

    [Fact]
    public void GatePhotos_WithoutTheVariable_StopsWithAClearMessage()
    {
        var error = Assert.Throws<VisualCheckException>(() => GateSettings.PhotosFolderFrom(null));
        Assert.Throws<VisualCheckException>(() => GateSettings.PhotosFolderFrom("   "));

        Assert.Contains("PL_GATE_PHOTOS", error.Message, StringComparison.Ordinal);
        Assert.Contains("no default", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GatePhotos_WithTheVariable_IsThatFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "my test photos");

        Assert.Equal(folder, GateSettings.PhotosFolderFrom("  " + folder + "  "));
    }
}
