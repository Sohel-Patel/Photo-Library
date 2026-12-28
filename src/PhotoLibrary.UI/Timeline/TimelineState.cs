using PhotoLibrary.Contracts.Assets;

namespace PhotoLibrary.UI.Timeline;

/// <summary>
/// The rules of the photo grid, in plain C# so they can be tested without a browser. The page only shows this state.
/// <list type="bullet">
/// <item>It first gets the list of months (one small call) and no photos at all.</item>
/// <item>The browser tells it which months are on or near the screen (<see cref="SetNear"/>, <see cref="SetRestNear"/>).
/// Only those months load their photos, one page at a time (<see cref="LoadPendingAsync"/>).</item>
/// <item>When more than <c>maxLoadedItems</c> photos are loaded, the months far from the screen are thrown away
/// (they load again when you scroll back), so the page stays small in a library of any size.</item>
/// </list>
/// The page listens to <see cref="Changed"/> and draws again.
/// </summary>
public sealed class TimelineState(TimelineClient client, int maxLoadedItems = TimelineState.DefaultMaxLoadedItems)
{
    /// <summary>How many photos and videos may be loaded at the same time.</summary>
    public const int DefaultMaxLoadedItems = 2000;

    private readonly List<MonthState> _months = [];
    private readonly Dictionary<string, MonthState> _monthsByKey = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pinnedMonths = new(StringComparer.Ordinal);

    // Items moved to the trash during this visit. A few ids at most: the grid makes a new TimelineState each time it is shown.
    private readonly HashSet<Guid> _removedIds = [];

    // One page request at a time, for the grid loader and the viewer together.
    private readonly SemaphoreSlim _pageLock = new(1, 1);

    /// <summary>Raised whenever something the page shows has changed.</summary>
    public event Action? Changed;

    /// <summary>The months, newest first, in the order the server sent them.</summary>
    public IReadOnlyList<MonthState> Months => _months;

    /// <summary>The list of months is being asked for.</summary>
    public bool LoadingMonths { get; private set; }

    /// <summary>The list of months has arrived (it can be empty).</summary>
    public bool MonthsLoaded { get; private set; }

    /// <summary>Why the list of months could not be loaded, or null.</summary>
    public string? LoadError { get; private set; }

    /// <summary>How many items one request may move to the trash (task 5.1). Null: the server is older and cannot change many at once.</summary>
    public int? MaxAssetsPerChange { get; private set; }

    /// <summary>The library has no photos at all (as far as the server said).</summary>
    public bool IsEmpty => MonthsLoaded && _months.Count == 0;

    /// <summary>How many photos and videos are loaded now, in all months.</summary>
    public int LoadedItemCount => _months.Sum(month => month.Items.Count);

    /// <summary>Asks the server for the list of months. Call it again for "Try again".</summary>
    public async Task LoadMonthsAsync(CancellationToken cancellationToken)
    {
        LoadingMonths = true;
        LoadError = null;
        Changed?.Invoke();

        var outcome = await client.GetBucketsAsync(cancellationToken);
        LoadingMonths = false;

        if (outcome.Value is null || !outcome.Ok)
        {
            LoadError = outcome.Message ?? "The list of months could not be loaded.";
            Changed?.Invoke();
            return;
        }

        _months.Clear();
        _monthsByKey.Clear();
        foreach (var bucket in outcome.Value.Buckets)
        {
            var month = new MonthState(bucket.Month, bucket.Count);
            _months.Add(month);
            _monthsByKey[month.Key] = month;
        }

        MaxAssetsPerChange = outcome.Value.MaxAssetsPerChange;
        MonthsLoaded = true;
        Changed?.Invoke();
    }

    /// <summary>The month is on or near the screen (true) or not any more (false). Call <see cref="LoadPendingAsync"/> after.</summary>
    public void SetNear(string month, bool near)
    {
        if (_monthsByKey.TryGetValue(month, out var state) && state.IsNear != near)
        {
            state.IsNear = near;
            if (!near)
            {
                DropFarMonths();
            }
        }
    }

