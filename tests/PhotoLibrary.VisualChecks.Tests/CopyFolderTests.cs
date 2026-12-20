using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Where the checks put their big temporary copies of the dev library: inside the repository, in its git-ignored
/// <c>.local</c> folder (owner's rule, 2026-12-20), never on the system drive's %TEMP%. Nothing is copied here.
/// </summary>
public sealed class CopyFolderTests
{
    private static readonly string Repo = Path.Combine(Path.GetTempPath(), "somewhere", "PhotoLibraryDev");

    [Fact]
    public void CopyFolder_IsInTheRepositorysDotLocalFolder_ByDefault()
    {
        var parent = StorageCopy.ResolveParent(null, Repo);

        Assert.Equal(Path.Combine(Repo, ".local", StorageCopy.ParentFolderName), parent);
    }

    [Fact]
    public void CopyFolder_CanBeChosenWithAVariable()
    {
        var chosen = Path.Combine(Path.GetTempPath(), "big-drive");

        var parent = StorageCopy.ResolveParent(chosen, Repo);

        Assert.Equal(Path.Combine(chosen, StorageCopy.ParentFolderName), parent);
    }

    [Fact]
    public void CopyFolder_AnEmptyVariable_IsTheSameAsNoVariable()
    {
        var parent = StorageCopy.ResolveParent("  ", Repo);

        Assert.Equal(Path.Combine(Repo, ".local", StorageCopy.ParentFolderName), parent);
    }

    [Fact]
    public void CopyFolder_IsAlwaysCalledPhotoLibraryVisualChecks_SoOnlyThatFolderIsCleanedUp()
    {
        Assert.Equal(StorageCopy.ParentFolderName, Path.GetFileName(StorageCopy.ResolveParent(null, Repo)));
        Assert.Equal(StorageCopy.ParentFolderName, Path.GetFileName(StorageCopy.ResolveParent(@"C:\x", Repo)));
        Assert.Equal(StorageCopy.ParentFolderName, Path.GetFileName(StorageCopy.DefaultParent));
    }

    [Fact]
    public void CopyFolder_OfTheRealRepository_IsInsideTheRepository()
    {
        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory, otherCheckout: null);
        var parent = StorageCopy.ResolveParent(null, repoRoot);

        Assert.StartsWith(Path.Combine(repoRoot, ".local") + Path.DirectorySeparatorChar, parent, StringComparison.OrdinalIgnoreCase);
    }
}
