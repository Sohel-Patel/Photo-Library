using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>Task 3.8b: which Android permissions backup asks for on which Android version, and how the answers add up (plain C#, no phone).</summary>
public sealed class PhotoPermissionRulesTests
{
    private static Func<string, bool> Granted(params string[] names) => name => names.Contains(name);

    [Theory]
    [InlineData(29)]
    [InlineData(32)]
    public void Android10To12_AsksForTheOldStoragePermission(int api)
    {
        Assert.Equal([PhotoPermissionRules.ReadExternalStorage], PhotoPermissionRules.PhotosToAsk(api));
    }

    [Fact]
    public void Android13_AsksForImagesAndVideos()
    {
        Assert.Equal([PhotoPermissionRules.ReadMediaImages, PhotoPermissionRules.ReadMediaVideo], PhotoPermissionRules.PhotosToAsk(33));
    }

    [Theory]
    [InlineData(34)]
    [InlineData(36)]
    public void Android14AndNewer_AlsoAsksForTheSelectedPhotosPermission_SoAllCanBeToldFromSome(int api)
    {
        Assert.Equal(
            [PhotoPermissionRules.ReadMediaImages, PhotoPermissionRules.ReadMediaVideo, PhotoPermissionRules.ReadMediaVisualUserSelected],
            PhotoPermissionRules.PhotosToAsk(api));
    }

    [Fact]
    public void PhotoLocation_IsAlwaysTheMediaLocationPermission()
    {
        Assert.Equal([PhotoPermissionRules.AccessMediaLocation], PhotoPermissionRules.LocationToAsk());
    }

    [Theory]
    [InlineData(29, 0)]
    [InlineData(32, 0)]
    [InlineData(33, 1)]
    [InlineData(36, 1)]
    public void Notifications_NeedAQuestionOnlyFromAndroid13(int api, int count)
    {
        Assert.Equal(count, PhotoPermissionRules.NotificationsToAsk(api).Count);
    }

    [Fact]
    public void Android12_StoragePermissionMeansAllPhotos()
    {
        Assert.Equal(PhotoAccess.All, PhotoPermissionRules.PhotosFrom(31, Granted(PhotoPermissionRules.ReadExternalStorage)));
        Assert.Equal(PhotoAccess.None, PhotoPermissionRules.PhotosFrom(31, Granted()));
    }

    [Fact]
    public void Android13_NeedsBothImagesAndVideos()
    {
        Assert.Equal(PhotoAccess.All, PhotoPermissionRules.PhotosFrom(33, Granted(PhotoPermissionRules.ReadMediaImages, PhotoPermissionRules.ReadMediaVideo)));
        Assert.Equal(PhotoAccess.None, PhotoPermissionRules.PhotosFrom(33, Granted(PhotoPermissionRules.ReadMediaImages)));
    }

    [Fact]
    public void Android13_TheSelectedPhotosPermissionDoesNotExistThere()
    {
        // The permission only means something from Android 14: on 13 it must not turn "none" into "only some".
        Assert.Equal(PhotoAccess.None, PhotoPermissionRules.PhotosFrom(33, Granted(PhotoPermissionRules.ReadMediaVisualUserSelected)));
    }

    [Fact]
    public void Android14_OnlyTheSelectedPermission_MeansOnlySomePhotos()
    {
        Assert.Equal(PhotoAccess.SelectedOnly, PhotoPermissionRules.PhotosFrom(34, Granted(PhotoPermissionRules.ReadMediaVisualUserSelected)));
    }

    [Fact]
    public void Android14_ImagesAndVideosAllowed_MeansAllPhotos_EvenWithTheSelectedPermission()
    {
        Assert.Equal(
            PhotoAccess.All,
            PhotoPermissionRules.PhotosFrom(34, Granted(PhotoPermissionRules.ReadMediaImages, PhotoPermissionRules.ReadMediaVideo, PhotoPermissionRules.ReadMediaVisualUserSelected)));
    }

    [Fact]
    public void Android14_NothingAllowed_MeansNone()
    {
        Assert.Equal(PhotoAccess.None, PhotoPermissionRules.PhotosFrom(36, Granted()));
    }

    [Theory]
    [InlineData(false, false, true)] // never asked: Android will show its question
    [InlineData(true, true, true)] // refused once: Android wants a reason shown, and then asks again
    [InlineData(true, false, false)] // refused twice: Android stays silent, only the Settings app helps
    [InlineData(false, true, true)]
    public void AndroidStillAsks_UntilItHasBeenRefusedTwice(bool askedBefore, bool shouldShowRationale, bool canAsk)
    {
        Assert.Equal(canAsk, PhotoPermissionRules.CanAsk(askedBefore, shouldShowRationale));
    }

    [Fact]
    public void ARequestThatChangedNothing_AndWantsNoReason_WasIgnoredByAndroid()
    {
        var before = new PermissionSnapshot(PhotoAccess.None, false, false);

        Assert.True(PhotoPermissionRules.RequestWasIgnored(before, before, shouldShowRationale: false));
        Assert.False(PhotoPermissionRules.RequestWasIgnored(before, before, shouldShowRationale: true)); // refused once: it will ask again
        Assert.False(PhotoPermissionRules.RequestWasIgnored(before, before with { Photos = PhotoAccess.All }, shouldShowRationale: false));
    }

    [Theory]
    [InlineData(29, false)]
    [InlineData(33, false)]
    [InlineData(34, true)]
    [InlineData(36, true)]
    public void LocationNeedsThePhotosFirst_OnlyOnAndroid14AndNewer(int api, bool expected) =>
        Assert.Equal(expected, PhotoPermissionRules.LocationNeedsPhotosFirst(api));
}
