#if DEBUG
using Android.App;
using Android.Content;
using Android.Util;

namespace PhotoLibrary.Mobile.DebugBackup;

// DEBUG BUILDS ONLY (task 3.8c): see DebugBackupHost.

/// <summary>Runs one Debug backup command that came by <c>adb shell am broadcast</c> and writes the answer to the log (tag PLBACKUP).</summary>
[BroadcastReceiver(Name = "com.suhel.photos.DebugBackupReceiver", Enabled = true, Exported = true, Permission = "android.permission.DUMP")] // only adb (the shell) holds this: no other app can send a command
public sealed class DebugBackupReceiver : BroadcastReceiver
{
    public const string LogTag = "PLBACKUP";
    public const string CommandExtra = "command";
    public const string IdExtra = "id";

    public override void OnReceive(Context? context, Intent? intent)
    {
        var command = intent?.GetStringExtra(CommandExtra) ?? "";
        var id = intent?.GetIntExtra(IdExtra, 0) ?? 0;
        var pending = GoAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                var host = IPlatformApplication.Current?.Services.GetService<DebugBackupHost>();
                if (host is null)
                {
                    Log.Info(LogTag, $"#{id} FAILED: the app is not ready");
                    return;
                }

                var answer = await host.RunCommandAsync(command);
                Log.Info(LogTag, $"#{id} {answer.ReplaceLineEndings(" ")}");
            }
            catch (Exception exception)
            {
                Log.Info(LogTag, $"#{id} FAILED: {exception.GetType().Name}: {exception.Message}");
            }
            finally
            {
                pending?.Finish();
            }
        });
    }
}
#endif
