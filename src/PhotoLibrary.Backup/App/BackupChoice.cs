namespace PhotoLibrary.Backup.App;

/// <summary>
/// What the phone backs up (task 5.2, plan <c>docs/tasks/5.2-what-to-back-up.md</c>). The choice is a setting of each phone
/// (<see cref="IBackupSettings.Choice"/>); the scan and the engine follow it.
/// </summary>
public enum BackupChoice
{
    /// <summary>Only the photos and videos in the phone's camera folder (<see cref="Phone.CameraFolderRules"/>).</summary>
    CameraOnly,

    /// <summary>All photos and videos on the phone.</summary>
    Everything,
}

/// <summary>How the app came to this phone, as far as Android can tell.</summary>
public enum InstallKind
{
    /// <summary>A first install that was never updated, and the app has saved nothing yet.</summary>
    New,

    /// <summary>The app was installed before and then updated.</summary>
    Updated,

    /// <summary>Android does not say, or what it says does not fit what the app has saved.</summary>
    Unknown,
}

/// <summary>
/// The choice a phone starts with (decided ONCE, at the first start of a version that has the choice, and then saved). A new install gets
/// "Camera only" (Q1). A phone that updates keeps "Everything" (Q2): an update never changes what is backed up. When the app cannot tell,
/// it takes "Everything", so that nothing silently stops being backed up.
/// </summary>
public static class BackupChoiceRules
{
    /// <param name="firstInstallMs">Android's <c>PackageInfo.firstInstallTime</c>: when the app was first installed. Null when it cannot be read.</param>
    /// <param name="lastUpdateMs">Android's <c>PackageInfo.lastUpdateTime</c>: the same time until the app is updated.</param>
    /// <param name="hasSavedData">The app has already saved something (a server, a setting, its backup list).</param>
    public static InstallKind KindOf(long? firstInstallMs, long? lastUpdateMs, bool hasSavedData)
    {
        if (firstInstallMs is not > 0 || lastUpdateMs is not > 0)
        {
            return InstallKind.Unknown;
        }

        if (firstInstallMs != lastUpdateMs)
        {
            return InstallKind.Updated;
        }

        return hasSavedData ? InstallKind.Unknown : InstallKind.New;
    }

    /// <summary>Saves the starting choice when none is saved yet. Call it at every app start, before anything else is saved.</summary>
    public static void DecideOnce(IBackupSettings settings, long? firstInstallMs, long? lastUpdateMs, bool hasSavedData)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.HasChoice)
        {
            return;
        }

        var kind = KindOf(firstInstallMs, lastUpdateMs, hasSavedData);

        // The note first: if the app is killed between the two, the next start decides again.
        settings.ShowNewChoiceNote = kind != InstallKind.New;
        settings.Choice = kind == InstallKind.New ? BackupChoice.CameraOnly : BackupChoice.Everything;
    }
}

/// <summary>The question before the backup choice changes: its words, with the numbers.</summary>
public sealed record ChoiceQuestion(BackupChoice To, string Title, string Message, string ConfirmText)
{
    public static ChoiceQuestion For(BackupChoice to, Engine.ChoiceChange change, bool wifiOnly)
    {
        ArgumentNullException.ThrowIfNull(change);
        return to == BackupChoice.CameraOnly
            ? new ChoiceQuestion(to, BackupTexts.CameraOnlyQuestionTitle, BackupTexts.CameraOnlyQuestion(change.StayOnServer), BackupTexts.CameraOnlyOption)
            : new ChoiceQuestion(to, BackupTexts.EverythingQuestionTitle, BackupTexts.EverythingQuestion(change.AddedCount, change.AddedBytes, wifiOnly), BackupTexts.EverythingOption);
    }
}
