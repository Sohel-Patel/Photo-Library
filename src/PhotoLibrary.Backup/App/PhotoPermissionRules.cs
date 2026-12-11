namespace PhotoLibrary.Backup.App;

/// <summary>
/// The Android permission rules of the backup (task 3.8b), as plain C# so they are tested on the PC: which permissions to ask for on which
/// Android version, how the answers add up to "all / only some / none", and when Android no longer shows its question.
/// The Android project only reads the real answers and hands them over.
/// <list type="table">
/// <item><term>Android 10 to 12 (API 29 to 32)</term><description>READ_EXTERNAL_STORAGE; the photo location is ACCESS_MEDIA_LOCATION</description></item>
/// <item><term>Android 13 (API 33)</term><description>READ_MEDIA_IMAGES + READ_MEDIA_VIDEO; notifications need POST_NOTIFICATIONS</description></item>
/// <item><term>Android 14 and newer</term><description>the same, plus READ_MEDIA_VISUAL_USER_SELECTED so the app can tell "all" from "only the photos the person picked"</description></item>
/// </list>
/// </summary>
public static class PhotoPermissionRules
{
    public const string ReadExternalStorage = "android.permission.READ_EXTERNAL_STORAGE";
    public const string ReadMediaImages = "android.permission.READ_MEDIA_IMAGES";
    public const string ReadMediaVideo = "android.permission.READ_MEDIA_VIDEO";
    public const string ReadMediaVisualUserSelected = "android.permission.READ_MEDIA_VISUAL_USER_SELECTED";
    public const string AccessMediaLocation = "android.permission.ACCESS_MEDIA_LOCATION";
    public const string PostNotifications = "android.permission.POST_NOTIFICATIONS";

    /// <summary>Android 13 (API 33): the photo permissions are split into images and videos, and notifications need a question.</summary>
    public const int FirstApiWithMediaPermissions = 33;

    /// <summary>Android 14 (API 34): "Select photos and videos" exists.</summary>
    public const int FirstApiWithSelectedPhotos = 34;

    /// <summary>The permissions to ask for when the app has no access to photos and videos yet.</summary>
    public static IReadOnlyList<string> PhotosToAsk(int apiLevel) => apiLevel switch
    {
        >= FirstApiWithSelectedPhotos => [ReadMediaImages, ReadMediaVideo, ReadMediaVisualUserSelected],
        >= FirstApiWithMediaPermissions => [ReadMediaImages, ReadMediaVideo],
        _ => [ReadExternalStorage],
    };

    /// <summary>The permission that lets the app read the place inside a photo.</summary>
    public static IReadOnlyList<string> LocationToAsk() => [AccessMediaLocation];

    /// <summary>First Android version where the photo location is asked only after ALL photos are allowed (seen on Android 16: asking earlier, also with "only some", shows no question at all).</summary>
    public const int FirstApiWithLocationAfterPhotos = 34;

    public static bool LocationNeedsPhotosFirst(int apiLevel) => apiLevel >= FirstApiWithLocationAfterPhotos;

    /// <summary>The notification permission; none to ask for before Android 13 (notifications are on unless the person turned them off).</summary>
    public static IReadOnlyList<string> NotificationsToAsk(int apiLevel) =>
        apiLevel >= FirstApiWithMediaPermissions ? [PostNotifications] : [];

    /// <summary>
    /// How much of the photo library the app may read, from the answers Android gives (<paramref name="granted"/> says whether one
    /// permission is granted). On Android 14 "only some" is: nothing of images / videos, but READ_MEDIA_VISUAL_USER_SELECTED.
    /// Only one of images and videos on Android 13 is not enough for a backup of both, so it counts as "none".
    /// </summary>
    public static PhotoAccess PhotosFrom(int apiLevel, Func<string, bool> granted)
    {
        ArgumentNullException.ThrowIfNull(granted);

        if (apiLevel < FirstApiWithMediaPermissions)
        {
            return granted(ReadExternalStorage) ? PhotoAccess.All : PhotoAccess.None;
        }

        if (granted(ReadMediaImages) && granted(ReadMediaVideo))
        {
            return PhotoAccess.All;
        }

        return apiLevel >= FirstApiWithSelectedPhotos && granted(ReadMediaVisualUserSelected) ? PhotoAccess.SelectedOnly : PhotoAccess.None;
    }

    /// <summary>
    /// Whether Android will still show its question. Android does not say "never ask again" out loud: after a refusal it says
    /// "show the reason first" (<paramref name="shouldShowRationale"/>) once, and after the second refusal it stays silent and every
    /// request is answered with "no" at once. So: never asked, or the system still wants a reason shown, means we can ask;
    /// asked before and no reason wanted means the question is gone and only the Settings app can help.
    /// </summary>
    public static bool CanAsk(bool askedBefore, bool shouldShowRationale) => !askedBefore || shouldShowRationale;

    /// <summary>
    /// A request that ended with NOTHING changed and no reason to show (the system did not even show its dialog): it will not ask again.
    /// </summary>
    public static bool RequestWasIgnored(PermissionSnapshot before, PermissionSnapshot after, bool shouldShowRationale) =>
        !shouldShowRationale && before.Photos == after.Photos && before.PhotoLocation == after.PhotoLocation && before.Notifications == after.Notifications;
}
