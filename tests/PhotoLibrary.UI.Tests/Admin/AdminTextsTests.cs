using PhotoLibrary.UI.Admin;

namespace PhotoLibrary.UI.Tests.Admin;

public sealed class AdminTextsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(500L, "1 KB")]
    [InlineData(5L * 1024 * 1024, "5 MB")]
    [InlineData(12L * 1024 * 1024 * 1024, "12.0 GB")]
    public void Size_IsInPlainUnits(long bytes, string expected) => Assert.Equal(expected, AdminTexts.Size(bytes));

    [Fact]
    public void Quota_NullMeansNoLimit() => Assert.Equal("No limit", AdminTexts.Quota(null));

    [Theory]
    [InlineData(-30, "Just now")]
    [InlineData(-90, "1 minute ago")]
    [InlineData(-300, "5 minutes ago")]
    [InlineData(-3600, "1 hour ago")]
    [InlineData(-3 * 3600, "3 hours ago")]
    [InlineData(-30 * 3600, "1 day ago")]
    [InlineData(-5 * 86400, "5 days ago")]
    public void LastSeen_IsInPlainWords(int secondsFromNow, string expected) =>
        Assert.Equal(expected, AdminTexts.LastSeen(Now.AddSeconds(secondsFromNow), Now));

    [Fact]
    public void LastSeen_Never_SaysNever() => Assert.Equal("Never", AdminTexts.LastSeen(null, Now));

    [Fact]
    public void LastSeen_VeryOld_ShowsTheDate() =>
        Assert.Equal("1 Oct 2026", AdminTexts.LastSeen(new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero), Now));

    [Fact]
    public void TurnOff_Question_NamesTheAccountAndSaysThePhotosAreKept()
    {
        Assert.Equal("Turn off Anna?", AdminTexts.TurnOffTitle("Anna"));
        Assert.Contains("The photos are kept.", AdminTexts.TurnOffMessage("Anna"), StringComparison.Ordinal);
        Assert.Contains("signed out", AdminTexts.TurnOffMessage("Anna"), StringComparison.Ordinal);
    }

    [Fact]
    public void Phones_OneAndMany()
    {
        Assert.Equal("1 phone", AdminTexts.Phones(1));
        Assert.Equal("3 phones", AdminTexts.Phones(3));
    }
}
