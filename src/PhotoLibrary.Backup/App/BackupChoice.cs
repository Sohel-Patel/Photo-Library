namespace PhotoLibrary.Backup.App;

/// <summary>
/// What the phone backs up (task 5.2, plan <c>docs/tasks/5.2-what-to-back-up.md</c>). The choice is a setting of each phone.
/// The scan and the engine follow it (5.2c). There is no setting for it yet: until 5.2d the app always gives <see cref="Everything"/>.
/// </summary>
public enum BackupChoice
{
    /// <summary>Only the photos and videos in the phone's camera folder (<see cref="Phone.CameraFolderRules"/>).</summary>
    CameraOnly,

    /// <summary>All photos and videos on the phone.</summary>
    Everything,
}
