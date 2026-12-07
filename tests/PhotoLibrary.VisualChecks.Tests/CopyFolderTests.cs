using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Where the checks put their big temporary copies of the dev library. They must not go to the system drive's %TEMP%
/// (it can be nearly full, and a 4.7 GB copy there made check 2.4 unreliable). Nothing is copied here.
/// </summary>
public sealed class CopyFolderTests
{
    private static readonly string Repo = Path.Combine(Path.GetTempPath(), "somewhere", "PhotoLibraryDev");

    [Fact]
    public void CopyFolder_IsNextToTheRepository_ByDefault()
    {
        var parent = StorageCopy.ResolveParent(null, Repo);

        Assert.Equal(Path.Combine(Path.GetTempPath(), "somewhere", StorageCopy.ParentFolderName), parent);
    }

    [Fact]
    public void CopyFolder_CanBeChosenWithAVariable()
    {
        var chosen = Path.Combine(Path.GetTempPath(), "big-drive");

        var parent = StorageCopy.ResolveParent(chosen, Repo);

        Assert.Equal(Path.Combine(chosen, StorageCopy.ParentFolderName), parent);
    }

    [Fact]
    public void CopyFolder_FallsBackToTemp_WhenTheRepositoryIsNotFound()
    {
        var parent = StorageCopy.ResolveParent("  ", null);

        Assert.Equal(Path.Combine(Path.GetTempPath(), StorageCopy.ParentFolderName), parent);
    }

    [Fact]
    public void CopyFolder_IsAlwaysCalledPhotoLibraryVisualChecks_SoOnlyThatFolderIsCleanedUp()
    {
        Assert.Equal(StorageCopy.ParentFolderName, Path.GetFileName(StorageCopy.ResolveParent(null, Repo)));
        Assert.Equal(StorageCopy.ParentFolderName, Path.GetFileName(StorageCopy.ResolveParent(@"C:\x", null)));
        Assert.Equal(StorageCopy.ParentFolderName, Path.GetFileName(StorageCopy.DefaultParent));
    }

    [Fact]
    public void CopyFolder_OfTheRealRepository_IsOnTheSameDrive_AndOutsideTheRepository()
    {
        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        var parent = StorageCopy.ResolveParent(null, repoRoot);

        Assert.Equal(Path.GetPathRoot(repoRoot), Path.GetPathRoot(parent));
        Assert.False(parent.StartsWith(repoRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }
}
