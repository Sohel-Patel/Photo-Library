using PhotoLibrary.VisualChecks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The list of checks that the tool knows.</summary>
public sealed class CheckListTests
{
    [Fact]
    public void ChecksWithoutLogin_AreListed()
    {
        var withoutLogin = CheckList.All.Where(check => !check.NeedsLogin).Select(check => check.Name);

        Assert.Equal(["2.2-setup"], withoutLogin);
    }

    [Fact]
    public void EveryCheck_HasItsOwnName()
    {
        var names = CheckList.All.Select(check => check.Name).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ChecksThatLogIn_AreTheDefault()
    {
        Assert.All(CheckList.All.Where(check => check.Name != "2.2-setup"), check => Assert.True(check.NeedsLogin));
    }
}
