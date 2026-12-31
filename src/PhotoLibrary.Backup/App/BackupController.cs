using PhotoLibrary.Backup.Engine;
using PhotoLibrary.Backup.Storage;

namespace PhotoLibrary.Backup.App;

/// <summary>Where the backup is in its life.</summary>
public enum BackupPhase
{
    /// <summary>No backup is going on.</summary>
    Idle,

    /// <summary>"Backup now" was tapped; the foreground service is being started.</summary>
    Starting,

    /// <summary>The engine is running.</summary>
    Running,

    /// <summary>Stop was asked for; the engine is ending its run.</summary>
    Stopping,
}

/// <summary>Who stopped a backup. Only the words on the screen differ; the engine always stops the same clean way.</summary>
public enum StopReason
{
    /// <summary>The Stop button in the app or in the notification.</summary>
    Person,

    /// <summary>Android 15+ ended the foreground service after its 6 hours a day.</summary>
    AndroidTimeLimit,

    /// <summary>Log out or "Change server": the backup ends first.</summary>
    LoggingOut,

    /// <summary>"Backup now" was tapped during a short automatic run: that one ends, and the normal backup goes on from the same byte (task 5.3).</summary>
    TakenOver,

    /// <summary>Automatic backup was switched off while an automatic run was going on.</summary>
    SwitchedOff,
}

/// <summary>Everything the Backup tab and the notification show, at one moment.</summary>
/// <param name="Progress">The newest progress report of the run going on; null when idle.</param>
/// <param name="LastResult">How the last run of THIS app session ended (the sentence may be replaced, see <see cref="StopReason.AndroidTimeLimit"/>).</param>
/// <param name="Summary">The counts from the phone's list; null until it was read once.</param>
/// <param name="PauseReason">Why the backup is paused by the rules right now (battery, Wi-Fi), or null.</param>
/// <param name="IsAutomatic">The run going on was started by Android's job (task 5.3): "Backup now" can take over.</param>
public sealed record BackupStatus(
    BackupPhase Phase,
    BackupProgress? Progress,
    BackupRunResult? LastResult,
    BackupSummary? Summary,
    string? PauseReason,
    ChoiceCheck Check = ChoiceCheck.None,
    bool IsAutomatic = false)
{
    public bool IsBusy => Phase != BackupPhase.Idle;
}

/// <summary>Whether the numbers belong to the backup choice of now (task 5.2d). Unless it is <see cref="None"/>, there is no summary.</summary>
public enum ChoiceCheck
{
    None,

    /// <summary>The phone is being scanned.</summary>
    Checking,

    /// <summary>The scan needs the photo access.</summary>
    NeedsAccess,

    /// <summary>The scan failed; it is tried again when the Backup tab opens.</summary>
    Failed,
}

/// <summary>The answer to a button: whether it worked, and a sentence for the screen.</summary>
public sealed record ActionAnswer(bool Ok, string Message);

/// <summary>
/// The backup of the phone app, as the screens and the foreground service see it (task 3.8a). Plain C#: the phone parts come in
/// through the ports of <c>BackupAppPorts.cs</c>, so all of this is tested on the PC.
/// <list type="bullet">
/// <item><see cref="Start"/> ("Backup now") checks <see cref="StartRules"/>, takes the stay-awake locks (<see cref="IBackupLocks"/>) and
/// asks the <see cref="IBackupHost"/> to start the foreground service. The service calls <see cref="RunAsync"/>, which runs the engine
/// once. A service that does not start, or does not call <see cref="RunAsync"/> within <see cref="StartLimit"/>, ends the attempt.</item>
/// <item><see cref="Stop"/> cancels the run (the app's and the notification's Stop, Android's time limit, log out).</item>
/// <item>The locks are taken once and let go once, however the attempt ends: complete, stopped, an exception, Android ending the
/// service, log out, or a service that never started.</item>
/// <item><see cref="RunAutomaticAsync"/> is the short run of Android's background job (task 5.3), without the foreground service. It never
/// runs beside another run. "Backup now" takes it over: the short run ends, the normal one waits for that and goes on.</item>
/// <item>The network and battery rules (<see cref="PauseRules"/>) drive the engine's <see cref="BackupPause"/> at every change, also
/// while idle, so a run that starts on mobile data with "Wi-Fi only" starts paused.</item>
/// <item><see cref="Changed"/> rings after every change of <see cref="Status"/> (at most 4 progress reports a second, from the engine).</item>
/// </list>
/// </summary>
public sealed class BackupController : IDisposable
{
    private readonly Func<BackupPause, CancellationToken, Task<BackupEngine>> _engineFactory;
    private readonly IBackupAccount _account;
    private readonly IServerOnline _server;
    private readonly IBackupPermissions _permissions;
    private readonly IDeviceConditions _device;
    private readonly IBackupSettings _settings;
    private readonly IBackupHost _host;
    private readonly IBackupLocks _locks;
    private readonly TimeProvider _time;
    private readonly BackupPause _pause = new();
    private readonly SemaphoreSlim _engineGate = new(1, 1);
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly Lock _lock = new();

