using PhotoLibrary.Mobile.Connect;
using PhotoLibrary.Mobile.PhoneAccess;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile;

public partial class App : Application
{
    private readonly ServerTrust _trust;
    private readonly AppFileRequests _files;
    private readonly ServerStatusWatch _status;
    private readonly AndroidBackupPermissions _permissions;
    private readonly ServerKeyKeeper _keys;
    private readonly ServerFinder _finder;
    private readonly EncryptionMove _move;
    private readonly AuthSession _session;

    // The watch is asked for here, before anything else asks the server a question: it must hear the answer of the app start,
    // so the chip is right from the first screen. The key keeper and the finder (task 4.9d) only listen to the watch and to ServerTrust, so they must
    // exist before the first question too; nobody else asks for the finder.
    public App(ServerTrust trust, AppFileRequests files, ServerStatusWatch status, AndroidBackupPermissions permissions,
        ServerKeyKeeper keys, ServerFinder finder, EncryptionMove move, AndroidDownloadsFolder downloads, AuthSession session)
    {
        _session = session;
        AndroidDownloadsFolder.CancelOldDownloads(); // before the app can move to the encrypted address (task 5.4f)
        _ = downloads.CleanUpAsync();
        _move = move; // like the finder: it only listens (task 5.4d)
        _keys = keys;
        _finder = finder;
        _trust = trust;
        _files = files;
        _status = status;
        _permissions = permissions;
        InitializeComponent();

        // The network changed (Wi-Fi to mobile data, home to a café, ...): the server at the saved address may be another one now.
        // The app asks it who it is before it sends anything private again (see ServerTrust), and the status watch asks at once
        // (only while the app is on the screen).
        Connectivity.Current.ConnectivityChanged += (_, _) =>
        {
            _trust.Reset();
            _ = _status.NetworkChanged();
        };
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        // An Android System WebView that is too old cannot run the web pages: a plain native message takes their place (task 3.8d).
        Page first = WebViewCheck.State() == WebViewState.TooOld ? new OldWebViewPage() : new MainPage(_files);
        var window = new Window(first) { Title = "PhotoLibrary" };

        // Back on the screen after a while (the phone may have changed network without telling an app that was not running):
        // ask the server who it is, and start the regular "is the server on?" checks again.
        window.Resumed += (_, _) =>
        {
            _trust.Reset();
            _ = _status.Resume();
            _ = _session.ResumeTimerAsync();

            // The person may have changed a permission in the Settings app: the "Set up backup" screen reads it again.
            _permissions.Refresh();
        };

        // Off the screen: no checks in the background (battery), and no login renewal by the clock (Android may end the app in the middle of it).
        // The next Resumed asks at once.
        window.Stopped += (_, _) => _status.Pause();
        window.Stopped += (_, _) => _session.PauseTimer();

        // The first start: the window is on the screen (Resumed only comes after a Stopped). A background job may have started the app before, with
        // the clock of the login paused.
        _ = _session.ResumeTimerAsync();
        _ = _status.Resume();
        return window;
    }
}