    /// <summary>The end of the month's loaded part is near the screen (true) or not (false). Call <see cref="LoadPendingAsync"/> after.</summary>
    public void SetRestNear(string month, bool near)
    {
        if (_monthsByKey.TryGetValue(month, out var state) && state.IsRestNear != near)
        {
            state.IsRestNear = near;
            if (!near)
            {
                DropFarMonths();
            }
        }
    }

    /// <summary>
    /// Loads what the months near the screen need, one page at a time, newest month first. Before each page it looks
    /// again at which months are near, so a quick scroll past a month loads nothing for it. A second call while
    /// the first is running returns at once: the first one will also see what changed.
    /// </summary>
    public async Task LoadPendingAsync(CancellationToken cancellationToken)
    {
        // Someone else is loading a page (this loader, or the viewer): they will look again at what is near when done.
        if (cancellationToken.IsCancellationRequested || !await _pageLock.WaitAsync(0, CancellationToken.None))
        {
            return;
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested && _months.FirstOrDefault(month => month.WantsPage) is { } next)
            {
                await LoadPageAsync(next, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The page is closed: nothing to do.
        }
        finally
        {
            _pageLock.Release();
        }
    }

    /// <summary>
    /// For the viewer: makes sure the month has loaded the item at <paramref name="index"/> (or all of its items, when
    /// the month ends before that), one page at a time. Waits for a page that is loading already (the viewer and the
    /// grid never ask for two pages together). Returns false when a page could not be loaded: the month then has an
    /// <see cref="MonthState.Error"/> (the grid shows "Try again" there). Pin the month first, so it is not thrown away.
    /// </summary>
    public async Task<bool> LoadUntilAsync(MonthState month, int index, CancellationToken cancellationToken)
    {
        await _pageLock.WaitAsync(cancellationToken);
        try
        {
            month.Error = null;
            while (!month.IsComplete && month.Items.Count <= index)
            {
                await LoadPageAsync(month, cancellationToken);
                if (month.Error is not null)
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            _pageLock.Release();
        }
    }

    /// <summary>A month the viewer is using: it is never thrown away, whatever is far from the screen. Call <see cref="Unpin"/> after.</summary>
    public void Pin(string month) => _pinnedMonths.Add(month);

    /// <summary>The month may be thrown away again when it is far from the screen.</summary>
    public void Unpin(string month)
    {
        if (_pinnedMonths.Remove(month))
        {
            DropFarMonths();
        }
    }

    /// <summary>Finds a loaded photo or video by its id. False when it is not loaded (any more).</summary>
    public bool TryFind(Guid assetId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MonthState? month, out int index)
    {
        foreach (var candidate in _months)
        {
            for (var i = 0; i < candidate.Items.Count; i++)
            {
                if (candidate.Items[i].Id == assetId)
                {
                    month = candidate;
                    index = i;
                    return true;
                }
            }
        }

        month = null;
        index = -1;
        return false;
    }

    /// <summary>
    /// A photo or video went to the trash (the server has done it): takes it out of the grid. The month has one item
    /// less, and a month with no item left disappears. Returns false when the item is not loaded here (nothing changes).
    /// </summary>
    public bool Remove(Guid assetId)
    {
        // Remembered even when the item is not loaded: a page that is on its way may still carry it (the server
        // made that page before it moved the item). The page loader leaves such items out.
        _removedIds.Add(assetId);

        if (!TryFind(assetId, out var month, out var index))
        {
            return false;
        }

        month.RemoveAt(index);
        ForgetIfEmpty(month);
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Many items went to the trash in one request (task 5.1): takes them all out at once, and the page draws only once. The ids are given per month, because a
    /// selected photo may be in a month that is not loaded any more: that month still gets the right count.
    /// </summary>
    public void RemoveMany(IReadOnlyDictionary<string, IReadOnlyCollection<Guid>> idsByMonth)
    {
        foreach (var (key, ids) in idsByMonth)
        {
            _removedIds.UnionWith(ids); // a page on its way may still carry them, see Remove
            if (_monthsByKey.TryGetValue(key, out var month))
            {
                month.RemoveMany(ids as IReadOnlySet<Guid> ?? ids.ToHashSet());
                ForgetIfEmpty(month);
            }
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Items came back from the trash (Undo; the server has done it): asks for the list of months again and loads the months they belong to again, so counts and
    /// order come from the server. What is on the screen is replaced in one step when the new pages are here, so nothing turns grey meanwhile. A month that
    /// had disappeared is there again. When the server cannot be asked, the counts are worked out here and the photos load later, like always.
    /// </summary>
    public async Task BringBackAsync(IReadOnlyDictionary<string, IReadOnlyCollection<Guid>> idsByMonth, CancellationToken cancellationToken)
    {
        await _pageLock.WaitAsync(cancellationToken);
        try
        {
            // First: or the pages that carry them would leave them out.
            foreach (var ids in idsByMonth.Values)
            {
                _removedIds.ExceptWith(ids);
            }

            var outcome = await client.GetBucketsAsync(cancellationToken);
            var buckets = outcome is { Ok: true, Value: { } value }
                ? value.Buckets
                : [.. _months.Select(month => (month.Key, month.Count))
                    .Concat(idsByMonth.Select(pair => (pair.Key, pair.Value.Count)))
                    .GroupBy(part => part.Key, part => part.Count, StringComparer.Ordinal)
                    .OrderByDescending(group => group.Key, StringComparer.Ordinal)
                    .Select(group => new Contracts.Timeline.TimelineBucket(group.Key, group.Sum()))];

            // The new pages of the months on the screen, before anything on the page changes.
            var fresh = new Dictionary<string, (List<AssetSummary> Items, string? Cursor)>(StringComparer.Ordinal);
            foreach (var (key, ids) in idsByMonth)
            {
                if (_monthsByKey.TryGetValue(key, out var month) && month.Items.Count > 0 && (month.IsNear || month.IsRestNear)
                    && await LoadAgainAsync(key, month.Items.Count + ids.Count, cancellationToken) is { } pages)
                {
                    fresh[key] = pages;
                }
            }

            var before = new Dictionary<string, MonthState>(_monthsByKey, StringComparer.Ordinal);
            _months.Clear();
            _monthsByKey.Clear();
            foreach (var bucket in buckets)
            {
                if (!before.TryGetValue(bucket.Month, out var month))
                {
                    month = new MonthState(bucket.Month, bucket.Count);
                }
                else if (idsByMonth.ContainsKey(bucket.Month))
                {
                    month.Drop();
                    month.Count = bucket.Count;
                    if (fresh.TryGetValue(bucket.Month, out var pages))
                    {
                        month.AddPage(pages.Items, pages.Cursor);
                    }
                }

                _months.Add(month);
                _monthsByKey[month.Key] = month;
            }
        }
        finally
        {
            _pageLock.Release();
        }

        Changed?.Invoke();
        await LoadPendingAsync(cancellationToken);
    }

    // At least this many items of a month from its start (fewer when it has no more). Null when a page did not come.
    private async Task<(List<AssetSummary> Items, string? Cursor)?> LoadAgainAsync(string month, int atLeast, CancellationToken cancellationToken)
    {
        var items = new List<AssetSummary>();
        string? cursor = null;
        do
        {
            var outcome = await client.GetPageAsync(month, cursor, cancellationToken);
            if (outcome is not { Ok: true, Value: { } page })
            {
                return null;
            }

            items.AddRange(page.Items.Where(item => !_removedIds.Contains(item.Id)));
            cursor = page.Items.Count == 0 ? null : page.NextCursor;
        }
        while (cursor is not null && items.Count < atLeast);

        return (items, cursor);
    }

    private void ForgetIfEmpty(MonthState month)
    {
        if (month.Count == 0 && month.Items.Count == 0)
        {
            _months.Remove(month);
            _monthsByKey.Remove(month.Key);
            _pinnedMonths.Remove(month.Key);
        }
    }

    /// <summary>"Try again" for a month that could not be loaded.</summary>
    public Task RetryMonthAsync(string month, CancellationToken cancellationToken)
    {
        if (_monthsByKey.TryGetValue(month, out var state) && state.Error is not null)
        {
            state.Error = null;
            state.Version++;
            Changed?.Invoke();
        }

        return LoadPendingAsync(cancellationToken);
    }

    /// <summary>
    /// The server is back (the status watch says so): tries again what failed, without anybody tapping "Try again". The list
    /// of months, if it could not be loaded, and every month that had an error. A month loads its photos again only when it
    /// is near the screen (like always). Nothing failed: nothing happens.
    /// </summary>
    public async Task RetryFailedAsync(CancellationToken cancellationToken)
    {
        if (LoadError is not null && !LoadingMonths)
        {
            await LoadMonthsAsync(cancellationToken);
        }

        var cleared = false;
        foreach (var month in _months.Where(month => month.Error is not null))
        {
            month.Error = null;
            month.Version++;
            cleared = true;
        }

        if (cleared)
        {
            Changed?.Invoke();
        }

        await LoadPendingAsync(cancellationToken);
    }

    private async Task LoadPageAsync(MonthState month, CancellationToken cancellationToken)
    {
        var generation = month.Generation;
        month.IsLoading = true;
        month.Version++;
        Changed?.Invoke();

        try
        {
            var outcome = await client.GetPageAsync(month.Key, month.NextCursor, cancellationToken);

            if (generation != month.Generation)
            {
                return; // the month was thrown away while the answer was on its way: this page is not wanted
            }

            if (outcome.Value is { } page && outcome.Ok)
            {
                IReadOnlyList<AssetSummary> items = page.Items;
                if (_removedIds.Count > 0)
                {
                    items = [.. page.Items.Where(item => !_removedIds.Contains(item.Id))];
                }

                month.AddPage(items, page.NextCursor, skipped: page.Items.Count - items.Count);
                DropFarMonths();
            }
            else
            {
                month.Error = outcome.Message ?? "These photos could not be loaded.";
            }
        }
        finally
        {
            month.IsLoading = false;
            month.Version++;
            Changed?.Invoke();
        }
    }

    // While too much is loaded: throws away the loaded month that is farthest from the months near the screen.
    // A month that is near is never thrown away.
    private void DropFarMonths()
    {
        var total = LoadedItemCount;
        while (total > maxLoadedItems && FindFarthestLoadedMonth() is { } farthest)
        {
            total -= farthest.Items.Count;
            farthest.Drop();
            Changed?.Invoke();
        }
    }

    private MonthState? FindFarthestLoadedMonth()
    {
        var anchors = new List<int>();
        for (var i = 0; i < _months.Count; i++)
        {
            if (_months[i].IsNear || _months[i].IsRestNear)
            {
                anchors.Add(i);
            }
        }

        MonthState? farthest = null;
        var farthestDistance = -1;
        for (var i = 0; i < _months.Count; i++)
        {
            var month = _months[i];
            if (month.Items.Count == 0 || month.IsNear || month.IsRestNear || _pinnedMonths.Contains(month.Key))
            {
                continue;
            }

            // How many months lie between this one and the nearest month on the screen. With none on the screen, all are far.
            var distance = anchors.Count == 0 ? int.MaxValue : anchors.Min(anchor => Math.Abs(anchor - i));
            if (distance >= farthestDistance) // on a tie the older month (later in the list) goes first
            {
                farthest = month;
                farthestDistance = distance;
            }
        }

        return farthest;
    }
}
