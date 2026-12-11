using System.Collections.Concurrent;

namespace PhotoLibrary.Backup.Fingerprints;

/// <summary>
/// ONE dedicated background thread that runs the heavy reading work (fingerprints), so it never runs on the screen's thread
/// and never two files at a time. Work waits in a queue and runs in order.
/// </summary>
public sealed class FingerprintThread : IDisposable
{
    private readonly BlockingCollection<Action> _queue = [];
    private readonly Thread _thread;

    /// <param name="priority">Task 3.8 can lower it further for Android (background priority) through <paramref name="onThreadStart"/>.</param>
    /// <param name="onThreadStart">Runs on the new thread before its first piece of work (3.8: set Android's background thread priority).</param>
    public FingerprintThread(ThreadPriority priority = ThreadPriority.BelowNormal, Action? onThreadStart = null)
    {
        _thread = new Thread(() =>
        {
            onThreadStart?.Invoke();
            foreach (var work in _queue.GetConsumingEnumerable())
            {
                work();
            }
        })
        {
            Name = "PhotoLibrary.Fingerprints",
            IsBackground = true, // never keeps the app alive
            Priority = priority,
        };
        _thread.Start();
    }

    /// <summary>The managed id of the dedicated thread (tests use it to prove the work does not run on the caller's thread).</summary>
    public int ThreadId => _thread.ManagedThreadId;

    /// <summary>Runs <paramref name="work"/> on the dedicated thread. Work that has not started when the token is cancelled never runs.</summary>
    public Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                done.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                done.TrySetResult(work());
            }
            catch (OperationCanceledException ex)
            {
                done.TrySetCanceled(ex.CancellationToken.IsCancellationRequested ? ex.CancellationToken : cancellationToken);
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        return done.Task;
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(5));
        _queue.Dispose();
    }
}
