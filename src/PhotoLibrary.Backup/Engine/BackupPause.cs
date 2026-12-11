namespace PhotoLibrary.Backup.Engine;

/// <summary>
/// The pause hook for task 3.8 (for example: the network changed to mobile data, the battery is low). It is NOT a Stop and NOT a
/// failure: while paused the engine sends no request to the server, an upload piece on its way is cancelled at once (no try is
/// counted), and <see cref="Resume"/> lets it go on from the offset the server has. The engine only obeys; 3.8 decides the reasons.
/// </summary>
public sealed class BackupPause
{
    private readonly Lock _lock = new();
    private CancellationTokenSource _pausedSignal = new();
    private TaskCompletionSource _resumed = NewResumed(completed: true);
    private bool _paused;
    private string? _reason;

    public bool IsPaused
    {
        get
        {
            lock (_lock)
            {
                return _paused;
            }
        }
    }

    /// <summary>The reason given to <see cref="Pause"/>, or null when not paused.</summary>
    public string? Reason
    {
        get
        {
            lock (_lock)
            {
                return _reason;
            }
        }
    }

    /// <summary>Pauses the backup. Calling it while already paused only changes the reason.</summary>
    public void Pause(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        CancellationTokenSource? toCancel = null;
        lock (_lock)
        {
            if (!_paused)
            {
                _paused = true;
                _resumed = NewResumed(completed: false);
                toCancel = _pausedSignal;
            }

            _reason = reason;
        }

        toCancel?.Cancel(); // outside the lock: the callbacks of the cancel may call back into this class
    }

    /// <summary>Lets a paused backup go on. Nothing happens when it is not paused.</summary>
    public void Resume()
    {
        TaskCompletionSource? done = null;
        lock (_lock)
        {
            if (_paused)
            {
                _paused = false;
                _reason = null;
                _pausedSignal = new CancellationTokenSource(); // the next pause cancels this new one
                done = _resumed;
            }
        }

        done?.TrySetResult();
    }

    /// <summary>A token that is cancelled when the backup is paused (a token taken while paused is cancelled already). For the engine.</summary>
    internal CancellationToken PauseToken
    {
        get
        {
            lock (_lock)
            {
                if (_paused)
                {
                    return new CancellationToken(canceled: true);
                }

                return _pausedSignal.Token;
            }
        }
    }

    /// <summary>
    /// Waits until the backup is resumed. Returns false when <paramref name="limit"/> passed first (measured by <paramref name="time"/>).
    /// Cancelling <paramref name="cancellationToken"/> (Stop) throws: Stop always wins over Pause.
    /// </summary>
    internal async Task<bool> WaitForResumeAsync(TimeSpan limit, TimeProvider time, CancellationToken cancellationToken)
    {
        Task resumed;
        lock (_lock)
        {
            if (!_paused)
            {
                return true;
            }

            resumed = _resumed.Task;
        }

        using var timeout = new CancellationTokenSource();
        var wait = Task.Delay(limit, time, timeout.Token);
        try
        {
            var first = await Task.WhenAny(resumed, wait).WaitAsync(cancellationToken);
            return first == resumed;
        }
        finally
        {
            await timeout.CancelAsync();
        }
    }

    private static TaskCompletionSource NewResumed(bool completed)
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (completed)
        {
            source.SetResult();
        }

        return source;
    }
}
