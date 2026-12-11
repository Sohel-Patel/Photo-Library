namespace PhotoLibrary.Backup.Engine;

/// <summary>
/// Holds the current <see cref="BackupProgress"/> of a run and hands it to the screen at most once every
/// <see cref="BackupEngineOptions.ProgressInterval"/> (250 ms = 4 a second). An update that comes too early is not lost: the newest
/// one is sent when the interval has passed (a timer of the engine's clock), so the screen always ends on the latest picture.
/// Safe to call from any thread (the fingerprint thread and the upload both report).
/// </summary>
internal sealed class ProgressReporter : IDisposable
{
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SpeedSampleGap = TimeSpan.FromMilliseconds(100);

    private readonly IProgress<BackupProgress>? _sink;
    private readonly TimeProvider _time;
    private readonly TimeSpan _interval;
    private readonly Lock _lock = new();
    private readonly Queue<(long Timestamp, long Bytes)> _samples = new();

    private BackupProgress _current = new(BackupStage.Scanning, 0, 0, null, 0, 0, 0, 0, null);
    private bool _hasSent;
    private long _lastSentAt;
    private bool _pending;
    private long _lastSample;
    private ITimer? _timer;
    private bool _disposed;

    public ProgressReporter(IProgress<BackupProgress>? sink, TimeProvider time, TimeSpan interval)
    {
        _sink = sink;
        _time = time;
        _interval = interval;
    }

    /// <summary>How many reports were really handed to the screen (tests read it).</summary>
    public int ReportsSent { get; private set; }

    public BackupProgress Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    /// <summary>Changes the current picture and, when it is time, hands it on.</summary>
    public void Update(Func<BackupProgress, BackupProgress> change)
    {
        BackupProgress? toSend = null;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var before = _current.RunBytesSent;
            _current = change(_current);
            var now = _time.GetTimestamp();
            if (_current.RunBytesSent != before)
            {
                AddSample(now, _current.RunBytesSent);
            }

            _current = _current with { BytesPerSecond = Speed(now) };

            if (_sink is null)
            {
                return;
            }

            var waited = _hasSent ? _time.GetElapsedTime(_lastSentAt, now) : TimeSpan.MaxValue;
            if (waited >= _interval)
            {
                toSend = TakeForSending(now);
            }
            else
            {
                _pending = true;
                _timer ??= _time.CreateTimer(OnTimer, null, _interval - waited, Timeout.InfiniteTimeSpan);
            }
        }

        if (toSend is not null)
        {
            _sink!.Report(toSend);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _pending = false;
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void OnTimer(object? state)
    {
        BackupProgress? toSend = null;
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
            if (_pending && !_disposed)
            {
                toSend = TakeForSending(_time.GetTimestamp());
            }
        }

        if (toSend is not null)
        {
            _sink!.Report(toSend);
        }
    }

    // Called with the lock held.
    private BackupProgress TakeForSending(long now)
    {
        _hasSent = true;
        _lastSentAt = now;
        _pending = false;
        ReportsSent++;
        return _current;
    }

    private void AddSample(long now, long bytes)
    {
        // At most one sample every 100 ms, so a fast upload does not fill the queue with thousands of entries.
        if (_samples.Count > 0 && _time.GetElapsedTime(_lastSample, now) < SpeedSampleGap)
        {
            return;
        }

        _lastSample = now;
        _samples.Enqueue((now, bytes));
        while (_samples.Count > 1 && _time.GetElapsedTime(_samples.Peek().Timestamp, now) > SpeedWindow)
        {
            _samples.Dequeue();
        }
    }

    private double Speed(long now)
    {
        if (_samples.Count < 2)
        {
            return 0;
        }

        var oldest = _samples.Peek();
        var seconds = _time.GetElapsedTime(oldest.Timestamp, now).TotalSeconds;
        return seconds <= 0 ? 0 : (_current.RunBytesSent - oldest.Bytes) / seconds;
    }
}
