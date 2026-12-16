using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Engine;
using PhotoLibrary.Core.Tests;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>
/// Gate 3.9c (owner's decision): a run that left items "Not accepted" must not say only "Backup complete". The engine's sentence, the Backup tab's
/// headline and the notification say "Backup finished · 1 item could not be backed up".
/// </summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class HonestEndTests
{
    private static readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 11, 16, 0, 0, TimeSpan.Zero));
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-GB");
    private static readonly DateTimeOffset At1420 = new(2026, 12, 11, 14, 20, 0, TimeSpan.Zero);
    private static readonly PermissionSnapshot AllAllowed = new(PhotoAccess.All, PhotoLocation: true, Notifications: true);

    private static BackupScreen ScreenAfterCompleteRun(int notAccepted)
    {
        var run = new BackupRunInfo(1, "server", "admin", At1420.AddMinutes(-5), At1420, nameof(BackupRunKind.Complete), "Backup complete.", 0, 0, 0);
        var summary = new BackupSummary(10, 0, notAccepted, 0, 0, 0, 0, run);
        return BackupScreen.From(new BackupStatus(BackupPhase.Idle, null, null, summary, null), null, AllAllowed, null, Time, Culture);
    }

    // ----- The engine -----

    [Fact]
    public async Task RunThatLeftAnItemNotAccepted_SaysBackupFinished_WithTheCount_NotOnlyBackupComplete()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("DCIM/a.jpg", seed: 1);
        h.AddNotAPhoto("DCIM/fake.jpg"); // the server refuses it three times

        var result = await h.RunAsync();

        Assert.Equal(BackupRunKind.Complete, result.Kind); // nothing is left to send
        Assert.Equal("Backup finished · 1 item could not be backed up.", result.Message);
        Assert.Equal(1, result.ItemsNotAccepted);
        Assert.DoesNotContain("Backup complete", result.Message);
    }

    [Fact]
    public async Task TwoItemsNotAccepted_AreCountedInTheSentence()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddNotAPhoto("DCIM/fake-1.jpg");
        h.AddNotAPhoto("DCIM/fake-2.jpg");

        var result = await h.RunAsync();

        Assert.Equal("Backup finished · 2 items could not be backed up.", result.Message);
        Assert.Equal(2, result.ItemsNotAccepted);
    }

    [Fact]
    public async Task RunThatSentEverything_StillSaysBackupComplete()
    {
        await using var h = await EngineHarness.StartAsync();
        h.AddPhoto("DCIM/a.jpg", seed: 1);

        var result = await h.RunAsync();

        Assert.Equal("Backup complete.", result.Message);
        Assert.Equal(0, result.ItemsNotAccepted);
    }

    // ----- The Backup tab -----

    [Fact]
    public void Tab_AfterARunWithAnItemNotAccepted_SaysBackupFinished_AndTheTimeUnderIt()
    {
        var screen = ScreenAfterCompleteRun(notAccepted: 1);

        Assert.Equal("Backup finished · 1 item could not be backed up", screen.Headline);
        Assert.Equal(BackupTexts.LastBackup(At1420, Time, Culture), screen.Detail);
        Assert.DoesNotContain("Backup complete", screen.Headline);
    }

    [Fact]
    public void Tab_WithTwoItemsNotAccepted_SaysItems()
    {
        Assert.Equal("Backup finished · 2 items could not be backed up", ScreenAfterCompleteRun(notAccepted: 2).Headline);
    }

    [Fact]
    public void Tab_WithNothingNotAccepted_StillSaysBackupComplete()
    {
        Assert.StartsWith("Backup complete · last backup", ScreenAfterCompleteRun(notAccepted: 0).Headline);
    }

    // ----- The notification -----

    [Fact]
    public void Notification_AfterARunWithAnItemNotAccepted_SaysBackupFinished_AndWhereToLook()
    {
        var notice = BackupNotice.ForEnd(new BackupRunResult(BackupRunKind.Complete, "Backup finished · 1 item could not be backed up.", ItemsNotAccepted: 1));

        Assert.Equal("Backup finished", notice.Title);
        Assert.Equal("1 item could not be backed up. See \"Not accepted\" on the Backup tab.", notice.Text);
        Assert.Equal("Backup finished", notice.Public.Title); // the lock screen: no counts
        Assert.DoesNotContain("1 item", notice.Public.Title);
    }

    [Fact]
    public void Notification_AfterARunThatSentEverything_StillSaysBackupComplete()
    {
        var notice = BackupNotice.ForEnd(new BackupRunResult(BackupRunKind.Complete, "Backup complete."));

        Assert.Equal("Backup complete", notice.Title);
        Assert.Equal("Backup complete", notice.Public.Title);
    }
}