    private readonly Action? _wifiOnlyChanged; // the automatic backup's jobs are planned again
    private readonly Action? _fullBackup;      // a run backed up everything: the reminder may go (task 5.3d)
    private BackupEngine? _engine;
    private BackupStatus _status = new(BackupPhase.Idle, null, null, null, null);
    private bool _pausedForBattery;
    private ActiveRun? _run;                      // the run that owns the status and the locks now
    private Task _runDone = Task.CompletedTask;   // ends when no run is left, also not one that was taken over
    private bool _locksHeld;
    private ITimer? _startWatch;
    private int _startAttempt;

    /// <summary>How long the foreground service may take to call <see cref="RunAsync"/> after <see cref="Start"/>.</summary>
    public static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(30);

    /// <summary>Android lets go of the locks of an automatic run after this time, whatever happens (the run itself is shorter).</summary>
    public static readonly TimeSpan AutomaticLockLimit = TimeSpan.FromMinutes(10);

    public BackupController(
        Func<BackupPause, CancellationToken, Task<BackupEngine>> engineFactory,
        IBackupAccount account,
        IServerOnline server,
        IBackupPermissions permissions,
        IDeviceConditions device,
        IBackupSettings settings,
        IBackupHost host,
        IBackupLocks locks,
        TimeProvider? time = null,
        Action? wifiOnlyChanged = null,
        Action? fullBackup = null)
    {
        _fullBackup = fullBackup;
        _wifiOnlyChanged = wifiOnlyChanged;
        _engineFactory = engineFactory;
        _account = account;
        _server = server;
        _permissions = permissions;
        _device = device;
        _settings = settings;
        _host = host;
        _locks = locks;
        _time = time ?? TimeProvider.System;

        _device.Changed += OnConditionsChanged;
        _server.Changed += RaiseChanged;
        ApplyPauseRules();
    }

    /// <summary>Rings after every change of <see cref="Status"/> and when the server goes on or off. May ring on any thread.</summary>
    public event Action? Changed;

    public BackupStatus Status
    {
        get
        {
            lock (_lock)
            {
                return _status;
            }
        }
    }

    /// <summary>"Wi-Fi only" (true, the default) or "Wi-Fi and mobile data". A change acts at once, also during a run.</summary>
    public bool WifiOnly
    {
        get => _settings.WifiOnly;
        set
        {
            _settings.WifiOnly = value;
            ApplyPauseRules();
            _wifiOnlyChanged?.Invoke();
        }
    }

    /// <summary>Null when "Backup now" may start; otherwise why not. The permissions are read fresh every time.</summary>
    public StartBlock? WhyNotStart() =>
        Check(Status);

    private StartBlock? Check(BackupStatus status) =>
        StartRules.Check(status is { IsBusy: true, IsAutomatic: false }, _account.Current is not null, _permissions.Read(), _server.IsOnline, _account.IsChecking)
        ?? (status.Check == ChoiceCheck.Checking ? StartBlock.CheckingPhotos : null);

