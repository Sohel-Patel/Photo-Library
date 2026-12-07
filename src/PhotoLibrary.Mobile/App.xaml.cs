using PhotoLibrary.Mobile.Connect;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile;

public partial class App : Application
{
    private readonly ServerTrust _trust;
    private readonly AppFileRequests _files;

    public App(ServerTrust trust, AppFileRequests files)
    {
        _trust = trust;
        _files = files;
        InitializeComponent();

        // The network changed (Wi-Fi to mobile data, home to a café, ...): the server at the saved address may be another one now.
        // The app asks it who it is before it sends anything private again (see ServerTrust).
        Connectivity.Current.ConnectivityChanged += (_, _) => _trust.Reset();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new MainPage(_files)) { Title = "PhotoLibrary" };

        // Back on the screen after a while (the phone may have changed network without telling an app that was not running).
        window.Resumed += (_, _) => _trust.Reset();
        return window;
    }
}
