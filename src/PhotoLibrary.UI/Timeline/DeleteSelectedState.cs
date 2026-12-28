using PhotoLibrary.UI.Trash;

namespace PhotoLibrary.UI.Timeline;

/// <summary>What the message at the bottom offers.</summary>
public enum UndoOffer
{
    /// <summary>Only a sentence.</summary>
    None,

    /// <summary>"12 items moved to Trash" with the Undo button.</summary>
    Undo,

    /// <summary>Undo did not work: the same button says "Try again".</summary>
    TryAgain,
}

/// <summary>
/// Delete and Undo for the selected photos (task 5.1), in plain C#:
/// <list type="bullet">
/// <item>up to <see cref="AskFrom"/> - 1 items go to the Trash at once (Undo is there); from <see cref="AskFrom"/> on the app asks first;</item>
/// <item>it is ONE request. It worked: the items leave the grid and selection mode ends. It failed: nothing changes and Delete can be pressed again;</item>
/// <item>then a message with Undo stays for <see cref="MessageTime"/>. The time stands still while the mouse or the keyboard is on it.</item>
/// </list>
/// </summary>
public sealed class DeleteSelectedState(TimelineState timeline, SelectionState selection, TrashClient trash, TimeProvider clock) : IDisposable
{
    /// <summary>From this many items on, the app asks before it deletes.</summary>
    public const int AskFrom = 51;

    /// <summary>How long the message with Undo stays.</summary>
    public static readonly TimeSpan MessageTime = TimeSpan.FromSeconds(10);

    public const string DeleteFailedText = "The items could not be moved to the Trash. Please try again.";

    private IReadOnlyDictionary<string, IReadOnlyCollection<Guid>> _deleted = new Dictionary<string, IReadOnlyCollection<Guid>>();
    private int _trashDays;
    private ITimer? _timer;
    private int _timerNumber; // a timer that was replaced or stopped must not close a newer message
    private DateTimeOffset _closesAt;
    private TimeSpan _timeLeft;
    private bool _held;

    /// <summary>Something the page shows has changed.</summary>
    public event Action? Changed;

    /// <summary>
    /// Called just before items leave or come back into the grid (the ids that leave): the page notes which photo is at the top of the screen.
    /// </summary>
    public Func<IReadOnlyCollection<Guid>, Task>? BeforeGridChanges { get; set; }

    /// <summary>Called after it: the page puts that photo back to the same place on the screen.</summary>
    public Action? AfterGridChanged { get; set; }

    /// <summary>"Move 51 items to trash?" is open.</summary>
    public bool IsAsking { get; private set; }

    /// <summary>The items are on their way to the Trash.</summary>
    public bool IsDeleting { get; private set; }

    /// <summary>The items are on their way back.</summary>
    public bool IsUndoing { get; private set; }

    /// <summary>The Delete button works now.</summary>
    public bool CanDelete => selection.Count > 0 && !selection.IsLoading && !IsAsking && !IsDeleting && !IsUndoing;

    /// <summary>The message at the bottom, or null.</summary>
    public string? Message { get; private set; }

    public UndoOffer Offer { get; private set; }

    /// <summary>Goes up with every new message, so the page knows when to move the focus to it.</summary>
    public int MessageNumber { get; private set; }