    /// <summary>
    /// "Backup now": checks the rules, then starts the foreground service (which calls <see cref="RunAsync"/>). Returns null when it
    /// started, or the reason it did not.
    /// </summary>
    public StartBlock? Start()
    {
        int attempt;
        ActiveRun? automatic = null;
        lock (_lock)
        {
            var block = Check(_status);
            if (block is not null)
            {
                return block;
            }

            if (_status.IsAutomatic)
            {
                // The short run gives everything away now and ends; RunAsync waits until it is really over.
                automatic = _run;
                if (automatic is not null)
                {
                    automatic.Reason ??= StopReason.TakenOver;
                }

                _run = null;
                ReleaseLocks();
            }

            _status = _status with { Phase = BackupPhase.Starting, Progress = null, IsAutomatic = false };
            attempt = ++_startAttempt;
            TakeLocks();

            // A service that Android accepted but never runs would leave "Starting…" (and the locks) for ever.
            _startWatch?.Dispose();
            _startWatch = _time.CreateTimer(_ => OnStartTooSlow(attempt), null, StartLimit, Timeout.InfiniteTimeSpan);
        }

        automatic?.Cancel();
        RaiseChanged();

        try
        {
            _host.Start(); // at once, also after a take-over: Android allows it only right after the tap
        }
        catch (Exception exception)
        {
            // Android can refuse to start a foreground service. Say so; nothing was changed.
            EndStartAttempt(attempt, new BackupRunResult(BackupRunKind.Failed, BackupTexts.CouldNotStart(exception.Message)));
        }

        return null;
    }

    /// <summary>
    /// Runs the engine once. Called by the foreground service (on Android) after <see cref="Start"/>; the service ends itself when it
    /// returns. <paramref name="serviceToken"/> is cancelled when Android ends the service. Never throws for a run that went wrong:
    /// the result says what happened.
    /// </summary>
    public async Task<BackupRunResult> RunAsync(CancellationToken serviceToken)
    {
        var target = _account.Current;
        ActiveRun run;

        lock (_lock)
        {
            if (_status.Phase is BackupPhase.Running or BackupPhase.Stopping)
            {
                return new BackupRunResult(BackupRunKind.AlreadyRunning, BackupTexts.AlreadyRunning);
            }
        }

        if (target is null)
        {
            // Logged out between the tap and the start of the service: the attempt ends here, and so do its locks.
            var notLoggedIn = new BackupRunResult(BackupRunKind.LoginEnded, BackupTexts.NotLoggedIn);
            lock (_lock)
            {
                StopStartWatch();
                ReleaseLocks();
            }

            SetIdle(notLoggedIn);
            return notLoggedIn;
        }

        lock (_lock)
        {
            if (_status.Phase is BackupPhase.Running or BackupPhase.Stopping)
            {
                return new BackupRunResult(BackupRunKind.AlreadyRunning, BackupTexts.AlreadyRunning);
            }

            StopStartWatch();
            TakeLocks(); // already held after Start; taken here when Android restarted the service by itself
            run = BeginRun(serviceToken, automatic: false);
        }

        return await RunToTheEndAsync(run, target, limits: null);
    }

    /// <summary>
    /// The short run of Android's background job (task 5.3): the same engine and the same list, but it waits for nothing, stops after
    /// <paramref name="timeLimit"/> and shows no notification. Ask <see cref="AutoBackupRules"/> first. While any backup is going on it does
    /// nothing. <paramref name="jobToken"/> is cancelled when Android ends the job.
    /// </summary>
    public async Task<BackupRunResult> RunAutomaticAsync(TimeSpan timeLimit, CancellationToken jobToken)
    {
        if (_account.Current is not { } target)
        {
            return new BackupRunResult(BackupRunKind.LoginEnded, BackupTexts.NotLoggedIn);
        }

        ActiveRun run;
        lock (_lock)
        {
            if (_status.IsBusy || _status.Check == ChoiceCheck.Checking)
            {
                return new BackupRunResult(BackupRunKind.AlreadyRunning, BackupTexts.AlreadyRunning);
            }

            TakeLocks(AutomaticLockLimit);
            run = BeginRun(jobToken, automatic: true);
        }

        return await RunToTheEndAsync(run, target, RunLimits.Automatic(timeLimit) with
        {
            StoppedByPerson = () => run.Reason is StopReason.Person or StopReason.LoggingOut or StopReason.SwitchedOff,
        });
    }

