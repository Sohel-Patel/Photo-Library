namespace PhotoLibrary.Backup.App;

/// <summary>
/// The automatic backup a phone starts with, decided ONCE and then saved (task 5.3, question A2). A new install: on. A phone that updates, or
/// one the app cannot judge: off, with the note "New: automatic backup". An update never starts something by itself.
/// </summary>
public static class AutoBackupStart
{
    public static void DecideOnce(IBackupSettings settings, InstallKind kind)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.HasAutoBackup)
        {
            return;
        }

        // The note first: if the app is killed between the two, the next start decides again.
        settings.ShowAutoBackupNote = kind != InstallKind.New;
        settings.AutoBackup = kind == InstallKind.New;
    }
}
