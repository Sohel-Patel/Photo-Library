using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Keeps the chosen server in the app's <c>Preferences</c> (a private file of the app). Nothing secret is here: the address, the
/// server's id and its name (shown while the server is off). The login tokens are NOT here: see <c>SecureTokenStore</c>.
/// </summary>
public sealed class PreferencesServerStore : IServerStore
{
    private const string AddressKey = "server.address";
    private const string IdKey = "server.id";
    private const string NameKey = "server.name";

    public Task<SavedServer?> ReadAsync(CancellationToken cancellationToken)
    {
        var preferences = Preferences.Default;
        var address = preferences.Get(AddressKey, "");
        var id = preferences.Get(IdKey, "");
        var name = preferences.Get(NameKey, "");

        // Anything missing or damaged counts as "no server chosen": the person connects again.
        SavedServer? saved = Uri.TryCreate(address, UriKind.Absolute, out var uri) && Guid.TryParse(id, out var serverId)
            ? new SavedServer(uri, serverId, name.Length == 0 ? null : name)
            : null;
        return Task.FromResult(saved);
    }

    public Task SaveAsync(SavedServer server, CancellationToken cancellationToken)
    {
        var preferences = Preferences.Default;
        preferences.Set(AddressKey, server.Address.AbsoluteUri);
        preferences.Set(IdKey, server.ServerId.ToString("D"));
        preferences.Set(NameKey, server.ServerName ?? "");
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        var preferences = Preferences.Default;
        preferences.Remove(AddressKey);
        preferences.Remove(IdKey);
        preferences.Remove(NameKey);
        return Task.CompletedTask;
    }
}
