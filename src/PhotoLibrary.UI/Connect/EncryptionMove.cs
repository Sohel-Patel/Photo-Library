using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// Moves an updated phone from the plain address of its server to the encrypted one, by itself (task 5.4d, plan 2.4). The person does nothing: the login,
/// the backup list and all settings stay.
/// <para>
/// <b>When.</b> The server at the saved plain address just said "it is me" and named an encrypted port, its key is saved
/// (<see cref="ServerKeyKeeper"/> gets it first when it is not) and no backup is running. The app then asks <c>server/info</c> over the encrypted port;
/// only a server with the saved key gets this question. A right answer: the new address, "encrypted" and the mark are saved in one step.
/// </para>
/// <para>
/// <b>A server that accepts only encrypted connections</b> (from version 0.6, <see cref="ServerTrust.PlainRefused"/>): nothing is sent plain any
/// more, so the move does not wait for a backup. A phone without a saved key cannot read it over plain HTTP there; it takes the key it sees on
/// the encrypted port, as at a typed address (<see cref="SavedServer.KeyFromFirstContact"/>).
/// </para>
/// <para>
/// <b>When it does not work</b> (a firewall, an old server) nothing changes: the server stays "on", and the app tries again
/// at the next <see cref="ServerStatusWatch.FreshLook"/> or when the server was away and is back. An old server is still used over plain HTTP.
/// </para>
/// </summary>
public sealed class EncryptionMove : IDisposable
{
    /// <summary>
    /// How long the move waits for plain requests that are on their way. Longer (a video that plays): it is left for the next "the server is on". Short,
    /// because new requests wait at the same time.
    /// </summary>
    public static readonly TimeSpan PlainRequestsLimit = TimeSpan.FromSeconds(2);

    private readonly ServerConnection _connection;
    private readonly ServerTrust _trust;
    private readonly ServerConnector _connector;
    private readonly ServerStatusWatch _watch;
    private readonly Func<bool> _isBackupRunning;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly object _lock = new();
    private bool _due = true; // the encrypted port may be tried (again)
    private bool _running;
    private bool _again; // something happened during a try: look once more

    /// <param name="log">Gets one line per try, without an address.</param>
    public EncryptionMove(
        ServerConnection connection, ServerTrust trust, ServerConnector connector, ServerStatusWatch watch, Func<bool> isBackupRunning,
        TimeProvider time, Action<string> log)
    {
        _connection = connection;
        _trust = trust;
        _connector = connector;
        _watch = watch;
        _isBackupRunning = isBackupRunning;
        _time = time;
        _log = log;

        trust.MoveNow = TryNow;
        trust.Answered += OnAnswered;
        watch.FreshLook += TryAgainLater;
        watch.CameBackOnline += OnNews;
        connection.KeyStateChanged += OnNews;
        connection.Changed += TryAgainLater;
    }

    /// <summary>The try that runs now, or the last one (tests wait for it).</summary>
    public Task LastTry { get; private set; } = Task.CompletedTask;

    public void Dispose()
    {
        _trust.MoveNow = null;
        _trust.Answered -= OnAnswered;
        _watch.FreshLook -= TryAgainLater;
        _watch.CameBackOnline -= OnNews;
        _connection.KeyStateChanged -= OnNews;
        _connection.Changed -= TryAgainLater;
    }

    private void TryAgainLater()
    {
        lock (_lock)
        {
            _due = true;
        }
    }

    private void OnAnswered(TrustAnswer answer)
    {
        if (answer == TrustAnswer.Verified)
        {
            TryStart();
        }
    }

    // The key was just saved, or the server is back (perhaps after its update).
    private void OnNews()
    {
        TryAgainLater();
        if (_trust.IsVerified)
        {
            TryStart();
        }
    }

    // A request waits for the encrypted connection (the server takes nothing else).
    private Task TryNow()
    {
        TryStart();
        lock (_lock)
        {
            return LastTry;
        }
    }

    private void TryStart()
    {
        if (_connection.Current is not { Encrypted: false, KeyChanged: false } saved
            || (saved.PublicKey is null && !_trust.PlainRefused)
            || saved.Address.Scheme != Uri.UriSchemeHttp
            || ServerConnector.EncryptedAddress(saved.Address, _trust.EncryptedPort) is not { } https
            || MustWaitForBackup()) // still due: the answer after the backup starts it
        {
            return;
        }

        lock (_lock)
        {
            if (_running)
            {
                _again = true;
                return;
            }

            if (!_due)
            {
                return;
            }

            _due = false;
            _running = true;
            LastTry = Task.Run(() => RunAsync(saved, https));
        }
    }

    private bool MustWaitForBackup() => _isBackupRunning() && !_trust.PlainRefused;

    private async Task RunAsync(SavedServer saved, Uri https)
    {
        var moved = false;
        try
        {
            moved = await MoveAsync(saved, https);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _log($"Encrypted connection: failed ({exception.GetType().Name})"); // only the kind of error: its text could hold an address
        }

        bool again;
        lock (_lock)
        {
            _running = false;
            again = _again && !moved;
            _again = false;
        }

        if (moved)
        {
            await _trust.CheckNowAsync(CancellationToken.None); // "Server is on" over the new address
        }
        else if (again)
        {
            TryStart();
        }
    }

    private async Task<bool> MoveAsync(SavedServer saved, Uri https)
    {
        if ((saved.PublicKey ?? await _connector.ReadKeyAsync(https, CancellationToken.None)) is not { } key)
        {
            _log("Encrypted connection: not yet (CannotReach)");
            return false;
        }

        var answer = await _connector.ProbeAsync(https, CancellationToken.None, ServerTrust.QuestionTimeout, key);
        if (!answer.Succeeded || answer.Info!.ServerId != saved.ServerId)
        {
            _log($"Encrypted connection: not yet ({(answer.Succeeded ? "OtherServer" : answer.Problem)})");
            return false;
        }

        if (MustWaitForBackup())
        {
            TryAgainLater(); // it started meanwhile
            return false;
        }

        using var limit = new CancellationTokenSource(PlainRequestsLimit, _time);
        switch (await _connection.EncryptAsync(saved, https, limit.Token, key))
        {
            case EncryptOutcome.Done:
                _log("Encrypted connection: on");
                return true;
            case EncryptOutcome.Busy:
                _log("Encrypted connection: later, the app is loading");
                TryAgainLater();
                return false;
            default:
                return false; // the person chose another server or address meanwhile
        }
    }
}
