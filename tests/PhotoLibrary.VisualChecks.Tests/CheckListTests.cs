using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The list of checks that the tool knows.</summary>
public sealed class CheckListTests
{
    [Fact]
    public void ChecksWithoutLogin_AreListed()
    {
        var withoutLogin = CheckList.All.Where(check => !check.NeedsLogin).Select(check => check.Name);

        Assert.Equal(["2.3", "3.1", "3.2", "3.4", "emulator-start", "emulator-stop", "3.R", "3.R-restore", "3.R-web", "3.5", "3.7", "3.8", "3.9-seed", "3.9-unseed", "4.1", "4.1-service", "4.1-restore", "4.2", "4.10", "4.9", "4.6", "5.1", "5.4", "5.3"], withoutLogin);
    }

    [Fact]
    public void EveryCheck_HasItsOwnName()
    {
        var names = CheckList.All.Select(check => check.Name).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void TimelineCheck_NeedsTheDevLogin()
    {
        Assert.True(CheckList.All.Single(check => check.Name == "2.4").NeedsLogin);
    }

    [Fact]
    public void ViewerCheck_NeedsTheDevLogin()
    {
        Assert.True(CheckList.All.Single(check => check.Name == "2.5").NeedsLogin);
    }

    [Fact]
    public void TrashCheck_NeedsTheDevLogin()
    {
        Assert.True(CheckList.All.Single(check => check.Name == "2.6").NeedsLogin);
    }

    [Fact]
    public void VideoPosterCheck_NeedsTheDevLogin()
    {
        Assert.True(CheckList.All.Single(check => check.Name == "2.7").NeedsLogin);
    }

    [Fact]
    public void ChecksThatLogIn_AreTheDefault()
    {
        Assert.All(CheckList.All.Where(check => check.Name is not ("2.3" or "3.1" or "3.2" or "3.4" or "emulator-start" or "emulator-stop" or "3.R" or "3.R-restore" or "3.R-web" or "3.5" or "3.7" or "3.8" or "3.9-seed" or "3.9-unseed" or "4.1" or "4.1-service" or "4.1-restore" or "4.2" or "4.10" or "4.9" or "4.6" or "5.1" or "5.4" or "5.3")), check => Assert.True(check.NeedsLogin));
    }

    [Fact]
    public void PairingCheck_IsListed_AndNeedsNoLoginAtStart()
    {
        Assert.False(CheckList.All.Single(check => check.Name == "3.5").NeedsLogin); // it makes its own server and its own account
        Assert.Contains(StorageCopy.PrefixOfCheck35, StorageCopy.KnownPrefixes);
    }

    [Fact]
    public void SelectPhotosCheck_IsListed_AndMakesItsOwnLibrary()
    {
        Assert.False(CheckList.All.Single(check => check.Name == "5.1").NeedsLogin); // it deletes: never on the dev library
        Assert.Contains(StorageCopy.PrefixOfCheck51, StorageCopy.KnownPrefixes);
        Assert.Contains(StorageCopy.PrefixOfCheck54, StorageCopy.KnownPrefixes);
        Assert.Contains(StorageCopy.PrefixOfCheck53, StorageCopy.KnownPrefixes);
    }

    [Fact]
    public void CheckList_Has31()
    {
        Assert.Contains(CheckList.All, check => check.Name == "3.1");
    }

    [Fact]
    public void CheckList_HasTheEmulatorHelpers()
    {
        Assert.Contains(CheckList.All, check => check.Name == "emulator-start");
        Assert.Contains(CheckList.All, check => check.Name == "emulator-stop");
    }

    [Fact]
    public void CheckList_Has32()
    {
        Assert.Contains(CheckList.All, check => check.Name == "3.2");
    }
}
