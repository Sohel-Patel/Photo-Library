namespace PhotoLibrary.UI.Auth;

/// <summary>
/// Where the app keeps the token pair. The web app uses the browser's localStorage (shared by all tabs);
/// the phone app will use the phone's secure storage.
/// </summary>
public interface ITokenStore
{
    /// <summary>The saved pair, or null when nobody is logged in.</summary>
    Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken);

    Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken);

    Task DeleteAsync(CancellationToken cancellationToken);
}
