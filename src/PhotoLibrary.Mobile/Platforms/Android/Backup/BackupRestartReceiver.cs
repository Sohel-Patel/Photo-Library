using Android.App;
using Android.Content;
using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// The phone was restarted, or the app was updated: the automatic backup's jobs are planned again (task 5.3c). Android keeps only the hourly one over a
/// restart. Nothing is planned when the person has not switched it on.
/// </summary>
[BroadcastReceiver(Name = "com.suhel.photos.BackupRestartReceiver", Enabled = true, Exported = false)]
[IntentFilter([Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced])]
public sealed class BackupRestartReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (intent?.Action is Intent.ActionBootCompleted or Intent.ActionMyPackageReplaced)
        {
            IPlatformApplication.Current?.Services.GetService<AutoBackupSwitch>()?.Apply();
        }
    }
}
