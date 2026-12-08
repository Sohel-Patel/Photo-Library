using System.Globalization;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Viewer;

/// <summary>What the viewer shows for one photo or video.</summary>
public enum ViewerKind
{
    /// <summary>A photo with a preview: show the preview (the small thumbnail first).</summary>
    Photo,

    /// <summary>A photo whose thumbnails are not ready (or failed): "No preview yet", download still works.</summary>
    PhotoWithoutPreview,

    /// <summary>A video: the browser plays the original.</summary>
    Video,
}

/// <summary>What <see cref="ViewerState.DeleteCurrentAsync"/> did.</summary>
public enum DeleteResult
{
    /// <summary>Nothing happened: the viewer is closed, or it is busy with a move or another delete.</summary>
    Ignored,

    /// <summary>The server did not move the item to the trash. It is still shown; <see cref="ViewerState.Error"/> says why.</summary>
    Failed,

    /// <summary>The item is in the trash and out of the grid. The viewer shows another item (or was closed by the person meanwhile).</summary>
    Deleted,

    /// <summary>
    /// The item is in the trash and no other item could be shown, so the viewer closed itself. The page must still go
    /// back one step in the history (the address has "#viewer"), as it does when the person closes the viewer.
    /// </summary>
    DeletedAndClosed,
}

/// <summary>
/// The rules of the photo viewer, in plain C# so they can be tested without a browser. It works on the photos the grid
/// has loaded (<see cref="TimelineState"/>): "next" is the next cell of the grid (an older photo), "previous" the one
/// before it, over all months. When the next photo is on a page or in a month that is not loaded yet, it is loaded first.
/// It can also move the shown item to the trash (<see cref="DeleteCurrentAsync"/>).
/// The page listens to <see cref="Changed"/> and draws again.
/// </summary>
public sealed class ViewerState(TimelineState timeline, TrashClient trash)
{
    private MonthState? _month;
    private int _index;
    private int _session; // goes up on every open and close, so a move that finishes after the viewer was closed does nothing
    private bool _barHidden; // the person tapped the picture to hide the bar (task 3.3f-1)

    /// <summary>Raised whenever something the page shows has changed.</summary>
    public event Action? Changed;

    public bool IsOpen => _month is not null;

    /// <summary>The photo or video shown now, or null when the viewer is closed.</summary>
    public AssetSummary? Current => _month?.Items[_index];

    /// <summary>A move to the next or previous photo is waiting for a page. Another press is ignored meanwhile.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>The shown item is being moved to the trash. The buttons wait, and other presses are ignored.</summary>
    public bool IsDeleting { get; private set; }

    /// <summary>Why the last move or delete failed, or null. The viewer stays on the photo it had.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// The top bar (and, on a computer, the arrow buttons) are hidden: the person tapped the picture. It stays hidden while the
    /// person moves to other photos, and shows again when the viewer is opened again. A video always shows its bar: a tap on a
    /// video belongs to the video and its controls (so after a video the next photo is hidden again).
    /// </summary>
    public bool ControlsHidden => _barHidden && Kind != ViewerKind.Video;

    /// <summary>How to show <see cref="Current"/>.</summary>
    public ViewerKind Kind => CurrentSlide?.Kind ?? ViewerKind.PhotoWithoutPreview;

    /// <summary>The small thumbnail: it is in the browser cache from the grid, so it shows at once while the preview loads.</summary>
    public string? PlaceholderUrl => CurrentSlide?.PlaceholderUrl;

    /// <summary>The 1,920 px preview of a photo. Photos never load the original.</summary>
    public string? PreviewUrl => CurrentSlide?.PreviewUrl;

    /// <summary>The original of a video, for the video tag (the server supports Range, so the video can jump).</summary>
    public string? VideoUrl => CurrentSlide?.VideoUrl;

