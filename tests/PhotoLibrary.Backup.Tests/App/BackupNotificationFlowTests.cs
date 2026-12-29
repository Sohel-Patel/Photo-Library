using Microsoft.Extensions.Time.Testing;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;

namespace PhotoLibrary.Backup.Tests.App;

/// <summary>
/// The owner's hand test (2026-12-29): after "Backup now" ended with "Backup finished · 1 item could not be backed up", the notification
/// "Backing up photos — Asking the server what it already has (6 of 10)…" with its Stop button stayed for more than 10 minutes.
/// Android limits how fast an app may UPDATE a notification that is already there (about 5 a second, a moving average; an update over the limit is
/// dropped without a word). Posting a NEW notification and taking one away are not limited. These tests play that shade (<see cref="AndroidLikeShade"/>).
/// </summary>
public sealed class BackupNotificationFlowTests
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly AndroidLikeShade _shade;
    private readonly BackupNotificationFlow _flow;

    public BackupNotificationFlowTests()
    {
        _shade = new AndroidLikeShade(_clock);
        _flow = new BackupNotificationFlow(_shade, _clock);
    }

    private static BackupNotice Running(string text) => new(BackupTexts.NotificationRunning, text, null);

    private static readonly BackupNotice Finished =
        BackupNotice.ForEnd(new BackupRunResult(BackupRunKind.Complete, "done", ItemsNotAccepted: 1));

    private void RunWithProgressEverySecond(int seconds)
    {
        _flow.Started(Running(BackupTexts.StartingBackup));
        for (var i = 1; i <= seconds; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            _flow.Progress(Running($"Asking the server what it already has ({i} of 10)…"));
        }
    }

    [Fact]
    public void AnEndRightAfterAProgressUpdate_ReplacesTheProgressNotification()
    {
        RunWithProgressEverySecond(6); // the last words: "(6 of 10)"
        _clock.Advance(TimeSpan.FromMilliseconds(5)); // the run ends a moment later (Not accepted items end it quickly)

        _flow.Ended(Finished);

        var shown = Assert.Single(_shade.Visible);
        Assert.False(shown.Running); // no Stop button, can be swiped away
        Assert.Equal(BackupTexts.NotificationFinished, shown.Notice.Title);
        Assert.False(_shade.IsForeground);
    }

    [Fact]
    public void AnEndLongAfterTheLastUpdate_ReplacesTheProgressNotification()
    {
        RunWithProgressEverySecond(3);
        _clock.Advance(TimeSpan.FromSeconds(20));

        _flow.Ended(Finished);

        var shown = Assert.Single(_shade.Visible);
        Assert.False(shown.Running);
        Assert.Equal(BackupTexts.NotificationFinished, shown.Notice.Title);
    }

    [Fact]
    public void ProgressAfterTheEnd_ChangesNothing()
    {
        RunWithProgressEverySecond(2);
        _flow.Ended(Finished);

        _clock.Advance(TimeSpan.FromSeconds(1));
        _flow.Progress(Running("late"));

        var shown = Assert.Single(_shade.Visible);
        Assert.False(shown.Running);
    }

    [Fact]
    public void Progress_IsShownOnlyWhenTheWordsChange_AtMostOnceASecond()
    {
        _flow.Started(Running(BackupTexts.StartingBackup));
        _clock.Advance(TimeSpan.FromSeconds(1));
        _flow.Progress(Running("a"));
        _flow.Progress(Running("b")); // the same second: not yet
        _clock.Advance(TimeSpan.FromSeconds(1));
        _flow.Progress(Running("b"));
        _clock.Advance(TimeSpan.FromSeconds(1));
        _flow.Progress(Running("b")); // the same words

        Assert.Equal(3, _shade.Calls.Count(c => c.StartsWith("show", StringComparison.Ordinal))); // the start, "a", "b"
    }

    [Fact]
    public void AnEndWithNothingToSay_RemovesTheProgressNotification()
    {
        RunWithProgressEverySecond(2);

        _flow.EndedSilently();

        Assert.Empty(_shade.Visible);
        Assert.False(_shade.IsForeground);
    }

    [Fact]
    public void ANewRun_TakesTheAnswerOfTheLastRunAway()
    {
        RunWithProgressEverySecond(2);
        _flow.Ended(Finished);
        var next = new BackupNotificationFlow(_shade, _clock);
        _clock.Advance(TimeSpan.FromMinutes(5));

        next.Started(Running(BackupTexts.StartingBackup));

        var shown = Assert.Single(_shade.Visible);
        Assert.True(shown.Running);
    }

    [Fact]
    public void ThePretendShade_DropsAFastUpdate_LikeAndroid()
    {
        // The test's own shade must really drop fast updates, or the tests above would prove nothing.
        _shade.Show(1, Running("a"), running: true);
        _clock.Advance(TimeSpan.FromSeconds(1));
        _shade.Show(1, Running("b"), running: true);
        _clock.Advance(TimeSpan.FromMilliseconds(2));
        _shade.Show(1, Running("c"), running: true);
        _clock.Advance(TimeSpan.FromMilliseconds(2));
        _shade.Show(1, Running("d"), running: true);

        Assert.Equal("c", Assert.Single(_shade.Visible).Notice.Text); // "d" came too fast
        Assert.Contains("dropped", _shade.Calls[^1], StringComparison.Ordinal);
    }

    /// <summary>
    /// A shade with Android's rule for updates (NotificationManagerService: an update of a notification that is already there is dropped while the
    /// app's enqueue rate is over 5 a second; the rate is a moving average of the time between enqueues, weight 0.8 for the newest). A new
    /// notification and a cancel always pass. StopForeground with the notification kept counts as one more enqueue of it (the system takes the
    /// foreground flag off by updating it).
    /// </summary>
    private sealed class AndroidLikeShade(TimeProvider clock) : IBackupNotificationShade
    {
        private const double MaxRate = 5;
        private readonly Dictionary<int, (BackupNotice Notice, bool Running)> _shown = [];
        private double _interval = 10; // seconds between enqueues, estimated
        private long? _lastEnqueue;
        private int? _foregroundId;

        public List<string> Calls { get; } = [];

        public bool IsForeground => _foregroundId is not null;

        public IReadOnlyList<(BackupNotice Notice, bool Running)> Visible => [.. _shown.Values];

        public void StartForeground(int id, BackupNotice notice)
        {
            Calls.Add($"start {id}");
            _foregroundId = id;
            Enqueue(id, notice, running: true);
        }

        public void Show(int id, BackupNotice notice, bool running) => Enqueue(id, notice, running);

        public void StopForeground(bool removeNotification)
        {
            Calls.Add($"stop-foreground remove={removeNotification}");
            if (_foregroundId is { } id)
            {
                if (removeNotification)
                {
                    _shown.Remove(id);
                }
                else if (_shown.TryGetValue(id, out var current))
                {
                    Enqueue(id, current.Notice, current.Running); // the flag is taken off by an update
                }
            }

            _foregroundId = null;
        }

        public void Cancel(int id)
        {
            Calls.Add($"cancel {id}");
            _shown.Remove(id);
        }

        private void Enqueue(int id, BackupNotice notice, bool running)
        {
            var now = clock.GetTimestamp();
            if (_lastEnqueue is { } last)
            {
                _interval = (0.8 * clock.GetElapsedTime(last, now).TotalSeconds) + (0.2 * _interval);
            }

            _lastEnqueue = now;
            var rate = 1 / Math.Max(_interval, 0.0005);
            if (_shown.ContainsKey(id) && rate > MaxRate)
            {
                Calls.Add($"show {id} dropped (rate {rate:0.0}/s): {notice.Text}");
                return;
            }

            Calls.Add($"show {id}: {notice.Text}");
            _shown[id] = (notice, running);
        }
    }
}
