using PhotoLibrary.Core.Trash;

namespace PhotoLibrary.Core.Tests.Trash;

public sealed class TrashRulesTests
{
    private const int TrashDays = 30;
    private static readonly DateTime DeletedAt = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void PhotoDeletedJustNow_Has30DaysLeft()
    {
        Assert.Equal(30, TrashRules.DaysLeft(DeletedAt, DeletedAt, TrashDays));
        Assert.False(TrashRules.IsDue(DeletedAt, DeletedAt, TrashDays));
    }

    [Fact]
    public void PhotoDeletedOneHourAgo_Has29FullDaysLeft()
    {
        Assert.Equal(29, TrashRules.DaysLeft(DeletedAt, DeletedAt.AddHours(1), TrashDays));
    }

    [Fact]
    public void PhotoDeleted30DaysAgo_IsDue()
    {
        var now = DeletedAt.AddDays(30);

        Assert.True(TrashRules.IsDue(DeletedAt, now, TrashDays));
        Assert.Equal(0, TrashRules.DaysLeft(DeletedAt, now, TrashDays));
    }

    [Fact]
    public void OneMinuteBefore30Days_IsNotDueYet()
    {
        Assert.False(TrashRules.IsDue(DeletedAt, DeletedAt.AddDays(30).AddMinutes(-1), TrashDays));
    }

    [Fact]
    public void LastDay_ShowsLessThanOneDayAsZero()
    {
        Assert.Equal(0, TrashRules.DaysLeft(DeletedAt, DeletedAt.AddDays(29).AddHours(12), TrashDays));
    }

    [Fact]
    public void ServerOffFor40Days_ItemIsDueWithZeroDaysLeft()
    {
        var now = DeletedAt.AddDays(40);

        Assert.True(TrashRules.IsDue(DeletedAt, now, TrashDays));
        Assert.Equal(0, TrashRules.DaysLeft(DeletedAt, now, TrashDays)); // never a negative number
    }

    [Fact]
    public void DueIfDeletedBefore_IsNowMinusTheTrashDays()
    {
        var now = new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc);

        Assert.Equal(DeletedAt, TrashRules.DueIfDeletedBeforeUtc(now, TrashDays));
    }
}
