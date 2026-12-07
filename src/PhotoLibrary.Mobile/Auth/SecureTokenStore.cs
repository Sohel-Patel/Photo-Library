using System.Text.Json;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.Mobile.Auth;

/// <summary>
/// Keeps the login tokens in the phone's secure storage: encrypted with a key in the Android Keystore that never leaves the
/// phone. (The web app uses localStorage; the app must not use <c>Preferences</c> for tokens: that file is not encrypted.)
/// The pair is one JSON text under one key. The password is never kept.
/// </summary>
public sealed class SecureTokenStore : ITokenStore
{
    private const string Key = "photolibrary.tokens";

    public async Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var json = await SecureStorage.Default.GetAsync(Key);
            return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<StoredTokens>(json);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // On some phones the Keystore key is lost (after a system update, or a changed screen lock) and the saved text can no
            // longer be read. That must not crash the app: forget it and the person logs in again.
            SecureStorage.Default.Remove(Key);
            return null;
        }
    }

    public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken) =>
        SecureStorage.Default.SetAsync(Key, JsonSerializer.Serialize(tokens));

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        SecureStorage.Default.Remove(Key);
        return Task.CompletedTask;
    }
}
