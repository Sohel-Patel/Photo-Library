using PhotoLibrary.Backup;
using PhotoLibrary.Backup.App;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// Who backs up to which server: the chosen server and the logged-in person (<see cref="BackupTarget"/>). The user name is read from the
/// saved login on the phone, so it is known at once: also while the server is off, and just after it was found at a new address (before, the
/// server was asked, and "Backup now" was refused with "Checking…" until it had answered). It is read again when the login or the server
/// changes; a known answer is kept when only the address changed or the server came back. Plain C#, tested in PhotoLibrary.Backup.Tests.
/// </summary>
public sealed class AppBackupAccount : IBackupAccount, IDisposable
{
    private const long RetryAfterMs = 5000;

    private readonly ServerConnection _connection;
    private readonly AuthSession _session;
    private readonly ApiClient _api;
    private readonly ServerStatusWatch _watch;
    private readonly Lock _lock = new();
    private BackupTarget? _target;
    private bool _knownLoggedOut;
    private long _newest;        // the number of the newest lookup: only its answer counts, an older one may hold the old name
    private bool _running;       // the newest lookup has no answer yet
    private long _startedAt;
    private Guid? _askedFor;     // the server of the newest lookup

    public AppBackupAccount(ServerConnection connection, AuthSession session, ApiClient api, ServerStatusWatch watch)
    {
        _connection = connection;
        _session = session;
        _api = api;
        _watch = watch;
        _connection.Changed += OnConnectionChanged;
        _session.LoginStateChanged += OnLoginChanged;
        _watch.CameBackOnline += OnCameBackOnline;
        _ = LookUpAsync();
    }

    /// <summary>Rings when the answer of <see cref="Current"/> may have changed (the user name was read, or the login ended). The Backup tab draws again.</summary>
    public event Action? Changed;

    /// <summary>True while a server is saved but it is not yet known who is logged in (the saved login is being read).</summary>
    public bool IsChecking
    {
        get
        {
            lock (_lock)
            {
                return _connection.Current is not null && KnownTarget() is null && !_knownLoggedOut;
            }
        }
    }

    public BackupTarget? Current
    {
        get
        {
            bool lookAgain;
            lock (_lock)
            {
                if (KnownTarget() is { } known)
                {
                    return known;
                }

                // Not known yet. The app read its saved server after the last lookup: look at once. The last try failed: at most every 5 seconds.
                lookAgain = _connection.Current is { } server
                    && (_askedFor != server.ServerId || (!_running && Environment.TickCount64 - _startedAt > RetryAfterMs));
            }

            if (lookAgain)
            {
                _ = LookUpAsync();
            }

            lock (_lock)
            {
                return KnownTarget();
            }
        }
    }

    public void Dispose()
    {
        _connection.Changed -= OnConnectionChanged;
        _session.LoginStateChanged -= OnLoginChanged;
        _watch.CameBackOnline -= OnCameBackOnline;
    }

    /// <summary>The target, but only if it belongs to the server that is chosen now.</summary>
    private BackupTarget? KnownTarget() =>
        _target is { } target && _connection.Current?.ServerId.ToString("N") == target.ServerId ? target : null;

    private bool IsKnown()
    {
        lock (_lock)
        {
            return KnownTarget() is not null;
        }
    }

    // The same server at a new address (task 4.9d, or a typed address): the same person on the same server, so the answer stays right.
    private void OnConnectionChanged()
    {
        if (!IsKnown())
        {
            ForgetAndLookUp();
        }
    }

    // Only for a lookup that failed. A server that comes back does not change who is logged in.
    private void OnCameBackOnline()
    {
        if (!IsKnown())
        {
            _ = LookUpAsync();
        }
    }

    // Login or logout: the old name may be wrong, so it is gone before the new one is read.
    private void OnLoginChanged() => ForgetAndLookUp();

    private void ForgetAndLookUp()
    {
        lock (_lock)
        {
            _newest++; // a lookup that still runs must not bring the old name back
            _target = null;
            _knownLoggedOut = false;
        }

        Changed?.Invoke();
        _ = LookUpAsync();
    }

    private async Task LookUpAsync()
    {
        long mine;
        SavedServer? server;
        lock (_lock)
        {
            mine = ++_newest;
            _running = true;
            _startedAt = Environment.TickCount64;
            server = _connection.Current;
            _askedFor = server?.ServerId;
        }

        BackupTarget? target = null;
        var loggedOut = false;
        try
        {
            if (server is not null)
            {
                if (await _session.IsLoggedInAsync(CancellationToken.None))
                {
                    // The server is asked only when the saved login holds no readable name.
                    var name = await _session.GetUserNameAsync(CancellationToken.None)
                        ?? (await _api.GetCurrentUserAsync(CancellationToken.None))?.UserName;
                    target = name is null ? null : new BackupTarget(server.ServerId.ToString("N"), name);
                }
                else
                {
                    loggedOut = true;
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The login could not be read, or the server cannot be reached now: Current stays null and is looked up again later.
        }

        lock (_lock)
        {
            if (mine != _newest)
            {
                return; // the login or the server changed meanwhile: a newer lookup has the answer
            }

            _running = false;
            _target = target;
            _knownLoggedOut = loggedOut;
        }

        Changed?.Invoke();
    }
}
