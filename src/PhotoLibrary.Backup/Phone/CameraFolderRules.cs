using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Backup.Phone;

/// <summary>
/// Which folders are the phone's camera folder (task 5.2, the rule the owner approved; plan section 2a). The folder is MediaStore's
/// RELATIVE_PATH, so it is the same rule on every volume (the SD card too). Camera folders, and every folder inside them, letters
/// compared without case:
/// <list type="bullet">
/// <item><c>DCIM/Camera/</c></item>
/// <item><c>DCIM/</c> + three digits + <c>ANDRO/</c> (Sony Xperia: <c>100ANDRO</c>, <c>101ANDRO</c>, ...)</item>
/// <item><c>DCIM/</c> + three digits + <c>MEDIA/</c> (old HTC phones: <c>100MEDIA</c>)</item>
/// </list>
/// Nothing else counts. The app that made the file is not looked at: Android often does not say it.
/// </summary>
public static class CameraFolderRules
{
    /// <summary>True when the folder is a camera folder, or inside one. A missing folder is not one.</summary>
    public static bool IsCameraFolder(string? relativePath)
    {
        var parts = (relativePath ?? "").Split('/');
        return parts.Length >= 2
            && parts[0].Equals("DCIM", StringComparison.OrdinalIgnoreCase)
            && (parts[1].Equals("Camera", StringComparison.OrdinalIgnoreCase) || IsNumberedCameraFolder(parts[1]));
    }

    /// <summary>True when the choice takes this item.</summary>
    public static bool IsInChoice(BackupChoice choice, PhoneItem item) =>
        choice == BackupChoice.Everything || IsCameraFolder(item.Folder);

    /// <summary>"100ANDRO" or "100MEDIA": exactly three digits (0 to 9) and one of the two words.</summary>
    private static bool IsNumberedCameraFolder(string name) =>
        name.Length == 8
        && name.AsSpan(0, 3).IndexOfAnyExceptInRange('0', '9') < 0
        && (name.EndsWith("ANDRO", StringComparison.OrdinalIgnoreCase) || name.EndsWith("MEDIA", StringComparison.OrdinalIgnoreCase));
}
