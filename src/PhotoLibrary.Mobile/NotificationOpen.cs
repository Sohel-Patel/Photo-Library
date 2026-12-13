namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>
/// The tap on the backup notification, passed from Android's activity to the page (task 3.8d). The activity calls <see cref="Request"/>;
/// the page (<c>AppGate</c>) takes it with <see cref="TryTake"/>, at the app start or when it is told by <see cref="Requested"/>.
/// </summary>
public sealed class NotificationOpen
{
    private int _pending;

    /// <summary>Rings when a tap arrives while the app is already running (any thread).</summary>
    public event Action? Requested;

    public void Request()
    {
        Interlocked.Exchange(ref _pending, 1);
        Requested?.Invoke();
    }

    /// <summary>
    /// Drops every page that still listens. The activity calls this when it is created and when it is destroyed: after a swipe
    /// from the recent apps the process (and this object) lives on, but the old page is dead and was never disposed. Without
    /// this, the dead page took the tap and the new page opened on Photos (found by the hand test T10(c), task 3.9b).
    /// </summary>
    public void ForgetListeners() => Requested = null;

    /// <summary>True once for each tap: the one who takes it must act on it.</summary>
    public bool TryTake() => Interlocked.Exchange(ref _pending, 0) == 1;
}
