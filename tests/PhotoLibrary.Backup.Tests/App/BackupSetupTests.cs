using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 3.8b: what the "Set up backup" screen says and which buttons it offers (plain C#).</summary>
public sealed class BackupSetupTests
{
    private static SetupRow Row(BackupSetup setup, string key) => setup.Rows.Single(r => r.Key == key);

    [Fact]
    public void ThePermissionCard_HasOneClearSentence_NotTheSameThingTwice()
    {
        Assert.Equal("Backup needs permission to read your photos and videos.", BackupTexts.SetUpCardText);
        Assert.NotEqual(BackupSetup.NotReadyHeadline, BackupTexts.SetUpCardText);
        Assert.DoesNotContain("needs your permission", BackupTexts.SetUpCardText);
    }

    [Fact]
    public void EverythingAllowed_IsReady_AndHasNoButton()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.All, PhotoLocation: true, Notifications: true));

        Assert.True(setup.Ready);
        Assert.Equal(BackupSetup.ReadyHeadline, setup.Headline);
        Assert.All(setup.Rows, row =>
        {
            Assert.True(row.Ok);
            Assert.Equal(SetupAction.None, row.Action);
            Assert.Null(row.Explain);
        });
    }

    [Fact]
    public void NothingAllowed_IsNotReady_AndEachRowOffersItsOwnQuestion()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.None, PhotoLocation: false, Notifications: false));

        Assert.False(setup.Ready);
        Assert.Equal(SetupAction.AskPhotos, Row(setup, "photos").Action);
        Assert.Equal(BackupSetup.AllowPhotosButton, Row(setup, "photos").ButtonText);
        Assert.Equal(SetupAction.AskLocation, Row(setup, "location").Action);
        Assert.Equal(SetupAction.AskNotifications, Row(setup, "notifications").Action);
    }

    [Fact]
    public void OnlySomePhotos_SaysSo_AndOffersAllowAll()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.SelectedOnly, PhotoLocation: true, Notifications: true));
        var photos = Row(setup, "photos");

        Assert.False(setup.Ready);
        Assert.Equal(BackupSetup.OnlySomeAllowed, photos.State);
        Assert.Equal(BackupTexts.OnlySomePhotos, photos.Explain);
        Assert.Equal(BackupSetup.AllowAllButton, photos.ButtonText);
        Assert.Equal(SetupAction.AskPhotos, photos.Action);
    }

    [Fact]
    public void LocationRefused_IsNotReady_AndTheReasonIsGiven()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.All, PhotoLocation: false, Notifications: true));

        Assert.False(setup.Ready);
        Assert.Equal(BackupTexts.LocationNotAllowed, Row(setup, "location").Explain);
        Assert.True(Row(setup, "location").Required);
    }

    [Fact]
    public void NotificationsOff_BackupIsStillReady_AndTheNoteSaysWhatYouMiss()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.All, PhotoLocation: true, Notifications: false));
        var notifications = Row(setup, "notifications");

        Assert.True(setup.Ready); // owner answer 6: the backup runs without notifications
        Assert.False(notifications.Required);
        Assert.Equal(BackupTexts.NotificationsOff, notifications.Explain);
        Assert.Equal(SetupAction.AskNotifications, notifications.Action);
    }

    [Fact]
    public void WhenAndroidNoLongerAsks_TheButtonOpensSettings_AndTheTextSaysWhy()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.None, PhotoLocation: false, Notifications: false, CanAskPhotos: false, CanAskLocation: false, CanAskNotifications: false));

        foreach (var row in setup.Rows)
        {
            Assert.Equal(SetupAction.OpenSettings, row.Action);
            Assert.Equal(BackupSetup.OpenSettingsButton, row.ButtonText);
            Assert.Contains(BackupSetup.AndroidNoLongerAsks, row.Explain);
        }
    }

    [Fact]
    public void OneRowCanBeSilentWhileTheOthersStillAsk()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.All, PhotoLocation: false, Notifications: true, CanAskLocation: false));

        Assert.Equal(SetupAction.OpenSettings, Row(setup, "location").Action);
        Assert.Equal(SetupAction.None, Row(setup, "photos").Action);
    }

    [Fact]
    public void TheScreenAgrees_WithTheRuleThatDecidesWhetherBackupMayStart()
    {
        foreach (var photos in Enum.GetValues<PhotoAccess>())
        {
            foreach (var location in new[] { false, true })
            {
                var permissions = new PermissionSnapshot(photos, location, Notifications: false);

                Assert.Equal(permissions.AllowsBackup, BackupSetup.From(permissions).Ready);
            }
        }
    }

    [Theory]
    [InlineData(PhotoAccess.None, false)]
    [InlineData(PhotoAccess.None, true)]
    [InlineData(PhotoAccess.All, false)] // only the photo location is missing
    public void APermissionIsMissing_TheChoiceIsNotShown(PhotoAccess photos, bool location)
    {
        var permissions = new PermissionSnapshot(photos, location, Notifications: true);

        Assert.False(BackupSetup.OffersChoice(permissions, hasRunBefore: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlySomePhotosAllowed_TheChoiceIsNotShown(bool location)
    {
        var permissions = new PermissionSnapshot(PhotoAccess.SelectedOnly, location, Notifications: true);

        Assert.False(BackupSetup.OffersChoice(permissions, hasRunBefore: false));
    }

    [Fact]
    public void EverythingAllowed_BeforeTheFirstBackup_TheChoiceIsShown()
    {
        var permissions = new PermissionSnapshot(PhotoAccess.All, PhotoLocation: true, Notifications: true);

        Assert.True(BackupSetup.OffersChoice(permissions, hasRunBefore: false));
    }

    [Fact]
    public void NotificationsOff_DoesNotHideTheChoice()
    {
        var permissions = new PermissionSnapshot(PhotoAccess.All, PhotoLocation: true, Notifications: false);

        Assert.True(BackupSetup.OffersChoice(permissions, hasRunBefore: false));
    }

    [Fact]
    public void ABackupHasRunBefore_TheChoiceIsNotShown()
    {
        var permissions = new PermissionSnapshot(PhotoAccess.All, PhotoLocation: true, Notifications: true);

        Assert.False(BackupSetup.OffersChoice(permissions, hasRunBefore: true));
    }

    [Fact]
    public void OnNewAndroid_LocationHasNoButton_UntilAllPhotosAreAllowed()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.None, PhotoLocation: false, Notifications: true, LocationNeedsPhotosFirst: true));

        var location = Row(setup, "location");
        Assert.Equal(SetupAction.None, location.Action);
        Assert.Null(location.ButtonText);
        Assert.Equal(BackupSetup.AllowPhotosFirst, location.Explain);
    }

    [Fact]
    public void OnNewAndroid_LocationHasNoButton_WhenOnlySomePhotosAreAllowed()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.SelectedOnly, PhotoLocation: false, Notifications: true, LocationNeedsPhotosFirst: true));

        Assert.Equal(SetupAction.None, Row(setup, "location").Action);
        Assert.Null(Row(setup, "location").ButtonText);
    }

    [Fact]
    public void OnNewAndroid_LocationOffersItsQuestion_OnceAllPhotosAreAllowed()
    {
        var setup = BackupSetup.From(new PermissionSnapshot(PhotoAccess.All, PhotoLocation: false, Notifications: true, LocationNeedsPhotosFirst: true));

        Assert.Equal(SetupAction.AskLocation, Row(setup, "location").Action);
        Assert.Equal(BackupSetup.AllowLocationButton, Row(setup, "location").ButtonText);
    }
}
