using Microsoft.JSInterop;
using PhotoLibrary.UI.Auth;

namespace PhotoLibrary.Web.Auth;

/// <summary>
/// The lock that all tabs of this browser share (navigator.locks, see wwwroot/js/cross-tab-lock.js).
/// Where the browser has no navigator.locks (plain http on the home network), it works without a lock.
/// </summary>
public sealed class BrowserCrossTabLock(IJSRuntime js) : ICrossTabLock, IAsyncDisposable
{
    private IJSObjectReference? _module;

    public async Task<IAsyncDisposable> AcquireAsync(string name, CancellationToken cancellationToken)
    {
        _module ??= await js.InvokeAsync<IJSObjectReference>("import", cancellationToken, "./js/cross-tab-lock.js");
        var handle = await _module.InvokeAsync<IJSObjectReference?>("acquire", cancellationToken, name);
        return handle is null ? new NoLock() : new HeldLock(handle);
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is not null)
        {
            await _module.DisposeAsync();
        }
    }

    private sealed class HeldLock(IJSObjectReference handle) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await handle.InvokeVoidAsync("release");
            await handle.DisposeAsync();
        }
    }

    private sealed class NoLock : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
