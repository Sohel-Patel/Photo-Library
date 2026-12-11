namespace PhotoLibrary.Backup;

/// <summary>
/// Who the backup list belongs to: one server (by its <see cref="ServerId"/>, not its address) and one account on it.
/// When either one changes, the list forgets what the OLD server confirmed (the fingerprints stay).
/// </summary>
public sealed record BackupTarget(string ServerId, string UserName);
