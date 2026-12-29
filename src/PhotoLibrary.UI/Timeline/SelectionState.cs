using System.Globalization;

namespace PhotoLibrary.UI.Timeline;

/// <summary>How much of a month is selected (the checkbox on the month header).</summary>
public enum MonthSelection
{
    None,
    Some,
    All,
}

/// <summary>
/// What changed in the selection: only the changes, never the whole list. The page passes it to <c>selection.js</c>, which marks
/// just these cells, so no month is drawn again while a person selects.
/// </summary>
/// <param name="On">Selection mode is on (after this change).</param>
/// <param name="Added">These are selected now and were not before.</param>
/// <param name="Removed">These were selected and are not any more.</param>
public sealed record SelectionChange(bool On, IReadOnlyList<Guid> Added, IReadOnlyList<Guid> Removed);

/// <summary>
/// The rules of selecting many photos in the grid (task 5.1), in plain C# so they can be tested without a browser. The script only tells it what
/// the mouse or the keyboard did, and paints what it answers (<see cref="Painted"/>).
/// <list type="bullet">
/// <item>It holds ids, sorted by month. A month that is thrown away because it is far from the screen keeps its selection.</item>
/// <item>Only ids that came in the logged-in person's own pages can be selected, and at most <see cref="Limit"/> of them.</item>
/// <item>It lives as long as the grid: leaving the page or logging out ends it.</item>
/// </list>
/// </summary>
public sealed class SelectionState(TimelineState timeline)
{
    private readonly Dictionary<string, HashSet<Guid>> _byMonth = new(StringComparer.Ordinal);
    private (string Month, Guid Id)? _last; // the last clicked photo: a range starts here
    private CancellationTokenSource? _loading;
    private Drag? _drag; // a finger is down after the long press

    // Where the drag began, what was selected before it, what it has changed itself (id and month: selected, or taken out when Deselects), the months that
    // must stay loaded meanwhile, and the mode: a drag that starts on a selected photo takes the range OUT (like Google Photos).
    private sealed record Drag(string Month, Guid Id, HashSet<Guid> Before, Dictionary<Guid, string> Range, HashSet<string> Pinned, bool Deselects);

    /// <summary>Something the bar or a month header shows has changed.</summary>
    public event Action? Changed;

    /// <summary>These cells must be marked or unmarked.</summary>
    public event Action<SelectionChange>? Painted;

    /// <summary>The server can change many items at once, and there are photos. If not, the page offers no selection at all.</summary>
    public bool IsOffered => Limit > 0 && timeline.MonthsLoaded && !timeline.IsEmpty;

    /// <summary>How many items may be selected (the server says it; 0: an older server that cannot do it).</summary>
    public int Limit => timeline.MaxAssetsPerChange ?? 0;

    /// <summary>Selection mode is on. It can be on with nothing selected (the Select button).</summary>
    public bool IsOn { get; private set; }

    public int Count { get; private set; }

    /// <summary>The photos of a range or a month are being loaded ("Selecting…"). Other clicks wait; Esc and Cancel stop it.</summary>
    public bool IsLoading => _loading is not null;

    /// <summary>The selected items are being deleted (or the question is open): the selection must not change now.</summary>
    public bool IsFrozen { get; private set; }

    /// <summary>A finger is selecting a range (long press and drag): the count is read to screen readers only when it goes up.</summary>
    public bool IsDragging => _drag is not null;

    /// <summary>The finger's drag started on a selected photo, so it takes the range out of the selection (the count goes down).</summary>
    public bool IsDeselecting => _drag is { Deselects: true };

    /// <summary>A calm sentence for the bar (the limit, or photos that could not be loaded), or null.</summary>
    public string? Note { get; private set; }

    /// <summary>"12 selected".</summary>
    public string CountText => string.Create(CultureInfo.InvariantCulture, $"{Count:N0} selected");

    /// <summary>"You can select up to 1,000 items at a time."</summary>
    public string LimitText => string.Create(CultureInfo.InvariantCulture, $"You can select up to {Limit:N0} items at a time.");

    public const string LoadFailedText = "Some photos could not be loaded, so nothing was added. Please try again.";

