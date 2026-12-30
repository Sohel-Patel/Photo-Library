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
/// <param name="Encrypted">
/// True (task 5.4c): the address is an https one and the app accepts only a server with <see cref="PublicKey"/> there. Such a server is never saved
/// with a plain address again (<see cref="EncryptedOnlyRule"/>). An https address WITHOUT this (a server behind an internet name with a normal
/// certificate) is checked by Android, as before.
/// </param>
/// <param name="KeyFromFirstContact">
/// True when the app saw the key for the first time at a typed address, so nobody could check it. A QR code from the server's screen is the safe way.
/// </param>
public sealed record SavedServer(
    Uri Address, Guid ServerId, string? ServerName, string? PublicKey = null, bool KeyChanged = false, bool Encrypted = false,
    bool KeyFromFirstContact = false)
{
    /// <summary>The only key that a server at <see cref="Address"/> may show, or null when the app does not check the key there.</summary>
    public string? Pin => Encrypted ? PublicKey : null;

    /// <summary>The same server at the same address? (The name and the key do not count.)</summary>
    public bool IsSamePlace(SavedServer? other) => other is not null && other.ServerId == ServerId && other.Address == Address;
}

/// <summary>Where the app keeps the chosen server. The phone app uses its Preferences; tests use memory.</summary>
public interface IServerStore
{
    Task<SavedServer?> ReadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Saves everything in ONE step (all or nothing, also when the app is killed in the middle). For an encrypted server this also writes the mark
    /// "only encrypted from now on", with its key.
    /// </summary>
    Task SaveAsync(SavedServer server, CancellationToken cancellationToken);

    /// <summary>Forgets the server, but never a mark.</summary>
    Task DeleteAsync(CancellationToken cancellationToken);

    /// <summary>The key (base64) that this server had when the phone last used an encrypted connection with it. Null: never.</summary>
    Task<string?> ReadMarkAsync(Guid serverId, CancellationToken cancellationToken);
}

/// <summary>Somebody tried to save a plain address, or another key, for a server that the phone used encrypted before. Nothing was changed.</summary>
public sealed class EncryptedOnlyException() : InvalidOperationException(ConnectTexts.NotEncryptedAnyMore);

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
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        var saved = await store.ReadAsync(cancellationToken);

        // Address, key and mark are written in one step, so they always fit. If they ever do not, the app does not use the address: connect again.
        Current = saved is null || EncryptedOnlyRule.MaySave(saved, await store.ReadMarkAsync(saved.ServerId, cancellationToken), keyWasChecked: false)
            ? saved
            : null;
    }

    /// <summary>The key that this server had when the phone last used an encrypted connection with it, or null.</summary>
    public Task<string?> ReadMarkAsync(Guid serverId, CancellationToken cancellationToken) => store.ReadMarkAsync(serverId, cancellationToken);

    /// <summary>Raised after the saved key, or the note that it changed, was saved. The server and its address stayed the same.</summary>
    public event Action? KeyStateChanged;

    /// <param name="keyWasChecked">The key came with a QR code from the server's own screen: it may replace the key of an earlier encrypted connection.</param>
    /// <exception cref="EncryptedOnlyException">See <see cref="EncryptedOnlyRule"/>. Nothing was changed.</exception>
    public async Task SaveAsync(SavedServer server, CancellationToken cancellationToken, bool keyWasChecked = false)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!EncryptedOnlyRule.MaySave(server, await store.ReadMarkAsync(server.ServerId, cancellationToken), keyWasChecked))
            {
                throw new EncryptedOnlyException();
            }

            await store.SaveAsync(server, cancellationToken);
            Current = server;
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// A pairing or an invite did not work: the server is put back as it was before. When it was saved with a plain address and the phone has used it
    /// encrypted meanwhile, the encrypted one stays: it is the same server, and there is no way back to plain HTTP.
    /// </summary>
    public async Task PutBackAsync(SavedServer old, CancellationToken cancellationToken)
    {
        if (EncryptedOnlyRule.MaySave(old, await store.ReadMarkAsync(old.ServerId, cancellationToken), keyWasChecked: false))
        {
            await SaveAsync(old, cancellationToken);
        }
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
            if (Current is not { } current
                || change(current) is not { } next
                || !EncryptedOnlyRule.MaySave(next, await store.ReadMarkAsync(next.ServerId, cancellationToken), keyWasChecked: false))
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
