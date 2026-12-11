using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using PhotoLibrary.Backup.App;
using AndroidUri = Android.Net.Uri;

namespace PhotoLibrary.Mobile.PhoneAccess;

/// <summary>
/// The Android side of the backup permissions (task 3.8b): reads what is allowed now, asks Android's questions, and opens the app's page in
/// the Settings app when Android no longer asks. The rules (which permissions on which Android version, how the answers add up, when
/// Android stays silent) are plain C# in <see cref="PhotoPermissionRules"/> and <see cref="BackupSetup"/>, tested on the PC.
/// The state is read again every time it is needed (the person can change it in the Settings app at any time); the screen asks for
/// it again when the app comes back to the front (<see cref="Refresh"/>).
/// </summary>
public sealed class AndroidBackupPermissions : IBackupPermissions
{
    private const int RequestCode = 0x3801;
    private const string IgnoredKeyPrefix = "backup.permission-ignored.";

    private readonly Context _context = Android.App.Application.Context;
    private TaskCompletionSource? _pending;

    /// <summary>A permission changed, or the app came back to the screen: draw the "Set up backup" screen again.</summary>
    public event Action? Changed;

    private static int Api => (int)Build.VERSION.SdkInt;

    public PermissionSnapshot Read()
    {
        var photos = PhotoPermissionRules.PhotosFrom(Api, IsGranted);
        var location = IsGranted(PhotoPermissionRules.AccessMediaLocation);
        var notifications = NotificationManagerCompat.From(_context)!.AreNotificationsEnabled();

        // A group that is fine is not "ignored" any more (it can be taken away again later and then Android asks again).
        ForgetIgnoredIfFine("photos", photos == PhotoAccess.All);
        ForgetIgnoredIfFine("location", location);
        ForgetIgnoredIfFine("notifications", notifications);

        return new PermissionSnapshot(
            photos,
            location,
            notifications,
            CanAskPhotos: !IsIgnored("photos", photos.ToString()),
            CanAskLocation: !IsIgnored("location", location.ToString()),
            CanAskNotifications: Api >= PhotoPermissionRules.FirstApiWithMediaPermissions && !IsIgnored("notifications", notifications.ToString()),
            LocationNeedsPhotosFirst: PhotoPermissionRules.LocationNeedsPhotosFirst(Api));
    }

    /// <summary>The app came back to the screen, or a permission was changed somewhere else: tell the screen.</summary>
    public void Refresh() => Changed?.Invoke();

    /// <summary>
    /// Shows Android's question for one group and waits for the answer. When Android does not show its question (it was refused twice) the
    /// answer comes back at once with nothing changed: that is noted, and the screen then offers "Open settings" instead.
    /// </summary>
    public async Task<PermissionSnapshot> RequestAsync(SetupAction action)
    {
        var before = Read();
        var (group, names) = action switch
        {
            SetupAction.AskPhotos => ("photos", PhotoPermissionRules.PhotosToAsk(Api)),
            SetupAction.AskLocation => ("location", PhotoPermissionRules.LocationToAsk()),
            SetupAction.AskNotifications => ("notifications", PhotoPermissionRules.NotificationsToAsk(Api)),
            _ => ("", []),
        };

        var activity = Platform.CurrentActivity;
        if (names.Count == 0 || activity is null)
        {
            if (group.Length > 0)
            {
                MarkIgnored(group, before);
            }

            Refresh();
            return Read();
        }

        _pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ActivityCompat.RequestPermissions(activity, [.. names], RequestCode);
        await _pending.Task;
        _pending = null;

        var after = Read();
        var rationale = names.Any(name => ActivityCompat.ShouldShowRequestPermissionRationale(activity, name));
        if (PhotoPermissionRules.RequestWasIgnored(before, after, rationale))
        {
            MarkIgnored(group, after);
        }

        Refresh();
        return Read();
    }

    /// <summary>Called by the activity when Android's question was answered (or went away).</summary>
    public void OnRequestResult(int requestCode)
    {
        if (requestCode == RequestCode)
        {
            _pending?.TrySetResult();
        }
    }

    /// <summary>Opens this app's page in the Settings app (the only way to allow something Android no longer asks for).</summary>
    public void OpenAppSettings()
    {
        var intent = new Intent(Settings.ActionApplicationDetailsSettings, AndroidUri.FromParts("package", _context.PackageName, null));
        intent.AddFlags(ActivityFlags.NewTask);
        _context.StartActivity(intent);
    }

    private bool IsGranted(string permission) =>
        ContextCompat.CheckSelfPermission(_context, permission) == Permission.Granted;

    // The marker says: "the question was asked when the group was in this state, and nothing changed". It is only true while the state is still that one.
    private static string KeyOf(string group) => IgnoredKeyPrefix + group;

    private static bool IsIgnored(string group, string state) => Preferences.Default.Get(KeyOf(group), "") == state;

    private static void ForgetIgnoredIfFine(string group, bool fine)
    {
        if (fine && Preferences.Default.ContainsKey(KeyOf(group)))
        {
            Preferences.Default.Remove(KeyOf(group));
        }
    }

    private static void MarkIgnored(string group, PermissionSnapshot state)
    {
        var text = group switch
        {
            "photos" => state.Photos.ToString(),
            "location" => state.PhotoLocation.ToString(),
            "notifications" => state.Notifications.ToString(),
            _ => "",
        };
        if (text.Length > 0)
        {
            Preferences.Default.Set(KeyOf(group), text);
        }
    }
}
