using System.Threading.Channels;

namespace PhotoLibrary.Server.Background;

/// <summary>
/// A "wake up" bell for a background job. Something that has new work for the job rings it, so the job runs
/// at once, not only at its next timer tick. Each job has its own bell (a small class that inherits this one),
/// so ringing one never wakes the other.
/// </summary>
/// <remarks>
/// Ringing many times while the job is busy counts as ONE ring: the job then runs once more and takes
/// all its waiting work from the database anyway. (The channel holds at most one item and drops the rest.)
/// </remarks>
public abstract class WakeSignal(TimeProvider time)
{
    private readonly Channel<bool> _rings = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Wakes the job. Never waits and never fails.</summary>
    public void Notify() => _rings.Writer.TryWrite(true);

    /// <summary>
    /// Waits until <see cref="Notify"/> is called or <paramref name="timeout"/> has passed, whichever comes first.
    /// Throws OperationCanceledException only when <paramref name="cancellationToken"/> is cancelled (server stopping).
    /// </summary>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timer = new CancellationTokenSource(timeout, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);

        try
        {
            await _rings.Reader.ReadAsync(either.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The time is up: a normal wake-up from the timer.
        }
    }
}
