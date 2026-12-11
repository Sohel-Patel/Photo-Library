using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// The place where a backup runs (task 3.8c, decision D6): a foreground service of type <c>dataSync</c> (the "user-initiated" job type
/// exists only on Android 14+). <see cref="AndroidBackupHost"/> starts it when the person taps "Backup now" with the app on the screen;
/// it shows the notification, calls <see cref="BackupController.RunAsync"/> and ends itself when that returns. It is NOT sticky: if
/// Android or the phone maker kills it, nothing restarts it by itself (owner answer 2): the app says the backup was stopped and
/// "Backup now" goes on from the saved place.
/// <list type="bullet">
/// <item>The notification Stop button comes here as <see cref="ActionStop"/> and stops the run the same clean way as the app's button.</item>
/// <item>Android 15+ lets a dataSync service run 6 hours in 24: <see cref="OnTimeout(int, ForegroundService)"/> stops the run cleanly
/// (the screen says Android stopped it) and ends the service within the few seconds Android allows.</item>
/// <item>The stay-awake locks are the controller's job, not this class's: they are let go in every ending (see <see cref="BackupController"/>).</item>
/// </list>
/// </summary>
[Service(Name = "com.suhel.photos.BackupForegroundService", Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class BackupForegroundService : Service
{
    public const string ActionStop = "com.suhel.photos.BACKUP_STOP";

    /// <summary>How long after Android's time-limit call the service may still run (Android wants it to end within a few seconds).</summary>
    private static readonly TimeSpan TimeoutGrace = TimeSpan.FromSeconds(4);

    private readonly BackupNotifications _notifications = new();
    private readonly Lock _lock = new();
    private CancellationTokenSource? _serviceStop;
    private Task? _run;
    private Timer? _updater;
    private string _lastWords = "";
    private bool _ended;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var controller = IPlatformApplication.Current?.Services.GetService<BackupController>();

        if (intent?.Action == ActionStop)
        {
            // The Stop button of the notification (a service that is not running gets here only by a late tap: just end).
            controller?.Stop(StopReason.Person);
            if (_run is null)
            {
                StopSelf();
            }

            return StartCommandResult.NotSticky;
        }

        lock (_lock)
        {
            if (_run is not null)
            {
                return StartCommandResult.NotSticky; // a second start while running: the run goes on
            }
        }

        _notifications.EnsureChannel();
        var first = BackupNotice.ForRun(controller?.Status ?? new BackupStatus(BackupPhase.Starting, null, null, null, null));

        // Must happen at once (Android gives about 5 seconds). The type is given on purpose: Android 14+ insists on it.
        StartForeground(BackupNotifications.NotificationId, _notifications.BuildRunning(first), ForegroundService.TypeDataSync);

        if (controller is null)
        {
            StopForeground(StopForegroundFlags.Remove);
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        _serviceStop = new CancellationTokenSource();
        var token = _serviceStop.Token;
        _updater = new Timer(_ => UpdateNotification(controller), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        lock (_lock)
        {
            _run = Task.Run(() => RunAsync(controller, token));
        }

        return StartCommandResult.NotSticky;
    }

    // Android 15+: the dataSync limit (6 hours in 24) was reached. Stop the run the clean way, then end within the grace time.
    public override void OnTimeout(int startId, ForegroundService fgsType)
    {
        var controller = IPlatformApplication.Current?.Services.GetService<BackupController>();
        controller?.Stop(StopReason.AndroidTimeLimit);
        Android.Util.Log.Info("PhotoLibrary", "Android's time limit for the backup service was reached: stopping");
        Task? run;
        lock (_lock)
        {
            run = _run;
        }

        _ = Task.Run(async () =>
        {
            if (run is not null)
            {
                await Task.WhenAny(run, Task.Delay(TimeoutGrace));
            }

            EndService();
        });
    }

    public override void OnDestroy()
    {
        // Android (or StopSelf) ended the service: whatever still runs stops, and the controller lets go of its locks.
        _updater?.Dispose();
        _updater = null;
        try
        {
            _serviceStop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }

        base.OnDestroy();
    }

    private async Task RunAsync(BackupController controller, CancellationToken serviceToken)
    {
        BackupRunResult result;
        try
        {
            result = await controller.RunAsync(serviceToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            result = new BackupRunResult(BackupRunKind.Failed, exception.Message); // RunAsync does not throw; belt and braces
        }

        _updater?.Dispose();
        _updater = null;

        // The service ends; its notification stays as the answer ("Backup complete", "Backup ended") and can be swiped away.
        lock (_lock)
        {
            _ended = true;
        }

        StopForeground(StopForegroundFlags.Detach);
        _notifications.Show(_notifications.BuildEnded(BackupNotice.ForEnd(result)));
        StopSelf();
    }

    // Redraws the notification when its words changed, at most once a second (the timer's own rhythm).
    private void UpdateNotification(BackupController controller)
    {
        lock (_lock)
        {
            if (_ended)
            {
                return;
            }

            var notice = BackupNotice.ForRun(controller.Status);
            var words = $"{notice.Title}|{notice.Text}|{(notice.Percent is { } p ? (int)Math.Round(p) : -1)}";
            if (!DeviceConditionRules.ShouldUpdateNotification(TimeSpan.FromSeconds(1), words == _lastWords, force: false))
            {
                return;
            }

            _lastWords = words;
            _notifications.Show(_notifications.BuildRunning(notice));
        }
    }

    private void EndService()
    {
        lock (_lock)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
        }

        StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }
}
