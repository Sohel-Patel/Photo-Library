namespace PhotoLibrary.Backup.App;

/// <summary>
/// What the phone backs up (task 5.2, plan <c>docs/tasks/5.2-what-to-back-up.md</c>). The choice is a setting of each phone.
/// Nothing uses it yet: the backup still takes everything (the list and the engine follow the choice in step 5.2c).
/// </summary>
public enum BackupChoice
{
    /// <summary>Only the photos and videos in the phone's camera folder (<see cref="Phone.CameraFolderRules"/>).</summary>
    CameraOnly,

    /// <summary>All photos and videos on the phone.</summary>
    Everything,
}
