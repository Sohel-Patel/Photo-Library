using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Server.Thumbnails;

namespace PhotoLibrary.Server.Tests.Thumbnails;

/// <summary>
/// The job's wake-up bell. A fake clock is used, so "10 minutes later" happens at once and the
/// tests do not depend on how fast the computer is.
/// </summary>
public sealed class ThumbnailSignalTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ShortTime = TimeSpan.FromSeconds(5);

    private readonly FakeTimeProvider _clock = new();
    private readonly ThumbnailSignal _signal;

    public ThumbnailSignalTests()
    {
        _signal = new ThumbnailSignal(_clock);
    }

    [Fact]
    public async Task Notify_WakesTheWaitingJob()
    {
        var waiting = _signal.WaitAsync(Interval, CancellationToken.None);
        Assert.False(waiting.IsCompleted);

        _signal.Notify();

        await waiting.WaitAsync(ShortTime); // finishes, without any time passing on the clock
    }

    [Fact]
    public async Task TimerTick_WakesTheJobWithoutNotify()
    {
        var waiting = _signal.WaitAsync(Interval, CancellationToken.None);

        _clock.Advance(Interval);

        await waiting.WaitAsync(ShortTime);
    }

    [Fact]
    public async Task NoNotifyAndNoTick_JobKeepsWaiting()
    {
        var waiting = _signal.WaitAsync(Interval, CancellationToken.None);

        _clock.Advance(Interval - TimeSpan.FromSeconds(1)); // not quite there
        await Task.Delay(100);

        Assert.False(waiting.IsCompleted);
    }

    [Fact]
    public async Task ManyNotifies_WakeTheJobOnlyOnce()
    {
        // Ten uploads finish while the job is busy.
        for (var i = 0; i < 10; i++)
        {
            _signal.Notify();
        }

        await _signal.WaitAsync(Interval, CancellationToken.None).WaitAsync(ShortTime); // wakes once ...

        var second = _signal.WaitAsync(Interval, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(second.IsCompleted); // ... and then waits again
    }

    [Fact]
    public async Task ServerStopping_EndsTheWait()
    {
        using var stopping = new CancellationTokenSource();
        var waiting = _signal.WaitAsync(Interval, stopping.Token);

        await stopping.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(ShortTime));
    }
}
