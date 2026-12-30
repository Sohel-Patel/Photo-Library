using Android.App.Job;
using Android.Content;
using Android.Net;
using Android.Provider;
using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// Android's two jobs for the automatic backup (task 5.3c): one about every hour, which Android keeps over a restart, and one a few minutes after a
/// new photo. The second is only a bonus: Android can not keep or repeat it, so it is planned again after it ran and at every app start.
/// <see cref="BackupJobService"/> does the work.
/// </summary>
public sealed class AndroidAutoBackupPlan : IAutoBackupPlan
{
    public const int HourlyJob = 5301;
    public const int NewPhotoJob = 5302;

    private const long Hour = 60 * 60 * 1000;
    private const long AfterLastPhoto = 2 * 60 * 1000;   // no new photo for 2 minutes ...
    private const long AfterFirstPhoto = 10 * 60 * 1000; // ... or 10 minutes since the first one

    private readonly Context _context = Android.App.Application.Context;

    public void Plan(bool wifiOnly) => Quietly(jobs =>
    {
        foreach (var id in (int[])[HourlyJob, NewPhotoJob])
        {
            // Planning a job that is running would stop it, and planning the hourly one again would start its hour again.
            if (!IsPlanned(jobs, id, wifiOnly))
            {
                jobs.Schedule(Build(id, wifiOnly));
            }
        }
    });

    public void Remove() => Quietly(jobs =>
    {
        jobs.Cancel(HourlyJob);
        jobs.Cancel(NewPhotoJob);
    });

    /// <summary>For the log and the checks: which jobs Android has now.</summary>
    public string Describe()
    {
        var text = "";
        Quietly(jobs => text = string.Join(",", jobs.AllPendingJobs
            .Where(j => j.Id is HourlyJob or NewPhotoJob)
            .OrderBy(j => j.Id)
            .Select(j => $"{(j.Id == HourlyJob ? "hourly" : "new-photo")}:{(IsForFreeNetworks(j) ? "wifi" : "any")}")));
        return text.Length == 0 ? "none" : text;
    }

    private JobInfo Build(int id, bool wifiOnly)
    {
        var builder = new JobInfo.Builder(id, new ComponentName(_context.PackageName!, BackupJobService.ServiceName));
        builder.SetRequiredNetworkType(wifiOnly ? NetworkType.Unmetered : NetworkType.Any);
        builder.SetRequiresBatteryNotLow(true);
        if (id == HourlyJob)
        {
            builder.SetPeriodic(Hour);
            builder.SetPersisted(true);
        }
        else
        {
            foreach (var photos in new[] { MediaStore.Images.Media.ExternalContentUri, MediaStore.Video.Media.ExternalContentUri })
            {
                builder.AddTriggerContentUri(new JobInfo.TriggerContentUri(photos!, TriggerContentUriFlags.NotifyForDescendants));
            }

            builder.SetTriggerContentUpdateDelay(AfterLastPhoto);
            builder.SetTriggerContentMaxDelay(AfterFirstPhoto);
        }

        return builder.Build()!;
    }

    private static bool IsPlanned(JobScheduler jobs, int id, bool wifiOnly) =>
        jobs.GetPendingJob(id) is { } job && IsForFreeNetworks(job) == wifiOnly;

    private static bool IsForFreeNetworks(JobInfo job) => job.RequiredNetwork?.HasCapability(NetCapability.NotMetered) == true;

    private void Quietly(Action<JobScheduler> action)
    {
        try
        {
            if (_context.GetSystemService(Context.JobSchedulerService) is JobScheduler jobs)
            {
                action(jobs);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Android.Util.Log.Warn("PhotoLibrary", $"automatic backup not planned: {exception.Message}");
        }
    }
}
