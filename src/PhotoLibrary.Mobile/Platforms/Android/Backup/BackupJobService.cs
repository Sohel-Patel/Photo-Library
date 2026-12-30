using Android.App;
using Android.App.Job;
using Android.Content;
using Android.OS;
using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// Android starts this for an automatic backup (task 5.3c), usually without a screen and often in an app that was started only for it. The work is in
/// <see cref="BackgroundStart"/>. There is no foreground service and no notification: the run is short, and Android stops it when it must.
/// </summary>
[Service(Name = ServiceName, Permission = "android.permission.BIND_JOB_SERVICE", Exported = true)] // only Android itself has this permission
public sealed class BackupJobService : JobService
{
    public const string ServiceName = "com.suhel.photos.BackupJobService";

    /// <summary>How long the phone stays awake after Android stopped a job, for a login renewal that has begun.</summary>
    private const long EndingLimitMs = 30_000;

    private readonly Lock _lock = new();
    private readonly Dictionary<int, CancellationTokenSource> _running = [];

    public override bool OnStartJob(JobParameters? jobParameters)
    {
        var services = IPlatformApplication.Current?.Services;
        if (jobParameters is null || services is null)
        {
            return false;
        }

        var stop = new CancellationTokenSource();
        lock (_lock)
        {
            _running[jobParameters.JobId] = stop;
        }

        _ = Task.Run(() => RunAsync(services, jobParameters, stop));
        return true; // the work goes on
    }

    /// <summary>Android wants the job to end now: like "Stop". The half upload stays, and the next job goes on.</summary>
    public override bool OnStopJob(JobParameters? jobParameters)
    {
        lock (_lock)
        {
            if (jobParameters is not null && _running.Remove(jobParameters.JobId, out var stop))
            {
                KeepAwakeForTheEnd();
                stop.Cancel();
            }
        }

        return false; // no extra try: the hourly job comes again by itself
    }

    private async Task RunAsync(IServiceProvider services, JobParameters job, CancellationTokenSource stop)
    {
        try
        {
            var outcome = await services.GetRequiredService<BackgroundStart>().RunAsync(stop.Token);
            Android.Util.Log.Info("PhotoLibrary", $"automatic backup {job.JobId}: {outcome}");
        }
        catch (Exception exception) when (exception is not System.OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"automatic backup {job.JobId} failed: {exception.GetType().Name}: {exception.Message}");
        }

        bool stopped;
        lock (_lock)
        {
            stopped = !(_running.TryGetValue(job.JobId, out var mine) && mine == stop);
            if (!stopped)
            {
                _running.Remove(job.JobId);
            }
        }

        if (!stopped)
        {
            JobFinished(job, false);
        }

        // The new photo job is used up. Photos that came during the run are found by the hourly job.
        services.GetRequiredService<AutoBackupSwitch>().Apply();
    }

    private void KeepAwakeForTheEnd()
    {
        try
        {
            if (GetSystemService(PowerService) is PowerManager power && power.NewWakeLock(WakeLockFlags.Partial, "PhotoLibrary:job-end") is { } awake)
            {
                awake.Acquire(EndingLimitMs); // Android lets it go by itself
            }
        }
        catch (Exception exception) when (exception is not System.OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"not kept awake: {exception.Message}");
        }
    }
}
