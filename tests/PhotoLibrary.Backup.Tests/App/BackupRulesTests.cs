using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 3.8a: when "Backup now" may start, and when a backup pauses by itself (no phone, no server).</summary>
public sealed class BackupRulesTests
{
    private static readonly PermissionSnapshot AllAllowed = new(PhotoAccess.All, PhotoLocation: true, Notifications: true);

    [Fact]
    public void EverythingFine_BackupMayStart()
    {
        Assert.Null(StartRules.Check(running: false, loggedIn: true, AllAllowed, serverOn: true));
    }

    [Fact]
    public void StartRules_AnswerInTheirOrder()
    {
        var nothingAllowed = new PermissionSnapshot(PhotoAccess.None, PhotoLocation: false, Notifications: false);

        Assert.Equal(StartBlock.AlreadyRunning, StartRules.Check(true, false, nothingAllowed, false));
        Assert.Equal(StartBlock.NotLoggedIn, StartRules.Check(false, false, nothingAllowed, false));
        Assert.Equal(StartBlock.PhotosNotAllowed, StartRules.Check(false, true, nothingAllowed, false));
        Assert.Equal(StartBlock.OnlySomePhotos, StartRules.Check(false, true, nothingAllowed with { Photos = PhotoAccess.SelectedOnly }, false));
        Assert.Equal(StartBlock.LocationNotAllowed, StartRules.Check(false, true, nothingAllowed with { Photos = PhotoAccess.All }, false));
        Assert.Equal(StartBlock.ServerOff, StartRules.Check(false, true, AllAllowed, false));
    }

    [Fact]
    public void AccountStillBeingLookedUp_SaysChecking_NotLogInFirst()
    {
        var block = StartRules.Check(false, loggedIn: false, AllAllowed, serverOn: true, accountChecking: true);

        Assert.Equal(StartBlock.CheckingAccount, block);
        Assert.Equal("Checking…", BackupTexts.For(block!.Value));
        Assert.NotEqual(BackupTexts.NotLoggedIn, BackupTexts.For(block.Value));
    }

    [Fact]
    public void AccountStillBeingLookedUp_WithTheServerOff_SaysServerOff()
    {
        Assert.Equal(StartBlock.ServerOff, StartRules.Check(false, loggedIn: false, AllAllowed, serverOn: false, accountChecking: true));
    }

    [Fact]
    public void AccountKnownToBeLoggedOut_StillSaysLogInFirst()
    {
        Assert.Equal(StartBlock.NotLoggedIn, StartRules.Check(false, loggedIn: false, AllAllowed, serverOn: true, accountChecking: false));
    }

    [Fact]
    public void AccountFound_BackupMayStartEvenIfTheCheckFlagIsStillSet()
    {
        Assert.Null(StartRules.Check(false, loggedIn: true, AllAllowed, serverOn: true, accountChecking: true));
    }

    [Fact]
    public void NotificationsOff_DoNotStopABackup()
    {
        Assert.Null(StartRules.Check(false, true, AllAllowed with { Notifications = false }, serverOn: true));
        Assert.True((AllAllowed with { Notifications = false }).AllowsBackup);
    }

    [Theory]
    [InlineData(NetworkKind.Metered)]
    [InlineData(NetworkKind.None)]
    public void WifiOnly_PausesOnAnyNetworkThatIsNotUnmetered(NetworkKind network)
    {
        var decision = PauseRules.Decide(new DeviceConditions(network, 80, false), wifiOnly: true, pausedForBattery: false);

        Assert.Equal(BackupTexts.PausedWaitingForWifi, decision.Reason);
    }

    [Fact]
    public void WifiOnly_GoesOnOverWifi_AndMobileDataAllowed_GoesOnOverMobileData()
    {
        Assert.Null(PauseRules.Decide(new DeviceConditions(NetworkKind.Unmetered, 80, false), wifiOnly: true, false).Reason);
        Assert.Null(PauseRules.Decide(new DeviceConditions(NetworkKind.Metered, 80, false), wifiOnly: false, false).Reason);
    }

    [Theory]
    [InlineData(14, false, true)]  // below 15 %, not charging: pause
    [InlineData(15, false, false)] // 15 % is not below 15 %
    [InlineData(5, true, false)]   // charging: never paused for the battery
    public void LowBattery_PausesBelow15PercentWhenNotCharging(int percent, bool charging, bool paused)
    {
        var decision = PauseRules.Decide(new DeviceConditions(NetworkKind.Unmetered, percent, charging), wifiOnly: true, pausedForBattery: false);

        Assert.Equal(paused, decision.Reason == BackupTexts.PausedLowBattery);
        Assert.Equal(paused, decision.PausedForBattery);
    }

    [Theory]
    [InlineData(16, false, true)]  // between 15 and 20 %: the pause holds
    [InlineData(20, false, true)]  // 20 % is not above 20 %
    [InlineData(21, false, false)] // above 20 %: goes on
    [InlineData(16, true, false)]  // charging: goes on
    public void BatteryPause_EndsOnlyWhenChargingOrAbove20Percent(int percent, bool charging, bool stillPaused)
    {
        var decision = PauseRules.Decide(new DeviceConditions(NetworkKind.Unmetered, percent, charging), wifiOnly: true, pausedForBattery: true);

        Assert.Equal(stillPaused, decision.PausedForBattery);
    }

    [Fact]
    public void UnknownBatteryLevel_NeverPauses()
    {
        Assert.Null(PauseRules.Decide(new DeviceConditions(NetworkKind.Unmetered, null, false), wifiOnly: true, false).Reason);
        Assert.False(PauseRules.Decide(new DeviceConditions(NetworkKind.Unmetered, null, false), wifiOnly: true, true).PausedForBattery);
    }

    [Fact]
    public void LowBattery_IsTheReasonShown_WhenBothRulesHold()
    {
        var decision = PauseRules.Decide(new DeviceConditions(NetworkKind.Metered, 10, false), wifiOnly: true, false);

        Assert.Equal(BackupTexts.PausedLowBattery, decision.Reason);
    }
}
