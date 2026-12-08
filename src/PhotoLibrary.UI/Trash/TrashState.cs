using PhotoLibrary.Contracts.Trash;

namespace PhotoLibrary.UI.Trash;

/// <summary>
/// The rules of the Trash page, in plain C# so they can be tested without a browser. The page only shows this state.
/// <list type="bullet">
/// <item>It loads the trash page by page (<see cref="LoadAsync"/>, <see cref="ShowMoreAsync"/>); the trash is usually small.</item>
/// <item>An item can be restored or deleted forever; the whole trash can be emptied. The page asks "Are you sure?" before
/// the two deleting actions, this class only does what it is told.</item>
/// <item>An item leaves the list only when the server has said yes (or said that it is gone already).</item>
/// </list>
/// The page listens to <see cref="Changed"/> and draws again.
/// </summary>
public sealed class TrashState(TrashClient client)
{
    private readonly List<TrashItem> _items = [];
    private readonly HashSet<Guid> _busy = [];
    private string? _nextCursor;

    /// <summary>Raised whenever something the page shows has changed.</summary>
    public event Action? Changed;

    /// <summary>The items loaded so far, the item moved to the trash last first.</summary>
    public IReadOnlyList<TrashItem> Items => _items;

    /// <summary>How many items the whole trash has (also the ones that are not loaded yet).</summary>
    public int TotalCount { get; private set; }

    /// <summary>Items are deleted forever this many days after they were moved to the trash (the server's setting).</summary>
    public int TrashDays { get; private set; }

    /// <summary>The first page has arrived (the list can be empty).</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>A page is being asked for.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>"Empty trash" is being done.</summary>
    public bool IsEmptying { get; private set; }

    /// <summary>The trash is known to be empty.</summary>
    public bool IsEmpty => IsLoaded && TotalCount == 0 && _items.Count == 0;

    /// <summary>There are more items on the server than loaded: the page shows "Show more".</summary>
    public bool HasMore => _nextCursor is not null;

    /// <summary>Why the trash could not be loaded, or null. The page shows it with "Try again".</summary>
    public string? LoadError { get; private set; }

    /// <summary>Why the last Restore, Delete forever or Empty trash did not work, or null. The list is as it was.</summary>
    public string? ActionError { get; private set; }

    /// <summary>Restore or Delete forever of this item is being done. The page disables its buttons.</summary>
    public bool IsBusy(Guid assetId) => _busy.Contains(assetId);

    /// <summary>Loads the first page again. Also "Try again" after an error.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        LoadError = null;
        Changed?.Invoke();

        var outcome = await client.GetPageAsync(cursor: null, cancellationToken);
        IsLoading = false;

        if (outcome.Value is not { } page || !outcome.Ok)
        {
            LoadError = outcome.Message ?? "The trash could not be loaded.";
            Changed?.Invoke();
            return;
        }

