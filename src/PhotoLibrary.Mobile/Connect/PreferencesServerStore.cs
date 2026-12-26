using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Keeps the chosen server in the app's <c>Preferences</c> (a private file of the app). Nothing secret is here: the address, the
/// server's id, its name (shown while the server is off) and the public half of its key (task 4.9d: it can check a proof, never make one). The login tokens are NOT here: see <c>SecureTokenStore</c>.
/// </summary>
public sealed class PreferencesServerStore : IServerStore
{
    private const string AddressKey = "server.address";
    private const string IdKey = "server.id";
    private const string NameKey = "server.name";
    private const string PublicKeyKey = "server.key";
    private const string KeyChangedKey = "server.key-changed";

    public Task<SavedServer?> ReadAsync(CancellationToken cancellationToken)
    {
        var preferences = Preferences.Default;
        var address = preferences.Get(AddressKey, "");
        var id = preferences.Get(IdKey, "");
        var name = preferences.Get(NameKey, "");
        var publicKey = preferences.Get(PublicKeyKey, "");

        // Anything missing or damaged counts as "no server chosen": the person connects again.
        SavedServer? saved = Uri.TryCreate(address, UriKind.Absolute, out var uri) && Guid.TryParse(id, out var serverId)
            ? new SavedServer(
                uri, serverId, name.Length == 0 ? null : name,
                IsBase64(publicKey) ? publicKey : null, // a damaged key counts as "no key yet"
                preferences.Get(KeyChangedKey, false))
            : null;
        return Task.FromResult(saved);
    }

    public Task SaveAsync(SavedServer server, CancellationToken cancellationToken)
    {
        var preferences = Preferences.Default;
        preferences.Set(AddressKey, server.Address.AbsoluteUri);
        preferences.Set(IdKey, server.ServerId.ToString("D"));
        preferences.Set(NameKey, server.ServerName ?? "");
        preferences.Set(PublicKeyKey, server.PublicKey ?? "");
        preferences.Set(KeyChangedKey, server.KeyChanged);
        return Task.CompletedTask;
    }

    private static bool IsBase64(string text) => text.Length > 0 && Convert.TryFromBase64String(text, new byte[text.Length], out _);

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        var preferences = Preferences.Default;
        preferences.Remove(AddressKey);
        preferences.Remove(IdKey);
        preferences.Remove(NameKey);
        preferences.Remove(PublicKeyKey);
        preferences.Remove(KeyChangedKey);
        return Task.CompletedTask;
    }
}
