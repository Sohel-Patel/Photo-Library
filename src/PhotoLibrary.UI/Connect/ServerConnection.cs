namespace PhotoLibrary.UI.Connect;

/// <summary>The server the app is connected to: where it is, which server it is, and its name (to show while it is off).</summary>
/// <param name="Address">The clean address, for example <c>http://192.168.1.20:5080/</c>.</param>
/// <param name="ServerId">The server's id from <c>server/info</c>: the same server keeps it when its address changes.</param>
/// <param name="ServerName">The name the owner gave the server in the setup wizard.</param>
/// <param name="PublicKey">
/// The public half of the server's key (task 4.9d, base64), or null while the app has not read it yet. It lets the app check a server
/// that it finds at another address. It is not a secret.
/// </param>
/// <param name="KeyChanged">
/// True after a server with this id used another key. The app then never looks for the server by itself, until the person types or scans
/// the address again.
/// </param>
public sealed record SavedServer(Uri Address, Guid ServerId, string? ServerName, string? PublicKey = null, bool KeyChanged = false)
{
    /// <summary>The same server at the same address? (The name and the key do not count.)</summary>
    public bool IsSamePlace(SavedServer? other) => other is not null && other.ServerId == ServerId && other.Address == Address;
}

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
    // One change at a time: "the person typed an address" and "the app found the server" must not mix.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SavedServer? Current { get; private set; }

    public Uri? Address => Current?.Address;

    /// <summary>Raised after the chosen server was saved or forgotten.</summary>
    public event Action? Changed;

    /// <summary>Reads the saved server (call it when the app starts, before the first request).</summary>
    public async Task LoadAsync(CancellationToken cancellationToken) =>
        Current = await store.ReadAsync(cancellationToken);

    /// <summary>Raised after the saved key, or the note that it changed, was saved. The server and its address stayed the same.</summary>
    public event Action? KeyStateChanged;

    public async Task SaveAsync(SavedServer server, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await store.SaveAsync(server, cancellationToken);
            Current = server;
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    public async Task ForgetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await store.DeleteAsync(cancellationToken);
            Current = null;
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// The app found the same server at a new address (task 4.9d). Saves the address ONLY if <paramref name="expected"/> is still exactly the
    /// saved server: an address that the person typed meanwhile wins. The id, the name and the key stay. False: nothing was changed.
    /// </summary>
    public async Task<bool> MoveAsync(SavedServer expected, Uri newAddress, CancellationToken cancellationToken)
    {
        if (!await ChangeAsync(current => current == expected ? current with { Address = newAddress } : null, cancellationToken))
        {
            return false;
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Saves the key (or the note that it changed) if <paramref name="expected"/> is still the saved server at the same address.
    /// <see cref="Changed"/> is not raised: the app still talks to the same place. False: nothing was changed.
    /// </summary>
    public async Task<bool> SaveKeyStateAsync(SavedServer expected, string? publicKey, bool keyChanged, CancellationToken cancellationToken)
    {
        if (!await ChangeAsync(
                current => current.IsSamePlace(expected) && current.PublicKey == expected.PublicKey
                    ? current with { PublicKey = publicKey, KeyChanged = keyChanged }
                    : null,
                cancellationToken))
        {
            return false;
        }

        KeyStateChanged?.Invoke();
        return true;
    }

    private async Task<bool> ChangeAsync(Func<SavedServer, SavedServer?> change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (Current is not { } current || change(current) is not { } next)
            {
                return false;
            }

            await store.SaveAsync(next, cancellationToken);
            Current = next;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }
}
