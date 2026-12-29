namespace PhotoLibrary.Backup.App;

/// <summary>
/// What the backup notification can do on the phone (Android's NotificationManager and the foreground service, task 3.8c). Behind an interface so
/// the order of the calls can be tested without a phone (<see cref="BackupNotificationFlow"/>).
/// </summary>
public interface IBackupNotificationShade
{
    /// <summary>Makes the service a foreground service with this notification (Android wants it at once).</summary>
    void StartForeground(int id, BackupNotice notice);

    /// <summary>Posts a notification, or updates the one with this id.</summary>
    void Show(int id, BackupNotice notice, bool running);

    /// <summary>The service is no longer a foreground service. <paramref name="removeNotification"/>: its notification goes away too.</summary>
    void StopForeground(bool removeNotification);

    /// <summary>Takes a notification away.</summary>
    void Cancel(int id);
}

/// <summary>
/// The order of the backup notification's calls during one run of the foreground service: the progress notification while the run goes on
/// (at most once a second, only when its words changed), and the answer at the end ("Backup complete", "Backup finished · …", "Backup ended").
/// All calls happen under one lock, so a late progress update can never come after the end.
/// </summary>
public sealed class BackupNotificationFlow(IBackupNotificationShade shade, TimeProvider time)
{
    /// <summary>The progress notification of a running backup (the foreground service's own).</summary>
    public const int RunningId = 3801;

    /// <summary>
    /// The answer after the run. Its OWN id, so it is a new notification and never an update of the progress one: Android drops updates that
    /// come too fast (about 5 a second), but never a new notification or a removal.
    /// </summary>
    public const int EndedId = 3802;

    private readonly Lock _lock = new();
    private string _lastWords = "";
    private long? _lastShown;
    private bool _ended;

    /// <summary>The service started: the first words, at once.</summary>
    public void Started(BackupNotice first)
    {
        ArgumentNullException.ThrowIfNull(first);
        lock (_lock)
        {
            shade.Cancel(EndedId); // the answer of the last run goes: a new run starts
            shade.StartForeground(RunningId, first);
            _lastWords = Words(first);
            _lastShown = time.GetTimestamp();
        }
    }

    /// <summary>The run's progress now (the service asks every second). Shown only when the words changed.</summary>
    public void Progress(BackupNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        lock (_lock)
        {
            if (_ended)
            {
                return;
            }

            var words = Words(notice);
            var since = _lastShown is { } last ? time.GetElapsedTime(last) : TimeSpan.MaxValue;
            if (!DeviceConditionRules.ShouldUpdateNotification(since, words == _lastWords, force: false))
            {
                return;
            }

            _lastWords = words;
            _lastShown = time.GetTimestamp();
            shade.Show(RunningId, notice, running: true);
        }
    }

    /// <summary>
    /// The run is over: the progress notification is TAKEN AWAY with the foreground service, and the answer is posted as a new notification, which stays
    /// and can be swiped away. (Until 2026-12-29 the progress notification was kept and updated to the answer: right after a progress update that
    /// update could be dropped by Android, and "Asking the server… (6 of 10)" with its Stop button stayed. Owner's hand test.)
    /// </summary>
    public void Ended(BackupNotice answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        lock (_lock)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            shade.StopForeground(removeNotification: true);
            shade.Show(EndedId, answer, running: false);
        }
    }

    /// <summary>The service ends with nothing to say (Android's time limit, no backup parts): the progress notification goes away.</summary>
    public void EndedSilently()
    {
        lock (_lock)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            shade.StopForeground(removeNotification: true);
        }
    }

    private static string Words(BackupNotice notice) =>
        $"{notice.Title}|{notice.Text}|{(notice.Percent is { } p ? (int)Math.Round(p) : -1)}";
}
