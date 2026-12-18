using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using PhotoLibrary.Mobile.PhoneAccess;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile;

// Name: a fixed Android class name. Without it, .NET makes up a name (crc64...MainActivity) that can change,
// and "adb shell am start -n com.suhel.photos/.MainActivity" (used by the phone check) would break.
[Activity(
    Name = "com.suhel.photos.MainActivity",
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    private AppBackCallback? _backCallback;
    private Action? _stopEdges;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // The page of an earlier activity may still listen (the process lives on after a swipe from the recent apps).
        // It is dead: it must not take this tap. The new page subscribes later, when it starts.
        IPlatformApplication.Current?.Services.GetService<PhotoLibrary.Mobile.PhoneBackup.NotificationOpen>()?.ForgetListeners();

        // Started by a tap on the backup notification (the app was not running).
        OpenFromNotification(Intent);

        // The web view ends above an open keyboard (see KeyboardRoom).
        // The same listener tells us about every new set of window insets: the bar icon style goes on again then (gate 3.9c).
        KeyboardRoom.Attach(this, ReapplyBarStyle);

        // Our part of the Back button (see AppBackCallback). MAUI keeps its own part: the page's history and leaving the app.
        var controller = IPlatformApplication.Current?.Services.GetService<BackController>();
        if (controller is not null)
        {
            // MoveTaskToBack(true): Back on a root screen puts the app in the background instead of closing it (like Google Photos).
            _backCallback = new AppBackCallback(OnBackPressedDispatcher, controller, () => MoveTaskToBack(true));

            // The colour of the screen edges: the page colour, black while the viewer is open (see ScreenEdges).
            _stopEdges = ScreenEdges.Follow(this, controller);
        }
    }

    // The app was running and the person tapped the backup notification: the same activity gets the new intent (SingleTop).
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        OpenFromNotification(intent);
    }

    private static void OpenFromNotification(Intent? intent)
    {
        if (intent?.GetStringExtra(PhotoLibrary.Mobile.PhoneBackup.MainActivityExtras.Open) != PhotoLibrary.UI.Connect.NotificationRules.OpenBackupValue)
        {
            return;
        }

        intent.RemoveExtra(PhotoLibrary.Mobile.PhoneBackup.MainActivityExtras.Open); // one tap, one opening (a recreated activity must not open it again)
        IPlatformApplication.Current?.Services.GetService<PhotoLibrary.Mobile.PhoneBackup.NotificationOpen>()?.Request();
    }

    // Android's permission question was answered: tell the backup permissions (task 3.8b), which wait for it.
    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, [GeneratedEnum] Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        IPlatformApplication.Current?.Services.GetService<AndroidBackupPermissions>()?.OnRequestResult(requestCode);
    }

    protected override void OnResume()
    {
        base.OnResume();
        var controller = IPlatformApplication.Current?.Services.GetService<BackController>();
        if (controller is not null)
        {
            ScreenEdges.Reapply(this, controller);
        }
    }

    // Android may reset the bar icon colours after a change of the navigation style (3 buttons / gestures) while the window is being
    // rebuilt; when the window has the focus the colours are put on once more (found by check 3.R, task 3.8e).
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus && IPlatformApplication.Current?.Services.GetService<BackController>() is { } controller)
        {
            ScreenEdges.Reapply(this, controller);
        }
    }

    // A change of the screen (size, density, turning the phone) without a restart of the activity: Android may draw the navigation
    // pill light again (found by check 3.R on the small tablet on its side, task 3.8e). Put the colours on now and once more a moment
    // later, after Android has rebuilt the bars.
    // Gate 3.9c: once was not enough (P9L, check 3.R). Now: at once, and again after 150, 400, 700, 1,200 and 2,000 ms; plus on every new set of
    // window insets (KeyboardRoom), every layout pass (ScreenEdges.Follow), focus gain and resume.
    private static readonly long[] ReapplyDelaysMs = [150, 400, 700, 1200, 2000];

    public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        ReapplyEdges();
        var handler = new Handler(Looper.MainLooper!);
        foreach (var delay in ReapplyDelaysMs)
        {
            handler.PostDelayed(ReapplyEdges, delay);
        }
    }

    private void ReapplyEdges()
    {
        if (!IsDestroyed && IPlatformApplication.Current?.Services.GetService<BackController>() is { } controller)
        {
            ScreenEdges.Reapply(this, controller);
        }
    }

    private void ReapplyBarStyle()
    {
        if (!IsDestroyed && IPlatformApplication.Current?.Services.GetService<BackController>() is { } controller)
        {
            ScreenEdges.ReapplyBarStyle(this, controller);
        }
    }

    protected override void OnDestroy()
    {
        IPlatformApplication.Current?.Services.GetService<PhotoLibrary.Mobile.PhoneBackup.NotificationOpen>()?.ForgetListeners();
        _stopEdges?.Invoke();
        _stopEdges = null;
        _backCallback?.Detach();
        _backCallback = null;
        base.OnDestroy();
    }
}
