using Microsoft.Extensions.Logging;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Phone;
using PhotoLibrary.Backup.Storage;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Mobile.PhoneBackup;
using PhotoLibrary.Mobile.Auth;
using PhotoLibrary.Mobile.Connect;
using PhotoLibrary.Mobile.Media;
using PhotoLibrary.Mobile.PhoneAccess;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;
using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddMauiBlazorWebView();
        AddServerConnection(builder.Services);

#if DEBUG
        // Lets Chrome (chrome://inspect) and the phone check look into the app's page. Debug builds only:
        // a Release build cannot be inspected.
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

#if ANDROID
        // The web view has no colour of its own before the first page is drawn: it shows white or black for a moment. That flash made
        // Android's gesture-bar handle pick the wrong shade (white on the light page, found by check 3.R on tablets). Give it the page colour.
        Microsoft.AspNetCore.Components.WebView.Maui.BlazorWebViewHandler.BlazorWebViewMapper.AppendToMapping("PageColor",
            (handler, _) => handler.PlatformView.SetBackgroundColor(Android.Graphics.Color.ParseColor(ScreenEdges.PageColor)));
#endif

        var app = builder.Build();

#if ANDROID
        // Task 5.2d: a new install starts with "Camera only", an updated one keeps "Everything". Decided before the app saves anything.
        ((PreferencesBackupSettings)app.Services.GetRequiredService<IBackupSettings>()).DecideChoiceAtStart();

        // Task 5.3c: every start of the app, also one without a screen, plans the automatic backup's jobs again (or removes them).
        app.Services.GetRequiredService<AutoBackupSwitch>().Apply();
