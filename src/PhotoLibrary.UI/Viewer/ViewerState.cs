using System.Globalization;
using PhotoLibrary.Contracts.Assets;
using PhotoLibrary.UI.Timeline;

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

/// <summary>
/// The rules of the photo viewer, in plain C# so they can be tested without a browser. It works on the photos the grid
/// has loaded (<see cref="TimelineState"/>): "next" is the next cell of the grid (an older photo), "previous" the one
/// before it, over all months. When the next photo is on a page or in a month that is not loaded yet, it is loaded first.
/// The page listens to <see cref="Changed"/> and draws again.
/// </summary>
public sealed class ViewerState(TimelineState timeline)
{
    private MonthState? _month;
    private int _index;
    private int _session; // goes up on every open and close, so a move that finishes after the viewer was closed does nothing

    /// <summary>Raised whenever something the page shows has changed.</summary>
    public event Action? Changed;

    public bool IsOpen => _month is not null;

    /// <summary>The photo or video shown now, or null when the viewer is closed.</summary>
    public AssetSummary? Current => _month?.Items[_index];

    /// <summary>A move to the next or previous photo is waiting for a page. Another press is ignored meanwhile.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>Why the last move failed, or null. The viewer stays on the photo it had.</summary>
    public string? Error { get; private set; }

    /// <summary>How to show <see cref="Current"/>.</summary>
    public ViewerKind Kind => Current switch
    {
        null => ViewerKind.PhotoWithoutPreview,
        { Type: "Video" } => ViewerKind.Video,
        { ThumbStatus: "Ready", Urls.Preview: not null } => ViewerKind.Photo,
        _ => ViewerKind.PhotoWithoutPreview,
    };

    /// <summary>The small thumbnail: it is in the browser cache from the grid, so it shows at once while the preview loads.</summary>
    public string? PlaceholderUrl => Kind == ViewerKind.Photo ? Current?.Urls.Small : null;

    /// <summary>The 1,920 px preview of a photo. Photos never load the original.</summary>
    public string? PreviewUrl => Kind == ViewerKind.Photo ? Current?.Urls.Preview : null;

    /// <summary>The original of a video, for the video tag (the server supports Range, so the video can jump).</summary>
    public string? VideoUrl => Kind == ViewerKind.Video ? Current?.Urls.Original : null;

    /// <summary>The original file, for the download button.</summary>
    public string? DownloadUrl => Current?.Urls.Original;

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
        Show(month, index, previousMonth: null);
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
        IsLoading = false;
        Error = null;
        timeline.Unpin(key);
        Changed?.Invoke();
        return id;
    }

    /// <summary>Goes to the next photo (an older one). Loads the next page or month when needed.</summary>
    public async Task NextAsync(CancellationToken cancellationToken)
    {
        if (_month is null || IsLoading)
        {
            return;
        }

        await MoveAsync(forward: true, cancellationToken);
        await timeline.LoadPendingAsync(cancellationToken); // months near the screen that waited for the viewer's page
    }

    /// <summary>Goes to the previous photo (a newer one). At the start of a month it loads the whole newer month first.</summary>
    public async Task PreviousAsync(CancellationToken cancellationToken)
    {
        if (_month is null || IsLoading)
        {
            return;
        }

        await MoveAsync(forward: false, cancellationToken);
        await timeline.LoadPendingAsync(cancellationToken);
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

    private static void AddPreview(List<string> urls, AssetSummary? asset)
    {
        if (asset is { Type: "Photo", ThumbStatus: "Ready", Urls.Preview: { } preview })
        {
            urls.Add(preview);
        }
    }
}
