using Android.App;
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

        // The web view ends above an open keyboard (see KeyboardRoom).
        KeyboardRoom.Attach(this);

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

    protected override void OnDestroy()
    {
        _stopEdges?.Invoke();
        _stopEdges = null;
        _backCallback?.Detach();
        _backCallback = null;
        base.OnDestroy();
    }
}
