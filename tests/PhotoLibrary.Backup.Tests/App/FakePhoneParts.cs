using PhotoLibrary.Backup.App;

namespace PhotoLibrary.Backup.Tests.App;

// Pretend versions of the phone parts the controller talks to. Each one lets a test change what the "phone" says.

internal sealed class FakeAccount(BackupTarget? target) : IBackupAccount
{
    public BackupTarget? Current { get; set; } = target;

    public bool IsChecking { get; set; }
}

internal sealed class FakeServerOnline : IServerOnline
{
    private bool _isOnline = true;

    public bool IsOnline
    {
        get => _isOnline;
        set
        {
            _isOnline = value;
            Changed?.Invoke();
        }
    }

    public event Action? Changed;
}

internal sealed class FakePermissions : IBackupPermissions
{
    public PermissionSnapshot Now { get; set; } = new(PhotoAccess.All, PhotoLocation: true, Notifications: true);

    public PermissionSnapshot Read() => Now;
}

internal sealed class FakeDevice : IDeviceConditions
{
    private DeviceConditions _current = new(NetworkKind.Unmetered, BatteryPercent: 80, Charging: false);

    public DeviceConditions Current
    {
        get => _current;
        set
        {
            _current = value;
            Changed?.Invoke();
        }
    }

    public event Action? Changed;
}

internal sealed class FakeSettings : IBackupSettings
{
    public bool WifiOnly { get; set; } = true;

    private BackupChoice? _choice;

    public BackupChoice Choice
    {
        get => _choice ?? BackupChoice.Everything;
        set => _choice = value;
    }

    public bool HasChoice => _choice is not null;

    public bool ShowNewChoiceNote { get; set; }

    private bool? _autoBackup;

    public bool AutoBackup
    {
        get => _autoBackup ?? false;
        set => _autoBackup = value;
    }

    public bool HasAutoBackup => _autoBackup is not null;

    public bool ShowAutoBackupNote { get; set; }

    public IReadOnlySet<ReminderReason> RemindedFor { get; set; } = new HashSet<ReminderReason>();
}

/// <summary>The pretend stay-awake locks: counts every take and every let-go, and notes a let-go of a lock that was not held.</summary>
internal sealed class FakeLocks : IBackupLocks
{
    private readonly Lock _lock = new();

    public int Acquires { get; private set; }

    public int Releases { get; private set; }

    /// <summary>Let-goes while nothing was held, and takes while already held: both are mistakes.</summary>
    public int Mistakes { get; private set; }

    public bool IsHeld { get; private set; }

    /// <summary>The time limit of the newest take.</summary>
    public TimeSpan? Limit { get; private set; }

    public void Acquire(TimeSpan? limit)
    {
        lock (_lock)
        {
            Limit = limit;
            Acquires++;
            Mistakes += IsHeld ? 1 : 0;
            IsHeld = true;
        }
    }

    public void Release()
    {
        lock (_lock)
        {
            Releases++;
            Mistakes += IsHeld ? 0 : 1;
            IsHeld = false;
        }
    }

    /// <summary>The rule of task 3.8: taken exactly once, let go exactly once, nothing held at the end.</summary>
    public void AssertTakenOnceAndReleasedOnce()
    {
        lock (_lock)
        {
            Assert.Equal(1, Acquires);
            Assert.Equal(1, Releases);
            Assert.Equal(0, Mistakes);
            Assert.False(IsHeld);
        }
    }
}

/// <summary>The pretend foreground service: Start runs the controller's RunAsync on another thread, like Android's service does.</summary>
internal sealed class FakeHost : IBackupHost
{
    private readonly CancellationTokenSource _service = new();

    public BackupController? Controller { get; set; }

    public int Starts { get; private set; }

    /// <summary>When set, Start throws this (Android refused to start the service).</summary>
    public Exception? Refuse { get; set; }

    /// <summary>When true, Start says yes but the service never calls RunAsync (Android accepted it and then never ran it).</summary>
    public bool NeverRuns { get; set; }

    public Task<PhotoLibrary.Backup.Engine.BackupRunResult>? Run { get; private set; }

    public void Start()
    {
        if (Refuse is not null)
        {
            throw Refuse;
        }

        Starts++;
        if (NeverRuns)
        {
            return;
        }

        var controller = Controller!;
        Run = Task.Run(() => controller.RunAsync(_service.Token));
    }

    /// <summary>Android ends the service (for example its 6-hour limit was reached).</summary>
    public void EndService() => _service.Cancel();
}
