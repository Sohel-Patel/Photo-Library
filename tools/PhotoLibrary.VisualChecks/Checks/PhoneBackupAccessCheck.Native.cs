using System.Globalization;
using System.Text.RegularExpressions;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Part A without the app's page (task 3.8b). The Android 10 emulator image has a WebView 74, which cannot run the Blazor page (a real Android 10
/// phone updates its WebView from Google Play). The photo list code does not need the page, so on such a phone the same test commands are sent with
/// <c>adb shell am broadcast</c> to the Debug receiver, and the answer is read from the log (tag PLMEDIA). The permissions are given with
/// <c>pm grant</c> (Android 10 has one storage permission, READ_EXTERNAL_STORAGE); the screens and dialogs (A1 to A3) are NOT checked there.
/// </summary>
public sealed partial class PhoneBackupAccessCheck
{
    /// <summary>The WebView of this phone is too old for the app's page: the commands go by broadcast.</summary>
    private bool _native;

    private int _commandId;

    private const string ReceiverComponent = "com.suhel.photos/com.suhel.photos.DebugMediaReceiver";
    private const string StoragePermission = "android.permission.READ_EXTERNAL_STORAGE";

    // The page needs a WebView of this major version or newer (Blazor's script uses syntax from Chrome 80; the Oppo has 139, the Android 16 emulator 133).
    private const int OldestWebViewForThePage = 90;

    [GeneratedRegex(@"WebView package \(name, version\): \([^,]+, (?<major>\d+)\.")]
    private static partial Regex WebViewVersionPattern();

    /// <summary>The major version of the phone's current WebView, or null when it cannot be read.</summary>
    internal static int? WebViewMajorFrom(string dumpsysWebViewUpdate) =>
        WebViewVersionPattern().Match(dumpsysWebViewUpdate) is { Success: true } m ? int.Parse(m.Groups["major"].Value, CultureInfo.InvariantCulture) : null;

    internal static bool PageCanRunWith(int? webViewMajor) => webViewMajor is null || webViewMajor >= OldestWebViewForThePage;

    private async Task<bool> DetectOldWebViewAsync()
    {
        var major = WebViewMajorFrom(await _adb.RunAsync(["shell", "dumpsys", "webviewupdate"], _token));
        var old = !PageCanRunWith(major);
        _run.Note($"The phone's WebView is version {major?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}: {(old ? "too old for the app's page, so Part A runs WITHOUT the page (commands by broadcast; screens A1 to A3 are not checked on this phone)" : "the page works")}");
        return old;
    }

    private async Task PartANativeAsync()
    {
        var run = _run;
        run.Note("---- Part A without the page: the photo list on this Android version ----");
        await _adb.RunAsync(["shell", "am", "start", "-n", $"{PhoneApp.PackageId}/.MainActivity"], _token);
        await Task.Delay(4000, _token);

        // Android 10 has one storage permission (the photo location is a second one); the shell gives them, no dialog is driven here.
        await _adb.RunAsync(["shell", "pm", "grant", PhoneApp.PackageId, StoragePermission], _token);
        await _adb.RunAsync(["shell", "pm", "grant", PhoneApp.PackageId, MediaLocationPermission], _token);
        var granted = await _adb.RunAsync(["shell", "dumpsys", "package", PhoneApp.PackageId], _token);
        run.Check(granted.Contains("READ_EXTERNAL_STORAGE: granted=true", StringComparison.Ordinal) && granted.Contains("ACCESS_MEDIA_LOCATION: granted=true", StringComparison.Ordinal),
            "A4. The two permissions of Android 10 (storage, photo location) are given");

        await StepA4MediaAsync();
        await StepA5LocationTakenAwayAsync();
    }

    /// <summary>The same as the page's command box: sends the command by broadcast and reads the answer line from the log.</summary>
    private async Task<MediaAnswer> NativeCommandAsync(string command, TimeSpan? timeout)
    {
        var id = ++_commandId;
        var stop = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        var attempt = 0;
        while (true)
        {
            attempt++;
            await _adb.RunAsync(["shell", $"am broadcast -n {ReceiverComponent} --es command '{command}' --ei id {id.ToString(CultureInfo.InvariantCulture)}"], _token);

            // The answer line: "... PLMEDIA: #<id> <answer>".
            var marker = $"#{id.ToString(CultureInfo.InvariantCulture)} ";
            var text = (string?)null;
            while (DateTime.UtcNow < stop && text is null)
            {
                await Task.Delay(400, _token);
                var log = await _adb.RunAsync(["logcat", "-d", "-s", "PLMEDIA:I"], _token);
                foreach (var line in log.Split('\n'))
                {
                    var at = line.IndexOf("PLMEDIA", StringComparison.Ordinal);
                    var from = at < 0 ? -1 : line.IndexOf(marker, at, StringComparison.Ordinal);
                    if (from >= 0)
                    {
                        text = line[(from + marker.Length)..].Trim();
                    }
                }
            }

            if (text is null)
            {
                throw new VisualCheckException($"The command \"{command}\" did not answer in time (no PLMEDIA line #{id} in the log).");
            }

            if (text.Contains("the app is not ready", StringComparison.Ordinal) && attempt < 6)
            {
                await Task.Delay(1500, _token); // the app process was only just started: ask again
                stop = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
                continue;
            }

            _run.Note($"> {command}  =>  {text}");
            return MediaAnswer.Parse(text);
        }
    }
}
