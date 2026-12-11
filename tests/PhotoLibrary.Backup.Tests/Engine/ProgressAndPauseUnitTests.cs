using Microsoft.Extensions.Time.Testing;

using PhotoLibrary.Backup.Engine;

namespace PhotoLibrary.Backup.Tests.Engine;

/// <summary>The two small parts of the engine that can be tested alone: the 4-a-second progress throttle and the pause hook.</summary>
public sealed class ProgressAndPauseUnitTests
{
    private static BackupProgress Sent(long bytes) => new(BackupStage.Uploading, 1, 1, "a.jpg", bytes, 1_000, bytes, 0, null);

    // ---------------------------------------------------------------- progress

    [Fact]
    public void Progress_ManyUpdatesAtOnce_OnlyTheFirstIsSentAtOnce()
    {
        var time = new FakeTimeProvider();
        var seen = new List<BackupProgress>();
        using var reporter = new ProgressReporter(new SyncProgress(seen), time, TimeSpan.FromMilliseconds(250));

        for (var i = 1; i <= 100; i++)
        {
            reporter.Update(_ => Sent(i));
        }

        Assert.Single(seen);
        Assert.Equal(1, seen[0].BytesDone);
    }

    [Fact]
    public void Progress_TheNewestUpdateIsSentWhenTheIntervalHasPassed_SoTheScreenEndsOnTheLatestPicture()
    {
        var time = new FakeTimeProvider();
        var seen = new List<BackupProgress>();
        using var reporter = new ProgressReporter(new SyncProgress(seen), time, TimeSpan.FromMilliseconds(250));
        reporter.Update(_ => Sent(1));
        reporter.Update(_ => Sent(2));
        reporter.Update(_ => Sent(3));

        time.Advance(TimeSpan.FromMilliseconds(250));

        Assert.Equal([1L, 3L], seen.Select(p => p.BytesDone));
    }

    [Fact]
    public void Progress_NeverMoreThanFourReportsInOneSecond_WhateverTheNumberOfUpdates()
    {
        var time = new FakeTimeProvider();
        var seen = new List<BackupProgress>();
        using var reporter = new ProgressReporter(new SyncProgress(seen), time, TimeSpan.FromMilliseconds(250));

        for (var step = 0; step < 100; step++) // an update every 10 ms for one second
        {
            reporter.Update(_ => Sent(step));
            time.Advance(TimeSpan.FromMilliseconds(10));
        }

        Assert.InRange(seen.Count, 4, 5); // at 0, 250, 500, 750 (and at 1000 ms if the last tick counts)
    }

    [Fact]
    public void Progress_Speed_IsTheBytesSentOverTheLastSeconds()
    {
        var time = new FakeTimeProvider();
        using var reporter = new ProgressReporter(null, time, TimeSpan.Zero);

        for (var second = 0; second <= 3; second++)
        {
            var bytes = second * 1_000_000L; // 1 MB every second
            reporter.Update(p => p with { RunBytesSent = bytes });
            time.Advance(TimeSpan.FromSeconds(1));
        }

        reporter.Update(p => p with { RunBytesSent = 4_000_000 });

        Assert.InRange(reporter.Current.BytesPerSecond, 900_000, 1_100_000);
    }

    // ---------------------------------------------------------------- pause

    [Fact]
    public void Pause_SetsTheStateAndTheReason_ResumeClearsThem()
    {
        var pause = new BackupPause();
        Assert.False(pause.IsPaused);

        pause.Pause("Battery is low");
        Assert.True(pause.IsPaused);
        Assert.Equal("Battery is low", pause.Reason);

        pause.Pause("Mobile data"); // only the reason changes
        Assert.Equal("Mobile data", pause.Reason);

        pause.Resume();
        Assert.False(pause.IsPaused);
        Assert.Null(pause.Reason);
    }

    [Fact]
    public void PauseToken_IsCancelledByPause_AndIsNewAfterResume()
    {
        var pause = new BackupPause();
        var before = pause.PauseToken;
        Assert.False(before.IsCancellationRequested);

        pause.Pause("test");
        Assert.True(before.IsCancellationRequested); // a piece on its way is cancelled
        Assert.True(pause.PauseToken.IsCancellationRequested); // a piece started while paused is cancelled at once

        pause.Resume();
        Assert.False(pause.PauseToken.IsCancellationRequested);
    }

    [Fact]
    public async Task WaitForResume_EndsWhenResumed()
    {
        var pause = new BackupPause();
        pause.Pause("test");
        var wait = pause.WaitForResumeAsync(TimeSpan.FromMinutes(30), new FakeTimeProvider(), default);
        Assert.False(wait.IsCompleted);

        pause.Resume();

        Assert.True(await wait);
    }

    [Fact]
    public async Task WaitForResume_EndsAfterTheLimit_WithFalse()
    {
        var time = new FakeTimeProvider();
        var pause = new BackupPause();
        pause.Pause("test");
        var wait = pause.WaitForResumeAsync(TimeSpan.FromMinutes(30), time, default);

        time.Advance(TimeSpan.FromMinutes(31));

        Assert.False(await wait);
    }

    [Fact]
    public async Task WaitForResume_StopWins_ItThrows()
    {
        var pause = new BackupPause();
        pause.Pause("test");
        using var stop = new CancellationTokenSource();
        var wait = pause.WaitForResumeAsync(TimeSpan.FromMinutes(30), new FakeTimeProvider(), stop.Token);

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    private sealed class SyncProgress(List<BackupProgress> seen) : IProgress<BackupProgress>
    {
        public void Report(BackupProgress value) => seen.Add(value);
    }
}
