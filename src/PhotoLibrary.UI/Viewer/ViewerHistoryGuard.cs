using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.UI.Viewer;

/// <summary>
/// Keeps the browser history clean when the page changes while the photo viewer is open (task 3.3d, item b).
/// <para>
/// Opening the viewer adds one history entry (<c>/#viewer</c>); the viewer's own close button, Esc and Back remove it again. But
/// when the page changes by itself under an open viewer (the login ended, or a different server answers at the saved address), the
/// app goes to another page with <c>replace: true</c>. That replaces the viewer's entry, and the entry below it (the Photos page) is
/// left behind: Back on the new page walks into it, so the person has to press Back twice.
/// </para>
/// <para>
/// The fix is to take the viewer's entry away FIRST. While a viewer entry exists, a move to another page is held for a moment: the
/// guard goes one step back in the history (that is what closes the viewer) and, when the browser says the address changed, makes
/// the same move again, as a replace. The result is one history entry, so one Back press is enough.
/// </para>
/// A move inside the same page (our own <c>#viewer</c> push, Back from the viewer) is never held. The guard is plain C# on top of
/// <see cref="NavigationManager"/>, so it is tested without a browser.
/// </summary>
public sealed class ViewerHistoryGuard : IDisposable
{
    private readonly NavigationManager _navigation;
    private readonly Func<bool> _viewerEntryExists;
    private readonly Func<Task> _goBack;
    private readonly TimeSpan _maxWait;
    private readonly IDisposable _registration;
    private string? _target; // the address we are making again after the step back: it passes the guard at once
    private bool _disposed;

    /// <param name="navigation">The page's navigation manager.</param>
    /// <param name="viewerEntryExists">True while the address carries the viewer's own history entry.</param>
    /// <param name="goBack">One step back in the browser history (<c>history.back()</c>).</param>
    /// <param name="maxWait">How long to wait for the browser to answer the step back. After that the move is made anyway.</param>
    public ViewerHistoryGuard(NavigationManager navigation, Func<bool> viewerEntryExists, Func<Task> goBack, TimeSpan maxWait)
    {
        _navigation = navigation;
        _viewerEntryExists = viewerEntryExists;
        _goBack = goBack;
        _maxWait = maxWait;
        _registration = navigation.RegisterLocationChangingHandler(OnLocationChanging);
    }

    private ValueTask OnLocationChanging(LocationChangingContext context)
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        if (_target is not null && string.Equals(_target, context.TargetLocation, StringComparison.Ordinal))
        {
            _target = null; // our own second try: let it through
            return ValueTask.CompletedTask;
        }

        if (!_viewerEntryExists() || !IsOtherPage(context.TargetLocation))
        {
            return ValueTask.CompletedTask;
        }

        context.PreventNavigation();
        _ = LeaveAsync(context.TargetLocation, context.HistoryEntryState);
        return ValueTask.CompletedTask;
    }

    // The target is another page of this app (not the same page with another #fragment, and not another site).
    private bool IsOtherPage(string target)
    {
        try
        {
            // The target can be a plain "login" (the phone app passes it as typed): make it a full address first.
            var from = BackButtonRules.NormalPath(_navigation.ToBaseRelativePath(_navigation.Uri));
            var to = BackButtonRules.NormalPath(_navigation.ToBaseRelativePath(_navigation.ToAbsoluteUri(target).AbsoluteUri));
            return from != to;
        }
        catch (ArgumentException)
        {
            return false; // an address outside the app: not ours to hold
        }
    }

    private async Task LeaveAsync(string target, string? state)
    {
        var addressChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, LocationChangedEventArgs e) => addressChanged.TrySetResult();

        _navigation.LocationChanged += OnChanged;
        try
        {
            await _goBack();
            await Task.WhenAny(addressChanged.Task, Task.Delay(_maxWait));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The step back did not work (the page is going away): the move is still made, with the entry left behind.
        }
        finally
        {
            _navigation.LocationChanged -= OnChanged;
        }

        if (_disposed)
        {
            return;
        }

        _target = target;
        _navigation.NavigateTo(target, new NavigationOptions { ReplaceHistoryEntry = true, HistoryEntryState = state });
    }

    public void Dispose()
    {
        _disposed = true;
        _registration.Dispose();
    }
}
