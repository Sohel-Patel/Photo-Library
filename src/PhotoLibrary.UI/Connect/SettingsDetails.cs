using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.UI.Connect;

/// <summary>What the Settings tab shows for the two things that need the server: who is logged in, and "Your storage" (task 5.5).</summary>
/// <param name="UserName">"Logged in as <c>UserName</c>", or null when it is not known (yet).</param>
/// <param name="UserChecking">True: show "Checking who is logged in…" (the answer is on its way and the server is not known to be off).</param>
/// <param name="Storage">The storage bar and its lines, or null. Only while the server is on.</param>
/// <param name="RoomChecking">True: show "Checking free space…" (the server is on and the answer is on its way).</param>
public sealed record SettingsView(string? UserName, bool UserChecking, StorageView? Storage, bool RoomChecking);

/// <summary>
/// The server part of the Settings tab (T20, finding 1). The page must open at once, also when the server is off: before, it waited for
/// <c>auth/me</c> and <c>server/status</c> before it drew anything, and with a server that had just gone quiet that took 30 to 40 seconds.
/// Now <see cref="Start"/> only STARTS the two questions and returns; the page draws at once with "Checking…" and is told by
/// <see cref="Changed"/> when an answer came. Nothing is cancelled when the server turns out to be off (a cancelled request could cut a
/// token refresh in half); the page simply stops saying "Checking…" as soon as the status watch says "off" (<see cref="View"/>).
/// </summary>
public sealed class SettingsDetails(ApiClient api, ServerStatusClient status)
{
    public const string CheckingUser = "Checking who is logged in…";
    public const string CheckingRoom = "Checking free space…";

    private readonly object _lock = new();
    private Task _loading = Task.CompletedTask;
    private bool _isLoading;
    private string? _userName;
    private StorageView? _storage;

    /// <summary>Raised (on any thread) when an answer came or the loading ended.</summary>
    public event Action? Changed;

    /// <summary>The server said the login has ended (401 after a refresh): the page goes to Login.</summary>
    public bool LoginEnded { get; private set; }

    /// <summary>True while the questions are on their way.</summary>
    public bool IsLoading
    {
        get
        {
            lock (_lock)
            {
                return _isLoading;
            }
        }
    }

    /// <summary>The questions of the last <see cref="Start"/> (for tests: wait until they are answered).</summary>
    public Task Loading
    {
        get
        {
            lock (_lock)
            {
                return _loading;
            }
        }
    }

    /// <summary>
    /// Starts asking the server who is logged in and how much room there is, and returns AT ONCE (it never waits for the server).
    /// A second call while the first is still on its way does nothing.
    /// </summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_isLoading)
            {
                return;
            }

            _isLoading = true;
            _storage = null; // no old numbers while the new ones are on their way (task 5.5)
            _loading = Task.Run(LoadAsync);
        }
    }

    /// <summary>What the page shows now, for the status the watch says.</summary>
    public SettingsView View(ServerStatus serverStatus)
    {
        lock (_lock)
        {
            var off = serverStatus == ServerStatus.Off;
            if (off)
            {
                _storage = null; // nor after the server was off: they must be asked again
            }

            return new SettingsView(
                UserName: _userName,
                UserChecking: _userName is null && _isLoading && !off,
                Storage: serverStatus == ServerStatus.On ? _storage : null,
                RoomChecking: serverStatus == ServerStatus.On && _storage is null && _isLoading);
        }
    }

    private async Task LoadAsync()
    {
        try
        {
            var user = await api.GetCurrentUserAsync(CancellationToken.None);
            if (user is null)
            {
                LoginEnded = true; // the server refused the login (it ended)
                return;
            }

            lock (_lock)
            {
                _userName = user.UserName;
            }

            Changed?.Invoke();

            var answer = await status.GetAsync(CancellationToken.None);
            lock (_lock)
            {
                _storage = answer.Ok && answer.Value is { } value ? StorageView.From(value) : null;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            // The server cannot be reached (or it is another server: AppGate tells the person). The watch says why.
        }
        finally
        {
            lock (_lock)
            {
                _isLoading = false;
            }

            Changed?.Invoke();
        }
    }
}
