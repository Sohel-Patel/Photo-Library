using System.Globalization;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>Is the home server on? <see cref="Unknown"/> until the first answer.</summary>
public enum ServerStatus
{
    Unknown,
    On,
    Off,
}

/// <summary>Where the app keeps "when did I last see the server on", so it survives an app restart. The phone uses its Preferences.</summary>
public interface ILastSeenStore
{
    DateTimeOffset? Read();

    void Save(DateTimeOffset lastSeen);

    void Delete();
}

/// <summary>
/// Knows whether the home server is on, for the chip in the title row ("Server is on" / "Server is off · last seen 18:42").
/// The owner's laptop is off most of the time, so "off" is normal, not an error.
/// <list type="bullet">
/// <item>It hears every answer of <see cref="ServerTrust"/> (<see cref="ServerTrust.Answered"/>): Verified is "on" and
/// remembers the time, CannotReach is "off". Another server at the address changes nothing here: the Connect screen with its
/// message handles that.</item>
/// <item>While the app is on the screen (<see cref="Resume"/> until <see cref="Pause"/>) it asks every
/// <see cref="CheckEvery"/>, and at once when <see cref="Resume"/> is called. In the background it asks nothing (battery).</item>
/// <item>A real request that fails (<see cref="ServerTrust.RequestFailed"/>) makes it ask at once, so the chip turns "off"
/// in seconds, not after the next regular check.</item>
/// <item>When the server comes back (off, then on) <see cref="CameBackOnline"/> is raised: the grids load what failed.</item>
/// <item>It asks nothing while no server is chosen or nobody is logged in, and forgets everything (and the saved "last seen")
/// when the person logs out or chooses another server.</item>
/// </list>
/// Plain C# on the <see cref="TimeProvider"/>, so the tests use the fake clock and never wait.
/// </summary>
public sealed class ServerStatusWatch : IDisposable
{
    /// <summary>How often the app asks while it is on the screen.</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(30);

    /// <summary>"Last seen" is written to the saved settings at most this often while the server is on (it is written at once when the server goes off).</summary>
    public static readonly TimeSpan SaveAtMostEvery = TimeSpan.FromMinutes(1);

    private readonly ServerConnection _connection;
    private readonly ServerTrust _trust;
    private readonly AuthSession _session;
    private readonly ILastSeenStore _store;
    private readonly TimeProvider _time;
    private readonly CultureInfo? _culture;
    private readonly object _lock = new();

    private ServerStatus _status = ServerStatus.Unknown;
    private DateTimeOffset? _lastSeen;
    private DateTimeOffset? _savedValue; // what the store holds now
    private DateTimeOffset? _savedAt; // when we last wrote to it (clock time)
    private Guid? _knownServerId; // the server the last answer was about
    private ITimer? _timer;
    private Task _check = Task.CompletedTask;

    /// <param name="culture">The culture for the time text. None given: the phone's own (<see cref="CultureInfo.CurrentCulture"/>).</param>
    public ServerStatusWatch(
        ServerConnection connection,
        ServerTrust trust,
        AuthSession session,
        ILastSeenStore store,
        TimeProvider time,
        CultureInfo? culture = null)
    {
        _connection = connection;
        _trust = trust;
        _session = session;
        _store = store;
        _time = time;
        _culture = culture;

        _lastSeen = _savedValue = store.Read();

        trust.Answered += OnAnswered;
        trust.RequestFailed += OnRequestFailed;
        connection.Changed += OnConnectionChanged;
        session.LoginStateChanged += OnLoginStateChanged;
    }

    /// <summary>Raised when <see cref="Status"/> changed (and when everything was forgotten).</summary>
    public event Action? Changed;

    /// <summary>The server was off and is on again (not raised for the first answer after a start).</summary>
    public event Action? CameBackOnline;

    /// <summary>
    /// "Look again now": the app came to the screen, the network changed, or the person tapped "Check now". Raised just before the question,
    /// so <see cref="ServerFinder"/> knows that it may search at once when the server does not answer.
    /// </summary>
    public event Action? FreshLook;

    /// <summary>True between <see cref="Resume"/> and <see cref="Pause"/>.</summary>
    public bool IsOnTheScreen
    {
        get
        {
            lock (_lock)
            {
                return _timer is not null;
            }
        }
    }

    public ServerStatus Status
    {
        get
        {
            lock (_lock)
            {
                return _status;
            }
        }
    }

    /// <summary>True only when the last answer said the server is on. Task 3.8 uses it: "Backup now" cannot start while off.</summary>
    public bool IsOnline => Status == ServerStatus.On;

    /// <summary>A question to the server is on its way now (started by this watch).</summary>
    public bool IsChecking
    {
        get
        {
            lock (_lock)
            {
                return !_check.IsCompleted;
            }
        }
    }

    /// <summary>When the server was last seen on (also from before an app restart), or null.</summary>
    public DateTimeOffset? LastSeen
    {
        get
        {
            lock (_lock)
            {
                return _lastSeen;
            }
        }
    }

    /// <summary>"18:42", "yesterday 18:42", ... for the calm box ("last seen ..."). Null when the app has never seen the server on.</summary>
    public string? LastSeenText
    {
        get
        {
            lock (_lock)
            {
                return _lastSeen is { } seen ? ServerStatusTexts.LastSeen(seen, _time, _culture ?? CultureInfo.CurrentCulture) : null;
            }
        }
    }