    /// <summary>The Delete button or the Delete key.</summary>
    /// <param name="pageClosed">
    /// Cancelled when the person leaves the page. The request itself is NOT stopped by it (the person asked for it); only the page is left alone after it.
    /// </param>
    public Task DeleteAsync(CancellationToken pageClosed)
    {
        if (!CanDelete)
        {
            return Task.CompletedTask;
        }

        if (selection.Count < AskFrom)
        {
            return SendAsync(pageClosed);
        }

        IsAsking = true;
        selection.Freeze(true);
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    /// <summary>The answer to the question was yes.</summary>
    public Task ConfirmAsync(CancellationToken pageClosed)
    {
        if (!IsAsking)
        {
            return Task.CompletedTask;
        }

        IsAsking = false;
        return SendAsync(pageClosed);
    }

    /// <summary>The answer was no: nothing is deleted and the selection stays.</summary>
    public void CancelQuestion()
    {
        if (IsAsking)
        {
            IsAsking = false;
            selection.Freeze(false);
            Changed?.Invoke();
        }
    }

    /// <summary>Undo: brings the items of the last delete back.</summary>
    public async Task UndoAsync(CancellationToken pageClosed)
    {
        if (Offer == UndoOffer.None || IsUndoing || IsDeleting)
        {
            return;
        }

        StopTimer();
        IsUndoing = true;
        Changed?.Invoke();
        try
        {
            var asked = _deleted.Values.SelectMany(ids => ids).ToList();
            var outcome = await trash.RestoreManyAsync(asked, CancellationToken.None);
            if (pageClosed.IsCancellationRequested)
            {
                return;
            }

            if (outcome is not { Ok: true, Value: { } answer })
            {
                Show(TrashTexts.UndoFailed(asked.Count, _trashDays), UndoOffer.TryAgain);
                return;
            }

            var back = Only(_deleted, answer.Restored);
            if (back.Count > 0)
            {
                await (BeforeGridChanges?.Invoke([]) ?? Task.CompletedTask);
                await timeline.BringBackAsync(back, pageClosed);
                AfterGridChanged?.Invoke();
            }

            Show(TrashTexts.BroughtBack(answer.Restored.Count, asked.Count), UndoOffer.None);
        }
        catch (OperationCanceledException) when (pageClosed.IsCancellationRequested)
        {
            // The page was left while the months loaded again: the items are back all the same.
        }
        finally
        {
            IsUndoing = false;
            Changed?.Invoke();
        }
    }

    /// <summary>The mouse or the keyboard focus is on the message (true) or left it (false): the time stands still meanwhile.</summary>
    public void Hold(bool on)
    {
        if (Message is null || _held == on)
        {
            return;
        }

        _held = on;
        if (IsUndoing)
        {
            return; // no time is running now
        }

        if (on)
        {
            _timeLeft = _closesAt - clock.GetUtcNow();
            StopTimer();
        }
        else
        {
            StartTimer(_timeLeft);
        }
    }

    public void Dispose() => StopTimer();

    private async Task SendAsync(CancellationToken pageClosed)
    {
        IsDeleting = true;
        selection.Freeze(true);
        selection.Say(null);
        Changed?.Invoke();
        try
        {
            var chosen = selection.ByMonth();
            var ids = chosen.Values.SelectMany(month => month).ToList();

            var outcome = await trash.MoveManyToTrashAsync(ids, CancellationToken.None);
            if (pageClosed.IsCancellationRequested)
            {
                return;
            }

            if (outcome is not { Ok: true, Value: { } answer })
            {
                selection.Freeze(false);
                selection.Say(DeleteFailedText);
                return;
            }

            // Also the ones the server does not know (deleted forever on another device): they are gone all the same.
            await (BeforeGridChanges?.Invoke(ids) ?? Task.CompletedTask);
            selection.End();
            timeline.RemoveMany(chosen);
            AfterGridChanged?.Invoke();

            _deleted = Only(chosen, answer.InTrash);
            _trashDays = answer.TrashDays;
            Show(
                answer.InTrash.Count > 0 ? TrashTexts.Moved(answer.InTrash.Count) : "These items were deleted already.",
                answer.InTrash.Count > 0 ? UndoOffer.Undo : UndoOffer.None);
        }
        finally
        {
            IsDeleting = false;
            Changed?.Invoke();
        }

        await timeline.LoadPendingAsync(pageClosed); // months that came near the screen now
    }

    private static Dictionary<string, IReadOnlyCollection<Guid>> Only(
        IReadOnlyDictionary<string, IReadOnlyCollection<Guid>> byMonth, IReadOnlyList<Guid> wanted)
    {
        var set = wanted.ToHashSet();
        return byMonth
            .Select(pair => (pair.Key, Ids: (IReadOnlyCollection<Guid>)[.. pair.Value.Where(set.Contains)]))
            .Where(pair => pair.Ids.Count > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Ids, StringComparer.Ordinal);
    }

    private void Show(string message, UndoOffer offer)
    {
        _held = _held && Message is not null; // the mouse can still be on the message that this one replaces
        Message = message;
        Offer = offer;
        MessageNumber++;
        if (_held)
        {
            StopTimer();
            _timeLeft = MessageTime;
        }
        else
        {
            StartTimer(MessageTime);
        }

        Changed?.Invoke();
    }

    private void StartTimer(TimeSpan time)
    {
        StopTimer();
        var number = _timerNumber;
        _closesAt = clock.GetUtcNow() + time;
        _timer = clock.CreateTimer(_ => Close(number), null, time < TimeSpan.Zero ? TimeSpan.Zero : time, Timeout.InfiniteTimeSpan);
    }

    private void StopTimer()
    {
        _timerNumber++;
        _timer?.Dispose();
        _timer = null;
    }

    private void Close(int number)
    {
        if (number == _timerNumber)
        {
            StopTimer();
            Message = null;
            Offer = UndoOffer.None;
            Changed?.Invoke();
        }
    }
}
