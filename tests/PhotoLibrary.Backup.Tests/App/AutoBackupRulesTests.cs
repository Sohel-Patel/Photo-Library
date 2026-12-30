using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 5.3a: when an automatic backup may start, what a phone starts with, and when the app reminds.</summary>
public sealed class AutoBackupRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 20, 0, 0, TimeSpan.Zero);

    private static readonly AutoBackupFacts Fine = new(
        SwitchedOn: true, LoggedIn: true, Running: false, FirstBackupByHandDone: true,
        new PermissionSnapshot(PhotoAccess.All, PhotoLocation: true, Notifications: true),
        new DeviceConditions(NetworkKind.Unmetered, BatteryPercent: 80, Charging: false),
        WifiOnly: true);

    private int _phoneLooks;
    private int _serverAsks;

    private Task<AutoBackupBlock?> WhyNot(AutoBackupFacts facts, bool waiting = true, AutoServerAnswer server = AutoServerAnswer.Ready) =>
        AutoBackupRules.WhyNotAsync(
            facts,
            _ =>
            {
                _phoneLooks++;
                return Task.FromResult(waiting);
            },
            _ =>
            {
                _serverAsks++;
                return Task.FromResult(server);
            },
            CancellationToken.None);

    [Fact]
    public async Task EverythingFine_AndAPhotoWaits_Starts()
    {
        Assert.Null(await WhyNot(Fine));
        Assert.Equal(1, _serverAsks); // one question, not more
    }

    [Fact]
    public async Task NothingWaiting_DoesNotAskTheServer()
    {
        Assert.Equal(AutoBackupBlock.NothingWaiting, await WhyNot(Fine, waiting: false));
        Assert.Equal(0, _serverAsks);
    }

    [Theory]
    [InlineData(14, false, AutoBackupBlock.BatteryLow)]
    [InlineData(14, true, null)] // charging
    [InlineData(15, false, null)]
    public async Task LowBattery_DoesNotStart(int percent, bool charging, AutoBackupBlock? expected)
    {
        Assert.Equal(expected, await WhyNot(Fine with { Device = new DeviceConditions(NetworkKind.Unmetered, percent, charging) }));
    }

    [Fact]
    public async Task MobileData_DoesNotStart_WhenWifiOnly()
    {
        var mobile = Fine with { Device = new DeviceConditions(NetworkKind.Metered, 80, false) };

        Assert.Equal(AutoBackupBlock.WaitingForWifi, await WhyNot(mobile));
        Assert.Equal(0, _phoneLooks);
        Assert.Null(await WhyNot(mobile with { WifiOnly = false }));
    }

    [Fact]
    public async Task NoNetwork_DoesNotStart_AlsoWithMobileDataAllowed()
    {
        Assert.Equal(AutoBackupBlock.NoNetwork, await WhyNot(Fine with { WifiOnly = false, Device = new DeviceConditions(NetworkKind.None, 80, false) }));
    }

    [Fact]
    public async Task SwitchedOff_NeverStarts()
    {
        Assert.Equal(AutoBackupBlock.SwitchedOff, await WhyNot(Fine with { SwitchedOn = false }));
        Assert.Equal((0, 0), (_phoneLooks, _serverAsks));
    }

    [Fact]
    public async Task BeforeTheFirstBackupByHand_NothingStarts()
    {
        Assert.Equal(AutoBackupBlock.NoFirstBackup, await WhyNot(Fine with { FirstBackupByHandDone = false }));
        Assert.Equal((0, 0), (_phoneLooks, _serverAsks));
    }

    [Fact]
    public async Task LoggedOut_OrABackupIsRunning_DoesNotStart()
    {
        Assert.Equal(AutoBackupBlock.NotLoggedIn, await WhyNot(Fine with { LoggedIn = false }));
        Assert.Equal(AutoBackupBlock.AlreadyRunning, await WhyNot(Fine with { Running = true }));
    }

    [Theory]
    [InlineData(PhotoAccess.None, true, AutoBackupBlock.PhotosNotAllowed)]
    [InlineData(PhotoAccess.SelectedOnly, true, AutoBackupBlock.OnlySomePhotos)]
    [InlineData(PhotoAccess.All, false, AutoBackupBlock.LocationNotAllowed)]
    public async Task MissingPermission_ReadsNothing(PhotoAccess photos, bool location, AutoBackupBlock expected)
    {
        Assert.Equal(expected, await WhyNot(Fine with { Permissions = new PermissionSnapshot(photos, location, true) }));
        Assert.Equal(0, _phoneLooks);
    }

    [Theory]
    [InlineData(AutoServerAnswer.Off, AutoBackupBlock.ServerOff)]
    [InlineData(AutoServerAnswer.NotProven, AutoBackupBlock.ServerNotProven)]
    public async Task ServerOff_OrNotProven_DoesNotStart(AutoServerAnswer answer, AutoBackupBlock expected)
    {
        Assert.Equal(expected, await WhyNot(Fine, server: answer));
    }

    // ---- what a phone starts with

    [Fact]
    public void NewInstall_IsOn()
    {
        var settings = new FakeSettings();

        AutoBackupStart.DecideOnce(settings, InstallKind.New);

        Assert.True(settings.AutoBackup);
        Assert.False(settings.ShowAutoBackupNote);
    }

    [Fact]
    public void UpdatedPhone_IsOff_AndSeesTheNote()
    {
        var settings = new FakeSettings();

        AutoBackupStart.DecideOnce(settings, InstallKind.Updated);

        Assert.True(settings.HasAutoBackup);
        Assert.False(settings.AutoBackup);
        Assert.True(settings.ShowAutoBackupNote);
    }

    [Fact]
    public void UnknownPhone_IsOff()
    {
        var settings = new FakeSettings();

        AutoBackupStart.DecideOnce(settings, InstallKind.Unknown);

        Assert.False(settings.AutoBackup);
        Assert.True(settings.ShowAutoBackupNote);
    }

    [Fact]
    public void TheAnswerOfThePerson_IsNeverDecidedAgain()
    {
        var settings = new FakeSettings { AutoBackup = false };

        AutoBackupStart.DecideOnce(settings, InstallKind.New);

        Assert.False(settings.AutoBackup);
    }

    // ---- the reminder

    [Fact]
    public void Reminder_ComesAfterFiveDaysOfWaiting()
    {
        Assert.False(ReminderRules.HasWaitedTooLong(Now.AddDays(-5).AddMinutes(1), null, Now));
        Assert.True(ReminderRules.HasWaitedTooLong(Now.AddDays(-5), null, Now));
        Assert.False(ReminderRules.HasWaitedTooLong(Now.AddDays(-9), lastFullBackup: Now.AddDays(-1), Now)); // yesterday everything was finished
    }

    [Fact]
    public void NoNewPhotos_NoReminder()
    {
        Assert.False(ReminderRules.HasWaitedTooLong(null, lastFullBackup: Now.AddDays(-30), Now));
    }

    [Fact]
    public void ClockMovedBack_NoReminder()
    {
        Assert.False(ReminderRules.HasWaitedTooLong(Now.AddDays(20), null, Now));
        Assert.False(ReminderRules.HasWaitedTooLong(Now.AddDays(-9), lastFullBackup: Now.AddDays(20), Now));
    }

    [Fact]
    public void Reminder_ComesOnlyOnce()
    {
        ReminderReason[] problems = [ReminderReason.WaitingTooLong];

        Assert.Equal(ReminderReason.WaitingTooLong, ReminderRules.WhatToSay(problems, new HashSet<ReminderReason>()));
        Assert.Null(ReminderRules.WhatToSay(problems, new HashSet<ReminderReason> { ReminderReason.WaitingTooLong }));
    }

    [Fact]
    public void Reminder_ComesAgain_AfterASuccessAndANewProblem()
    {
        var full = Now.AddDays(-6);
        var said = new HashSet<ReminderReason> { ReminderReason.WaitingTooLong };
        said.Clear(); // a full backup forgets what was said

        Assert.True(ReminderRules.HasWaitedTooLong(Now.AddDays(-5), full, Now));
        Assert.Equal(ReminderReason.WaitingTooLong, ReminderRules.WhatToSay([ReminderReason.WaitingTooLong], said));
    }

    [Fact]
    public void WhatWasSaid_IsSavedAndReadBack()
    {
        var said = new HashSet<ReminderReason> { ReminderReason.ServerFull, ReminderReason.LoginLost };

        Assert.Equal("LoginLost,ServerFull", ReminderRules.ToText(said));
        Assert.Equal(said, ReminderRules.FromText(ReminderRules.ToText(said)));
        Assert.Empty(ReminderRules.FromText(null));
        Assert.Equal([ReminderReason.ServerFull], ReminderRules.FromText("SomethingNewer,ServerFull"));
    }
}
