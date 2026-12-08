using Android.Util;
using AndroidX.Activity;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile;

/// <summary>
/// The Back button rules that are ours (task 3.3c): a question is open (Cancel), Trash and Settings (go to Photos), Connect opened
/// from Settings (back to Settings), and (task 3.3d) a root screen with nothing open (Photos, Login, the first Connect screen): the
/// app moves to the background instead of closing, like Google Photos. The rules are <see cref="BackButtonRules"/>, the facts are
/// kept by <see cref="BackController"/>.
/// The only thing that stays with MAUI is the viewer: MAUI's own callback (BlazorWebViewBackCallback) goes one step back in the page's
/// history (that closes the viewer, which adds <c>#viewer</c> to the address).
/// <para>
/// Android asks the registered callbacks from the newest one down and uses the first that is ENABLED. So this callback is enabled
/// only while Back is ours (then MAUI's, which is enabled whenever the page has history, is not asked), and it is registered again
/// every time it gets switched on: that puts it above MAUI's, whenever MAUI registered its own.
/// </para>
/// </summary>
internal sealed class AppBackCallback : OnBackPressedCallback
{
    private const string LogTag = "PhotoLibrary";

    private readonly OnBackPressedDispatcher _dispatcher;
    private readonly BackController _controller;
    private readonly Action _moveToBackground;
    private bool _registered;

    /// <param name="moveToBackground">Moves the app's task to the background (the activity's <c>MoveTaskToBack(true)</c>).</param>
    public AppBackCallback(OnBackPressedDispatcher dispatcher, BackController controller, Action moveToBackground) : base(false)
    {
        _dispatcher = dispatcher;
        _controller = controller;
        _moveToBackground = moveToBackground;
        _controller.Changed += OnChanged;
        OnChanged();
    }

    /// <summary>The activity is going away: stop listening (the controller lives as long as the app).</summary>
    public void Detach()
    {
        _controller.Changed -= OnChanged;
        Remove();
    }

    public override void HandleOnBackPressed()
    {
#if DEBUG
        Log.Info(LogTag, $"Back pressed: ours = {_controller.Current}");
#endif
        if (_controller.Current == BackAction.LeaveToSystem)
        {
            // Not ours after all (the situation changed a moment ago): the system does its normal thing. Switched off for the
            // moment so the dispatcher does not ask this callback again.
            Enabled = false;
            _dispatcher.OnBackPressed();
            OnChanged();
            return;
        }

        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            if (await _controller.HandleBackAsync() == BackAction.MoveToBackground)
            {
                // The task is moved, not finished: the page, the scroll place and the login are all still there when the app comes back.
                MainThread.BeginInvokeOnMainThread(_moveToBackground);
            }
        }
        catch (Exception exception)
        {
            // A Back press that cannot be handled must never crash the app.
            Log.Warn(LogTag, $"Back button failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    // The situation changed (any thread): switch on or off on the main thread.
    private void OnChanged() => MainThread.BeginInvokeOnMainThread(() =>
    {
        var ours = _controller.Current != BackAction.LeaveToSystem;
        if (ours && !Enabled)
        {
            // Newest registration = asked first.
            if (_registered)
            {
                Remove();
            }

            _dispatcher.AddCallback(this);
            _registered = true;
        }

        Enabled = ours;
#if DEBUG
        Log.Info(LogTag, $"Back callback: ours = {ours}, now {_controller.Current}");
#endif
    });
}
