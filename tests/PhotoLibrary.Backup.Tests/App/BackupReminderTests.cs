using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 5.3d: the app says once what is wrong with the automatic backup, and stays quiet about everything else.</summary>
public sealed class BackupReminderTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 31, 8, 0, 0, TimeSpan.Zero));
    private readonly FakeSettings _settings = new() { AutoBackup = true };
    private readonly Notifier _notifier = new();
    private readonly BackupReminder _reminder;

    public BackupReminderTests() => _reminder = new BackupReminder(_settings, _notifier, _time);

    private WaitingWork Waiting(int days, int count = 42) => new(count, _time.GetUtcNow().AddDays(-days), _time.GetUtcNow().AddDays(-days));

    private void Job(AutoBackupBlock? block = null, BackupRunKind? result = null, WaitingWork? work = null, bool accountOff = false) =>
        _reminder.AfterJob(block, result is { } kind ? new BackupRunResult(kind, "words of the run") : null, work, accountOff);

    [Fact]
    public void LostLogin_TellsOnce()
    {
        Job(result: BackupRunKind.LoginEnded);
        Job(result: BackupRunKind.LoginEnded);
        _reminder.LoginEnded(accountTurnedOff: false, onTheScreen: false);

        Assert.Equal(["Log in again to go on with the backup"], _notifier.Shown.Select(n => n.Title));
    }

    [Fact]
    public void AccountTurnedOff_HasItsOwnWords()
    {
        Job(result: BackupRunKind.LoginEnded, accountOff: true);

        var notice = Assert.Single(_notifier.Shown);
        Assert.Equal("Your account is turned off", notice.Title);
        Assert.Equal("Ask the person who runs the server.", notice.Text);
    }

    [Fact]
    public void ServerFull_TellsOnce()
    {
        Job(result: BackupRunKind.ServerFull, work: Waiting(1));
        Job(result: BackupRunKind.ServerFull, work: Waiting(1));

        var notice = Assert.Single(_notifier.Shown);
        Assert.Equal("Your server is full", notice.Title);
        Assert.Equal("New photos are not backed up.", notice.Text);
    }

    [Theory]
    [InlineData(AutoBackupBlock.PhotosNotAllowed)]
    [InlineData(AutoBackupBlock.OnlySomePhotos)]
    [InlineData(AutoBackupBlock.LocationNotAllowed)]
    public void MissingPermission_TellsOnce(AutoBackupBlock block)
    {
        Job(block);
        Job(block);

        Assert.Equal("Backup needs access to your photos", Assert.Single(_notifier.Shown).Title);
    }

    [Theory]
    [InlineData(AutoBackupBlock.ServerOff)]
    [InlineData(AutoBackupBlock.ServerNotProven)]
    [InlineData(AutoBackupBlock.BatteryLow)]
    [InlineData(AutoBackupBlock.NotLoggedIn)]
    public void EverythingElse_IsQuiet_UntilAPhotoHasWaitedFiveDays(AutoBackupBlock block)
    {
        Job(block, work: Waiting(4));
        Assert.Empty(_notifier.Shown);

        Job(block, work: Waiting(5));
        Job(block, work: Waiting(6));

        var notice = Assert.Single(_notifier.Shown);
        Assert.Equal("Your photos were not backed up for 5 days", notice.Title);
        Assert.Equal("42 items are waiting. Turn on your server PC and open the app at home.", notice.Text);
    }

    [Fact]
    public void AfterASuccess_ItMayTellAgain()
    {
        Job(AutoBackupBlock.ServerOff, work: Waiting(5));
        Job(result: BackupRunKind.Complete);
        Assert.Equal(1, _notifier.Removed); // the old message goes away by itself
        Job(AutoBackupBlock.ServerOff, work: Waiting(5, count: 1));

        Assert.Equal(2, _notifier.Shown.Count);
        Assert.StartsWith("1 item is waiting.", _notifier.Shown[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void RunThatOnlyHadNoMoreTime_IsNoSuccess()
    {
        Job(AutoBackupBlock.ServerOff, work: Waiting(5));
        Job(result: BackupRunKind.TimeIsUp, work: Waiting(5));

        Assert.Equal(0, _notifier.Removed);
        Assert.Single(_notifier.Shown);
    }

    [Fact]
    public void TwoReasons_ShowOnlyTheOneThePersonCanFix()
    {
        Job(result: BackupRunKind.LoginEnded, work: Waiting(9));
        Job(result: BackupRunKind.LoginEnded, work: Waiting(9));

        Assert.Equal("Log in again to go on with the backup", Assert.Single(_notifier.Shown).Title);
    }

    [Theory]
    [InlineData(false, "Log in again to go on with the backup")]
    [InlineData(true, "Your account is turned off")]
    public void LoginEndedInTheMiddleOfAJob_IsNotReplacedByFiveDays(bool accountOff, string title)
    {
        _reminder.JobStarts();
        _reminder.LoginEnded(accountOff, onTheScreen: false); // the app removes its jobs then, and Android stops the one that is running
        Job(result: BackupRunKind.TimeIsUp, work: Waiting(9), accountOff: accountOff);

        Assert.Equal([title], _notifier.Shown.Select(n => n.Title));
    }

    [Fact]
    public void LoginEndedWithTheAppOpen_NothingIsSaid_TheLoginPageIsThere()
    {
        _reminder.JobStarts();
        _reminder.LoginEnded(accountTurnedOff: false, onTheScreen: true);
        Job(result: BackupRunKind.TimeIsUp, work: Waiting(9));

        Assert.Empty(_notifier.Shown);
    }

    [Fact]
    public void LoggedInAgain_FiveDaysAreToldAgain()
    {
        _reminder.LoginEnded(accountTurnedOff: false, onTheScreen: false);
        _reminder.JobStarts();
        Job(AutoBackupBlock.ServerOff, work: Waiting(5));

        Assert.Equal("Your photos were not backed up for 5 days", _notifier.Shown[^1].Title);
    }

    [Fact]
    public void SwitchedOff_NothingIsSaid()
    {
        _settings.AutoBackup = false;
        _reminder.LoginEnded(accountTurnedOff: false, onTheScreen: false);
        Job(AutoBackupBlock.SwitchedOff, work: Waiting(9));

        Assert.Empty(_notifier.Shown);
    }

    [Fact]
    public void ReminderText_HasNoFileNames_AndTheLockScreenHasNoNumbers()
    {
        foreach (var reason in Enum.GetValues<ReminderReason>())
        {
            var notice = ReminderTexts.For(reason, 42);
            Assert.DoesNotContain(".jpg", notice.Title + notice.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("42", notice.Public.Title + notice.Public.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NotificationsOff_ShowsTheBoxInTheApp()
    {
        var off = new PermissionSnapshot(PhotoAccess.All, PhotoLocation: true, Notifications: false);
        HashSet<ReminderReason> told = [ReminderReason.WaitingTooLong, ReminderReason.LoginLost, ReminderReason.PhotosNotAllowed];

        Assert.Equal("Your photos were not backed up for 5 days", ReminderTexts.BoxFor(told, off, 3)?.Title); // logged in and allowed again: these are over
        Assert.Equal("Backup needs access to your photos", ReminderTexts.BoxFor(told, off with { Photos = PhotoAccess.None }, 3)?.Title);
        Assert.Null(ReminderTexts.BoxFor(told, off with { Notifications = true }, 3)); // the notification said it
        Assert.Null(ReminderTexts.BoxFor(told, off, 0));
        Assert.Null(ReminderTexts.BoxFor(new HashSet<ReminderReason>(), off, 3));
    }

    [Fact]
    public async Task BackupNow_ThatBacksUpEverything_EndsTheReminder()
    {
        await using var s = await BackupControllerTests.Setup.StartAsync(fullBackup: _reminder.AfterFullBackup);
        s.H.AddPhoto("a.jpg", seed: 1);
        _settings.RemindedFor = new HashSet<ReminderReason> { ReminderReason.WaitingTooLong };

        await s.StartAndWaitAsync();

        Assert.Empty(_settings.RemindedFor);
        Assert.Equal(1, _notifier.Removed);
    }

    private sealed class Notifier : IReminderNotifier
    {
        public List<BackupNotice> Shown { get; } = [];

        public int Removed { get; private set; }

        public void Show(BackupNotice notice) => Shown.Add(notice);

        public void Remove() => Removed++;
    }
}
