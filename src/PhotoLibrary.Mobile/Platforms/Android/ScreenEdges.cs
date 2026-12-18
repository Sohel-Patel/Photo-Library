using Android.App;
using AndroidColor = Android.Graphics.Color;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using AndroidX.Core.View;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile;

/// <summary>
/// The colour of the screen edges (task 3.Rc-2). MAUI keeps the page inside the status bar, the camera and the navigation bar
/// (<c>SafeAreaEdges="Container"</c> in <c>MainPage.xaml</c>), so what you see in those strips, and in the band beside the page when
/// the phone lies on its side, is the WINDOW itself. This class colours it:
/// <list type="bullet">
/// <item>on the pages: the page colour (<see cref="PageColor"/>, the same as <c>--bg</c> in the style sheet), with dark icons;</item>
/// <item>while the photo viewer is open: black, with light icons, so the viewer looks like it fills the screen.</item>
/// </list>
/// On Android 15 and newer the bars are see-through by force, so the window colour shows. On older Android the bars have a colour of
/// their own (the theme's purple, white for the navigation bar), so we set that too. One call does all of it, the same way on every version.
/// </summary>
internal static class ScreenEdges
{
    /// <summary>Same as <c>--bg</c> in <c>PhotoLibrary.UI/wwwroot/css/photolibrary.css</c> (a test checks it).</summary>
    public const string PageColor = "#f4f5f7";

    public static void Apply(Activity activity, bool viewerOpen)
    {
        var window = activity.Window;
        if (window is null)
        {
            return;
        }

        var color = viewerOpen ? AndroidColor.Black : AndroidColor.ParseColor(PageColor);

        // The window behind everything: the strips and the side band.
        window.SetBackgroundDrawable(new ColorDrawable(color));

        // Below Android 15 the bars have their own colour. (From 15 on these two calls do nothing: the bars are see-through.)
#pragma warning disable CA1422 // Validate platform compatibility: deprecated from API 35, still the way for the older versions
        window.SetStatusBarColor(color);
        window.SetNavigationBarColor(color);
#pragma warning restore CA1422

        // The window also covers the camera cut-out on the short edges (and the camera side when the phone lies on its side); without this
        // Android paints that band black. MAUI still keeps the page itself out of it.
        if (Build.VERSION.SdkInt >= BuildVersionCodes.P && window.Attributes is { } attributes)
        {
            attributes.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
            window.Attributes = attributes;
        }

        // No grey strip that Android adds behind a see-through navigation bar.
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
        {
            window.NavigationBarContrastEnforced = false;
        }

        ApplyBarStyle(activity, viewerOpen);
    }

    /// <summary>
    /// Dark bar icons on the light page, light icons on black, set through Android's own system-bar style API
    /// (<c>WindowInsetsController.SetSystemBarsAppearance</c>, Android 11 and newer) AND through the compat controller (older Android).
    /// It sets the style every time it is called, without asking first whether it already looks right: on a small tablet that is turned,
    /// Android can reset the style while the compat getter still reports the old value, so a "compare, then set" never ran (gate 3.9c,
    /// check 3.R, P9L). Setting the same style again costs nothing; the framework ignores it when nothing changed.
    /// </summary>
    public static void ApplyBarStyle(Activity activity, bool viewerOpen)
    {
        var window = activity.Window;
        if (window is null)
        {
            return;
        }

        var light = !viewerOpen;

        if (OperatingSystem.IsAndroidVersionAtLeast(30) && window.InsetsController is { } platform)
        {
            var mask = (int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars);
            platform.SetSystemBarsAppearance(light ? mask : 0, mask);
        }

        if (window.DecorView is { } decor && WindowCompat.GetInsetsController(window, decor) is { } compat)
        {
            compat.AppearanceLightStatusBars = light;
            compat.AppearanceLightNavigationBars = light;
        }
    }

    /// <summary>Colours the edges now and again each time the viewer opens or closes. Returns the thing to call to stop.</summary>
    public static Action Follow(Activity activity, BackController controller)
    {
        var shown = controller.ViewerIsOpen;
        Apply(activity, shown);

        void OnChanged()
        {
            var open = controller.ViewerIsOpen;
            activity.RunOnUiThread(() =>
            {
                if (open != shown)
                {
                    shown = open;
                    Apply(activity, open);
                }
            });
        }

        // On a tablet that is turned, Android can draw the navigation pill (and the status icons) in its own colour again after the
        // window was rebuilt, and nothing tells the app (found by check 3.R, task 3.8e). So after every layout pass the style is set
        // again, through Android's own style API, without asking first (gate 3.9c: the old "compare, then set" read a stale value).
        var decor = activity.Window?.DecorView;
        void OnLayout(object? sender, EventArgs e) => ApplyBarStyle(activity, shown);

        decor?.ViewTreeObserver?.GlobalLayout += OnLayout;

        controller.Changed += OnChanged;
        return () =>
        {
            controller.Changed -= OnChanged;
            if (decor?.ViewTreeObserver is { IsAlive: true } observer)
            {
                observer.GlobalLayout -= OnLayout;
            }
        };
    }

    /// <summary>The colours are put on again when the app comes back (the system may have changed them while it was away).</summary>
    public static void Reapply(Activity activity, BackController controller) => Apply(activity, controller.ViewerIsOpen);

    /// <summary>Only the bar icon style, again (the light call for every window-insets change).</summary>
    public static void ReapplyBarStyle(Activity activity, BackController controller) => ApplyBarStyle(activity, controller.ViewerIsOpen);
}
