namespace PhotoLibrary.UI.Auth;

/// <summary>
/// A lock shared by all tabs of the same browser (or all windows of an app), so only one of them
/// refreshes the tokens at a time. A refresh token works only once: two tabs using the same one at
/// the same moment would make the server log the device out.
/// </summary>
public interface ICrossTabLock
{
    /// <summary>Waits for the lock. Dispose the result to let it go.</summary>
    Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken);
}

/// <summary>For apps with only one window (the phone), and for tests: no lock needed.</summary>
public sealed class NoCrossTabLock : ICrossTabLock
{
    public Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult<IAsyncDisposable>(Released.Instance);

    private sealed class Released : IAsyncDisposable
    {
        public static readonly Released Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
