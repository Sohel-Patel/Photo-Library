using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PhotoLibrary.Mobile.Tests;

/// <summary>
/// Task 3.8b: the Android side of backup access (the manifest, the permission code, the photo list code, the "Set up backup" page).
/// They read the project files as text: the real behaviour is checked on a real phone by check 3.8 part A.
/// </summary>
public sealed class BackupAccessTests
{
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

    private static IReadOnlyList<XElement> Permissions() =>
        XDocument.Parse(MobileProjectFiles.Read("Platforms", "Android", "AndroidManifest.xml"))
            .Descendants("uses-permission").ToList();

    private static XElement Permission(string name) =>
        Permissions().Single(p => (string?)p.Attribute(Android + "name") == $"android.permission.{name}");

    [Theory]
    [InlineData("READ_MEDIA_IMAGES")]
    [InlineData("READ_MEDIA_VIDEO")]
    [InlineData("READ_MEDIA_VISUAL_USER_SELECTED")]
    [InlineData("ACCESS_MEDIA_LOCATION")]
    [InlineData("POST_NOTIFICATIONS")]
    public void TheManifest_DeclaresThePermissionsBackupNeeds(string name)
    {
        Assert.NotNull(Permission(name));
    }

    [Fact]
    public void TheOldStoragePermission_IsDeclaredOnlyUpToAndroid12L()
    {
        // From Android 13 it does nothing; declaring it there would only confuse the permission screen.
        Assert.Equal("32", (string?)Permission("READ_EXTERNAL_STORAGE").Attribute(Android + "maxSdkVersion"));
    }

    [Fact]
    public void TheManifest_AsksForNoMoreThanBackupNeeds()
    {
        // No "all files" permission, no write permission, no camera: the app only reads photos and videos (and the old privacy rule: the app writes nothing there).
        var names = Permissions().Select(p => (string?)p.Attribute(Android + "name")).ToList();

        Assert.DoesNotContain("android.permission.MANAGE_EXTERNAL_STORAGE", names);
        Assert.DoesNotContain("android.permission.WRITE_EXTERNAL_STORAGE", names);
        Assert.DoesNotContain("android.permission.CAMERA", names);
        Assert.DoesNotContain("android.permission.ACCESS_FINE_LOCATION", names);
    }

    [Fact]
    public void ThePhotoList_ListsPendingItemsOnPurpose_AndReadsOriginalsOnly()
    {
        var code = MobileProjectFiles.Read("Platforms", "Android", "Media", "MediaStorePhoneMedia.cs");

        Assert.Contains("QueryArgMatchPending", code); // Android 11+: pending items are included...
        Assert.Contains("SetIncludePending", code); // ...and on Android 10 too
        Assert.Contains("SetRequireOriginal", code); // every read asks for the original (without it the place is cut out)
        Assert.Contains("GetExternalVolumeNames", code); // every volume, the SD card too
        Assert.Contains("DetachFd", code); // a descriptor that can seek: an upload resumes from its offset
        Assert.Contains("ReadsOriginals => permissions.Read().PhotoLocation", code); // true only with the photo location permission
    }

    [Fact]
    public void ThePhotoList_NeverReadsAFileThroughAPath()
    {
        // Reading by path would bypass MediaStore's permission and redaction rules.
        var code = MobileProjectFiles.Read("Platforms", "Android", "Media", "MediaStorePhoneMedia.cs");

        Assert.DoesNotContain("Environment.GetExternalStoragePublicDirectory", code);
        Assert.DoesNotContain("new FileStream(path", code);
        Assert.DoesNotContain("File.Open", code);
    }

    [Fact]
    public void ThePermissionCode_UsesTheSharedRules_AndTheActivityForwardsTheAnswer()
    {
        var permissions = MobileProjectFiles.Read("Platforms", "Android", "PhoneAccess", "AndroidBackupPermissions.cs");
        var activity = MobileProjectFiles.Read("Platforms", "Android", "MainActivity.cs");

        Assert.Contains("PhotoPermissionRules.PhotosFrom", permissions);
        Assert.Contains("PhotoPermissionRules.PhotosToAsk", permissions);
        Assert.Contains("OnRequestPermissionsResult", activity);
        Assert.Contains("OnRequestResult", activity);
    }

    [Fact]
    public void TheApp_ReadsThePermissionsAgain_WhenItComesBackToTheScreen()
    {
        var app = MobileProjectFiles.Read("App.xaml.cs");

        Assert.Contains("_permissions.Refresh()", app);
        Assert.Contains("window.Resumed", app);
    }

    [Fact]
    public void ThePhotoListAndThePermissions_AreRegisteredForTheEngine()
    {
        var program = MobileProjectFiles.Read("MauiProgram.cs");

        Assert.Contains("AddSingleton<AndroidBackupPermissions>", program);
        Assert.Contains("AddSingleton<IBackupPermissions>", program);
        Assert.Contains("new MediaStorePhoneMedia(", program);
    }

    [Fact]
    public void TheSetUpBackupPage_DrawsTheRulesOfBackupSetup_AndIsReachedFromSettings()
    {
        var page = MobileProjectFiles.Read("Components", "Pages", "BackupSetupPage.razor");
        var settings = MobileProjectFiles.Read("Components", "Pages", "Settings.razor");

        Assert.Contains("@page \"/backup-setup\"", page);
        Assert.Contains("BackupSetup.From(", page);
        Assert.Contains("Permissions.Changed", page); // reads the state again when the app comes back
        Assert.Contains("data-testid=\"setup-backup-link\"", settings);
        Assert.Contains("NavigateTo(\"backup-setup\", replace: true)", settings);
        Assert.Contains("replace: true", Regex.Match(settings, "private void OpenBackupSetup.*").Value); // like every page: no history entry is left behind
    }

    [Fact]
    public void TheSetUpBackupPage_HasNoRedAndNoErrorBox()
    {
        // A missing permission is a thing to do, not an error: no error words and no error box.
        var page = MobileProjectFiles.Read("Components", "Pages", "BackupSetupPage.razor");

        Assert.DoesNotContain("error-box", page);
        Assert.DoesNotContain("alert", page);
    }

    [Fact]
    public void TheBackupTab_IsNotThereYet()
    {
        // The bottom bar gets its fourth tab in task 3.8d, not before.
        Assert.DoesNotContain("tab-backup", MobileProjectFiles.Read("Components", "Layout", "BottomBar.razor"));
    }
}
