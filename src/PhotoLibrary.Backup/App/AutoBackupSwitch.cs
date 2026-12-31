namespace PhotoLibrary.Backup.App;

/// <summary>
/// Automatic backup on or off (task 5.3c), and the one place that plans or removes Android's jobs for it. <see cref="Apply"/> is called at every
/// app start, after a restart or an update of the phone app, after a login or logout, and when a setting changed.
/// </summary>
/// <param name="stopAutomatic">Ends an automatic run that is going on (<see cref="BackupController.StopAutomatic"/>).</param>
public sealed class AutoBackupSwitch(IBackupSettings settings, IAutoBackupPlan plan, Action stopAutomatic)
{
    private readonly Lock _lock = new();
    private bool _loggedOut;

    public bool IsOn => settings.AutoBackup;

    /// <summary>The box "New: automatic backup" (a phone that updated) still waits for an answer.</summary>
    public bool ShowNote => settings.ShowAutoBackupNote && !settings.AutoBackup;

    /// <summary>"Turn on" or "Not now". Either way the box does not come again.</summary>
    public void AnswerNote(bool turnOn)
    {
        settings.ShowAutoBackupNote = false;
        if (turnOn)
        {
            Set(true);
        }
    }

    public void Set(bool on)
    {
        settings.AutoBackup = on;
        settings.ShowAutoBackupNote = false; // the person has seen the switch and used it
        Apply();
        if (!on)
        {
            stopAutomatic();
        }
    }

    /// <summary>
    /// The app knows now whether somebody is logged in. Before that (the app just started) the jobs stay planned: a job that finds nobody ends
    /// at once.
    /// </summary>
    public void LoginChanged(bool loggedIn)
    {
        _loggedOut = !loggedIn;
        Apply();
    }

    public void Apply()
    {
        lock (_lock)
        {
            if (settings.AutoBackup && !_loggedOut)
            {
                plan.Plan(settings.WifiOnly);
            }
            else
            {
                plan.Remove();
            }
        }
    }
}
