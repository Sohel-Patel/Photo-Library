using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Phone;

namespace PhotoLibrary.Backup.Tests.Phone;

/// <summary>Task 5.2b: which folders are the phone's camera folder, and what each choice takes.</summary>
public sealed class CameraFolderRulesTests
{
    [Theory]
    [InlineData("DCIM/Camera/")]
    [InlineData("DCIM/Camera")]
    public void CameraFolder_IsACameraItem(string folder) => Assert.True(CameraFolderRules.IsCameraFolder(folder));

    [Theory]
    [InlineData("DCIM/Camera/Burst/")]
    [InlineData("DCIM/100ANDRO/Burst/")]
    [InlineData("DCIM/100MEDIA/Edited/2026/")]
    public void FolderInsideTheCameraFolder_IsACameraItem(string folder) => Assert.True(CameraFolderRules.IsCameraFolder(folder));

    [Fact]
    public void CameraFolderOnTheSdCard_IsACameraItem()
    {
        var item = Item("1A2B-3C4D", "DCIM/Camera/");

        Assert.True(CameraFolderRules.IsInChoice(BackupChoice.CameraOnly, item));
    }

    [Theory]
    [InlineData("DCIM/100ANDRO/")]
    [InlineData("DCIM/101ANDRO/")]
    [InlineData("DCIM/100MEDIA/")]
    public void CameraFolder_OfSonyAndOldHtc_IsACameraItem(string folder)
    {
        Assert.True(CameraFolderRules.IsInChoice(BackupChoice.CameraOnly, Item("external_primary", folder)));
        Assert.True(CameraFolderRules.IsInChoice(BackupChoice.CameraOnly, Item("1A2B-3C4D", folder))); // on the SD card
    }

    [Theory]
    [InlineData("dcim/camera/")]
    [InlineData("DCIM/CAMERA/")]
    [InlineData("Dcim/100andro/")]
    [InlineData("DCIM/100Media/")]
    public void LettersCase_DoesNotMatter(string folder) => Assert.True(CameraFolderRules.IsCameraFolder(folder));

    [Theory]
    [InlineData("DCIM/OLDANDRO/")]
    [InlineData("DCIM/1000ANDRO/")]
    [InlineData("DCIM/10ANDRO/")]
    [InlineData("DCIM/100ANDROID/")]
    [InlineData("DCIM/100APPLE/")]
    [InlineData("DCIM/١٠٠ANDRO/")] // digits of another script are not "three digits"
    [InlineData("Pictures/100ANDRO/")]
    [InlineData("DCIM/Facebook/")]
    [InlineData("DCIM/CameraOld/")]
    [InlineData("DCIM/")]
    [InlineData("Camera/")]
    [InlineData("Pictures/")]
    [InlineData("Movies/")]
    [InlineData("Pictures/DCIM/Camera/")]
    public void FoldersThatOnlyLookLikeACameraFolder_AreNotCameraItems(string folder) => Assert.False(CameraFolderRules.IsCameraFolder(folder));

    [Theory]
    [InlineData("DCIM/Screenshots/")]
    [InlineData("Pictures/Screenshots/")]
    public void Screenshots_InDcim_AreNotCameraItems(string folder) => Assert.False(CameraFolderRules.IsCameraFolder(folder));

    [Theory]
    [InlineData("DCIM/Screen recordings/")]
    [InlineData("DCIM/ScreenRecorder/")]
    [InlineData("Movies/")]
    public void ScreenRecordings_AreNotCameraItems(string folder) => Assert.False(CameraFolderRules.IsCameraFolder(folder));

    [Theory]
    [InlineData("Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/")]
    [InlineData("Android/media/com.whatsapp.w4b/WhatsApp Business/Media/WhatsApp Business Images/")]
    public void WhatsAppImages_AreNotCameraItems(string folder) => Assert.False(CameraFolderRules.IsCameraFolder(folder));

    [Fact]
    public void WhatsAppOnAndroid10_IsNotACameraItem() => Assert.False(CameraFolderRules.IsCameraFolder("WhatsApp/Media/WhatsApp Images/"));

    [Fact]
    public void Download_IsNotACameraItem() => Assert.False(CameraFolderRules.IsCameraFolder("Download/"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/")]
    public void NoFolder_IsNotACameraItem(string? folder) => Assert.False(CameraFolderRules.IsCameraFolder(folder));

    [Theory]
    [InlineData("DCIM/Camera/")]
    [InlineData("Download/")]
    [InlineData(null)]
    public void EverythingChoice_TakesEveryItem(string? folder) =>
        Assert.True(CameraFolderRules.IsInChoice(BackupChoice.Everything, Item("external_primary", folder)));

    [Fact]
    public void CameraOnlyChoice_LeavesOutADownload() =>
        Assert.False(CameraFolderRules.IsInChoice(BackupChoice.CameraOnly, Item("external_primary", "Download/")));

    private static PhoneItem Item(string volume, string? folder) =>
        MediaStoreRules.ToItem(volume, 1, "a.jpg", "image/jpeg", 1, 1, null, null, false, folder);
}
