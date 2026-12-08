using Android.App;
using Android.Content.PM;
using Android.OS;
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

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // Our part of the Back button (see AppBackCallback). MAUI keeps its own part: the page's history and leaving the app.
        var controller = IPlatformApplication.Current?.Services.GetService<BackController>();
        if (controller is not null)
        {
            // MoveTaskToBack(true): Back on a root screen puts the app in the background instead of closing it (like Google Photos).
            _backCallback = new AppBackCallback(OnBackPressedDispatcher, controller, () => MoveTaskToBack(true));
        }
    }

    protected override void OnDestroy()
    {
        _backCallback?.Detach();
        _backCallback = null;
        base.OnDestroy();
    }
}
