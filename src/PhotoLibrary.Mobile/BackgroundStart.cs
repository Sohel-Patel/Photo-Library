using PhotoLibrary.Backup.App;
using PhotoLibrary.Backup.Engine;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Connect;

namespace PhotoLibrary.Mobile.PhoneBackup;

/// <summary>What one job did: a run with its result, or the reason why there was none. Both null: Android ended the job before anything began.</summary>
/// <param name="Work">What waited on the phone before the run, when the job got that far.</param>
public sealed record BackgroundOutcome(AutoBackupBlock? Block, BackupRunResult? Result, WaitingWork? Work = null)
{
    /// <summary>One line for the phone's log. No names, addresses or files.</summary>
    public override string ToString() => Result is { } run ? $"ran: {run.Kind}" : Block is { } block ? $"did not run: {block}" : "ended by Android";
}

/// <summary>
/// One automatic backup without a screen (task 5.3c): Android's job calls it. The app may have been started only for this, so the saved server and the
/// login are read first. Everything else is as with "Backup now": the same controller, list and login. Plain C#, tested in
/// PhotoLibrary.Backup.Tests.
/// </summary>
/// <param name="isOnTheScreen">Whether the person has the app open. Then the login's own timer is left alone.</param>
public sealed class BackgroundStart(
    ServerConnection connection,
    ServerTrust trust,
    AuthSession session,
    IBackupAccount account,
    BackupController controller,
    IBackupPermissions permissions,
    IDeviceConditions device,
    IBackupSettings settings,
    BackupReminder reminder,
    Func<bool> isOnTheScreen)
{
    /// <summary>A run ends by itself after this long. Android gives a job about 10 minutes.</summary>
    public static readonly TimeSpan RunTime = TimeSpan.FromMinutes(8);

    private static readonly TimeSpan AccountLimit = TimeSpan.FromSeconds(5);

    private int _running;

    /// <param name="jobToken">Cancelled when Android ends the job.</param>
    public async Task<BackgroundOutcome> RunAsync(CancellationToken jobToken)
    {
        // The hourly job and the new photo job can come at the same moment.
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return new BackgroundOutcome(AutoBackupBlock.AlreadyRunning, null);
        }

        try
        {
            if (!isOnTheScreen())
            {
                session.PauseTimer(); // Android started the app only for this job; the App resumes it when a person opens the app
            }

            reminder.JobStarts();
            var outcome = await RunOnceAsync(jobToken);
            reminder.AfterJob(outcome.Block, outcome.Result, outcome.Work, session.LoggedOutNotice == AuthSession.AccountTurnedOffText);
            return outcome;
        }
        catch (OperationCanceledException) when (jobToken.IsCancellationRequested)
        {
            return new BackgroundOutcome(null, null);
        }
        finally
        {
            await session.WaitForRefreshAsync();
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<BackgroundOutcome> RunOnceAsync(CancellationToken jobToken)
    {
        if (!settings.AutoBackup)
        {
            return new BackgroundOutcome(AutoBackupBlock.SwitchedOff, null);
        }

        var loggedIn = await FindAccountAsync(jobToken);
        var facts = new AutoBackupFacts(
            SwitchedOn: true,
            loggedIn,
            controller.Status.IsBusy,
            FirstBackupByHandDone: loggedIn && await controller.HasRunByHandAsync(jobToken),
            permissions.Read(),
            device.Current,
            settings.WifiOnly);

        WaitingWork? work = null;
        var block = await AutoBackupRules.WhyNotAsync(
            facts,
            async token =>
            {
                work = await controller.LookOnThePhoneAsync(token);
                return work is { Count: > 0 };
            },
            AskServerAsync,
            jobToken);

        return block is null
            ? new BackgroundOutcome(null, await controller.RunAutomaticAsync(RunTime, jobToken), work)
            : new BackgroundOutcome(block, null, work);
    }

    private async Task<bool> FindAccountAsync(CancellationToken cancellationToken)
    {
        if (connection.Current is null)
        {
            await connection.LoadAsync(cancellationToken);
        }

        // The saved login is read from the phone's safe place, which takes a moment. The server is not asked.
        for (var waited = TimeSpan.Zero; account.Current is null && account.IsChecking && waited < AccountLimit; waited += Pause)
        {
            await Task.Delay(Pause, cancellationToken);
        }

        return account.Current is not null;
    }

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    // One question of at most 3 seconds, without the login. Only a server that shows the saved key over the encrypted connection is ours
    // (question A8): a phone that still uses plain HTTP waits until the person opens the app and it has moved.
    private async Task<AutoServerAnswer> AskServerAsync(CancellationToken cancellationToken)
    {
        if (connection.Current is not { Encrypted: true, PublicKey: not null, KeyChanged: false })
        {
            return AutoServerAnswer.NotProven;
        }

        return await trust.CheckNowAsync(cancellationToken) switch
        {
            TrustAnswer.Verified => AutoServerAnswer.Ready,
            TrustAnswer.CannotReach => AutoServerAnswer.Off,
            _ => AutoServerAnswer.NotProven,
        };
    }
}
