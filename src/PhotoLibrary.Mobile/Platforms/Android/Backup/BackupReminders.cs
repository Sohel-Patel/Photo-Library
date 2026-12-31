using Android.App;
using Android.Content;
using AndroidX.Core.App;
using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// The reminder about an automatic backup that does not work (task 5.3d). Its own channel, so the person can switch it off alone in Android's
/// settings; normal importance (it makes a sound once). A tap opens the Backup tab.
/// </summary>
public sealed class BackupReminders : IReminderNotifier
{
    public const string ChannelId = "backup-reminders";
    public const int NotificationId = 3803; // 3801 and 3802 are the backup's own (BackupNotificationFlow)

    private readonly BackupNotifications _notifications = new();

    public void Show(BackupNotice notice)
    {
        try
        {
            var channel = new NotificationChannel(ChannelId, ReminderTexts.ChannelName, NotificationImportance.Default)
            {
                Description = ReminderTexts.ChannelDescription,
            };
            (Android.App.Application.Context.GetSystemService(Context.NotificationService) as NotificationManager)?.CreateNotificationChannel(channel);
            _notifications.Show(NotificationId, _notifications.BuildReminder(notice, ChannelId));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"reminder not shown: {exception.Message}");
        }
    }

    public void Remove() => _notifications.Cancel(NotificationId);
}