#endif

        return app;
    }

    /// <summary>
    /// Everything about "which server, and who am I on it". One window means one of each, so all of it is a singleton.
    /// EVERY request of the app goes through <see cref="ServerHandlers.Create"/>: the chosen server's address in front, plain
    /// http only on the home network, and "ask the server who it is" before anything private is sent.
    /// </summary>
    private static void AddServerConnection(IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IServerStore, PreferencesServerStore>();
        services.AddSingleton<ITokenStore, SecureTokenStore>();
        services.AddSingleton<ICrossTabLock, NoCrossTabLock>(); // one window: nobody to wait for
        services.AddSingleton<IHostResolver, DnsHostResolver>();
        services.AddSingleton<HomeNetwork>();
        services.AddSingleton<ServerConnection>();
        services.AddSingleton<ConnectNotice>();

        services.AddSingleton(_ => AppNetwork.CreateHandler());
#if DEBUG
        // Debug builds only: the phone checks reach their small plain servers at 127.0.0.1 (adb reverse, over the cable).
        Func<Uri, bool>? mayStayPlain = address => address.IsLoopback;
#else
        Func<Uri, bool>? mayStayPlain = null; // no login and no code without encryption
#endif
        services.AddSingleton(services => new ServerConnector(
            services.GetRequiredService<HttpMessageHandler>(), services.GetRequiredService<HomeNetwork>(), services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ServerConnection>(), // it knows which servers are "encrypted only" (task 5.4c)
            mayStayPlain));
        services.AddSingleton<ServerTrust>();

        // Login and refresh: no token handler in front (they need no token), but the same chain behind it.
        services.AddSingleton(services =>
        {
            var session = new AuthSession(
                NewClient(services),
                services.GetRequiredService<ITokenStore>(),
                services.GetRequiredService<ICrossTabLock>(),
                services.GetRequiredService<TimeProvider>(),
                client: LoginClients.Phone); // task 4.6g: the admin account is refused on the phone
            session.LoginStateChanged += () => _ = TellTheSwitchAsync(services, session);
            return session;
        });

        // The HttpClients for pages: they add the access token and refresh it when needed. The photo grid and the Trash page
        // use the very same chain as ApiClient (address, home network, identity, token): no call goes around it.
        services.AddSingleton(services => new ApiClient(NewPageClient(services)));

        services.AddSingleton(services => new TimelineClient(NewPageClient(services)));
        services.AddSingleton(services => new TrashClient(NewPageClient(services)));

        // Is the home server on? (task 3.4) The chip in the title row, the calm box and the grids that load again by themselves when
        // the server is back. App.xaml.cs starts and pauses it with the window; it must exist before the first question is asked
        // (AppGate / AppStart), so the App makes it first. "Last seen" lives in Preferences. The web app has no such watch.
        services.AddSingleton(services => new ServerStatusClient(NewPageClient(services)));
        services.AddSingleton<ILastSeenStore, PreferencesLastSeenStore>();
        services.AddSingleton(services => new ServerStatusWatch(
            services.GetRequiredService<ServerConnection>(),
            services.GetRequiredService<ServerTrust>(),
            services.GetRequiredService<AuthSession>(),
            services.GetRequiredService<ILastSeenStore>(),
            services.GetRequiredService<TimeProvider>()));

        // The same server at a new address (task 4.9d): the server's public key, read once from the saved address, and the search on the home Wi-Fi.
        // The proof question goes straight to the network handler: no login can be added to it, and no redirect is followed.
        services.AddSingleton<IServerProofChecker, EcdsaProofChecker>();
        services.AddSingleton<ICurrentWifi, AndroidCurrentWifi>();
#if DEBUG
        // Debug builds only: a file takes the place of the LISTENING (see DebugAnnouncementFile). All the rules stay switched on.
        services.AddSingleton<IServerDiscovery>(_ => new DebugAnnouncementFile(new AndroidServerDiscovery(), FileSystem.AppDataDirectory));
#else
        services.AddSingleton<IServerDiscovery, AndroidServerDiscovery>();
#endif
        services.AddSingleton<IWaitingBackup>(services => new WaitingBackupFromController(services.GetRequiredService<BackupController>));
        services.AddSingleton(services => new ServerKeyKeeper(
            services.GetRequiredService<ServerConnection>(),
            services.GetRequiredService<ServerTrust>(),
            services.GetRequiredService<AuthSession>(),
            services.GetRequiredService<ServerStatusWatch>(),
            NewPageClient(services),
            services.GetRequiredService<IServerProofChecker>()));
        services.AddSingleton(services => new ServerFinder(
            services.GetRequiredService<ServerConnection>(),
            services.GetRequiredService<ServerTrust>(),
            services.GetRequiredService<ServerConnector>(),
            services.GetRequiredService<AuthSession>(),
            services.GetRequiredService<ServerStatusWatch>(),
            services.GetRequiredService<IServerDiscovery>(),
            services.GetRequiredService<ICurrentWifi>(),
            services.GetRequiredService<IWaitingBackup>(),
            new ServerProofQuestion(
                services.GetRequiredService<HttpMessageHandler>(), services.GetRequiredService<IServerProofChecker>(), services.GetRequiredService<TimeProvider>()),
            services.GetRequiredService<TimeProvider>(),
            line => Android.Util.Log.Info("PhotoLibrary", line)));

        // The move from the plain address to the encrypted one (task 5.4d), by itself, never in the middle of a backup.
        services.AddSingleton(services => new EncryptionMove(
            services.GetRequiredService<ServerConnection>(),
            services.GetRequiredService<ServerTrust>(),
            services.GetRequiredService<ServerConnector>(),
            services.GetRequiredService<ServerStatusWatch>(),
            () => services.GetRequiredService<BackupController>().Status.IsBusy,
            services.GetRequiredService<TimeProvider>(),
            line => Android.Util.Log.Info("PhotoLibrary", line)));

        // Photos and videos: the page asks the APP's address (https://0.0.0.1/api/v1/files/...: the server's links stay short,
        // see FileLinks) and the app fetches the file from the chosen server, through the same chain but with no token
        // handler (a signed link needs none). Android's WebView would block a plain-http picture in an https page.
        services.AddSingleton(services => new FileProxy(NewClient(services)));
        services.AddSingleton<AppFileRequests>();

        // Download (task 5.4f): the app loads the original through the same chain as the photos on the page and writes it into Downloads.
        services.AddSingleton<AndroidDownloadsFolder>();
        services.AddSingleton<IDownloadsFolder>(services => services.GetRequiredService<AndroidDownloadsFolder>());
        services.AddSingleton(services => new FileDownloader(
            services.GetRequiredService<ServerConnection>(),
            services.GetRequiredService<HomeNetwork>(),
            services.GetRequiredService<ServerTrust>(),
            NewClient(services),
            services.GetRequiredService<IDownloadsFolder>(),
            services.GetRequiredService<TimeProvider>()));
        services.AddSingleton(services => new DownloadMessages(services.GetRequiredService<FileDownloader>().DownloadAsync, services.GetRequiredService<TimeProvider>()));

        // The Android Back button: our rules (question open, Trash / Settings, Connect from Settings); MAUI keeps the rest.
        services.AddSingleton<BackController>();
        services.AddSingleton<PhotoLibrary.Mobile.PhoneBackup.NotificationOpen>();

        services.AddSingleton<ServerSwitcher>();
        services.AddSingleton<AppStart>();

        // "Scan QR code" on the Connect screen (task 3.5d): Google's scanner reads the code, PhonePairing does the rest.
#if DEBUG
        // Debug builds only: a file in the app's private folder takes the place of the camera (see DebugScanFile).
        services.AddSingleton<IQrScanner>(_ => new DebugScanFile(new GoogleQrScanner(), FileSystem.AppDataDirectory));
#else
        services.AddSingleton<IQrScanner, GoogleQrScanner>();
#endif
        services.AddSingleton<PhonePairing>();
        services.AddSingleton<PhoneInvite>(); // an invite QR code (task 4.6g): "Create your account"
        services.AddSingleton(services => new PhotoLibrary.UI.Account.PasswordClient(NewPageClient(services))); // "Change password" in Settings

        // Backup on the phone (task 3.8b): the permissions (Android's questions and the "Set up backup" screen) and the phone's real photo
        // list (MediaStore) for the backup engine. The Backup tab and the foreground service come in the next steps of task 3.8.
        services.AddSingleton<AndroidBackupPermissions>();
        services.AddSingleton<IBackupPermissions>(services => services.GetRequiredService<AndroidBackupPermissions>());
        services.AddSingleton<IPhoneMedia>(services => new MediaStorePhoneMedia(
            Android.App.Application.Context, services.GetRequiredService<IBackupPermissions>()));

        // The backup itself (task 3.8c): the controller of 3.8a with its real parts. The foreground service (BackupForegroundService) calls
        // RunAsync; the locks, the network and battery watchers, the account and the settings are the Android versions of its ports.
        services.AddSingleton<AndroidDeviceConditions>();
        services.AddSingleton<IDeviceConditions>(services => services.GetRequiredService<AndroidDeviceConditions>());
        services.AddSingleton<AndroidBackupLocks>();
        services.AddSingleton<IBackupLocks>(services => services.GetRequiredService<AndroidBackupLocks>());
        services.AddSingleton<IBackupHost, AndroidBackupHost>();
        services.AddSingleton<IBackupSettings, PreferencesBackupSettings>();
        services.AddSingleton<IServerOnline>(services => new ServerOnlineFromWatch(services.GetRequiredService<ServerStatusWatch>()));
        services.AddSingleton<AppBackupAccount>();
        services.AddSingleton<IBackupAccount>(services => services.GetRequiredService<AppBackupAccount>());
        services.AddSingleton(services =>
        {
            var media = services.GetRequiredService<IPhoneMedia>();
            var http = NewUploadClient(services); // no overall time limit: the engine's own "no progress for 60 s" rule decides (gate 3.9c)
            return new BackupController(
                async (pause, cancellationToken) =>
                {
                    var folder = Path.Combine(FileSystem.AppDataDirectory, "backup");
                    Directory.CreateDirectory(folder);
                    var store = await BackupStore.OpenAsync(Path.Combine(folder, "list.db"), TimeProvider.System, cancellationToken);
                    return new BackupEngine(media, store, http, new BackupEngineOptions(), pause);
                },
                services.GetRequiredService<IBackupAccount>(),
                services.GetRequiredService<IServerOnline>(),
                services.GetRequiredService<IBackupPermissions>(),
                services.GetRequiredService<IDeviceConditions>(),
                services.GetRequiredService<IBackupSettings>(),
                services.GetRequiredService<IBackupHost>(),
                services.GetRequiredService<IBackupLocks>(),
                wifiOnlyChanged: services.GetRequiredService<AutoBackupSwitch>().Apply,
                fullBackup: services.GetRequiredService<BackupReminder>().AfterFullBackup);
        });

        // "Your photos were not backed up for 5 days" (task 5.3d): once per reason, in its own notification channel.
        services.AddSingleton<IReminderNotifier, BackupReminders>();
        services.AddSingleton(services => new BackupReminder(
            services.GetRequiredService<IBackupSettings>(),
            services.GetRequiredService<IReminderNotifier>(),
#if DEBUG
            new DebugBackup.DebugClock())); // check 5.3 Part B moves it by days; the real clock otherwise
#else
            services.GetRequiredService<TimeProvider>()));
