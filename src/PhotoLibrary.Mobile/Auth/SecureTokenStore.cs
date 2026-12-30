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

    public async Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken)
    {
        await SecureStorage.Default.SetAsync(Key, JsonSerializer.Serialize(tokens));
        WriteToDiskNow();
    }

    /// <summary>
    /// MAUI only tells Android to write the file "soon". A refresh token works once, so the new one must not be lost when Android ends the app in the
    /// next moment (task 5.3c): an empty Commit on the same file waits until everything before it is on the disk.
    /// </summary>
    private static void WriteToDiskNow()
    {
#if ANDROID
        var file = $"{AppInfo.Current.PackageName}.microsoft.maui.essentials.preferences"; // SecureStorage's own file name
        Android.App.Application.Context.GetSharedPreferences(file, Android.Content.FileCreationMode.Private)?.Edit()?.Commit();
#endif
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        SecureStorage.Default.Remove(Key);
        return Task.CompletedTask;
    }
}