        _items.Clear();
        _items.AddRange(page.Items);
        _nextCursor = page.NextCursor;
        TotalCount = page.TotalCount;
        TrashDays = page.TrashDays;
        IsLoaded = true;
        Changed?.Invoke();
    }

    /// <summary>Loads the next page and adds it at the end of the list.</summary>
    public async Task ShowMoreAsync(CancellationToken cancellationToken)
    {
        if (IsLoading || _nextCursor is null)
        {
            return;
        }

        IsLoading = true;
        LoadError = null;
        Changed?.Invoke();

        var outcome = await client.GetPageAsync(_nextCursor, cancellationToken);
        IsLoading = false;

        if (outcome.Value is not { } page || !outcome.Ok)
        {
            LoadError = outcome.Message ?? "The trash could not be loaded.";
            Changed?.Invoke();
            return;
        }

        // An item may be on the list already (the list was loaded again meanwhile): never show one twice.
        var known = _items.Select(item => item.Asset.Id).ToHashSet();
        _items.AddRange(page.Items.Where(item => !known.Contains(item.Asset.Id)));
        _nextCursor = page.NextCursor;
        TotalCount = page.TotalCount;
        TrashDays = page.TrashDays;
        Changed?.Invoke();
    }

    /// <summary>
    /// The server is back (the status watch says so): tries again what failed to load, without anybody tapping "Try again".
    /// The first page if it never arrived, else the next page. Nothing failed: nothing happens. (A Restore or Delete that failed
    /// is not repeated by itself: the person decides.)
    /// </summary>
    public Task RetryFailedAsync(CancellationToken cancellationToken)
    {
        if (LoadError is null)
        {
            return Task.CompletedTask;
        }

        return IsLoaded ? ShowMoreAsync(cancellationToken) : LoadAsync(cancellationToken);
    }

    /// <summary>Brings the item back into the timeline. It leaves the list when the server has done it.</summary>
    public async Task RestoreAsync(Guid assetId, CancellationToken cancellationToken)
    {
        if (!StartWorkOn(assetId))
        {
            return;
        }

        try
        {
            var outcome = await client.RestoreAsync(assetId, cancellationToken);
            if (outcome.Ok || outcome.StatusCode == 404)
            {
                RemoveFromList(assetId); // 404: it is not in this trash any more (deleted forever elsewhere)
            }
            else if (outcome.IsConflict)
            {
                // "Being deleted forever" or "its file is gone": the server's list is the truth. Say why, then load it again.
                ActionError = outcome.Message;
                _busy.Remove(assetId);
                await LoadAsync(cancellationToken);
                return;
            }
            else
            {
                ActionError = outcome.CannotReach ? outcome.Message : "Could not restore this item. Try again.";
            }
        }
        finally
        {
            FinishWorkOn(assetId);
        }
    }

    /// <summary>Deletes the item forever (the page has asked "Are you sure?"). It leaves the list when the server has done it.</summary>
    public async Task DeleteForeverAsync(Guid assetId, CancellationToken cancellationToken)
    {
        if (!StartWorkOn(assetId))
        {
            return;
        }

        try
        {
            var outcome = await client.DeleteForeverAsync(assetId, cancellationToken);
            if (outcome.Ok || outcome.StatusCode == 404)
            {
                RemoveFromList(assetId); // 404: it is gone already
            }
            else
            {
                ActionError = outcome.CannotReach ? outcome.Message : "Could not delete this item. Try again.";
            }
        }
        finally
        {
            FinishWorkOn(assetId);
        }
    }

    /// <summary>Deletes everything in the trash forever (the page has asked "Are you sure?").</summary>
    public async Task EmptyAsync(CancellationToken cancellationToken)
    {
        if (IsEmptying)
        {
            return;
        }

        IsEmptying = true;
        ActionError = null;
        Changed?.Invoke();

        try
        {
            var outcome = await client.EmptyAsync(cancellationToken);
            if (outcome.Ok)
            {
                // Everything was marked at once, so the server's list is empty now (the files go in the background).
                _items.Clear();
                _nextCursor = null;
                TotalCount = 0;
            }
            else
            {
                ActionError = outcome.CannotReach ? outcome.Message : "Could not empty the trash. Try again.";
            }
        }
        finally
        {
            IsEmptying = false;
            Changed?.Invoke();
        }
    }

    // One action per item at a time: a second click on the same button does nothing.
    private bool StartWorkOn(Guid assetId)
    {
        if (IsEmptying || !_busy.Add(assetId))
        {
            return false;
        }

        ActionError = null;
        Changed?.Invoke();
        return true;
    }

    private void FinishWorkOn(Guid assetId)
    {
        _busy.Remove(assetId);
        Changed?.Invoke();
    }

    private void RemoveFromList(Guid assetId)
    {
        var index = _items.FindIndex(item => item.Asset.Id == assetId);
        if (index >= 0)
        {
            _items.RemoveAt(index);
            TotalCount = Math.Max(_items.Count, TotalCount - 1);
        }
    }
}
