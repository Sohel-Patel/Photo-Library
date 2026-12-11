using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 3.8c: how Android's raw network and battery readings become the facts of the backup rules, and the battery help links.</summary>
public sealed class DeviceConditionRulesTests
{
    [Fact]
    public void NoNetwork_IsNone()
    {
        Assert.Equal(NetworkKind.None, DeviceConditionRules.NetworkFrom(hasNetwork: false, canReachInternet: false, isNotMetered: false));
    }

    [Fact]
    public void ANetworkThatCannotReachTheInternet_IsNone()
    {
        Assert.Equal(NetworkKind.None, DeviceConditionRules.NetworkFrom(hasNetwork: true, canReachInternet: false, isNotMetered: true));
    }

    [Fact]
    public void HomeWifi_IsUnmetered()
    {
        Assert.Equal(NetworkKind.Unmetered, DeviceConditionRules.NetworkFrom(true, true, isNotMetered: true));
    }

    [Fact]
    public void MobileDataOrAHotspot_IsMetered()
    {
        Assert.Equal(NetworkKind.Metered, DeviceConditionRules.NetworkFrom(true, true, isNotMetered: false));
    }

    [Theory]
    [InlineData(50, 100, 50)]
    [InlineData(14, 100, 14)]
    [InlineData(1, 3, 33)]
    [InlineData(100, 100, 100)]
    [InlineData(0, 100, 0)]
    public void BatteryPercent_IsLevelOverScale(int level, int scale, int expected)
    {
        Assert.Equal(expected, DeviceConditionRules.BatteryPercentFrom(level, scale));
    }

    [Theory]
    [InlineData(-1, 100)]
    [InlineData(50, 0)]
    [InlineData(50, -1)]
    public void BatteryThatSaysNonsense_IsUnknown(int level, int scale)
    {
        Assert.Null(DeviceConditionRules.BatteryPercentFrom(level, scale));
    }

    [Theory]
    [InlineData(2, true)] // charging
    [InlineData(5, true)] // full, still plugged in
    [InlineData(3, false)] // discharging
    [InlineData(4, false)] // not charging
    [InlineData(1, false)] // unknown
    public void Charging_IsChargingOrFull(int status, bool expected)
    {
        Assert.Equal(expected, DeviceConditionRules.IsCharging(status));
    }

    [Fact]
    public void TheNotificationIsRedrawnAtMostOnceASecond()
    {
        Assert.False(DeviceConditionRules.ShouldUpdateNotification(TimeSpan.FromMilliseconds(400), sameWords: false, force: false));
        Assert.True(DeviceConditionRules.ShouldUpdateNotification(TimeSpan.FromMilliseconds(1000), sameWords: false, force: false));
    }

    [Fact]
    public void TheSameWordsAreNeverDrawnTwice_ButAFinalOneAlwaysIs()
    {
        Assert.False(DeviceConditionRules.ShouldUpdateNotification(TimeSpan.FromSeconds(30), sameWords: true, force: false));
        Assert.True(DeviceConditionRules.ShouldUpdateNotification(TimeSpan.Zero, sameWords: true, force: true));
    }

    [Fact]
    public void TheBatteryHelp_OpensTheAppsOwnPageFirst_ThenTheBatteryList()
    {
        Assert.Equal([BatteryHelpTarget.AppInfo, BatteryHelpTarget.BatteryOptimisationList], BatteryHelpLinks.Order);
    }
}
