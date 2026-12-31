using PhotoLibrary.Backup.Engine;

namespace PhotoLibrary.Backup.App;

/// <summary>Shows or removes the one reminder: on Android a notification in its own channel. Neither call may throw.</summary>
public interface IReminderNotifier
{
    void Show(BackupNotice notice);

    void Remove();
}

/// <summary>
/// Tells the person, once per reason, that the automatic backup does not work (task 5.3d; the rules are <see cref="ReminderRules"/>). Everything else
/// about a job stays quiet. Nothing is said while automatic backup is off.
/// </summary>
public sealed class BackupReminder(IBackupSettings settings, IReminderNotifier notifier, TimeProvider time)
{
    private readonly Lock _lock = new();
    private bool _loginEnded; // since the job started

    /// <summary>A job starts: call it before <see cref="AfterJob"/>.</summary>
    public void JobStarts()
    {
        lock (_lock)
        {
            _loginEnded = false;
        }
    }

    /// <summary>One job has ended.</summary>
    /// <param name="work">What waited before it, when the job looked.</param>
    /// <param name="accountTurnedOff">The login ended because the admin turned the account off.</param>
    public void AfterJob(AutoBackupBlock? block, BackupRunResult? result, WaitingWork? work, bool accountTurnedOff)
    {
        if (result is { IsComplete: true } || block == AutoBackupBlock.NothingWaiting)
        {
            AfterFullBackup();
            return;
        }

        var problems = new List<ReminderReason>();
        if (result?.Kind == BackupRunKind.LoginEnded)
        {
            problems.Add(accountTurnedOff ? ReminderReason.AccountTurnedOff : ReminderReason.LoginLost);
        }

        if (block is AutoBackupBlock.PhotosNotAllowed or AutoBackupBlock.OnlySomePhotos or AutoBackupBlock.LocationNotAllowed)
        {
            problems.Add(ReminderReason.PhotosNotAllowed);
        }

        if (result?.Kind == BackupRunKind.ServerFull)
        {
            problems.Add(ReminderReason.ServerFull);
        }

        if (work is { Count: > 0 } && ReminderRules.HasWaitedTooLong(work.OldestSince, work.LastFullBackup, time.GetUtcNow()))
        {
            problems.Add(ReminderReason.WaitingTooLong);
        }

        Say(problems, work?.Count ?? 0);
    }

    /// <summary>
    /// Nobody is logged in any more. Call it before the jobs are removed: that also stops the job that is running, whose result is then only "time
    /// is up", and "5 days" must not take the place of "log in again".
    /// </summary>
    /// <param name="onTheScreen">The person has the app open and sees the Login page: nothing is said.</param>
    public void LoginEnded(bool accountTurnedOff, bool onTheScreen)
    {
        lock (_lock)
        {
            _loginEnded = true;
        }

        if (!onTheScreen)
        {
            Say([accountTurnedOff ? ReminderReason.AccountTurnedOff : ReminderReason.LoginLost], 0);
        }
    }

    /// <summary>Everything is backed up, also after "Backup now": the reminder goes, and a new problem may be told again.</summary>
    public void AfterFullBackup()
    {
        lock (_lock)
        {
            if (settings.RemindedFor.Count > 0)
            {
                settings.RemindedFor = new HashSet<ReminderReason>();
                notifier.Remove();
            }
        }
    }

    private void Say(IReadOnlyCollection<ReminderReason> problems, int waiting)
    {
        lock (_lock)
        {
            if (_loginEnded)
            {
                problems = [.. problems.Where(problem => problem is ReminderReason.LoginLost or ReminderReason.AccountTurnedOff)];
            }

            var said = settings.RemindedFor;
            if (settings.AutoBackup && ReminderRules.WhatToSay(problems, said) is { } reason)
            {
                settings.RemindedFor = said.Append(reason).ToHashSet(); // first: a crash must not make it come every hour
                notifier.Show(ReminderTexts.For(reason, waiting));
            }
        }
    }
}

/// <summary>The words of the reminder. Never a file name; the lock screen shows the title only.</summary>
public static class ReminderTexts
{
    public const string ChannelName = "Backup reminders";
    public const string ChannelDescription = "Tells you when your photos are not backed up";

    public static BackupNotice For(ReminderReason reason, int waiting)
    {
        var (title, text) = reason switch
        {
            ReminderReason.LoginLost => ("Log in again to go on with the backup", ""),
            ReminderReason.AccountTurnedOff => ("Your account is turned off", "Ask the person who runs the server."),
            ReminderReason.PhotosNotAllowed => ("Backup needs access to your photos", ""),
            ReminderReason.ServerFull => ("Your server is full", "New photos are not backed up."),
            _ => ("Your photos were not backed up for 5 days",
                $"{(waiting == 1 ? "1 item is" : $"{waiting} items are")} waiting. Turn on your server PC and open the app at home."),
        };
        return new BackupNotice(title, text, null, title);
    }

    /// <summary>
    /// The same words as a box on the Backup tab, for a person who does not allow notifications (plan 3.4). Null: nothing to say. The tab is only
    /// there for a person who is logged in, so a lost login is never in the box.
    /// </summary>
    public static BackupNotice? BoxFor(IReadOnlySet<ReminderReason> told, PermissionSnapshot permissions, int waiting)
    {
        ArgumentNullException.ThrowIfNull(told);
        ArgumentNullException.ThrowIfNull(permissions);
        if (permissions.Notifications)
        {
            return null;
        }

        foreach (var reason in told.Order())
        {
            var isPast = reason is ReminderReason.LoginLost or ReminderReason.AccountTurnedOff
                || (reason == ReminderReason.PhotosNotAllowed && permissions.AllowsBackup)
                || (reason == ReminderReason.WaitingTooLong && waiting == 0);
            if (!isPast)
            {
                return For(reason, waiting);
            }
        }

        return null;
    }
}
