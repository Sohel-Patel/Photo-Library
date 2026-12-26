using Android.Content;
using Android.Provider;
using AndroidX.Core.Content;
using PhotoLibrary.Backup;
using PhotoLibrary.Backup.App;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;
using AndroidUri = Android.Net.Uri;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>Starts the foreground service where a backup runs (task 3.8c). Throws when Android refuses; the controller then says so.</summary>
public sealed class AndroidBackupHost : IBackupHost
{
    public void Start()
    {
        var context = Android.App.Application.Context;
        ContextCompat.StartForegroundService(context, new Intent(context, typeof(BackupForegroundService)));
    }
}

/// <summary>"Wi-Fi only" is kept in the app's Preferences. The default is on (owner answer 5).</summary>
public sealed class PreferencesBackupSettings : IBackupSettings
{
    private const string WifiOnlyKey = "backup.wifi-only";

    public bool WifiOnly
    {
        get => Preferences.Default.Get(WifiOnlyKey, true);
        set => Preferences.Default.Set(WifiOnlyKey, value);
    }
}

/// <summary>"Is the server on?" for the backup rules, from the 3.4 status watch.</summary>
public sealed class ServerOnlineFromWatch(ServerStatusWatch watch) : IServerOnline
{
    public bool IsOnline => watch.IsOnline;

    public event Action? Changed
    {
        add => watch.Changed += value;
        remove => watch.Changed -= value;
    }
}

/// <summary>
/// "Is a running backup waiting for the server?" Then the app may look for the server at a new address, also with the screen off (task 4.9d). The
/// controller is asked for late: it is made after the finder, and it uses the same server parts.
/// </summary>
public sealed class WaitingBackupFromController(Func<BackupController> controller) : IWaitingBackup
{
    public bool IsWaitingForServer =>
        controller().Status is { Phase: BackupPhase.Running, Progress.Stage: PhotoLibrary.Backup.Engine.BackupStage.WaitingForServer };
}

/// <summary>
/// Who backs up to which server: the chosen server and the logged-in person (<see cref="BackupTarget"/>). The user name needs one
/// question to the server, so it is looked up in the background when the login or the server changes, and again when the server
/// comes back; <see cref="Current"/> is null until it is known (and always when nobody is logged in).
/// </summary>
public sealed class AppBackupAccount : IBackupAccount, IDisposable
{
    private readonly ServerConnection _connection;
    private readonly AuthSession _session;
    private readonly ApiClient _api;
    private readonly ServerStatusWatch _watch;
    private readonly SemaphoreSlim _one = new(1, 1);
    private BackupTarget? _target;
    private long _lastTry;
    private volatile bool _knownLoggedOut;

    public AppBackupAccount(ServerConnection connection, AuthSession session, ApiClient api, ServerStatusWatch watch)
    {
        _connection = connection;
        _session = session;
        _api = api;
        _watch = watch;
        _connection.Changed += OnConnectionChanged;
        _session.LoginStateChanged += OnChanged;
        _watch.CameBackOnline += OnChanged;
        _ = RefreshAsync();
    }

    /// <summary>Rings when the answer of <see cref="Current"/> may have changed (the user name was looked up, or the login ended). The Backup tab draws again.</summary>
    public event Action? Changed;

    /// <summary>True while a server is saved but it is not yet known who is logged in (the lookup runs, or the server did not answer yet).</summary>
    public bool IsChecking => _connection.Current is not null && Volatile.Read(ref _target) is null && !_knownLoggedOut;

    public BackupTarget? Current
    {
        get
        {
            var target = Volatile.Read(ref _target);
            if (target is null && _connection.Current is not null && Environment.TickCount64 - Volatile.Read(ref _lastTry) > 5000)
            {
                _ = RefreshAsync(); // not known yet (the app just started, or the server was off): ask again, at most every 5 seconds
            }

            return target is not null && _connection.Current?.ServerId.ToString("N") == target.ServerId ? target : null;
        }
    }

    public void Dispose()
    {
        _connection.Changed -= OnConnectionChanged;
        _session.LoginStateChanged -= OnChanged;
        _watch.CameBackOnline -= OnChanged;
    }

    // The same server at a new address (task 4.9d, or a typed address): the same person on the same server, so the answer stays right.
    private void OnConnectionChanged()
    {
        if (Volatile.Read(ref _target) is { } target && _connection.Current?.ServerId.ToString("N") == target.ServerId)
        {
            return;
        }

        OnChanged();
    }

    private void OnChanged()
    {
        Volatile.Write(ref _target, null); // login, logout or another server: the old answer may be wrong
        _knownLoggedOut = false;
        Changed?.Invoke();
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (!await _one.WaitAsync(0))
        {
            return;
        }

        try
        {
            Volatile.Write(ref _lastTry, Environment.TickCount64);
            var server = _connection.Current;
            if (server is null || !await _session.IsLoggedInAsync(CancellationToken.None))
            {
                Volatile.Write(ref _target, null);
                _knownLoggedOut = server is not null; // the answer is known: nobody is logged in
                Changed?.Invoke();
                return;
            }

            var user = await _api.GetCurrentUserAsync(CancellationToken.None);
            Volatile.Write(ref _target, user is null ? null : new BackupTarget(server.ServerId.ToString("N"), user.UserName));
            Changed?.Invoke();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The server cannot be reached now: Current stays null and is asked again later.
        }
        finally
        {
            _one.Release();
        }
    }
}

/// <summary>The links of the battery help card (task 3.8c, owner answer 3). It only OPENS Android's pages; the app never asks to be taken off the battery list by itself.</summary>
public static class BatteryHelp
{
    /// <summary>Opens the first of <see cref="BatteryHelpLinks.Order"/> that this phone has. False when none opened.</summary>
    public static bool Open(Context context)
    {
        foreach (var target in BatteryHelpLinks.Order)
        {
            try
            {
                var intent = target switch
                {
                    BatteryHelpTarget.AppInfo => new Intent(Settings.ActionApplicationDetailsSettings, AndroidUri.FromParts("package", context.PackageName, null)),
                    _ => new Intent(Settings.ActionIgnoreBatteryOptimizationSettings),
                };
                intent.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(intent);
                return true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // This phone has no such page: try the next one.
            }
        }

        return false;
    }
}
