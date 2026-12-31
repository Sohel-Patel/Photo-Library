#if DEBUG
namespace PhotoLibrary.Mobile.DebugBackup;

// DEBUG BUILDS ONLY (task 5.3d): see DebugBackupHost.

/// <summary>The clock of the backup reminder only: check 5.3 Part B moves it by days (kept over an app start). Logins and the backup itself keep the real clock.</summary>
public sealed class DebugClock : TimeProvider
{
    private const string Key = "debug.clock-days";

    public static int DaysAhead
    {
        get => Preferences.Default.Get(Key, 0);
        set => Preferences.Default.Set(Key, value);
    }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddDays(DaysAhead);
}
#endif
