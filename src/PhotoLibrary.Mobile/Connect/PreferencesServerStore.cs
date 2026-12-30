using Android.Content;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.Connect;

/// <summary>
/// Keeps the chosen server in the app's <c>Preferences</c> (a private file of the app). Nothing secret is here: the address, the
/// server's id, its name (shown while the server is off) and the public half of its key (task 4.9d: it can check a proof, never make one). The login tokens are NOT here: see <c>SecureTokenStore</c>.
/// <para>
/// Since task 5.4c everything is written in ONE step (<see cref="OneSave"/>): the https address, the key and the mark "encrypted only" belong together,
/// and an app that is killed in the middle must find either all of the old or all of the new. The mark (<see cref="MarkKey"/>) is kept per server id
/// and stays when the server is forgotten (log out, "Change server").
/// </para>
/// </summary>
public sealed class PreferencesServerStore : IServerStore
{
    private const string AddressKey = "server.address";
    private const string IdKey = "server.id";
    private const string NameKey = "server.name";
    private const string PublicKeyKey = "server.key";
    private const string KeyChangedKey = "server.key-changed";
    private const string EncryptedKey = "server.encrypted";
    private const string KeyFromFirstContactKey = "server.key-from-first-contact";

    private static string MarkKey(Guid serverId) => $"server.encrypted-only.{serverId:N}";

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
                preferences.Get(KeyChangedKey, false),
                preferences.Get(EncryptedKey, false),
                preferences.Get(KeyFromFirstContactKey, false))
            : null;
        return Task.FromResult(saved);
    }

    public Task<string?> ReadMarkAsync(Guid serverId, CancellationToken cancellationToken) =>
        Task.FromResult(Preferences.Default.Get<string?>(MarkKey(serverId), null)); // also a damaged one: then no key fits it, and nothing is sent

    public Task SaveAsync(SavedServer server, CancellationToken cancellationToken)
    {
        using var preferences = new OneSave();
        preferences.Set(AddressKey, server.Address.AbsoluteUri);
        preferences.Set(IdKey, server.ServerId.ToString("D"));
        preferences.Set(NameKey, server.ServerName ?? "");
        preferences.Set(PublicKeyKey, server.PublicKey ?? "");
        preferences.Set(KeyChangedKey, server.KeyChanged);
        preferences.Set(EncryptedKey, server.Encrypted);
        preferences.Set(KeyFromFirstContactKey, server.KeyFromFirstContact);
        if (server.Pin is { } key)
        {
            preferences.Set(MarkKey(server.ServerId), key);
        }

        preferences.Commit();
        return Task.CompletedTask;
    }

    private static bool IsBase64(string text) => text.Length > 0 && Convert.TryFromBase64String(text, new byte[text.Length], out _);

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        // The marks stay: "never back to plain HTTP" also counts for a server that is chosen again later.
        using var preferences = new OneSave();
        preferences.Remove(AddressKey);
        preferences.Remove(IdKey);
        preferences.Remove(NameKey);
        preferences.Remove(PublicKeyKey);
        preferences.Remove(KeyChangedKey);
        preferences.Remove(EncryptedKey);
        preferences.Remove(KeyFromFirstContactKey);
        preferences.Commit();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Several values of the app's Preferences in one step. MAUI's own <c>Preferences.Set</c> writes each value for itself; Android's editor writes
    /// all of them or none. It is the same file (<c>&lt;package&gt;_preferences</c>), so values of an older app version are still there.
    /// </summary>
    private sealed class OneSave : IDisposable
    {
        private readonly ISharedPreferences _file;
        private readonly ISharedPreferencesEditor _editor;

        public OneSave()
        {
            var context = Android.App.Application.Context;
            _file = context.GetSharedPreferences($"{context.PackageName}_preferences", FileCreationMode.Private)
                ?? throw new InvalidOperationException("Android gave no place for the settings.");
            _editor = _file.Edit() ?? throw new InvalidOperationException("Android gave no place for the settings.");
        }

        public void Set(string key, string value) => _editor.PutString(key, value);

        public void Set(string key, bool value) => _editor.PutBoolean(key, value);

        public void Remove(string key) => _editor.Remove(key);

        /// <summary>Waits until the file is really written. An error is thrown: the app must not go on as if the new values were saved.</summary>
        public void Commit()
        {
            if (!_editor.Commit())
            {
                throw new IOException("The phone could not save the server's address.");
            }
        }

        public void Dispose()
        {
            _editor.Dispose();
            _file.Dispose();
        }
    }
}
