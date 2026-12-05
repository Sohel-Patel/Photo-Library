using System.Diagnostics;

namespace PhotoLibrary.Server.StartupCheck;

/// <summary>
/// The startup check: repairs what a sudden stop (laptop switched off, power cut) can leave behind.
/// See "Phase 1, last task: Startup check" in docs/plan.md.
/// <para>
/// It runs in <see cref="StartAsync"/>, so it is finished before the server accepts requests and before
/// the thumbnail job starts (hosted services start one after the other, in the order they were added).
/// Nothing else touches the files at that time, so no lock is needed.
/// </para>
/// <para>
/// It must never stop the server from starting: a problem is logged, and the server starts anyway.
/// Its time is logged, so we can see if it ever gets slow on a big library.
/// </para>
/// </summary>
internal sealed class StartupCheckHostedService(
    LeftoverUploadFinisher leftoverUploads,
    ILogger<StartupCheckHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        // (a) Finished uploads left in uploads/tmp.
        var uploads = new LeftoverUploadResult(0, 0, 0);
        try
        {
            uploads = await leftoverUploads.FinishAllAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            uploads = uploads with { Problems = uploads.Problems + 1 };
            logger.LogError(ex, "Startup check: finishing the uploads left in uploads/tmp failed. The server starts anyway");
        }

        logger.LogInformation(
            "Startup check finished in {Seconds:0.0} s: {Saved} uploads saved, {ThrownAway} uploads thrown away, {Problems} problems",
            stopwatch.Elapsed.TotalSeconds, uploads.Saved, uploads.ThrownAway, uploads.Problems);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
