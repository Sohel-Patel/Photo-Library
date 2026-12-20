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

public sealed class InviteTextsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static PhotoLibrary.Contracts.Invites.InviteListItem Item(string state, int endsInMinutes, string? label = "Mum", string? usedBy = null) =>
        new(Guid.NewGuid(), label, Now.AddMinutes(-5), Now.AddMinutes(endsInMinutes), state, usedBy);

    [Theory]
    [InlineData("Mum", "Mum")]
    [InlineData(null, "No label")]
    [InlineData("  ", "No label")]
    public void InviteName_IsTheLabelOrNoLabel(string? label, string expected) =>
        Assert.Equal(expected, AdminTexts.InviteName(Item("Waiting", 10, label)));

    [Fact]
    public void Waiting_SaysTheMinutesLeft() =>
        Assert.Equal("Waiting, 42 minutes left", AdminTexts.InviteStatus(Item("Waiting", 42), Now));

    [Fact]
    public void Waiting_LastMinute_IsSingular() =>
        Assert.Equal("Waiting, 1 minute left", AdminTexts.InviteStatus(Item("Waiting", 1), Now));

    [Fact]
    public void WaitingButTimeIsOver_ReadsExpiredAtOnce() =>
        Assert.Equal("Expired", AdminTexts.InviteStatus(Item("Waiting", -1), Now));

    [Fact]
    public void Used_NamesTheNewMember() =>
        Assert.Equal("Used by anna", AdminTexts.InviteStatus(Item("Used", -2, usedBy: "anna"), Now));

    [Fact]
    public void Used_WhenTheMemberWasDeleted_JustSaysUsed() =>
        Assert.Equal("Used", AdminTexts.InviteStatus(Item("Used", -2), Now));

    [Fact]
    public void ExpiredAndCancelled_AreSaidPlainly()
    {
        Assert.Equal("Expired", AdminTexts.InviteStatus(Item("Expired", -9), Now));
        Assert.Equal("Cancelled", AdminTexts.InviteStatus(Item("Cancelled", 30), Now));
    }

    [Fact]
    public void OnlyAWaitingInviteWithTimeLeft_CanBeCancelled()
    {
        Assert.True(AdminTexts.CanCancelInvite(Item("Waiting", 10), Now));
        Assert.False(AdminTexts.CanCancelInvite(Item("Waiting", -1), Now));
        Assert.False(AdminTexts.CanCancelInvite(Item("Used", 10), Now));
        Assert.False(AdminTexts.CanCancelInvite(Item("Cancelled", 10), Now));
        Assert.False(AdminTexts.CanCancelInvite(Item("Expired", -10), Now));
    }
}