    /// <summary>What the chip says.</summary>
    public string Text
    {
        get
        {
            lock (_lock)
            {
                return ServerStatusTexts.For(_status, _lastSeen, _time, _culture ?? CultureInfo.CurrentCulture);
            }
        }
    }

    /// <summary>The app is on the screen: asks now, then every <see cref="CheckEvery"/>. The task ends when that first answer is in.</summary>
    public Task Resume()
    {
        lock (_lock)
        {
            _timer ??= _time.CreateTimer(_ => _ = CheckSafelyAsync(), null, CheckEvery, CheckEvery);
        }

        FreshLook?.Invoke();
        return CheckSafelyAsync();
    }

    /// <summary>The app left the screen: no more regular checks (a check that is on its way still ends).</summary>
    public void Pause()
    {
        ITimer? timer;
        lock (_lock)
        {
            timer = _timer;
            _timer = null;
        }

        timer?.Dispose();
    }

    /// <summary>
    /// The phone's network changed (Wi-Fi to mobile data, home to a café, ...): asks at once, but only while the app is on the
    /// screen (between <see cref="Resume"/> and <see cref="Pause"/>); in the background nothing is asked (battery). Never throws.
    /// </summary>
    public Task NetworkChanged()
    {
        bool onTheScreen;
        lock (_lock)
        {
            onTheScreen = _timer is not null;
        }

        FreshLook?.Invoke();
        return onTheScreen ? CheckSafelyAsync() : Task.CompletedTask;
    }

    /// <summary>
    /// Asks the server now ("Check now", a tap on the chip, a network change). Does nothing while no server is chosen or
    /// nobody is logged in. The answer reaches <see cref="Status"/> through <see cref="ServerTrust.Answered"/>.
    /// </summary>
    public Task CheckNowAsync(CancellationToken cancellationToken)
    {
        FreshLook?.Invoke();
        return AskAsync(cancellationToken);
    }

    private async Task AskAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource? mine = null;
        Task running;
        lock (_lock)
        {
            if (_check.IsCompleted)
            {
                mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _check = running = mine.Task;
            }
            else
            {
                running = _check; // a check is on its way: share it
            }
        }

        if (mine is null)
        {
            await running.WaitAsync(cancellationToken);
            return;
        }

        try
        {
            if (_connection.Current is not null && await _session.IsLoggedInAsync(cancellationToken))
            {
                await _trust.CheckNowAsync(cancellationToken);
            }
        }
        finally
        {
            mine.SetResult();
        }
    }

    public void Dispose()
    {
        _trust.Answered -= OnAnswered;
        _trust.RequestFailed -= OnRequestFailed;
        _connection.Changed -= OnConnectionChanged;
        _session.LoginStateChanged -= OnLoginStateChanged;
        Pause();
    }

    // A check from a timer or an event has nobody to tell about a failure: the status simply stays as it was.
    private async Task CheckSafelyAsync()
    {
        try
        {
            await AskAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // The next check tries again.
        }
    }

    private void OnRequestFailed()
    {
        bool onTheScreen;
        lock (_lock)
        {
            onTheScreen = _timer is not null;
        }

        if (onTheScreen)
        {
            _ = CheckSafelyAsync();
        }
    }

    private void OnAnswered(TrustAnswer answer)
    {
        // Another server at the address: the Connect screen says so. While the app still looks for its own server, that one is simply "off".
        if (_connection.Current is not { } server || (answer == TrustAnswer.DifferentServer && !_trust.IsSearchingFirst))
        {
            return;
        }

        bool changed;
        bool cameBack = false;
        lock (_lock)
        {
            _knownServerId = server.ServerId;
            var before = _status;
            if (answer == TrustAnswer.Verified)
            {
                var now = _time.GetUtcNow();
                cameBack = before == ServerStatus.Off;
                _status = ServerStatus.On;
                _lastSeen = now;
                if (_savedAt is null || now - _savedAt >= SaveAtMostEvery)
                {
                    SaveLastSeen(now);
                }
            }
            else
            {
                _status = ServerStatus.Off;
                if (_lastSeen is { } seen && _savedValue != seen)
                {
                    SaveLastSeen(seen); // the moment that counts: it is what the person reads after a restart away from home
                }
            }

            changed = before != _status;
        }

        if (changed)
        {
            Changed?.Invoke();
        }

        if (cameBack)
        {
            CameBackOnline?.Invoke();
        }
    }

    private void SaveLastSeen(DateTimeOffset value)
    {
        _store.Save(value);
        _savedValue = value;
        _savedAt = _time.GetUtcNow();
    }

    // Another server was chosen (or none): the old server's "last seen" means nothing now. The same server at a new
    // address keeps it. Before the first answer the watch does not know which server it had seen: it keeps it.
    private void OnConnectionChanged()
    {
        var current = _connection.Current;
        bool another;
        lock (_lock)
        {
            another = current is null || (_knownServerId is { } known && known != current.ServerId);
        }

        if (another)
        {
            Forget();
        }
    }

    private void OnLoginStateChanged() => _ = ForgetWhenLoggedOutAsync();

    private async Task ForgetWhenLoggedOutAsync()
    {
        try
        {
            if (!await _session.IsLoggedInAsync(CancellationToken.None))
            {
                Forget();
            }
        }
        catch (Exception)
        {
            // The tokens could not be read: nothing to decide now.
        }
    }

    private void Forget()
    {
        lock (_lock)
        {
            _status = ServerStatus.Unknown;
            _lastSeen = _savedValue = _savedAt = null;
            _knownServerId = null;
            _store.Delete();
        }

        Changed?.Invoke();
    }
}