    /// <summary>
    /// What waits, from the phone and its own list only: no request to the server. Null when it cannot be said now (a backup is going on, no
    /// photo access, nobody logged in).
    /// </summary>
    public async Task<WaitingWork?> LookOnThePhoneAsync(CancellationToken cancellationToken)
    {
        var engine = await GetEngineAsync(cancellationToken);
        await _scanGate.WaitAsync(cancellationToken); // a backup that starts now waits for this scan
        try
        {
            return Status.IsBusy || !_permissions.Read().AllowsBackup || _account.Current is not { } target
                ? null
                : await engine.LookForWorkAsync(target, _settings.Choice, cancellationToken);
        }
        finally
        {
            _scanGate.Release();
        }
    }

    /// <summary>True when the person tapped "Backup now" at least once for the server and account of now.</summary>
    public async Task<bool> HasRunByHandAsync(CancellationToken cancellationToken) =>
        _account.Current is { } target && await (await GetEngineAsync(cancellationToken)).HasRunByHandAsync(target, cancellationToken);

    /// <summary>Automatic backup was switched off: an automatic run ends now. A backup by hand goes on.</summary>
    public void StopAutomatic()
    {
        if (Status is { IsBusy: true, IsAutomatic: true })
        {
            Stop(StopReason.SwitchedOff);
        }
    }

    // Called inside _lock.
    private ActiveRun BeginRun(CancellationToken outer, bool automatic)
    {
        var run = new ActiveRun(outer, before: _runDone);
        _run = run;
        _runDone = Task.WhenAll(run.Before, run.Done.Task);
        _status = _status with { Phase = BackupPhase.Running, Progress = null, IsAutomatic = automatic };
        return run;
    }

    private async Task<BackupRunResult> RunToTheEndAsync(ActiveRun run, BackupTarget target, RunLimits? limits)
    {
        var stop = run.Stop;
        var tookOver = false;
        var result = BackupEngine.Cancelled(limits);
        try
        {
            RaiseChanged();
            try
            {
                await run.Before.WaitAsync(stop.Token); // two backups never run at the same time
                var engine = await GetEngineAsync(stop.Token);
                await _scanGate.WaitAsync(stop.Token); // a scan after a change of the choice ends first
                _scanGate.Release();
                ApplyPauseRules();
                result = await engine.RunAsync(target, _settings.Choice, new ProgressSink(this, run), stop.Token, limits);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                result = BackupEngine.Cancelled(limits); // stopped before the engine was ready
            }
            catch (Exception exception)
            {
                result = new BackupRunResult(BackupRunKind.Failed, BackupTexts.Failed(exception.Message));
            }

            if (result.Kind == BackupRunKind.Stopped && run.Reason == StopReason.AndroidTimeLimit)
            {
                result = result with { Message = BackupTexts.StoppedByAndroidTimeLimit };
            }
        }
        finally
        {
            // Whatever happened above, the phone may sleep again. A run that "Backup now" took over owns nothing any more.
            lock (_lock)
            {
                tookOver = _run != run;
                if (!tookOver)
                {
                    _run = null;
                    ReleaseLocks();
                    _status = _status with { Phase = BackupPhase.Idle, Progress = null, LastResult = result, IsAutomatic = false };
                }
            }

            stop.Dispose();
            if (tookOver)
            {
                run.Done.TrySetResult();
            }
        }

        if (result.IsComplete)
        {
            _fullBackup?.Invoke();
        }

        if (!tookOver)
        {
            RaiseChanged();
            await RefreshQuietlyAsync();
            run.Done.TrySetResult();
        }

        return result;
    }