    /// <summary>The 1,920 px poster of a video (the picture shown before Play), or null when the video has no poster.</summary>
    public string? PosterUrl => CurrentSlide?.PosterUrl;

    /// <summary>The small poster of a video: in the browser cache from the grid, so it shows while the big poster loads.</summary>
    public string? PosterPlaceholderUrl => CurrentSlide?.PosterPlaceholderUrl;

    private ViewerSlide? CurrentSlide => Current is { } current ? new ViewerSlide(0, current) : null;

    /// <summary>
    /// What the page draws: the shown item and, when they are loaded, the item before it and the item after it (in this order).
    /// While a finger drags, the neighbours slide in beside the shown item, so they must be on the page already and never
    /// arrive empty. Empty when the viewer is closed.
    /// </summary>
    public IReadOnlyList<ViewerSlide> Slides
    {
        get
        {
            if (Current is not { } current)
            {
                return [];
            }

            var slides = new List<ViewerSlide>(3);
            if (NeighbourItem(-1) is { } before)
            {
                slides.Add(new ViewerSlide(-1, before));
            }

            slides.Add(new ViewerSlide(0, current));
            if (NeighbourItem(+1) is { } after)
            {
                slides.Add(new ViewerSlide(+1, after));
            }

            return slides;
        }
    }

    /// <summary>The original file, for the download button.</summary>
    public string? DownloadUrl => NoneIfEmpty(Current?.Urls.Original);

    // FileLinks gives an empty original link when the server sent one that must not be used.
    private static string? NoneIfEmpty(string? link) => string.IsNullOrEmpty(link) ? null : link;

    /// <summary>The name the file had on the phone. The server sends it too, so the browser saves it with this name.</summary>
    public string? FileName => Current?.OriginalFileName;

