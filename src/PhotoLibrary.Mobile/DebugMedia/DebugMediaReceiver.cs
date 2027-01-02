#if DEBUG
using Android.App;
using Android.Content;
using Android.Util;

namespace PhotoLibrary.Mobile.DebugMedia;

// DEBUG BUILDS ONLY (task 3.8b), like the rest of this folder (one #if DEBUG around the whole file).
//
// Why it exists: the Android 10 test phone (the emulator image) has a WebView 74 that cannot run the app's page (Blazor needs a newer one; a real
// Android 10 phone updates its WebView from Google Play). The media code itself does not need the page, so check 3.8 can send the same test
// commands with "adb shell am broadcast" and read the answer from the log (tag PLMEDIA): one line "#<id> <answer>".

/// <summary>Runs one Debug media command that came by <c>adb shell am broadcast</c> and writes the answer to the log.</summary>
[BroadcastReceiver(Name = "com.suhel.photos.DebugMediaReceiver", Enabled = true, Exported = true, Permission = "android.permission.DUMP")] // only adb (the shell) holds this: no other app can send a command
public sealed class DebugMediaReceiver : BroadcastReceiver
{
    public const string LogTag = "PLMEDIA";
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
                var host = IPlatformApplication.Current?.Services.GetService<DebugMediaHost>();
                if (host is null)
                {
                    Log.Info(LogTag, $"#{id} FAILED: the app is not ready");
                    return;
                }

                await host.RunCommandAsync(command);

                // "folders" answers one line per folder, and the log cuts a long line short: every line is written on its own.
                string[] lines = command == "folders" ? host.CommandResult.Split('\n') : [host.CommandResult.ReplaceLineEndings(" ")];
                foreach (var line in lines)
                {
                    Log.Info(LogTag, $"#{id} {line}");
                }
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
