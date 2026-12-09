using Android.App;
using Android.Views;
using AndroidX.Core.View;

namespace PhotoLibrary.Mobile;

/// <summary>
/// Room for the on-screen keyboard (task 3.Rd, rule R6). On Android 15 and newer the window is edge to edge by force, so Android no longer makes the
/// window smaller when the keyboard opens, and MAUI's frame (<c>SafeAreaEdges="Container"</c>) only keeps the page out of the bars: the keyboard
/// covered the field you type in and its Connect / Log in button.
/// <para>
/// This listener sits on the activity's content view, ABOVE MAUI's frame. It gives that view a bottom padding as high as the keyboard, so the
/// web view ends where the keyboard starts and the page can scroll its field and button into sight. The navigation bar's height is taken off
/// (MAUI's frame already keeps the page out of it), so the room is never counted twice. The insets are passed on unchanged.
/// </para>
/// </summary>
internal sealed class KeyboardRoom : Java.Lang.Object, IOnApplyWindowInsetsListener
{
    /// <summary>Puts the listener on the activity's content view.</summary>
    public static void Attach(Activity activity)
    {
        if (activity.FindViewById(Android.Resource.Id.Content) is { } content)
        {
            ViewCompat.SetOnApplyWindowInsetsListener(content, new KeyboardRoom());
        }
    }

    /// <summary>The bottom room for the keyboard: its height, minus the part the navigation bar already takes.</summary>
    internal static int RoomFor(int keyboardBottom, int barsBottom) => Math.Max(0, keyboardBottom - barsBottom);

    public WindowInsetsCompat? OnApplyWindowInsets(Android.Views.View? v, WindowInsetsCompat? insets)
    {
        if (v is null || insets is null)
        {
            return insets;
        }

        var keyboard = insets.GetInsets(WindowInsetsCompat.Type.Ime());
        var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars());
        var room = RoomFor(keyboard?.Bottom ?? 0, bars?.Bottom ?? 0);
        if (v.PaddingBottom != room)
        {
            v.SetPadding(v.PaddingLeft, v.PaddingTop, v.PaddingRight, room);
        }

        return insets;
    }
}