    /// <summary>Stops a running backup (the list stays correct; the next run goes on from where it stopped). Nothing happens when idle.</summary>
    public void Stop(StopReason reason = StopReason.Person)
    {
        ActiveRun? run;
        lock (_lock)
        {
            run = _run;
            if (run is null)
            {
                return;
            }

            run.Reason ??= reason;
            _status = _status with { Phase = BackupPhase.Stopping };
        }

        RaiseChanged();
        run.Cancel();
    }

    /// <summary>Stops a running backup and waits until it has ended (before log out or "Change server").</summary>
    public async Task StopAndWaitAsync(StopReason reason, CancellationToken cancellationToken)
    {
        Stop(reason);
        Task running;
        lock (_lock)
        {
            running = _runDone;
        }

        await running.WaitAsync(cancellationToken);
    }

    /// <summary>Reads the counts again from the phone's list (no request to the server).</summary>
    public async Task<BackupSummary?> RefreshAsync(CancellationToken cancellationToken)
    {
        var engine = await GetEngineAsync(cancellationToken);
        if (await engine.NeedsScanForAsync(_settings.Choice, cancellationToken))
        {
            return await RefreshFromPhoneAsync(cancellationToken); // the list's numbers belong to another choice
        }

        var summary = await engine.GetSummaryAsync(cancellationToken);
        lock (_lock)
        {
            _status = _status with { Summary = summary };
        }

        RaiseChanged();
        return summary;
    }

    /// <summary>
    /// Reads the counts again, also counting the new photos on the phone that no run has met yet (no request to the server). The Backup tab
    /// asks this every time it opens. When the list was sorted for another backup choice (a change that was not scanned yet, for example the
    /// app was closed during it), the phone is scanned first and no old number is shown meanwhile. Otherwise the list is not changed.
    /// Null when there are no numbers to show (<see cref="BackupStatus.Check"/> says why).
    /// </summary>
    public async Task<BackupSummary?> RefreshFromPhoneAsync(CancellationToken cancellationToken)
    {
        var engine = await GetEngineAsync(cancellationToken);
        await _scanGate.WaitAsync(cancellationToken);
        try
        {
            var choice = _settings.Choice;
            if (await engine.NeedsScanForAsync(choice, cancellationToken))
            {
                lock (_lock)
                {
                    if (_status.IsBusy)
                    {
                        return null; // the run going on scans by itself
                    }

                    _status = _status with { Summary = null, Check = ChoiceCheck.Checking };
                }

                RaiseChanged();

                // Without all photos the phone's list is partial: photos the app may not see would look "gone".
                if (!_permissions.Read().AllowsBackup || !await engine.ScanForChoiceAsync(choice, cancellationToken))
                {
                    SetCheck(ChoiceCheck.NeedsAccess);
                    return null;
                }
            }

            var summary = await engine.GetSummaryWithPhoneAsync(choice, cancellationToken);
            lock (_lock)
            {
                if (choice != _settings.Choice)
                {
                    return null; // changed meanwhile: the next refresh counts for the new one
                }

                _status = _status with { Summary = summary, Check = ChoiceCheck.None };
            }

            RaiseChanged();
            return summary;
        }
        catch
        {
            lock (_lock)
            {
                if (_status.Check == ChoiceCheck.Checking)
                {
                    _status = _status with { Check = ChoiceCheck.Failed };
                }
            }

            RaiseChanged();
            throw;
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private void SetCheck(ChoiceCheck check)
    {
        lock (_lock)
        {
            _status = _status with { Check = check };
        }

        RaiseChanged();
    }

    // ---------------------------------------------------------------- the backup choice (task 5.2d)

    /// <summary>What is backed up.</summary>
    public BackupChoice Choice => _settings.Choice;

    /// <summary>True on a phone that updated and has not shown "New: choose what to back up" yet.</summary>
    public bool ShowNewChoiceNote => _settings.ShowNewChoiceNote;

    /// <summary>The note was on the screen: it does not come again.</summary>
    public void NewChoiceNoteWasShown() => _settings.ShowNewChoiceNote = false;

    /// <summary>The choice is locked while a backup runs (a run keeps the choice it started with) and while the phone is being scanned.</summary>
    public bool CanChangeChoice => Status is { IsBusy: false, Check: not ChoiceCheck.Checking };

    /// <summary>True when a backup has ever been started on this phone (the setup page then no longer offers the choice).</summary>
    public async Task<bool> HasRunBeforeAsync(CancellationToken cancellationToken) =>
        await (await GetEngineAsync(cancellationToken)).HasRunBeforeAsync(cancellationToken);

    /// <summary>
    /// The question before the choice changes to <paramref name="to"/>, with numbers counted now from the phone and its list. Nothing
    /// changes. Null when there is nothing to ask (the same choice, or the choice is locked) or the photos cannot be counted.
    /// </summary>
    public async Task<ChoiceQuestion?> AskChoiceAsync(BackupChoice to, CancellationToken cancellationToken)
    {
        var from = _settings.Choice;
        if (to == from || !CanChangeChoice || !_permissions.Read().AllowsBackup)
        {
            return null;
        }

        var engine = await GetEngineAsync(cancellationToken);
        var change = await engine.PreviewChoiceAsync(from, to, cancellationToken);
        return ChoiceQuestion.For(to, change, _settings.WifiOnly);
    }

    /// <summary>
    /// Changes the choice and scans the phone at once, so the numbers are right. No backup is started, and nothing is deleted anywhere.
    /// Refused while a backup runs or the phone is being scanned.
    /// </summary>
    public async Task<ActionAnswer> ChangeChoiceAsync(BackupChoice to, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_status.IsBusy || _status.Check == ChoiceCheck.Checking)
            {
                return new ActionAnswer(false, BackupTexts.ChoiceLocked);
            }

            if (to == _settings.Choice)
            {
                return new ActionAnswer(true, "");
            }

            _settings.Choice = to;
            _status = _status with { Summary = null, LastResult = null, Check = ChoiceCheck.Checking };
        }

        RaiseChanged();
        try
        {
            await RefreshFromPhoneAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            SetCheck(ChoiceCheck.Failed);
        }

        return new ActionAnswer(true, "");
    }

