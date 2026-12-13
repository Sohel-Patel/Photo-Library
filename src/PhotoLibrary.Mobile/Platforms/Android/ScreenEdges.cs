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

        // Dark icons on the light page, light icons on black.
        if (window.DecorView is { } decor)
        {
            var controller = WindowCompat.GetInsetsController(window, decor);
            if (controller is null)
            {
                return;
            }

            controller.AppearanceLightStatusBars = !viewerOpen;
            controller.AppearanceLightNavigationBars = !viewerOpen;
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
        // window was rebuilt, and nothing tells the app (found by check 3.R, task 3.8e). So after every layout pass the icon colours
        // are compared with what they must be, and put right when they are not. The comparison costs nothing; it sets only on a difference.
        var decor = activity.Window?.DecorView;
        void OnLayout(object? sender, EventArgs e)
        {
            if (!IconsAreRight(activity, shown))
            {
                Apply(activity, shown);
            }
        }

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

    /// <summary>Are the status bar and navigation bar icons the colour the screen needs (dark on the page, light on the black viewer)?</summary>
    private static bool IconsAreRight(Activity activity, bool viewerOpen)
    {
        if (activity.Window is not { DecorView: { } decor } window || WindowCompat.GetInsetsController(window, decor) is not { } controller)
        {
            return true;
        }

        return controller.AppearanceLightStatusBars == !viewerOpen && controller.AppearanceLightNavigationBars == !viewerOpen;
    }

    /// <summary>The colours are put on again when the app comes back (the system may have changed them while it was away).</summary>
    public static void Reapply(Activity activity, BackController controller) => Apply(activity, controller.ViewerIsOpen);
}
