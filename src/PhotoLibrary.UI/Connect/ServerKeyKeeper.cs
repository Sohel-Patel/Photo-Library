using System.Net.Http.Json;
using PhotoLibrary.Contracts.Server;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>
/// Keeps the public half of the server's key on the phone (task 4.9d), and knows whether to show "Your server's security key has changed".
/// <list type="bullet">
/// <item>The key is read ONLY from the saved address, with the member's login, after the server said "same id" (<see cref="ServerTrust"/>). Never
/// from an announcement or a found address.</item>
/// <item>It is asked once per app start. While no key is saved yet (a server that was too old), it is asked again when the app comes back to the
/// screen.</item>
/// <item>A key that is there is never replaced silently: another key only sets <see cref="SavedServer.KeyChanged"/>. The person typing or scanning
/// the address again (<see cref="ServerSwitcher"/>) saves the server without a key, and then the new key is read here.</item>
/// <item>The saved address giving the saved key again takes the note back: then only a stranger had another key.</item>
/// </list>
/// </summary>
public sealed class ServerKeyKeeper : IDisposable
{
    private readonly ServerConnection _connection;
    private readonly ServerTrust _trust;
    private readonly AuthSession _session;
    private readonly ServerStatusWatch _watch;
    private readonly HttpClient _http;
    private readonly IServerProofChecker _checker;
    private readonly object _lock = new();
    private bool _asked; // this app start has its answer
    private bool _asking; // a question is on its way
    private bool _again; // something happened meanwhile (a login, "the server is on"): look once more when it ends
    private bool _messageSeen;

    /// <param name="http">The client that pages use: it adds the login and only talks to the saved server.</param>
    public ServerKeyKeeper(
        ServerConnection connection, ServerTrust trust, AuthSession session, ServerStatusWatch watch, HttpClient http, IServerProofChecker checker)
    {
        _connection = connection;
        _trust = trust;
        _session = session;
        _watch = watch;
        _http = http;
        _checker = checker;

        trust.Answered += OnAnswered;
        session.LoginStateChanged += OnLoginStateChanged;
        watch.FreshLook += OnFreshLook;
        connection.Changed += OnConnectionChanged;
        connection.KeyStateChanged += RaiseMessageChanged;
    }

    /// <summary>The last question for the key (tests wait for it).</summary>
    public Task LastQuestion { get; private set; } = Task.CompletedTask;

    /// <summary>True: show the changed-key box. Once per app start, until the person connected again.</summary>
    public bool ShowMessage => _connection.Current is { KeyChanged: true } && !_messageSeen;

    /// <summary><see cref="ShowMessage"/> may have changed. May ring on any thread.</summary>
    public event Action? MessageChanged;

    /// <summary>The person closed the box or went on to type the address: not again in this app start.</summary>
    public void MessageSeen()
    {
        _messageSeen = true;
        RaiseMessageChanged();
    }

    public void Dispose()
    {
        _trust.Answered -= OnAnswered;
        _session.LoginStateChanged -= OnLoginStateChanged;
        _watch.FreshLook -= OnFreshLook;
        _connection.Changed -= OnConnectionChanged;
        _connection.KeyStateChanged -= RaiseMessageChanged;
    }

    private void OnAnswered(TrustAnswer answer)
    {
        if (answer == TrustAnswer.Verified)
        {
            if (_connection.Current is { Encrypted: true, KeyChanged: true } saved)
            {
                // It answered over a connection that only the saved key can open: whoever had another key was a stranger.
                _ = _connection.SaveKeyStateAsync(saved, saved.PublicKey, keyChanged: false, CancellationToken.None);
            }

            AskIfNeeded();
        }
    }

    private void OnLoginStateChanged()
    {
        AskAgainWhenNoKey();
        if (_trust.IsVerified)
        {
            AskIfNeeded();
        }
    }

    private void OnFreshLook() => AskAgainWhenNoKey();

    private void OnConnectionChanged()
    {
        AskAgainWhenNoKey();
        if (_connection.Current is { KeyChanged: false })
        {
            _messageSeen = false; // connected again: a later change is news
        }

        RaiseMessageChanged();
    }

    private void RaiseMessageChanged() => MessageChanged?.Invoke();

    private void AskAgainWhenNoKey()
    {
        if (_connection.Current is { PublicKey: null })
        {
            lock (_lock)
            {
                _asked = false;
            }
        }
    }

    private void AskIfNeeded()
    {
        lock (_lock)
        {
            if (_asking)
            {
                _again = true;
                return;
            }

            if (!_asked)
            {
                _asking = true;
                LastQuestion = Task.Run(AskUntilAnsweredAsync);
            }
        }
    }

    private async Task AskUntilAnsweredAsync()
    {
        while (true)
        {
            lock (_lock)
            {
                _again = false;
                _asked = true;
            }

            await AskAsync();
            lock (_lock)
            {
                if (_asked || !_again)
                {
                    _asking = false;
                    return;
                }
            }
        }
    }

    private async Task AskAsync()
    {
        try
        {
            if (_connection.Current is not { } saved || !await _session.IsLoggedInAsync(CancellationToken.None))
            {
                Forget();
                return;
            }

            using var response = await _http.GetAsync("api/v1/server/key", CancellationToken.None);
            if (!response.IsSuccessStatusCode)
            {
                return; // an old server, or one that cannot read its key file
            }

            var answer = await response.Content.ReadFromJsonAsync<ServerKeyResponse>(CancellationToken.None);
            if (answer?.PublicKey is not { Length: > 0 } key || !_checker.IsUsableKey(key))
            {
                return;
            }

            var text = Convert.ToBase64String(key);
            var changed = saved.PublicKey is not null && saved.PublicKey != text;
            if (saved.PublicKey is not null && changed == saved.KeyChanged)
            {
                return; // nothing new
            }

            if (await _connection.SaveKeyStateAsync(saved, saved.PublicKey ?? text, changed, CancellationToken.None))
            {
                lock (_lock)
                {
                    _asked = true; // "ask again, there is no key yet" may have come while this question was on its way
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Forget(); // the server went off meanwhile: the next "it is on" asks again
        }
    }

    private void Forget()
    {
        lock (_lock)
        {
            _asked = false;
        }
    }
}
