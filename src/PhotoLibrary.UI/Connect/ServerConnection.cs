namespace PhotoLibrary.UI.Connect;

/// <summary>The server the app is connected to: where it is, which server it is, and its name (to show while it is off).</summary>
/// <param name="Address">The clean address, for example <c>http://192.168.1.20:5080/</c>.</param>
/// <param name="ServerId">The server's id from <c>server/info</c>: the same server keeps it when its address changes.</param>
/// <param name="ServerName">The name the owner gave the server in the setup wizard.</param>
public sealed record SavedServer(Uri Address, Guid ServerId, string? ServerName);

/// <summary>Where the app keeps the chosen server. The phone app uses its Preferences; tests use memory.</summary>
public interface IServerStore
{
    Task<SavedServer?> ReadAsync(CancellationToken cancellationToken);

    Task SaveAsync(SavedServer server, CancellationToken cancellationToken);

    Task DeleteAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The server the app talks to RIGHT NOW. On the web the server is where the page came from and never changes; in the phone
/// app the person types the address and can change it. <see cref="ServerAddressHandler"/> reads <see cref="Address"/> for
/// every request, so a new address is used by the very next request.
/// </summary>
public sealed class ServerConnection(IServerStore store)
{
    public SavedServer? Current { get; private set; }

    public Uri? Address => Current?.Address;

    /// <summary>Raised after the chosen server was saved or forgotten.</summary>
    public event Action? Changed;

    /// <summary>Reads the saved server (call it when the app starts, before the first request).</summary>
    public async Task LoadAsync(CancellationToken cancellationToken) =>
        Current = await store.ReadAsync(cancellationToken);

    public async Task SaveAsync(SavedServer server, CancellationToken cancellationToken)
    {
        await store.SaveAsync(server, cancellationToken);
        Current = server;
        Changed?.Invoke();
    }

    public async Task ForgetAsync(CancellationToken cancellationToken)
    {
        await store.DeleteAsync(cancellationToken);
        Current = null;
        Changed?.Invoke();
    }
}