    /// <summary>The items of one list ("Deleted on the server", "Not accepted", "Too big"), newest first.</summary>
    public async Task<IReadOnlyList<BackupItemInfo>> ListAsync(BackupItemState state, CancellationToken cancellationToken)
    {
        var engine = await GetEngineAsync(cancellationToken);
        return await engine.ListAsync(state, cancellationToken);
    }

    /// <summary>"Back up again" for items deleted forever on the server: the server forgets them and the next Backup now sends them.</summary>
    public async Task<ActionAnswer> BackUpAgainAsync(IReadOnlyList<string> sha256s, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sha256s);
        if (Status.IsBusy)
        {
            return new ActionAnswer(false, BackupTexts.WaitUntilTheBackupEnds);
        }

        if (!_server.IsOnline)
        {
            return new ActionAnswer(false, BackupTexts.NeedsTheServer);
        }

        try
        {
            var engine = await GetEngineAsync(cancellationToken);
            var count = await engine.BackUpAgainAsync(sha256s, cancellationToken);
            await RefreshQuietlyAsync();
            return new ActionAnswer(true, BackupTexts.WillBeBackedUp(count));
        }
        catch (BackupServerException exception)
        {
            return new ActionAnswer(false, exception.Message);
        }
    }

    /// <summary>"Try again" for items the server refused three times (null = all of them).</summary>
    public async Task<ActionAnswer> TryAgainAsync(IReadOnlyList<string>? itemIds, CancellationToken cancellationToken)
    {
        if (Status.IsBusy)
        {
            return new ActionAnswer(false, BackupTexts.WaitUntilTheBackupEnds);
        }

        var engine = await GetEngineAsync(cancellationToken);
        var count = await engine.TryNotAcceptedAgainAsync(itemIds, cancellationToken);
        await RefreshQuietlyAsync();
        return new ActionAnswer(true, BackupTexts.WillBeBackedUp(count));
    }

    public void Dispose()
    {
        _device.Changed -= OnConditionsChanged;
        _server.Changed -= RaiseChanged;
        Stop(StopReason.LoggingOut);
        lock (_lock)
        {
            if (_run is null)
            {
                // No run owns the locks (it would let them go itself): end a start that is still waiting.
                StopStartWatch();
                ReleaseLocks();
            }
        }

        _engineGate.Dispose();
    }

    // ---------------------------------------------------------------- private: the locks and the start

    // Called inside _lock. Taken at most once per attempt.
    private void TakeLocks(TimeSpan? limit = null)
    {
        if (!_locksHeld)
        {
            _locks.Acquire(limit);
            _locksHeld = true;
        }
    }

    // Called inside _lock. Let go at most once.
    private void ReleaseLocks()
    {
        if (_locksHeld)
        {
            _locksHeld = false;
            _locks.Release();
        }
    }

    // Called inside _lock.
    private void StopStartWatch()
    {
        _startWatch?.Dispose();
        _startWatch = null;
    }

    private void OnStartTooSlow(int attempt) =>
        EndStartAttempt(attempt, new BackupRunResult(BackupRunKind.Failed, BackupTexts.ServiceDidNotStart));

    // Ends a start that never became a run (the service failed or never called RunAsync). Does nothing when that attempt is already
    // running or over.
    private void EndStartAttempt(int attempt, BackupRunResult result)
    {
        lock (_lock)
        {
            if (attempt != _startAttempt || _status.Phase != BackupPhase.Starting)
            {
                return;
            }

            StopStartWatch();
            ReleaseLocks();
            _status = _status with { Phase = BackupPhase.Idle, Progress = null, LastResult = result };
        }

        RaiseChanged();
    }

    // ---------------------------------------------------------------- private

    private async Task<BackupEngine> GetEngineAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _engine) is { } ready)
        {
            return ready;
        }

        await _engineGate.WaitAsync(cancellationToken);
        try
        {
            return _engine ??= await _engineFactory(_pause, cancellationToken);
        }
        finally
        {
            _engineGate.Release();
        }
    }

    private void OnConditionsChanged() => ApplyPauseRules();

    private void ApplyPauseRules()
    {
        string? reason;
        bool changed;
        lock (_lock)
        {
            var decision = PauseRules.Decide(_device.Current, _settings.WifiOnly, _pausedForBattery);
            _pausedForBattery = decision.PausedForBattery;
            reason = decision.Reason;
            changed = _status.PauseReason != reason;
            _status = _status with { PauseReason = reason };
        }

        if (reason is null)
        {
            _pause.Resume();
        }
        else
        {
            _pause.Pause(reason);
        }

        if (changed)
        {
            RaiseChanged();
        }
    }

    private void SetIdle(BackupRunResult result)
    {
        lock (_lock)
        {
            _status = _status with { Phase = BackupPhase.Idle, Progress = null, LastResult = result };
        }

        RaiseChanged();
    }

    // The counts after a run or a button: a list that cannot be read now does not hide the result of the run.
    private async Task RefreshQuietlyAsync()
    {
        try
        {
            await RefreshAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The screen keeps the old counts; the next refresh tries again.
        }
    }

    private void OnProgress(ActiveRun run, BackupProgress progress)
    {
        lock (_lock)
        {
            if (_run != run)
            {
                return; // a late report after the run ended or was taken over
            }

            _status = _status with { Progress = progress };
        }

        RaiseChanged();
    }

    private void RaiseChanged() => Changed?.Invoke();

    // Reports go straight to the controller (not through Progress<T>, which would post them to a UI thread that may not exist: the
    // foreground service has none).
    private sealed class ProgressSink(BackupController owner, ActiveRun run) : IProgress<BackupProgress>
    {
        public void Report(BackupProgress value) => owner.OnProgress(run, value);
    }

    /// <summary>One run: how to stop it, who stopped it, and when it is really over.</summary>
    private sealed class ActiveRun(CancellationToken outer, Task before)
    {
        /// <summary>The run before this one; it may still be ending.</summary>
        public Task Before { get; } = before;

        public CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(outer);

        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public StopReason? Reason { get; set; }

        public void Cancel()
        {
            try
            {
                Stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // It ended by itself a moment ago.
            }
        }
    }
}