#endif

        // Automatic backup (task 5.3c): Android's jobs, the switch that plans them, and what a job does when no screen is open.
        services.AddSingleton<AndroidAutoBackupPlan>();
        services.AddSingleton<IAutoBackupPlan>(services => services.GetRequiredService<AndroidAutoBackupPlan>());
        services.AddSingleton(services => new AutoBackupSwitch(
            services.GetRequiredService<IBackupSettings>(),
            services.GetRequiredService<IAutoBackupPlan>(),
            () => services.GetRequiredService<BackupController>().StopAutomatic()));
        services.AddSingleton(services =>
        {
            var watch = services.GetRequiredService<ServerStatusWatch>(); // exists before the first question, like in App
            return new BackgroundStart(
                services.GetRequiredService<ServerConnection>(),
                services.GetRequiredService<ServerTrust>(),
                services.GetRequiredService<AuthSession>(),
                services.GetRequiredService<IBackupAccount>(),
                services.GetRequiredService<BackupController>(),
                services.GetRequiredService<IBackupPermissions>(),
                services.GetRequiredService<IDeviceConditions>(),
                services.GetRequiredService<IBackupSettings>(),
                services.GetRequiredService<BackupReminder>(),
                () => watch.IsOnTheScreen);
        });

#if DEBUG
        // The Debug-only commands of check 3.8 parts B and C (task 3.8c): start, stop and read the backup without the Backup tab (3.8d).
        services.AddSingleton(services => new DebugBackup.DebugBackupHost(
            services.GetRequiredService<BackupController>(), services.GetRequiredService<AndroidBackupLocks>(), services.GetRequiredService<AndroidDeviceConditions>(),
            services.GetRequiredService<AutoBackupSwitch>(), services.GetRequiredService<AndroidAutoBackupPlan>(), services.GetRequiredService<PhonePairing>()));

        // The Debug-only engine page of task 3.7d (check 3.7): the real backup engine on a folder of test files, through the same guarded chain.
        services.AddSingleton(services => new DebugEngine.DebugEngineHost(
            services.GetRequiredService<ServerConnection>(), services.GetRequiredService<ApiClient>(), NewUploadClient(services)));

        // The Debug-only media test page of task 3.8b (check 3.8 part A): scan, pending item, read with and without the original, media audit.
        services.AddSingleton(services => new DebugMedia.DebugMediaHost(
            Android.App.Application.Context, services.GetRequiredService<AndroidBackupPermissions>()));
