using System.Globalization;

using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Backup.Tests.Engine;
using PhotoLibrary.UI.Connect;

using Setup = PhotoLibrary.Backup.Tests.App.BackupControllerTests.Setup;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 5.2d: the starting choice of a phone, the question before a change, the check after it, and the words on the screen.</summary>
[Collection(MemoryMeasuredCollection.Name)]
public sealed class BackupChoiceTests
{
    private const string Camera = "DCIM/Camera/";
    private const string WhatsApp = "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/";

    private static BackupScreen Screen(Setup s) => BackupScreen.From(
        s.Controller.Status, s.Controller.WhyNotStart(), s.Permissions.Read(), null, s.H.Kit.Time, CultureInfo.InvariantCulture, s.Controller.Choice);

    /// <summary>One camera photo and two WhatsApp photos, all backed up with "Everything".</summary>
    private static async Task<Setup> BackedUpEverythingAsync()
    {
        var s = await Setup.StartAsync();
        s.H.AddPhoto(Camera + "a.jpg", seed: 1);
        s.H.AddPhoto(WhatsApp + "w1.jpg", seed: 2);
        s.H.AddPhoto(WhatsApp + "w2.jpg", seed: 3);
        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);
        return s;
    }

    // ---------------------------------------------------------------- new or updated

    [Fact]
    public void NewInstall_GetsTheDefaultChoice()
    {
        var settings = new FakeSettings();

        BackupChoiceRules.DecideOnce(settings, firstInstallMs: 1_000, lastUpdateMs: 1_000, hasSavedData: false);

        Assert.Equal(BackupChoice.CameraOnly, settings.Choice);
        Assert.False(settings.ShowNewChoiceNote);
    }

    [Theory]
    [InlineData(true)]  // it has connected (or backed up) before
    [InlineData(false)] // installed and updated, but never used
    public void UpdatedApp_KeepsBackingUpEverything(bool hasSavedData)
    {
        var settings = new FakeSettings();

        BackupChoiceRules.DecideOnce(settings, firstInstallMs: 1_000, lastUpdateMs: 9_000, hasSavedData);

        Assert.Equal(BackupChoice.Everything, settings.Choice);
        Assert.True(settings.ShowNewChoiceNote);
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(1_000L, null, false)]
    [InlineData(null, 1_000L, false)]
    [InlineData(0L, 0L, false)]
    [InlineData(1_000L, 1_000L, true)] // Android says "never updated", but the app has saved data already: that does not fit
    public void WhenTheAppCannotTell_ItUsesEverything(long? first, long? last, bool hasSavedData)
    {
        var settings = new FakeSettings();

        BackupChoiceRules.DecideOnce(settings, first, last, hasSavedData);

        Assert.Equal(InstallKind.Unknown, BackupChoiceRules.KindOf(first, last, hasSavedData));
        Assert.Equal(BackupChoice.Everything, settings.Choice);
    }

    [Fact]
    public void TheStartingChoice_IsDecidedOnlyOnce()
    {
        var settings = new FakeSettings();
        BackupChoiceRules.DecideOnce(settings, 1_000, 1_000, hasSavedData: false); // a new install

        BackupChoiceRules.DecideOnce(settings, 1_000, 9_000, hasSavedData: true); // the next update of the app

        Assert.Equal(BackupChoice.CameraOnly, settings.Choice);
        Assert.False(settings.ShowNewChoiceNote);
    }

    [Fact]
    public async Task Choice_IsKeptAfterLogOutAndOtherServer()
    {
        await using var s = await BackedUpEverythingAsync();
        await s.Controller.ChangeChoiceAsync(BackupChoice.CameraOnly, default);

        s.Account.Current = null;
        s.Account.Current = new BackupTarget("another-server", "someone");
        await s.H.Kit.Store.BindTargetAsync(s.Account.Current, default);
        await s.Controller.RefreshFromPhoneAsync(default);

        Assert.Equal(BackupChoice.CameraOnly, s.Controller.Choice);
        Assert.Equal(2, s.Controller.Status.Summary!.OutsideChoiceCount);
    }

    // ---------------------------------------------------------------- the question

    [Fact]
    public async Task Question_SaysBackedUpItemsStayOnTheServer()
    {
        await using var s = await BackedUpEverythingAsync();

        var question = (await s.Controller.AskChoiceAsync(BackupChoice.CameraOnly, default))!;

        Assert.Equal("Back up camera only?", question.Title);
        Assert.Equal(
            "Nothing is deleted from your server or your phone. From now on, only your phone's camera folder is backed up. " +
            "2 items that are already backed up stay on your server.",
            question.Message);
        Assert.Equal("Camera only", question.ConfirmText);
    }

    [Theory]
    [InlineData(1, "It is sent when you tap Backup now.")]
    [InlineData(2, "They are sent when you tap Backup now.")]
    public void Question_UsesTheRightWordForOneOrMoreItems(int added, string expected) =>
        Assert.Contains(expected, BackupTexts.EverythingQuestion(added, 1024, wifiOnly: true));

    [Fact]
    public async Task Question_SaysHowManyItemsAndHowMuchIsAdded()
    {
        await using var s = await Setup.StartAsync();
        s.Settings.Choice = BackupChoice.CameraOnly;
        s.H.AddPhoto(Camera + "a.jpg", seed: 1);
        s.H.AddPhoto(WhatsApp + "w1.jpg", seed: 2, size: 1024 * 1024);
        s.H.AddPhoto(WhatsApp + "w2.jpg", seed: 3, size: 1024 * 1024);
        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);
        s.H.AddPhoto("Download/new.jpg", seed: 4, size: 1024 * 1024); // not seen by any run yet

        var question = (await s.Controller.AskChoiceAsync(BackupChoice.Everything, default))!;

        Assert.Equal("Back up everything?", question.Title);
        Assert.Equal(
            "Nothing is deleted from your server or your phone. This adds 3 items (3 MB) to the backup. They are sent when you tap Backup now.",
            question.Message);
    }

    [Fact]
    public async Task Question_CountsNothingThatTheServerHasAlready()
    {
        await using var s = await BackedUpEverythingAsync();
        await s.Controller.ChangeChoiceAsync(BackupChoice.CameraOnly, default);
        s.H.AddPhoto("Download/copy.jpg", seed: 4);

        var question = (await s.Controller.AskChoiceAsync(BackupChoice.Everything, default))!;

        Assert.StartsWith("Nothing is deleted from your server or your phone. This adds 1 item (", question.Message); // the two WhatsApp photos are on the server
    }

    [Fact]
    public void Question_WarnsAboutMobileData_WhenWifiOnlyIsOff()
    {
        Assert.Contains("This may use mobile data.", BackupTexts.EverythingQuestion(5, 5_000_000, wifiOnly: false));
        Assert.DoesNotContain("mobile data", BackupTexts.EverythingQuestion(5, 5_000_000, wifiOnly: true));
        Assert.DoesNotContain("mobile data", BackupTexts.EverythingQuestion(0, 0, wifiOnly: false));
        Assert.StartsWith("Nothing is deleted from your server or your phone. There is nothing more to send now.", BackupTexts.EverythingQuestion(0, 0, wifiOnly: false));
    }

    [Fact]
    public async Task Cancel_ChangesNothing()
    {
        await using var s = await BackedUpEverythingAsync();
        s.H.AddPhoto("Download/new.jpg", seed: 4); // a scan would put it into the list
        var before = await s.H.Kit.Store.ListAsync(null, includeGone: true, default);

        Assert.NotNull(await s.Controller.AskChoiceAsync(BackupChoice.CameraOnly, default));
        // ... and the person answers Cancel: nothing more is called.

        Assert.Equal(BackupChoice.Everything, s.Controller.Choice);
        Assert.Equal(before, await s.H.Kit.Store.ListAsync(null, includeGone: true, default));
    }

    [Fact]
    public void BackClosesTheQuestion()
    {
        Assert.Equal(BackAction.CancelQuestion, BackButtonRules.Decide(new BackSituation("backup", QuestionOpen: true, ConnectOpenedFrom: null)));
    }

    // ---------------------------------------------------------------- after the change

    [Fact]
    public async Task AfterAChange_ThePhoneIsCheckedAtOnce_AndNoOldNumberOrCompleteIsShownMeanwhile()
    {
        await using var s = await BackedUpEverythingAsync();
        Assert.StartsWith("Backup complete", Screen(s).Headline);
        var seen = new List<BackupScreen>();
        s.Controller.Changed += () => seen.Add(Screen(s));

        await s.Controller.ChangeChoiceAsync(BackupChoice.CameraOnly, default);

        Assert.Equal("Checking your photos…", seen[0].Headline);
        Assert.Empty(seen[0].Counts);
        Assert.False(seen[0].CanStart);
        Assert.True(seen[0].Choice!.Locked);
        Assert.All(seen.Where(screen => screen.Counts.Count > 0), screen => Assert.False(screen.Choice!.Locked));
        var after = Screen(s);
        Assert.StartsWith("Backup complete", after.Headline); // every camera photo IS on the server
        Assert.False(await s.H.Kit.Store.NeedsScanForAsync(BackupChoice.CameraOnly, default));
        Assert.Equal(BackupPhase.Idle, s.Controller.Status.Phase);
        Assert.Equal(1, s.Host.Starts); // no backup was started by the change
    }

    [Fact]
    public async Task AfterAChangeToEverything_TheOldBackupCompleteIsNotShown()
    {
        await using var s = await Setup.StartAsync();
        s.Settings.Choice = BackupChoice.CameraOnly;
        s.H.AddPhoto(Camera + "a.jpg", seed: 1);
        s.H.AddPhoto(WhatsApp + "w1.jpg", seed: 2);
        Assert.Equal(BackupRunKind.Complete, (await s.StartAndWaitAsync()).Kind);

        await s.Controller.ChangeChoiceAsync(BackupChoice.Everything, default);

        var screen = Screen(s);
        Assert.Equal("1 item not backed up yet", screen.Headline);
        Assert.Null(screen.Detail);
    }

    [Fact]
    public async Task AChangeThatWasNotChecked_IsCheckedBeforeAnyNumberIsShown()
    {
        await using var s = await BackedUpEverythingAsync();
        s.Settings.Choice = BackupChoice.CameraOnly; // as after an app that was closed during the check

        var summary = await s.Controller.RefreshAsync(default);

        Assert.Equal(2, summary!.OutsideChoiceCount);
    }

    [Fact]
    public async Task WithoutThePhotoAccess_NothingIsScanned_AndNoOldNumberIsShown()
    {
        await using var s = await BackedUpEverythingAsync();
        s.Permissions.Now = s.Permissions.Now with { Photos = PhotoAccess.SelectedOnly };

        await s.Controller.ChangeChoiceAsync(BackupChoice.CameraOnly, default);

        Assert.Equal(ChoiceCheck.NeedsAccess, s.Controller.Status.Check);
        Assert.Null(s.Controller.Status.Summary);
        Assert.All(await s.H.Kit.Store.ListAsync(null, includeGone: true, default), item => Assert.False(item.IsGone || item.IsOutsideChoice));
        Assert.Null(Screen(s).Choice); // the card is not offered; "Set up backup" is
    }

    [Fact]
    public async Task Choice_CannotChangeWhileABackupRuns()
    {
        await using var s = await Setup.StartAsync();
        s.H.AddPhoto(Camera + "a.jpg", seed: 1, size: 200_000);
        s.H.Folder.SlowReads(Camera + "a.jpg", TimeSpan.FromMilliseconds(300));
        Assert.Null(s.Controller.Start());
        await EngineHarness.WaitForAsync(() => s.Controller.Status.Phase == BackupPhase.Running, "the run to start");

        var answer = await s.Controller.ChangeChoiceAsync(BackupChoice.CameraOnly, default);

        Assert.False(answer.Ok);
        Assert.Equal("You cannot change this while a backup is running. Tap Stop first.", answer.Message);
        Assert.Equal(BackupChoice.Everything, s.Controller.Choice);
        Assert.Null(await s.Controller.AskChoiceAsync(BackupChoice.CameraOnly, default));
        var card = Screen(s).Choice!;
        Assert.True(card.Locked);
        Assert.Equal(answer.Message, card.LockedNote);

        s.Controller.Stop();
        await s.Host.Run!;
        Assert.False(Screen(s).Choice!.Locked);
    }

    // ---------------------------------------------------------------- the words on the screen

    [Fact]
    public void NotBackedUpLine_ShowsTheThreeBiggestAlbums()
    {
        var line = BackupTexts.NotBackedUpLine(
            [new("WhatsApp Images", 1203), new("Screenshots", 88), new("Download", 12), new("Telegram", 2), new("", 1), new("Pictures", 1), new("Movies", 1)]);

        Assert.Equal("Not backed up: WhatsApp Images 1,203 · Screenshots 88 · Download 12 · 4 more", line);
        Assert.Equal("Not backed up: Other 1", BackupTexts.NotBackedUpLine([new("", 1)]));
        Assert.Null(BackupTexts.NotBackedUpLine([]));
    }

    [Fact]
    public async Task Texts_HaveNoFileNames()
    {
        await using var s = await BackedUpEverythingAsync();
        s.H.AddPhoto("Download/secret-name.jpg", seed: 4);
        var question = (await s.Controller.AskChoiceAsync(BackupChoice.CameraOnly, default))!;
        await s.Controller.ChangeChoiceAsync(BackupChoice.CameraOnly, default);
        var screen = Screen(s);

        foreach (var text in new[] { question.Message, screen.Headline, screen.Detail, screen.Choice!.NotBackedUpLine })
        {
            Assert.DoesNotContain(".jpg", text ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret-name", text ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task NoCameraPhotosButOtherPhotos_ShowsAWarning_AndNotBackupComplete()
    {
        await using var s = await Setup.StartAsync();
        s.Settings.Choice = BackupChoice.CameraOnly;
        s.H.AddPhoto(WhatsApp + "w.jpg", seed: 1);

        await s.Controller.RefreshFromPhoneAsync(default); // before any backup
        Assert.Equal("No camera photos found", Screen(s).Headline);

        var result = await s.StartAndWaitAsync();

        var screen = Screen(s);
        Assert.True(screen.NoCameraPhotos);
        Assert.Equal("No camera photos found", screen.Headline);
        Assert.Contains("choose \"Everything\"", screen.Detail);
        Assert.DoesNotContain("complete", screen.Headline + screen.Detail + result.Message, StringComparison.OrdinalIgnoreCase);
        var notice = BackupNotice.ForEnd(result);
        Assert.DoesNotContain("complete", notice.Title + notice.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("choose \"Everything\"", notice.Text);

        // Choosing "Everything" takes the warning (and the old run's words) away.
        await s.Controller.ChangeChoiceAsync(BackupChoice.Everything, default);
        Assert.Equal("1 item not backed up yet", Screen(s).Headline);
        Assert.Null(Screen(s).Detail);
    }

    [Fact]
    public async Task NoPhotosAtAll_ShowsNoWarning()
    {
        await using var s = await Setup.StartAsync();
        s.Settings.Choice = BackupChoice.CameraOnly;

        await s.Controller.RefreshFromPhoneAsync(default);

        Assert.False(Screen(s).NoCameraPhotos);
        Assert.Equal(BackupTexts.NoBackupYet, Screen(s).Headline);
    }
}
