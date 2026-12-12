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

    /// <summary>True once for each tap: the one who takes it must act on it.</summary>
    public bool TryTake() => Interlocked.Exchange(ref _pending, 0) == 1;
}