    /// <summary>"Saturday 28 December 2024, 14:42": when it was taken, where it was taken. Always English.</summary>
    public string DateText =>
        Current?.TakenAtLocal.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture) ?? "";

    /// <summary>There may be a next photo (an older one). The button is hidden on the oldest photo.</summary>
    public bool CanGoNext =>
        _month is not null
        && (_index + 1 < _month.Items.Count || !_month.IsComplete || timeline.Months.SkipWhile(m => m != _month).Skip(1).Any(m => m.Count > 0));

    /// <summary>There may be a previous photo (a newer one). The button is hidden on the newest photo.</summary>
    public bool CanGoPrevious =>
        _month is not null
        && (_index > 0 || timeline.Months.TakeWhile(m => m != _month).Any(m => m.Count > 0));

    /// <summary>
    /// The previews of the photos after and before this one, when they are loaded already. The page loads them in the
    /// background, so the next press shows the picture at once.
    /// </summary>
    public IReadOnlyList<string> PreloadUrls
    {
        get
        {
            if (_month is null)
            {
                return [];
            }

            var urls = new List<string>(2);
            AddPreview(urls, NeighbourItem(+1));
            AddPreview(urls, NeighbourItem(-1));
            return urls;
        }
    }

    /// <summary>Opens the viewer on a photo that the grid has loaded. False when the photo is not loaded.</summary>
    public bool Open(Guid assetId)
    {
        if (!timeline.TryFind(assetId, out var month, out var index))
        {
            return false;
        }

        _session++;
        _barHidden = false;
        Show(month, index, previousMonth: null);
        return true;
    }

    /// <summary>
    /// A single tap on the picture: hides the bar, or shows it again. Does nothing when the viewer is closed or a video is shown
    /// (a video always shows its bar). Gives true when something changed.
    /// </summary>
    public bool ToggleControls()
    {
        if (_month is null || Kind == ViewerKind.Video)
        {
            return false;
        }

        _barHidden = !_barHidden;
        return true;
    }

    /// <summary>Shows the bar (the Tab key does it when the bar is hidden). Gives true when something changed.</summary>
    public bool ShowControls()
    {
        if (_month is null || !_barHidden)
        {
            return false;
        }

        _barHidden = false;
        return true;
    }

    /// <summary>Closes the viewer. Gives the id of the last photo shown (the grid shows that one), or null if it was closed.</summary>
    public Guid? Close()
    {
        if (_month is null)
        {
            return null;
        }

        var id = _month.Items[_index].Id;
        var key = _month.Key;
        _session++;
        _month = null;
        _index = 0;
        _barHidden = false;
        IsLoading = false;
        Error = null;
        timeline.Unpin(key);
        Changed?.Invoke();
        return id;
    }

    /// <summary>Goes to the next photo (an older one). Loads the next page or month when needed.</summary>
    public async Task NextAsync(CancellationToken cancellationToken)
    {
        if (_month is null || IsLoading || IsDeleting)
        {
            return;
        }

        await MoveAsync(forward: true, cancellationToken);
        await timeline.LoadPendingAsync(cancellationToken); // months near the screen that waited for the viewer's page
    }

    /// <summary>Goes to the previous photo (a newer one). At the start of a month it loads the whole newer month first.</summary>
    public async Task PreviousAsync(CancellationToken cancellationToken)
    {
        if (_month is null || IsLoading || IsDeleting)
        {
            return;
        }

        await MoveAsync(forward: false, cancellationToken);
        await timeline.LoadPendingAsync(cancellationToken);
    }

    /// <summary>
    /// Makes sure the item after the shown one and the item before it are loaded (when there are such items), so the swipe can
    /// slide to them at once. Loads the next page of the month, the first page of the next (older) month, or the whole newer
    /// month. It runs quietly: no "Loading..." and no error (a failed page leaves the month with its usual error and the
    /// swipe then works as before: it goes to the item when the press has loaded it). Does nothing while a move or a delete is
    /// running, and stops when the viewer is closed or opened on another item. Call it again when the shown item changed.
    /// </summary>
    public async Task PrepareNeighboursAsync(CancellationToken cancellationToken)
    {
        if (_month is null || IsLoading || IsDeleting)
        {
            return;
        }

        var session = _session;
        await PrepareAsync(+1, session, cancellationToken);
        if (session == _session && !IsLoading && !IsDeleting)
        {
            await PrepareAsync(-1, session, cancellationToken);
        }
    }

    private async Task PrepareAsync(int step, int session, CancellationToken cancellationToken)
    {
        if (_month is not { } start || NeighbourItem(step) is not null || !(step > 0 ? CanGoNext : CanGoPrevious))
        {
            return;
        }

        var pinned = new List<string>();
        try
        {
            // The next item is still on the next page of this month.
            if (step > 0 && _index + 1 >= start.Items.Count && !start.IsComplete
                && (!await timeline.LoadUntilAsync(start, _index + 1, cancellationToken) || session != _session))
            {
                return;
            }

            // Months with nothing in them are skipped, like a move does.
            var month = start;
            while (session == _session && NeighbourItem(step) is null && NeighbourMonth(month, step) is { } neighbour)
            {
                timeline.Pin(neighbour.Key);
                pinned.Add(neighbour.Key);
                if (!await timeline.LoadUntilAsync(neighbour, step > 0 ? 0 : int.MaxValue, cancellationToken))
                {
                    return;
                }

                if (neighbour.Items.Count > 0)
                {
                    break;
                }

                month = neighbour;
            }

            if (session == _session)
            {
                Changed?.Invoke(); // the page can draw the neighbour now
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The viewer was closed while a page was loading.
        }
        finally
        {
            foreach (var key in pinned)
            {
                timeline.Unpin(key);
            }
        }
    }

    /// <summary>
    /// Moves the shown photo or video to the trash (the page has asked "Move to trash?" already). Nothing is deleted
    /// from the disk: it can be restored for 30 days. When the server has done it:
    /// <list type="bullet">
    /// <item>the viewer first moves to the next (older) item, or the previous one when this was the oldest;</item>
    /// <item>then the item leaves the grid and its month count goes down (an empty month disappears);</item>
    /// <item>with no other item to show, the viewer closes (<see cref="DeleteResult.DeletedAndClosed"/>).</item>
    /// </list>
    /// If the server says no, nothing changes except <see cref="Error"/>.
    /// </summary>
    public async Task<DeleteResult> DeleteCurrentAsync(CancellationToken cancellationToken)
    {
        if (_month is null || IsLoading || IsDeleting)
        {
            return DeleteResult.Ignored;
        }

        var item = _month.Items[_index];
        var session = _session;
        IsDeleting = true;
        Error = null;
        Changed?.Invoke();

        DeleteResult result;
        try
        {
            result = await DeleteAsync(item, session, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result = DeleteResult.Failed; // the page was closed while the server was working
        }
        finally
        {
            IsDeleting = false;
            Changed?.Invoke();
        }

        if (result is DeleteResult.Deleted or DeleteResult.DeletedAndClosed)
        {
            await timeline.LoadPendingAsync(cancellationToken); // months near the screen that waited for us
        }

        return result;
    }

    private async Task<DeleteResult> DeleteAsync(AssetSummary item, int session, CancellationToken cancellationToken)
    {
        var outcome = await trash.MoveToTrashAsync(item.Id, cancellationToken);

        // 404: the item is not there any more (another tab moved it first). It is gone from the timeline all the same.
        if (!outcome.Ok && outcome.StatusCode != 404)
        {
            if (session == _session)
            {
                Error = outcome.CannotReach ? outcome.Message : "Could not move this to the trash. Try again.";
            }

            return DeleteResult.Failed;
        }

        // The viewer was closed (or opened on another photo) while the server worked: only the grid changes.
        if (session != _session)
        {
            RemoveFromGrid(item.Id);
            return DeleteResult.Deleted;
        }

        // Show another item first, while the deleted one is still in the grid (the move needs the neighbours).
        // Next (older) first; when there is none, the previous (newer) one. A move that fails to load a page also
        // leaves us on the item, and then the other direction is tried.
        await MoveAsync(forward: true, cancellationToken);
        if (session == _session && Current?.Id == item.Id)
        {
            await MoveAsync(forward: false, cancellationToken);
        }

        if (session != _session)
        {
            RemoveFromGrid(item.Id);
            return DeleteResult.Deleted;
        }

        if (Current?.Id == item.Id)
        {
            // Nothing else to show: close the viewer, then take the item out of the grid.
            var key = _month!.Key;
            _session++;
            _month = null;
            _index = 0;
            Error = null;
            timeline.Remove(item.Id);
            timeline.Unpin(key);
            return DeleteResult.DeletedAndClosed;
        }

        RemoveFromGrid(item.Id);
        return DeleteResult.Deleted;
    }

    // Takes the item out of the grid. The item shown now (if any) is a different one; taking an item out of its month
    // moves the items after it one place up, so the shown one gets a new place in the list.
    // The page draws again INSIDE timeline.Remove (it listens to the timeline), and reads the shown item then. So the
    // index must already be right before the removal: fixing it afterwards leaves one draw with an index that is one
    // too high (found by visual check 2.6: the shown item was the last of its month).
    private void RemoveFromGrid(Guid assetId)
    {
        var shownId = _month is null ? (Guid?)null : _month.Items[_index].Id;
        if (_month is not null && timeline.TryFind(assetId, out var removedMonth, out var removedIndex)
            && removedMonth == _month && removedIndex < _index)
        {
            _index--;
        }

        timeline.Remove(assetId);

        if (shownId is { } shown && timeline.TryFind(shown, out var month, out var index))
        {
            _month = month;
            _index = index;
        }
    }

    private async Task MoveAsync(bool forward, CancellationToken cancellationToken)
    {
        var start = _month!;
        var session = _session;
        var pinned = new List<string>(); // months pinned during this move, besides the one we start in
        IsLoading = true;
        Error = null;
        Changed?.Invoke();

        try
        {
            var month = start;
            var index = forward ? _index + 1 : _index - 1;

            while (true)
            {
                if (forward && index >= month.Items.Count && !month.IsComplete)
                {
                    var loaded = await timeline.LoadUntilAsync(month, index, cancellationToken);
                    if (session != _session)
                    {
                        Unpin(pinned, except: null); // closed (or opened on another photo) while the page was on its way
                        return;
                    }

                    if (!loaded)
                    {
                        Fail(pinned, start);
                        return;
                    }
                }

                if (index >= 0 && index < month.Items.Count)
                {
                    Show(month, index, start);
                    Unpin(pinned, except: month);
                    return;
                }

                // Past the end (or the start) of this month: on to the next (older) or the previous (newer) month.
                var neighbour = NeighbourMonth(month, forward ? +1 : -1);
                if (neighbour is null)
                {
                    Unpin(pinned, except: start); // nothing there: stay where we are
                    return;
                }

                timeline.Pin(neighbour.Key);
                pinned.Add(neighbour.Key);

                // Going forward we need its first photo; going back, its last one, so all of it.
                var neighbourLoaded = await timeline.LoadUntilAsync(neighbour, forward ? 0 : int.MaxValue, cancellationToken);
                if (session != _session)
                {
                    Unpin(pinned, except: null);
                    return;
                }

                if (!neighbourLoaded)
                {
                    Fail(pinned, start);
                    return;
                }

                month = neighbour;
                index = forward ? 0 : neighbour.Items.Count - 1;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Unpin(pinned, except: start); // the page was closed while a page was loading
        }
        finally
        {
            IsLoading = false;
            Changed?.Invoke();
        }
    }

    private void Fail(List<string> pinned, MonthState start)
    {
        Error = "Could not load more photos. Try again.";
        Unpin(pinned, except: start);
    }

    private void Unpin(List<string> pinned, MonthState? except)
    {
        foreach (var key in pinned)
        {
            if (key != except?.Key)
            {
                timeline.Unpin(key);
            }
        }

        pinned.Clear();
    }

    private void Show(MonthState month, int index, MonthState? previousMonth)
    {
        timeline.Pin(month.Key);
        if (previousMonth is not null && previousMonth != month)
        {
            timeline.Unpin(previousMonth.Key);
        }

        _month = month;
        _index = index;
        Error = null;
        Changed?.Invoke();
    }

    // The photo after (+1) or before (-1) the current one, if it is loaded already. Never loads anything.
    private AssetSummary? NeighbourItem(int step)
    {
        var index = _index + step;
        if (index >= 0 && index < _month!.Items.Count)
        {
            return _month.Items[index];
        }

        if (step > 0 && !_month!.IsComplete)
        {
            return null; // the next page is not loaded yet
        }

        var neighbour = NeighbourMonth(_month!, step);
        if (neighbour is null || neighbour.Items.Count == 0)
        {
            return null;
        }

        if (step > 0)
        {
            return neighbour.Items[0];
        }

        return neighbour.IsComplete ? neighbour.Items[^1] : null;
    }

    private MonthState? NeighbourMonth(MonthState month, int step)
    {
        var months = timeline.Months;
        for (var i = 0; i < months.Count; i++)
        {
            if (months[i] == month)
            {
                var other = i + step;
                return other >= 0 && other < months.Count ? months[other] : null;
            }
        }

        return null;
    }

    // A neighbour photo, or a neighbour video that has a poster, has a preview to load in the background.
    private static void AddPreview(List<string> urls, AssetSummary? asset)
    {
        if (asset is { ThumbStatus: "Ready", Urls.Preview: { } preview })
        {
            urls.Add(preview);
        }
    }
}
