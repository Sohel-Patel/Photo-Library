using Android.App;
using Android.Content.PM;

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
}
