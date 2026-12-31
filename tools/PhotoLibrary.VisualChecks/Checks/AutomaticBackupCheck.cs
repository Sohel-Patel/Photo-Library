namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Check 5.3: the automatic backup (task 5.3). Part A, Android's background jobs with the app closed, and Part B, the reminder (task 5.3d),
/// run on the emulators; their steps are in <c>PhoneBackupAccessCheck.Automatic.cs</c> and <c>.Reminder.cs</c>, because they need the phone, the test pictures and the clean-up of check 3.8.
/// </summary>
public sealed class AutomaticBackupCheck : IVisualCheck
{
    public string Name => "5.3";

    public string Description => "Automatic backup, Part A (--device emulator-5554; Android 16 and Android 10): the job backs up with the app closed, only after a first backup by hand and only over HTTPS; quiet when nothing waits or the server is off; never beside \"Backup now\"; a 1 GB file over several jobs; Doze, the restricted bucket, an app update, a restart of the phone. Part B: the reminder comes once per reason, a tap opens the Backup tab, a full backup removes it. PL_CHECK_53_PARTS=A or B picks one";

    public bool NeedsLogin => false;

    public Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken) => PhoneBackupAccessCheck.RunAutomaticAsync(run, cancellationToken);
}