    public bool IsSelected(Guid id) => _byMonth.Values.Any(ids => ids.Contains(id));

    /// <summary>The selected ids of each month (a copy).</summary>
    public IReadOnlyDictionary<string, IReadOnlyCollection<Guid>> ByMonth() =>
        _byMonth.ToDictionary(pair => pair.Key, pair => (IReadOnlyCollection<Guid>)[.. pair.Value], StringComparer.Ordinal);

    public MonthSelection SelectionOf(MonthState month) =>
        !_byMonth.TryGetValue(month.Key, out var ids) || ids.Count == 0 ? MonthSelection.None
        : ids.Count >= month.Count ? MonthSelection.All
        : MonthSelection.Some;

    /// <summary>The Select button: starts with nothing selected. A second press ends it.</summary>
    public void Toggle()
    {
        if (IsOn)
        {
            Cancel();
        }
        else if (IsOffered)
        {
            IsOn = true;
            Apply([], []);
        }
    }

    /// <summary>
    /// A photo was clicked (or its checkbox, or Space was pressed on it): selects it, or takes it out. The first one starts selection mode, and taking
    /// the last one out ends it. False when the click does nothing now.
    /// </summary>
    public bool Click(Guid id)
    {
        if (!CanChange || !timeline.TryFind(id, out var month, out _))
        {
            return false;
        }

        Note = null;
        if (_byMonth.TryGetValue(month.Key, out var ids) && ids.Contains(id))
        {
            _last = (month.Key, id);
            Remove(month.Key, [id]);
            return true;
        }

        if (Count >= Limit)
        {
            Say(LimitText);
            return false;
        }

        _last = (month.Key, id);
        Add([(month.Key, id)]);
        return true;
    }