#endif
    }

    // A login or a logout: the automatic backup's jobs are planned or removed (task 5.3c). A login that ends while the app is not on the screen was
    // ended by the server: nobody sees the Login page then, so the person is told (task 5.3d).
    private static async Task TellTheSwitchAsync(IServiceProvider services, AuthSession session)
    {
        try
        {
            var loggedIn = await session.IsLoggedInAsync(CancellationToken.None);
            if (!loggedIn)
            {
                services.GetRequiredService<BackupReminder>().LoginEnded(
                    session.LoggedOutNotice == AuthSession.AccountTurnedOffText, services.GetRequiredService<ServerStatusWatch>().IsOnTheScreen);
            }

            services.GetRequiredService<AutoBackupSwitch>().LoginChanged(loggedIn);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The saved login can not be read now: the jobs stay as they are, and a job that finds nobody ends at once.
        }
    }

    private static HttpMessageHandler NewChain(IServiceProvider services) =>
        ServerHandlers.Create(
            services.GetRequiredService<ServerConnection>(),
            services.GetRequiredService<HomeNetwork>(),
            services.GetRequiredService<ServerTrust>(),
            services.GetRequiredService<HttpMessageHandler>());

    private static HttpClient NewPageClient(IServiceProvider services) =>
        new(new AuthorizingHandler(services.GetRequiredService<AuthSession>()) { InnerHandler = NewChain(services) }, disposeHandler: false)
        {
            BaseAddress = ServerAddressHandler.PlaceholderBase,
        };

    /// <summary>
    /// The client of the backup engine (gate 3.9c): the page client, but with NO overall time limit (<c>Timeout.InfiniteTimeSpan</c>). .NET's default
    /// 100 s cut every 8 MB upload piece on a link slower than about 0.7 Mbit/s, so a big file could never get through. The engine has its own
    /// limits: "no progress for 60 s" for an upload piece and 60 s for every small call (<c>RemoteOptions</c>).
    /// </summary>
    private static HttpClient NewUploadClient(IServiceProvider services)
    {
        var client = NewPageClient(services);
        client.Timeout = Timeout.InfiniteTimeSpan;
        return client;
    }

    private static HttpClient NewClient(IServiceProvider services) =>
        new(NewChain(services), disposeHandler: false) { BaseAddress = ServerAddressHandler.PlaceholderBase };
}
