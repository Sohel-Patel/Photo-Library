using System.Diagnostics;

namespace PhotoLibrary.Server.StartupCheck;

/// <summary>
/// The startup check: repairs what a sudden stop (laptop switched off, power cut) can leave behind.
/// See "Phase 1, last task: Startup check" in docs/plan.md.
/// <list type="number">
/// <item>(a) Finished uploads left in uploads/tmp are saved (<see cref="LeftoverUploadFinisher"/>).</item>
/// <item>(b) Library files without a database row are deleted or adopted (<see cref="MissingRowRepair"/>).</item>
/// </list>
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
    MissingRowRepair missingRows,
    ILogger<StartupCheckHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        // (a) first: the uploads it saves get their rows, so (b) does not see them as files without a row.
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

        // (b) runs even if (a) failed.
        var library = new MissingRowResult(0, 0, 0, 0);
        try
        {
            library = await missingRows.RepairAllAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            library = library with { Problems = library.Problems + 1 };
            logger.LogError(ex, "Startup check: checking the library for files without a row failed. The server starts anyway");
        }

        logger.LogInformation(
            "Startup check finished in {Seconds:0.0} s: {Saved} uploads saved, {ThrownAway} uploads thrown away, " +
            "{Adopted} files adopted, {Deleted} extra files deleted, {LeftAlone} files left alone, {Problems} problems",
            stopwatch.Elapsed.TotalSeconds, uploads.Saved, uploads.ThrownAway,
            library.Adopted, library.Deleted, library.LeftAlone, uploads.Problems + library.Problems);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
