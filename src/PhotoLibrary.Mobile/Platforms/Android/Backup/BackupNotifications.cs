using Android.App;
using Android.Content;
using AndroidX.Core.App;
using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// The backup notification (task 3.8c). All words come from <see cref="BackupNotice"/> (plain C#, tested). Channel "Backup" with low
/// importance (no sound); a bar; a Stop button while it runs; a tap opens the app; and a PUBLIC version for the lock screen that
/// shows one plain title (no file names, counts or sizes).
/// </summary>
public sealed class BackupNotifications
{
    public const string ChannelId = "backup";
    /// <summary>The progress notification of a running backup (the foreground service's own).</summary>
    public const int NotificationId = BackupNotificationFlow.RunningId;

    /// <summary>The answer after a run: its own id, so it is a new notification and never a dropped update (see <see cref="BackupNotificationFlow"/>).</summary>
    public const int EndedNotificationId = BackupNotificationFlow.EndedId;

    private readonly Context _context = Android.App.Application.Context;

    public void EnsureChannel()
    {
        var channel = new NotificationChannel(ChannelId, "Backup", NotificationImportance.Low)
        {
            Description = "Progress of the photo backup",
        };
        channel.SetShowBadge(false);
        (_context.GetSystemService(Context.NotificationService) as NotificationManager)?.CreateNotificationChannel(channel);
    }

    /// <summary>The notification of a running backup: a bar and a Stop button.</summary>
    public Notification BuildRunning(BackupNotice notice) => Build(notice, running: true);

    /// <summary>The notification after the run: no bar, no Stop, can be swiped away.</summary>
    public Notification BuildEnded(BackupNotice notice) => Build(notice, running: false);

    /// <summary>The reminder of task 5.3d (<see cref="BackupReminders"/>), in its own channel. A tap opens the Backup tab.</summary>
    public Notification BuildReminder(BackupNotice notice, string channel) =>
        NewBuilder(notice, running: false).SetChannelId(channel)!
            .SetPublicVersion(NewBuilder(notice.Public, running: false).SetChannelId(channel)!.Build()!)!
            .SetVisibility(NotificationCompat.VisibilityPrivate)!
            .SetCategory(NotificationCompat.CategoryReminder)!
            .Build()!;

    public void Show(int id, Notification notification)
    {
        try
        {
            (_context.GetSystemService(Context.NotificationService) as NotificationManager)?.Notify(id, notification);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"notification not shown: {exception.Message}");
        }
    }

    public void Cancel(int id)
    {
        try
        {
            (_context.GetSystemService(Context.NotificationService) as NotificationManager)?.Cancel(id);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"notification not removed: {exception.Message}");
        }
    }

    private Notification Build(BackupNotice notice, bool running)
    {
        var builder = NewBuilder(notice, running);

        // The lock screen shows this one instead: one plain title.
        var publicNotice = notice.Public;
        var publicVersion = NewBuilder(publicNotice, running).SetVisibility(NotificationCompat.VisibilityPublic)!.Build()!;
        builder.SetPublicVersion(publicVersion);
        builder.SetVisibility(NotificationCompat.VisibilityPrivate);

        if (running)
        {
            if (notice.Percent is { } percent)
            {
                builder.SetProgress(100, (int)Math.Round(percent), false);
            }
            else
            {
                builder.SetProgress(0, 0, true);
            }

            var stop = new Intent(_context, typeof(BackupForegroundService)).SetAction(BackupForegroundService.ActionStop);
            var stopIntent = PendingIntent.GetService(_context, 1, stop, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
            builder.AddAction(0, BackupTexts.NotificationStop, stopIntent);
        }

        return builder.Build()!;
    }

    private NotificationCompat.Builder NewBuilder(BackupNotice notice, bool running)
    {
        var open = _context.PackageManager?.GetLaunchIntentForPackage(_context.PackageName ?? "");
        // A tap opens the app on the Backup tab. SingleTop: an app that is already open gets OnNewIntent instead of a second screen.
        open?.PutExtra(MainActivityExtras.Open, PhotoLibrary.UI.Connect.NotificationRules.OpenBackupValue);
        open?.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
        var openIntent = open is null ? null : PendingIntent.GetActivity(_context, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        var builder = new NotificationCompat.Builder(_context, ChannelId)
            .SetSmallIcon(Resource.Drawable.ic_backup_notification)!
            .SetContentTitle(notice.Title)!
            .SetContentText(notice.Text)!
            .SetOnlyAlertOnce(true)!
            .SetOngoing(running)!
            .SetAutoCancel(!running)!
            .SetCategory(running ? NotificationCompat.CategoryProgress : NotificationCompat.CategoryStatus)!
            .SetForegroundServiceBehavior(NotificationCompat.ForegroundServiceImmediate)!;

        if (notice.Text.Length > 0)
        {
            builder.SetStyle(new NotificationCompat.BigTextStyle().BigText(notice.Text));
        }

        if (openIntent is not null)
        {
            builder.SetContentIntent(openIntent);
        }

        return builder;
    }
}

/// <summary>The name of the extra that the backup notification puts in the intent that opens the app.</summary>
public static class MainActivityExtras
{
    public const string Open = "com.suhel.photos.OPEN";
}