    /// <summary>
    /// Shift+click: selects everything from the last clicked photo to this one, in the order of the grid, whichever comes first. Pages in between that
    /// are not loaded are loaded first. All or nothing: over the limit, stopped with Esc, or a page that does not come: nothing is added.
    /// Shift+click on a photo that is ALREADY selected takes the range out instead (the same rule as the finger's drag; there is no limit then).
    /// </summary>
    public async Task SelectRangeAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!CanChange || !timeline.TryFind(id, out var target, out _))
        {
            return;
        }

        if (_last is not { } last || IndexOf(last.Month) is not (>= 0 and var lastMonth))
        {
            Click(id); // no photo to start from: like a normal click on the checkbox
            return;
        }

        var deselects = IsSelected(id);
        var targetMonth = IndexOf(target.Key);
        var from = Math.Min(lastMonth, targetMonth);
        var to = Math.Max(lastMonth, targetMonth);

        // The whole months in the middle already say when it must be too much: then nothing is loaded for it.
        if (!deselects && timeline.Months.Skip(from + 1).Take(to - from - 1).Sum(month => month.Count) > Limit)
        {
            Say(LimitText);
            return;
        }

        await WhileLoadingAsync([.. timeline.Months.Skip(from).Take(to - from + 1)], cancellationToken, async (months, token) =>
        {
            if (!await LoadRangeAsync(months, last, (target.Key, id), token, checkLimit: !deselects))
            {
                return false;
            }

            token.ThrowIfCancellationRequested(); // Esc while the last page was arriving
            if (Note is not null)
            {
                return true; // over the limit: it was said already
            }

            if (deselects)
            {
                var order = months.SelectMany(month => month.Items.Select(item => (month.Key, item.Id))).ToList();
                var one = order.FindIndex(item => item.Id == last.Id);
                var other = order.FindIndex(item => item.Id == id);
                if (other < 0)
                {
                    return false;
                }

                one = one < 0 ? other : one;
                RemoveMany(order.GetRange(Math.Min(one, other), Math.Abs(one - other) + 1));
                _last = (target.Key, id);
                return true;
            }

            var all = months.SelectMany(month => month.Items.Select(item => (month.Key, item.Id))).ToList();
            var first = all.FindIndex(item => item.Id == last.Id);
            var second = all.FindIndex(item => item.Id == id);
            if (second < 0)
            {
                return false;
            }

            if (first < 0) // the first photo is gone (deleted on another device)
            {
                first = second;
            }

            if (AddUpToLimit(all.GetRange(Math.Min(first, second), Math.Abs(first - second) + 1)))
            {
                _last = (target.Key, id);
            }

            return true;
        });
    }

    /// <summary>
    /// The month header: selects every photo of the month, or takes them all out when all are selected. The rest of the month is loaded first. A month that
    /// would go over the limit selects nothing.
    /// </summary>
    public async Task ToggleMonthAsync(string key, CancellationToken cancellationToken)
    {
        if (!CanChange || !IsOn || IndexOf(key) is not (>= 0 and var index))
        {
            return;
        }

        var month = timeline.Months[index];
        if (SelectionOf(month) == MonthSelection.All)
        {
            Note = null;
            Remove(key, [.. _byMonth[key]]);
            return;
        }

        var already = _byMonth.TryGetValue(key, out var ids) ? ids.Count : 0;
        if (Count - already + month.Count > Limit)
        {
            Say(LimitText);
            return;
        }

        await WhileLoadingAsync([month], cancellationToken, async (_, token) =>
        {
            if (!await timeline.LoadUntilAsync(month, int.MaxValue, token))
            {
                return false;
            }

            token.ThrowIfCancellationRequested(); // Esc while the last page was arriving
            AddUpToLimit([.. month.Items.Select(item => (key, item.Id))]);
            return true;
        });
    }

    /// <summary>
    /// The long press on the phone starts a drag. The photo under the finger decides what the drag does (like Google Photos): on a photo that is not
    /// selected it selects (this photo at once), on a selected photo it takes the range out (this photo at once). False when that is not possible now.
    /// </summary>
    public bool StartDrag(Guid id)
    {
        if (!CanChange || !timeline.TryFind(id, out var month, out _))
        {
            return false;
        }

        var deselects = IsSelected(id);
        if (Count >= Limit && !deselects)
        {
            Say(LimitText);
            return false;
        }

        _drag = new Drag(month.Key, id, [.. _byMonth.Values.SelectMany(ids => ids)], [], [], deselects);
        DragTo(id);
        return true;
    }

    /// <summary>
    /// The finger is on this photo now. The range is everything from the first photo to this one in the order of the grid; it grows and shrinks with the
    /// finger, and photos outside it are as they were before the drag. A selecting drag selects the range (up to the limit); a deselecting drag takes the
    /// range out, and a photo the finger leaves again comes back. It stops at a part that is not loaded (never change what was not seen).
    /// </summary>
    public void DragTo(Guid id)
    {
        if (_drag is not { } drag || IsFrozen || !timeline.TryFind(id, out var target, out var to)
            || !timeline.TryFind(drag.Id, out var start, out var from))
        {
            return;
        }

        var range = new Dictionary<Guid, string>();
        var full = false;
        foreach (var (month, item) in Between(start, from, target, to))
        {
            if (drag.Pinned.Add(month))
            {
                timeline.Pin(month); // or its photos would be thrown away when it is far from the screen, and the range would end there
            }

            if (drag.Deselects)
            {
                if (drag.Before.Contains(item))
                {
                    range.Add(item, month); // only what was selected can be taken out
                }
            }
            else if (!drag.Before.Contains(item))
            {
                if (drag.Before.Count + range.Count >= Limit)
                {
                    full = true;
                    break;
                }

                range.Add(item, month);
            }

            _last = (month, item);
        }

        var entered = range.Where(item => !drag.Range.ContainsKey(item.Key)).ToList();
        var left = drag.Range.Where(item => !range.ContainsKey(item.Key)).ToList();
        var note = full ? LimitText : null;
        if (entered.Count == 0 && left.Count == 0 && IsOn)
        {
            if (Note != note)
            {
                Say(note);
            }

            return;
        }

        foreach (var (item, month) in left)
        {
            drag.Range.Remove(item);
            if (drag.Deselects)
            {
                PutIn(month, item); // the finger went back: it was selected before the drag
            }
            else
            {
                TakeOut(month, [item]);
            }
        }

        foreach (var (item, month) in entered)
        {
            drag.Range.Add(item, month);
            if (drag.Deselects)
            {
                TakeOut(month, [item]);
            }
            else
            {
                PutIn(month, item);
            }
        }

        Note = note;
        IsOn = true; // also at 0 while a deselecting drag is on: the finger can still go back
        var selected = drag.Deselects ? left : entered;
        var unselected = drag.Deselects ? entered : left;
        Apply([.. selected.Select(item => item.Key)], [.. unselected.Select(item => item.Key)]);
    }

    /// <summary>
    /// The finger went up, or the drag was interrupted (a second finger, a phone call, a turned screen): the range stays as it is. A deselecting drag that
    /// took the last photo out ends selection mode.
    /// </summary>
    public void EndDrag()
    {
        if (_drag is not null)
        {
            ForgetDrag();
            if (Count == 0 && IsOn)
            {
                _last = null;
                Note = null;
                IsOn = false;
                Apply([], []);
                return;
            }

            Changed?.Invoke();
        }
    }

    /// <summary>Esc: stops the loading of a range or a month if one is running (the selection stays); otherwise ends selection mode.</summary>
    public void Escape()
    {
        if (_loading is { } loading)
        {
            loading.Cancel();
        }
        else
        {
            Cancel();
        }
    }

    /// <summary>Ends selection mode and forgets everything. Does nothing while the items are being deleted.</summary>
    public void Cancel()
    {
        if (IsFrozen)
        {
            return;
        }

        _loading?.Cancel();
        End();
    }

    // Also ends it when it is frozen: the items are deleted.
    internal void End()
    {
        if (!IsOn)
        {
            return;
        }

        ForgetDrag();
        var all = _byMonth.Values.SelectMany(ids => ids).ToList();
        _byMonth.Clear();
        _last = null;
        Count = 0;
        Note = null;
        IsOn = false;
        IsFrozen = false;
        Apply([], all);
    }

    internal void Freeze(bool on)
    {
        IsFrozen = on;
        Changed?.Invoke();
    }

    /// <summary>Shows a sentence in the bar until the next change.</summary>
    internal void Say(string? note)
    {
        Note = note;
        Changed?.Invoke();
    }

    private bool CanChange => IsOffered && !IsLoading && !IsFrozen && !IsDragging;

    // The loaded photos from one to the other, both included, in either direction. Stops where photos are missing in between.
    private IEnumerable<(string Month, Guid Id)> Between(MonthState start, int from, MonthState target, int to)
    {
        var first = IndexOf(start.Key);
        var last = IndexOf(target.Key);
        var step = last > first || (last == first && to >= from) ? 1 : -1;
        for (var m = first; ; m += step)
        {
            var month = timeline.Months[m];
            if (m != first && (step > 0 ? month.Items.Count == 0 : !month.IsComplete))
            {
                yield break; // going up into a month whose end is not loaded, or down into one with no photos yet
            }

            var i = m == first ? from : step > 0 ? 0 : month.Items.Count - 1;
            var end = m == last ? to : step > 0 ? month.Items.Count - 1 : 0;
            for (; step > 0 ? i <= end : i >= end; i += step)
            {
                yield return (month.Key, month.Items[i].Id);
            }

            if (m == last || (step > 0 && !month.IsComplete))
            {
                yield break;
            }
        }
    }

    private void ForgetDrag()
    {
        if (_drag is { } drag)
        {
            _drag = null;
            foreach (var month in drag.Pinned)
            {
                timeline.Unpin(month);
            }
        }
    }

    private int IndexOf(string key)
    {
        for (var i = 0; i < timeline.Months.Count; i++)
        {
            if (timeline.Months[i].Key == key)
            {
                return i;
            }
        }

        return -1;
    }

    // Loads what a range needs: the newest month to its end, the months in the middle completely, the oldest one down to its photo.
    private async Task<bool> LoadRangeAsync(
        IReadOnlyList<MonthState> months, (string Month, Guid Id) one, (string Month, Guid Id) other, CancellationToken cancellationToken, bool checkLimit = true)
    {
        for (var i = 0; i < months.Count; i++)
        {
            var month = months[i];
            Guid[] here = [.. new[] { one, other }.Where(photo => photo.Month == month.Key).Select(photo => photo.Id)];
            if (here.Length > 0 && !await LoadUntilFoundAsync(month, here, cancellationToken))
            {
                return false;
            }

            if (i == months.Count - 1)
            {
                break;
            }

            if (i == 0 && checkLimit)
            {
                // Now it is known how many of the newest month are in the range: stop before loading thousands for nothing.
                var before = month.Items.TakeWhile(item => !here.Contains(item.Id)).Count();
                if (month.Count - before + months.Skip(1).Take(months.Count - 2).Sum(middle => middle.Count) > Limit)
                {
                    Say(LimitText);
                    return true;
                }
            }

            if (!await LoadUntilFoundAsync(month, [], cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    // Loads the month page by page until all these ids are there. With no ids, or when one is not in the month any more: the whole month.
    private async Task<bool> LoadUntilFoundAsync(MonthState month, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        while (!month.IsComplete && (ids.Count == 0 || !ids.All(id => month.Items.Any(item => item.Id == id))))
        {
            if (!await timeline.LoadUntilAsync(month, month.Items.Count, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    // Shows "Selecting…" while the work runs, keeps its months from being thrown away, and can be stopped (Esc). `work` gives false when a page did not come.
    private async Task WhileLoadingAsync(
        IReadOnlyList<MonthState> months, CancellationToken cancellationToken, Func<IReadOnlyList<MonthState>, CancellationToken, Task<bool>> work)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loading = stop;
        Note = null;
        foreach (var month in months)
        {
            timeline.Pin(month.Key);
        }

        Changed?.Invoke();
        try
        {
            if (!await work(months, stop.Token) && !stop.IsCancellationRequested)
            {
                Note = LoadFailedText;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped by the person (Esc, Cancel) or the page was left: nothing is added.
        }
        finally
        {
            _loading = null;
            foreach (var month in months)
            {
                timeline.Unpin(month.Key);
            }

            Changed?.Invoke();
        }

        await timeline.LoadPendingAsync(cancellationToken); // months near the screen that waited for our pages
    }

    // All or nothing. False (with the sentence about the limit) when it would be too many.
    private bool AddUpToLimit(IReadOnlyList<(string Month, Guid Id)> items)
    {
        var added = items.Where(item => !(_byMonth.TryGetValue(item.Month, out var ids) && ids.Contains(item.Id))).ToList();
        if (Count + added.Count > Limit)
        {
            Say(LimitText);
            return false;
        }

        Add(added);
        return true;
    }

    private void Add(IReadOnlyList<(string Month, Guid Id)> items)
    {
        foreach (var (month, id) in items)
        {
            PutIn(month, id);
        }

        IsOn = true;
        Apply([.. items.Select(item => item.Id)], []);
    }

    private void Remove(string month, IReadOnlyList<Guid> removed)
    {
        TakeOut(month, removed);
        if (Count == 0)
        {
            _last = null;
            IsOn = false; // the last one is taken out: selection mode ends
        }

        Apply([], removed);
    }

    // Takes every selected photo of these out at once (one paint). The last one out ends selection mode.
    private void RemoveMany(IReadOnlyList<(string Month, Guid Id)> items)
    {
        var removed = new List<Guid>();
        foreach (var group in items.GroupBy(item => item.Month))
        {
            if (_byMonth.TryGetValue(group.Key, out var ids))
            {
                List<Guid> here = [.. group.Select(item => item.Id).Where(ids.Contains)];
                TakeOut(group.Key, here);
                removed.AddRange(here);
            }
        }

        Note = null;
        if (Count == 0)
        {
            _last = null;
            IsOn = false;
        }

        Apply([], removed);
    }

    private void PutIn(string month, Guid id)
    {
        if (!_byMonth.TryGetValue(month, out var ids))
        {
            _byMonth[month] = ids = [];
        }

        ids.Add(id);
        Count++;
    }

    private void TakeOut(string month, IReadOnlyList<Guid> removed)
    {
        var ids = _byMonth[month];
        ids.ExceptWith(removed);
        Count -= removed.Count;
        if (ids.Count == 0)
        {
            _byMonth.Remove(month);
        }
    }

    private void Apply(IReadOnlyList<Guid> added, IReadOnlyList<Guid> removed)
    {
        Painted?.Invoke(new SelectionChange(IsOn, added, removed));
        Changed?.Invoke();
    }
}
