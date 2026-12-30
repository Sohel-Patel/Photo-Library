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

    public void Set(bool on)
    {
        settings.AutoBackup = on;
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
